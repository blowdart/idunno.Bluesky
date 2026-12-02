// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.Json;

using idunno.AtProto.Space;
using idunno.AtProto.Space.Models;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

public static partial class AtProtoServer
{
    /// <summary>Gets an authenticated current commit for a repository in a space.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID.</param>
    /// <param name="credential">The live credential for this space.</param>
    /// <param name="service">The repository's personal data server.</param>
    /// <param name="httpClient">The HTTP client used for repository and DID resolution requests.</param>
    /// <param name="loggerFactory">The optional logger factory.</param>
    /// <param name="maximumResponseSize">The maximum buffered JSON response size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The authenticated current commit and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space is a record URI or the credential has another scope.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maximumResponseSize"/> is not positive.</exception>
    /// <exception cref="SpaceKemException">The repository KEM key is invalid.</exception>
    /// <exception cref="SpaceMacException">The response MAC cannot be verified.</exception>
    /// <exception cref="SpaceRepoVerificationException">The commit is invalid or identifies another repository or space.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RepoNotFound</c>, <c>RepoTakendown</c>,
    /// <c>RepoSuspended</c> or <c>RepoDeactivated</c>.</para>
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The response is registered in SpaceSourceGenerationContext.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The response is registered in SpaceSourceGenerationContext.")]
    public static Task<AtProtoHttpResult<SpaceCommit>> GetSpaceLatestCommit(
        SpaceAtUri space,
        Did repo,
        SpaceCredential credential,
        Uri service,
        HttpClient httpClient,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);
        return GetSpaceLatestCommitCore(
            space,
            repo,
            credential,
            service,
            httpClient,
            loggerFactory,
            maximumResponseSize,
            plcDirectory: null,
            cancellationToken);
    }

    /// <summary>Streams and verifies a repository's authenticated space snapshot.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID.</param>
    /// <param name="credential">The live credential for this space.</param>
    /// <param name="service">The repository's personal data server.</param>
    /// <param name="httpClient">The HTTP client used for repository and DID resolution requests.</param>
    /// <param name="maximumResponseSize">The maximum buffered error response size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>An owned reader for the authenticated STAR archive.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space is a record URI or the credential has another scope.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="maximumResponseSize"/> is not positive.</exception>
    /// <exception cref="SpaceKemException">The repository KEM key is invalid.</exception>
    /// <exception cref="SpaceMacException">The response MAC cannot be verified.</exception>
    /// <exception cref="StarParseException">The archive framing or metadata is malformed.</exception>
    /// <exception cref="SpaceRepoVerificationException">The repository metadata or commit is invalid.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RepoNotFound</c>, <c>RepoTakendown</c>,
    /// <c>RepoSuspended</c> or <c>RepoDeactivated</c>. The returned reader owns a live HTTP response and must be
    /// disposed. Record CIDs are calculated from the encoded bytes; the complete snapshot is checked against the
    /// authenticated commit only after full enumeration. Stage records until that check succeeds.</para>
    /// </remarks>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership of the verified reader is transferred to the caller.")]
    public static Task<AtProtoHttpResult<SpaceRepoReader>> GetSpaceRepo(
        SpaceAtUri space,
        Did repo,
        SpaceCredential credential,
        Uri service,
        HttpClient httpClient,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);
        return GetSpaceRepoCore(space, repo, credential, service, httpClient, maximumResponseSize, plcDirectory: null, cancellationToken);
    }

    /// <summary>Gets one authenticated page of operations for a repository in a space.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID.</param>
    /// <param name="credential">The live credential for this space.</param>
    /// <param name="service">The repository's personal data server.</param>
    /// <param name="httpClient">The HTTP client used for repository and DID resolution requests.</param>
    /// <param name="since">An optional revision after which to list operations.</param>
    /// <param name="limit">The maximum number of operations to return, from 1 through 1000.</param>
    /// <param name="cursor">An optional continuation cursor.</param>
    /// <param name="excludeValues"><see langword="true"/> to omit operation values; otherwise, <see langword="false"/>.</param>
    /// <param name="loggerFactory">The optional logger factory.</param>
    /// <param name="maximumResponseSize">The maximum buffered JSON response size.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The operation page, its cursor and the authenticated current commit.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space is a record URI or the credential has another scope.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> or <paramref name="maximumResponseSize"/> is invalid.</exception>
    /// <exception cref="SpaceKemException">The repository KEM key is invalid.</exception>
    /// <exception cref="SpaceMacException">The response MAC cannot be verified.</exception>
    /// <exception cref="SpaceRepoVerificationException">The operation page or commit is invalid.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RepoNotFound</c>, <c>RepoTakendown</c>,
    /// <c>RepoSuspended</c>, <c>RepoDeactivated</c> or <c>InvalidCursor</c>. Only the page's current commit is
    /// authenticated; operations and history completeness are not. Syncers must compare the SHA-256 digest of
    /// their resulting LtHash with the data in a final authenticated commit.</para>
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The response is registered in SpaceSourceGenerationContext.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The response is registered in SpaceSourceGenerationContext.")]
    public static Task<AtProtoHttpResult<SpaceRepoOpsPage>> ListSpaceRepoOps(
        SpaceAtUri space,
        Did repo,
        SpaceCredential credential,
        Uri service,
        HttpClient httpClient,
        TimestampIdentifier? since = null,
        int? limit = null,
        string? cursor = null,
        bool excludeValues = false,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(credential);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);
        return ListSpaceRepoOpsCore(
            space,
            repo,
            credential,
            service,
            httpClient,
            since,
            limit,
            cursor,
            excludeValues,
            loggerFactory,
            maximumResponseSize,
            plcDirectory: null,
            cancellationToken);
    }

    /// <summary>Gets and authenticates a commit using the agent's configured PLC directory.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The response is registered in SpaceSourceGenerationContext.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The response is registered in SpaceSourceGenerationContext.")]
    internal static async Task<AtProtoHttpResult<SpaceCommit>> GetSpaceLatestCommitCore(
        SpaceAtUri space,
        Did repo,
        SpaceCredential? credential,
        Uri service,
        HttpClient httpClient,
        ILoggerFactory? loggerFactory,
        int maximumResponseSize,
        Uri? plcDirectory,
        CancellationToken cancellationToken,
        SpaceAccountRead? account = null)
    {
        ValidateRequest(space, repo, credential, service, httpClient, maximumResponseSize, account);
        using SpaceCommitMacContext mac = await SpaceCommitMacContext.CreateAsync(
            space, repo, credential, httpClient, plcDirectory, cancellationToken).ConfigureAwait(false);

        AtProtoHttpClient<SpaceLatestCommitResponse> client = CreateClient<SpaceLatestCommitResponse>(null, loggerFactory, maximumResponseSize);
        client.OnSendingRequest = (request, _) =>
        {
            mac.ConfigureRequest(request);
            return Task.CompletedTask;
        };
        client.OnResponseReceived = async (response, token) =>
        {
            if (response.IsSuccessStatusCode)
            {
                SpaceLatestCommitResponse parsed;
                try
                {
                    parsed = JsonSerializer.Deserialize(
                        await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false),
                        SpaceSourceGenerationContext.Default.SpaceLatestCommitResponse) ??
                        throw new SpaceRepoVerificationException("The response contains no commit.");
                }
                catch (JsonException exception)
                {
                    throw new SpaceRepoVerificationException("The response contains an invalid space commit.", exception);
                }

                mac.Verify(response.Headers, parsed.Commit);
            }
        };

        AtProtoHttpResult<SpaceLatestCommitResponse> response = await client.Get(
            service: service,
            endpoint: $"/xrpc/com.atproto.space.getLatestCommit?space={Uri.EscapeDataString(space.ToString())}&repo={Uri.EscapeDataString(repo.Value)}",
            credentials: account?.Credentials,
            httpClient: httpClient,
            onCredentialsUpdated: account?.OnCredentialsUpdated,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return new AtProtoHttpResult<SpaceCommit>(
            result: response.Succeeded ? response.Result.Commit : null,
            statusCode: response.StatusCode,
            httpResponseHeaders: response.HttpResponseHeaders,
            atErrorDetail: response.AtErrorDetail,
            rateLimit: response.RateLimit);
    }

    /// <summary>Streams and authenticates a STAR snapshot using the agent's configured PLC directory.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Stream responses do not use JSON reflection.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Stream responses do not use JSON reflection.")]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership of the verified reader is transferred to the caller.")]
    internal static async Task<AtProtoHttpResult<SpaceRepoReader>> GetSpaceRepoCore(
        SpaceAtUri space,
        Did repo,
        SpaceCredential? credential,
        Uri service,
        HttpClient httpClient,
        int maximumResponseSize,
        Uri? plcDirectory,
        CancellationToken cancellationToken,
        SpaceAccountRead? account = null)
    {
        ValidateRequest(space, repo, credential, service, httpClient, maximumResponseSize, account);
        using SpaceCommitMacContext mac = await SpaceCommitMacContext.CreateAsync(
            space, repo, credential, httpClient, plcDirectory, cancellationToken).ConfigureAwait(false);
        Uri requestUri = new(
            service,
            $"/xrpc/com.atproto.space.getRepo?space={Uri.EscapeDataString(space.ToString())}&repo={Uri.EscapeDataString(repo.Value)}");
        AtProtoHttpClient<Stream> client = CreateClient<Stream>(null, null, maximumResponseSize);
        client.OnSendingRequest = (request, _) =>
        {
            request.Headers.Accept.Clear();
            request.Headers.Accept.ParseAdd("application/vnd.dasl.star");
            mac.ConfigureRequest(request);
            return Task.CompletedTask;
        };
        AtProtoHttpResult<Stream> response = await client.Get(
            service: service,
            endpoint: requestUri.PathAndQuery,
            credentials: account?.Credentials,
            httpClient: httpClient,
            onCredentialsUpdated: account?.OnCredentialsUpdated,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (!response.Succeeded)
        {
            return new AtProtoHttpResult<SpaceRepoReader>(
                result: null,
                statusCode: response.StatusCode,
                httpResponseHeaders: response.HttpResponseHeaders,
                atErrorDetail: response.AtErrorDetail,
                rateLimit: response.RateLimit);
        }

        if (response.HttpResponseHeaders is null)
        {
            await response.Result.DisposeAsync().ConfigureAwait(false);
            throw new SpaceMacException("The successful response has no HTTP headers.");
        }

        SpaceRepoReader reader = await SpaceRepoReader.VerifyAsync(
            response.Result,
            response.HttpResponseHeaders,
            mac.KeyShare,
            mac.Secret,
            space,
            repo,
            cancellationToken).ConfigureAwait(false);
        return new AtProtoHttpResult<SpaceRepoReader>(
            result: reader,
            statusCode: response.StatusCode,
            httpResponseHeaders: response.HttpResponseHeaders,
            rateLimit: response.RateLimit);
    }

    /// <summary>Lists and authenticates one operation page using the agent's configured PLC directory.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The response is registered in SpaceSourceGenerationContext.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The response is registered in SpaceSourceGenerationContext.")]
    internal static async Task<AtProtoHttpResult<SpaceRepoOpsPage>> ListSpaceRepoOpsCore(
        SpaceAtUri space,
        Did repo,
        SpaceCredential? credential,
        Uri service,
        HttpClient httpClient,
        TimestampIdentifier? since,
        int? limit,
        string? cursor,
        bool excludeValues,
        ILoggerFactory? loggerFactory,
        int maximumResponseSize,
        Uri? plcDirectory,
        CancellationToken cancellationToken,
        SpaceAccountRead? account = null)
    {
        ValidateRequest(space, repo, credential, service, httpClient, maximumResponseSize, account);
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The limit must be between 1 and 1000.");
        }

        using SpaceCommitMacContext mac = await SpaceCommitMacContext.CreateAsync(
            space, repo, credential, httpClient, plcDirectory, cancellationToken).ConfigureAwait(false);
        StringBuilder endpoint = new(
            $"/xrpc/com.atproto.space.listRepoOps?space={Uri.EscapeDataString(space.ToString())}&repo={Uri.EscapeDataString(repo.Value)}");
        if (since is not null)
        {
            endpoint.Append("&since=").Append(Uri.EscapeDataString(since.Value));
        }

        if (limit is not null)
        {
            endpoint.Append("&limit=").Append(limit.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (cursor is not null)
        {
            endpoint.Append("&cursor=").Append(Uri.EscapeDataString(cursor));
        }

        endpoint.Append("&excludeValues=").Append(excludeValues ? "true" : "false");
        AtProtoHttpClient<SpaceRepoOpsPage> client = CreateClient<SpaceRepoOpsPage>(null, loggerFactory, maximumResponseSize);
        client.OnSendingRequest = (request, _) =>
        {
            mac.ConfigureRequest(request);
            return Task.CompletedTask;
        };
        client.OnResponseReceived = async (response, token) =>
        {
            if (response.IsSuccessStatusCode)
            {
                SpaceRepoOpsPage parsed;
                try
                {
                    parsed = JsonSerializer.Deserialize(
                        await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false),
                        SpaceSourceGenerationContext.Default.SpaceRepoOpsPage) ??
                        throw new SpaceRepoVerificationException("The response contains no operation page.");
                }
                catch (JsonException exception)
                {
                    throw new SpaceRepoVerificationException("The response contains an invalid operation page.", exception);
                }

                mac.Verify(response.Headers, parsed.Commit);
                ValidateOperations(parsed, limit ?? 100);
            }
        };

        return await client.Get(
            service: service,
            endpoint: endpoint.ToString(),
            credentials: account?.Credentials,
            httpClient: httpClient,
            onCredentialsUpdated: account?.OnCredentialsUpdated,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Validates included operation values against their CIDs before returning the page.</summary>
    private static void ValidateOperations(SpaceRepoOpsPage page, int limit)
    {
        if (page.Ops is null || page.Ops.Count > limit)
        {
            throw new SpaceRepoVerificationException("The operation page is missing or exceeds the requested page size.");
        }

        foreach (SpaceRepoOp operation in page.Ops)
        {
            if (operation is null || operation.Rev is null || operation.Collection is null || operation.Rkey is null)
            {
                throw new SpaceRepoVerificationException("The operation page contains an operation with missing identity fields.");
            }

            if (operation.Cid is null)
            {
                if (operation.Value is not null)
                {
                    throw new SpaceRepoVerificationException("A delete operation cannot contain a record value.");
                }

                continue;
            }

            if (operation.Value is JsonElement value &&
                (value.ValueKind != JsonValueKind.Object ||
                 GetSpaceRecordCid(value) != operation.Cid))
            {
                throw new SpaceRepoVerificationException("An operation value does not match its CID.");
            }
        }
    }

    /// <summary>Checks request scope and required services before identity resolution.</summary>
    private static void ValidateRequest(
        SpaceAtUri space,
        Did repo,
        SpaceCredential? credential,
        Uri service,
        HttpClient httpClient,
        int maximumResponseSize,
        SpaceAccountRead? account)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumResponseSize);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference is required.", nameof(space));
        }

        ValidateSpaceReadAuthorization(space, repo, credential, service, account);
    }
}
