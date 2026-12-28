// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Runtime.ExceptionServices;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Repo;
using idunno.AtProto.Sync;

using Microsoft.Extensions.Logging;

namespace idunno.Bluesky.Labeler.Issuance;

/// <summary>Resolves issuance targets through the existing identity and repository clients.</summary>
/// <remarks><para>Resolution verifies identity and record location, not an application's lexicon schema.
/// Withdrawals never call this component: the stored DID and signed scope remain usable when the subject
/// has been deleted or its PDS is unavailable.</para></remarks>
internal sealed class LabelTargetResolver(
    HttpClient httpClient,
    ILoggerFactory loggerFactory,
    Func<AtUri, Cid, CancellationToken, Task<bool>>? historicalPostVersionExists = null)
{
    /// <summary>The PLC directory that identity resolution uses by default for <c>did:plc</c> documents.</summary>
    private static readonly Uri s_plcDirectory = new("https://plc.directory/");

    /// <summary>A repository status is a few small fields; anything larger is not a status response.</summary>
    private const int MaximumRepoStatusResponseSize = 16 * 1024;
    /// <summary>Verifies identity and, for records, checks the requested version at its discovered PDS.</summary>
    /// <remarks><para>An omitted CID remains omitted in the returned target: fetching a record proves its
    /// existence at lookup time, but must not silently change a URI-wide decision into a pinned one.</para></remarks>
    internal async Task<LabelServiceResult<LabelTarget>> ResolveAsync(LabelTarget target, CancellationToken token)
    {
        try
        {
            Did? did = target.Repository as Did;
            if (target.Repository is Handle handle)
            {
                did = await IdentityResolution.ResolveHandleAsync(
                    handle: handle,
                    httpClient: httpClient,
                    loggerFactory: loggerFactory,
                    cancellationToken: token).ConfigureAwait(false);
                if (did is null || !await IdentityResolution.VerifyHandleAsync(
                    handle: handle,
                    did: did,
                    httpClient: httpClient,
                    loggerFactory: loggerFactory,
                    cancellationToken: token).ConfigureAwait(false))
                {
                    return Failure("The handle and account ID could not be confirmed as belonging to each other.");
                }
            }

            if (did is null)
            {
                return Failure("The account identifier could not be resolved.");
            }

            DidDocument? document = null;
            HttpRequestException? identityFailure = null;
            try
            {
                document = await IdentityResolution.ResolveDidDocumentAsync(
                    did: did,
                    httpClient: httpClient,
                    loggerFactory: loggerFactory,
                    cancellationToken: token).ConfigureAwait(false);
            }
            catch (HttpRequestException exception)
            {
                identityFailure = exception;
            }

            if (document is null && await IsPlcDidRemovedAsync(did, token).ConfigureAwait(false))
            {
                return LabelServiceResult<LabelTarget>.Failure(
                    new(
                        code: LabelServiceErrorCode.TargetAccountDeleted,
                        message: "The PLC directory reports this account ID as unregistered or deleted."));
            }

            if (identityFailure is not null)
            {
                ExceptionDispatchInfo.Throw(identityFailure);
            }

            if (document is null || document.Id != did)
            {
                return Failure("The account's public identity information could not confirm this account ID.");
            }

            LabelTarget resolved = target.WithRepository(did);
            if (resolved.Kind == LabelTargetKind.Account)
            {
                return LabelServiceResult<LabelTarget>.Success(resolved);
            }

            Uri? pds = await IdentityResolution.ResolvePdsAsync(
                did: did,
                httpClient: httpClient,
                loggerFactory: loggerFactory,
                cancellationToken: token).ConfigureAwait(false);
            if (pds is null)
            {
                return Failure("The DID document has no usable personal data server.");
            }

            AtUri uri = resolved.RecordUri!;
            AtProtoHttpResult<AtProtoRepositoryRecord> response = await GetRecordAsync(
                did: did,
                uri: uri,
                cid: target.Cid,
                pds: pds,
                token: token).ConfigureAwait(false);

            // Some account servers, such as Bridgy Fed, refuse version-specific lookups. The current
            // record is then fetched instead; the checks below still require its CID to equal the
            // requested one, so the label stays pinned to the requested version.
            if (target.Cid is not null && IsVersionedLookupRejected(response))
            {
                LabelIssuanceLog.VersionedLookupRejected(loggerFactory.CreateLogger<LabelTargetResolver>(), pds.Host);
                response = await GetRecordAsync(
                    did: did,
                    uri: uri,
                    cid: null,
                    pds: pds,
                    token: token).ConfigureAwait(false);
            }

            if (!response.Succeeded)
            {
                // Only an authoritative record/version absence is NotFound. Other HTTP errors retain
                // their original diagnostics rather than masquerading as a nonexistent target.
                bool missing = response.StatusCode == HttpStatusCode.NotFound ||
                    response.AtErrorDetail?.Error is "RecordNotFound";
                if (missing &&
                    target.Cid is { } requestedCid &&
                    uri.Collection?.ToString() == "app.bsky.feed.post" &&
                    historicalPostVersionExists is not null &&
                    await historicalPostVersionExists(uri, requestedCid, token).ConfigureAwait(false))
                {
                    return LabelServiceResult<LabelTarget>.Success(resolved);
                }

                // PDSes report every record of a deleted, deactivated or taken-down account as a generic
                // client error such as "Could not find repo", so the account's own status separates those
                // permanent states from temporary failures.
                if (!missing &&
                    (int?)response.StatusCode is >= 400 and <= 499 &&
                    await GetInactiveAccountCodeAsync(did, pds, token).ConfigureAwait(false) is { } inactive)
                {
                    return LabelServiceResult<LabelTarget>.Failure(
                        new(
                            code: inactive,
                            message: inactive == LabelServiceErrorCode.TargetAccountDeleted
                                ? "The account server reports this account as deleted."
                                : "The account server reports this account as deactivated, suspended or taken down.",
                            statusCode: response.StatusCode,
                            atErrorDetail: response.AtErrorDetail));
                }

                return LabelServiceResult<LabelTarget>.Failure(
                    new(
                        code: missing ? LabelServiceErrorCode.TargetNotFound : LabelServiceErrorCode.TargetResolutionFailed,
                        message: missing ? "The specified content version was not found." : "The content could not be loaded from the account server.",
                        statusCode: response.StatusCode,
                        atErrorDetail: response.AtErrorDetail));
            }

            if (response.Result.Uri != uri)
            {
                return Failure("The server returned a different record identity.");
            }

            if (target.Cid is not null && (!response.Result.HasCid || target.Cid != response.Result.Cid))
            {
                if (target.Cid is { } requestedCid &&
                    uri.Collection?.ToString() == "app.bsky.feed.post" &&
                    historicalPostVersionExists is not null)
                {
                    if (await historicalPostVersionExists(uri, requestedCid, token).ConfigureAwait(false))
                    {
                        return LabelServiceResult<LabelTarget>.Success(resolved);
                    }

                    return LabelServiceResult<LabelTarget>.Failure(new(
                        code: LabelServiceErrorCode.TargetNotFound,
                        message: "The specified content version was not found."));
                }

                return LabelServiceResult<LabelTarget>.Failure(
                    new(
                        code: LabelServiceErrorCode.CidMismatch,
                        message: "The returned record CID differs from the requested version."));
            }

            return LabelServiceResult<LabelTarget>.Success(resolved);
        }
        catch (HttpRequestException exception)
        {
            return LabelServiceResult<LabelTarget>.Failure(
                new(
                    code: LabelServiceErrorCode.TargetResolutionFailed,
                    message: "The account or content lookup failed. Check the HTTP error details and retry the same request.",
                    statusCode: exception.StatusCode,
                    exception: exception));
        }
        catch (JsonException exception)
        {
            return LabelServiceResult<LabelTarget>.Failure(
                new(
                    code: LabelServiceErrorCode.TargetResolutionFailed,
                    message: "The account or content lookup returned an invalid response.",
                    exception: exception));
        }
        catch (ArgumentException exception)
        {
            return LabelServiceResult<LabelTarget>.Failure(
                new(
                    code: LabelServiceErrorCode.TargetResolutionFailed,
                    message: "The account or content lookup returned invalid values.",
                    exception: exception));
        }
        catch (OperationCanceledException exception) when (!token.IsCancellationRequested)
        {
            return LabelServiceResult<LabelTarget>.Failure(
                new(
                    code: LabelServiceErrorCode.TargetResolutionFailed,
                    message: "The target lookup timed out; retry the same request when the service is available.",
                    exception: exception));
        }
    }

    /// <summary>Fetches a record, optionally at a specific version, from the account's discovered PDS
    /// through the resolver's SSRF-protected, size-limited client.</summary>
    private Task<AtProtoHttpResult<AtProtoRepositoryRecord>> GetRecordAsync(
        Did did,
        AtUri uri,
        Cid? cid,
        Uri pds,
        CancellationToken token) =>
        AtProtoServer.GetRecord(
            repo: did,
            collection: uri.Collection!,
            rKey: uri.RecordKey!,
            cid: cid,
            service: pds,
            accessCredentials: null,
            httpClient: httpClient,
            loggerFactory: loggerFactory,
            cancellationToken: token);

    /// <summary>Detects a server refusing the <c>cid</c> parameter itself, as Bridgy Fed does with
    /// <c>400 InvalidRequest</c>, rather than reporting the record or version absent or failing.</summary>
    /// <remarks><para>The check is deliberately narrow: absence (<c>RecordNotFound</c>), server errors and
    /// other client errors keep their existing classification without a second lookup.</para></remarks>
    private static bool IsVersionedLookupRejected(AtProtoHttpResult<AtProtoRepositoryRecord> response) =>
        !response.Succeeded &&
        response.StatusCode == HttpStatusCode.BadRequest &&
        response.AtErrorDetail?.Error is "InvalidRequest";

    /// <summary>Asks the account's own PDS, through the resolver's protected client, whether its repository is permanently
    /// gone or administratively inactive.</summary>
    /// <returns><see cref="LabelServiceErrorCode.TargetAccountDeleted"/> for <c>RepoNotFound</c> or a <c>deleted</c> status;
    /// <see cref="LabelServiceErrorCode.TargetAccountUnavailable"/> for a <c>takendown</c>, <c>suspended</c> or <c>deactivated</c>
    /// status; otherwise <see langword="null"/>, including for other statuses, a different DID, an active repository, or
    /// a failed or unimplemented status check.</returns>
    private async Task<LabelServiceErrorCode?> GetInactiveAccountCodeAsync(Did did, Uri pds, CancellationToken token)
    {
        AtProtoHttpResult<RepoHostingStatus> status;
        try
        {
            status = await AtProtoServer.GetRepoStatus(
                did: did,
                service: pds,
                httpClient: httpClient,
                loggerFactory: loggerFactory,
                maximumResponseSize: MaximumRepoStatusResponseSize,
                cancellationToken: token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or ArgumentException)
        {
            return null;
        }

        if (!status.Succeeded)
        {
            return status.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound &&
                status.AtErrorDetail?.Error == "RepoNotFound"
                ? LabelServiceErrorCode.TargetAccountDeleted
                : null;
        }

        if (status.Result.Did != did || status.Result.Active)
        {
            return null;
        }

        return status.Result.Status switch
        {
            RepoStatus.Deleted => LabelServiceErrorCode.TargetAccountDeleted,
            RepoStatus.Takendown or RepoStatus.Suspended or RepoStatus.Deactivated => LabelServiceErrorCode.TargetAccountUnavailable,
            _ => null
        };
    }

    /// <summary>Asks the PLC directory whether a <c>did:plc</c> is unregistered (<c>404</c>) or tombstoned (<c>410</c>).</summary>
    /// <remarks><para>Only the status code is read. Other DID methods, other statuses and failed requests return
    /// <see langword="false"/>, so a directory outage is never mistaken for a deleted account.</para></remarks>
    private async Task<bool> IsPlcDidRemovedAsync(Did did, CancellationToken token)
    {
        if (!did.Value.StartsWith("did:plc:", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using HttpResponseMessage response = await httpClient.GetAsync(
                new Uri(s_plcDirectory, Uri.EscapeDataString(did.Value)),
                HttpCompletionOption.ResponseHeadersRead,
                token).ConfigureAwait(false);

            return response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Gone;
        }
        catch (HttpRequestException)
        {
            return false;
        }
    }

    /// <summary>Reports unverifiable identity or location without misclassifying it as authoritative absence.</summary>
    private static LabelServiceResult<LabelTarget> Failure(string message) =>
        LabelServiceResult<LabelTarget>.Failure(
            new(
                code: LabelServiceErrorCode.TargetResolutionFailed,
                message: message));
}
