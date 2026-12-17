// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Repo;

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

            DidDocument? document = await IdentityResolution.ResolveDidDocumentAsync(
                did: did,
                httpClient: httpClient,
                loggerFactory: loggerFactory,
                cancellationToken: token).ConfigureAwait(false);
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
            AtProtoHttpResult<AtProtoRepositoryRecord> response = await AtProtoServer.GetRecord(
                repo: did,
                collection: uri.Collection!,
                rKey: uri.RecordKey!,
                cid: target.Cid,
                service: pds,
                accessCredentials: null,
                httpClient: httpClient,
                loggerFactory: loggerFactory,
                cancellationToken: token).ConfigureAwait(false);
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

    /// <summary>Reports unverifiable identity or location without misclassifying it as authoritative absence.</summary>
    private static LabelServiceResult<LabelTarget> Failure(string message) =>
        LabelServiceResult<LabelTarget>.Failure(
            new(
                code: LabelServiceErrorCode.TargetResolutionFailed,
                message: message));
}
