// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;

using idunno.AtProto.Space;
using idunno.AtProto.Sync;
using idunno.AtProto.Sync.Model;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto;

public static partial class AtProtoServer
{
    /// <summary>Streams a blob referenced by a repository in a space.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID that references the blob.</param>
    /// <param name="cid">The content identifier of the blob, normally taken from the blob reference in a verified record.</param>
    /// <param name="credential">The live credential for this space.</param>
    /// <param name="service">The repository's personal data server.</param>
    /// <param name="httpClient">The HTTP client used for the request.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to buffer from an error response.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A streamed blob whose content and response must be disposed by the caller.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record, <paramref name="cid"/> is not a CIDv1 raw-codec
    /// SHA-256 identifier, or the credential has another scope.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The maximum error response size is not positive.</exception>
    /// <exception cref="InvalidOperationException">The credential has expired.</exception>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>BlobNotFound</c>, <c>SpaceNotFound</c>, <c>RepoNotFound</c>,
    /// <c>RepoTakendown</c>, <c>RepoSuspended</c> or <c>RepoDeactivated</c>.</para>
    /// <para>The blob is streamed rather than buffered. Its bytes are hashed as they are read and checked against
    /// <paramref name="cid"/> when the content stream reaches its end; a mismatch makes that read, and any later read,
    /// throw <see cref="SpaceRepoVerificationException"/>. Bytes are unverified until the stream has been read to its end
    /// without an exception, so do not use or publish them before then.</para>
    /// <para>The returned content type and length are supplied by the server and are untrusted. Disable automatic redirects
    /// in the client.</para>
    /// </remarks>
    [SuppressMessage(
        "Reliability",
        "CA2000:Dispose objects before losing scope",
        Justification = "Ownership of BlobContent, and the response it wraps, is transferred to the caller.")]
    public static Task<AtProtoHttpResult<BlobContent>> GetSpaceBlob(
        SpaceAtUri space,
        Did repo,
        Cid cid,
        SpaceCredential credential,
        Uri service,
        HttpClient httpClient,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        return GetSpaceBlobCore(
            space: space,
            repo: repo,
            cid: cid,
            credential: credential,
            service: service,
            httpClient: httpClient,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken);
    }

    /// <summary>Streams a CID-verified blob with space-proof or own-account authentication.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Stream responses do not use JSON reflection.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "Stream responses do not use JSON reflection.")]
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "Ownership of BlobContent is transferred to the caller.")]
    internal static async Task<AtProtoHttpResult<BlobContent>> GetSpaceBlobCore(
        SpaceAtUri space,
        Did repo,
        Cid cid,
        SpaceCredential? credential,
        Uri service,
        HttpClient httpClient,
        int maximumResponseSize,
        CancellationToken cancellationToken,
        SpaceAccountRead? account = null)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(cid);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentOutOfRangeException.ThrowIfLessThan(maximumResponseSize, 1);
        ValidateSpaceReference(space);
        SpaceBlobVerifyingStream.ThrowIfNotBlobCid(cid);
        ValidateSpaceReadAuthorization(space, repo, credential, service, account);

        Uri requestUri = new(
            service,
            $"/xrpc/com.atproto.space.getBlob?space={Uri.EscapeDataString(space.ToString())}&repo={Uri.EscapeDataString(repo.Value)}&cid={Uri.EscapeDataString(cid.ToString())}");
        AtProtoHttpClient<Stream> client = CreateClient<Stream>(null, null, maximumResponseSize);
        client.OnSendingRequest = (request, _) =>
        {
            request.Headers.Accept.Clear();
            request.Headers.Accept.ParseAdd("*/*");
            credential?.SignRequest(request, space, repo);
            return Task.CompletedTask;
        };
        AtProtoHttpResult<Stream> streamResult = await client.Get(
            service: service,
            endpoint: requestUri.PathAndQuery,
            credentials: account?.Credentials,
            httpClient: httpClient,
            onCredentialsUpdated: account?.OnCredentialsUpdated,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (!streamResult.Succeeded)
        {
            return new AtProtoHttpResult<BlobContent>(
                result: null,
                statusCode: streamResult.StatusCode,
                httpResponseHeaders: streamResult.HttpResponseHeaders,
                atErrorDetail: streamResult.AtErrorDetail,
                rateLimit: streamResult.RateLimit);
        }

        HttpContentHeaders? contentHeaders = (streamResult.Result as ResponseOwnedStream)?.ContentHeaders;
        return new AtProtoHttpResult<BlobContent>(
            result: new BlobContent(
                content: new SpaceBlobVerifyingStream(streamResult.Result, cid),
                cid: cid,
                contentType: contentHeaders?.ContentType,
                contentLength: contentHeaders?.ContentLength),
            statusCode: streamResult.StatusCode,
            httpResponseHeaders: streamResult.HttpResponseHeaders,
            rateLimit: streamResult.RateLimit);
    }

    /// <summary>Lists the blob CIDs referenced by a repository in a space.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID.</param>
    /// <param name="credential">The live credential for this space.</param>
    /// <param name="service">The repository's personal data server.</param>
    /// <param name="httpClient">The HTTP client used for the request.</param>
    /// <param name="limit">The maximum page size, between 1 and 1000. The server default is 500.</param>
    /// <param name="cursor">The optional pagination cursor.</param>
    /// <param name="loggerFactory">The optional logger factory.</param>
    /// <param name="maximumResponseSize">The maximum number of bytes to read from the response.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A page of blob CIDs and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record, or the credential has another scope.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The limit is outside 1 through 1000.</exception>
    /// <exception cref="InvalidOperationException">The credential has expired.</exception>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    /// <exception cref="InvalidDataException">The CID collection is missing or exceeds the requested page size.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RepoNotFound</c>, <c>RepoTakendown</c>,
    /// <c>RepoSuspended</c>, <c>RepoDeactivated</c> or <c>InvalidCursor</c>.</para>
    /// <para>The listing is not response-MAC authenticated and does not prove completeness or freshness.
    /// Disable automatic redirects in the client.</para>
    /// </remarks>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The response is registered in SourceGenerationContext.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The response is registered in SourceGenerationContext.")]
    public static Task<AtProtoHttpResult<PagedCidCollection>> ListSpaceBlobs(
        SpaceAtUri space,
        Did repo,
        SpaceCredential credential,
        Uri service,
        HttpClient httpClient,
        int? limit = null,
        string? cursor = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize,
        CancellationToken cancellationToken = default)
    {
        return ListSpaceBlobsCore(
            space: space,
            repo: repo,
            credential: credential,
            service: service,
            httpClient: httpClient,
            limit: limit,
            cursor: cursor,
            loggerFactory: loggerFactory,
            maximumResponseSize: maximumResponseSize,
            cancellationToken: cancellationToken);
    }

    /// <summary>Lists blobs using space-proof or own-account authentication.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "The response is source generated.")]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = "The response is source generated.")]
    internal static async Task<AtProtoHttpResult<PagedCidCollection>> ListSpaceBlobsCore(
        SpaceAtUri space,
        Did repo,
        SpaceCredential? credential,
        Uri service,
        HttpClient httpClient,
        int? limit,
        string? cursor,
        ILoggerFactory? loggerFactory,
        int maximumResponseSize,
        CancellationToken cancellationToken,
        SpaceAccountRead? account = null)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(service);
        ArgumentNullException.ThrowIfNull(httpClient);
        ValidateSpaceReference(space);
        ValidateSpaceReadAuthorization(space, repo, credential, service, account);
        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The limit must be between 1 and 1000.");
        }

        StringBuilder endpoint = new(
            $"/xrpc/com.atproto.space.listBlobs?space={Uri.EscapeDataString(space.ToString())}&repo={Uri.EscapeDataString(repo.Value)}");
        if (limit is not null)
        {
            endpoint.Append("&limit=").Append(limit.Value.ToString(CultureInfo.InvariantCulture));
        }

        if (cursor is not null)
        {
            endpoint.Append("&cursor=").Append(Uri.EscapeDataString(cursor));
        }

        AtProtoHttpClient<ListBlobsResponse> client = CreateClient<ListBlobsResponse>(null, loggerFactory, maximumResponseSize);
        client.OnSendingRequest = (request, _) =>
        {
            credential?.SignRequest(request, space, repo);
            return Task.CompletedTask;
        };
        AtProtoHttpResult<ListBlobsResponse> response = await client.Get(
            service: service,
            endpoint: endpoint.ToString(),
            credentials: account?.Credentials,
            httpClient: httpClient,
            onCredentialsUpdated: account?.OnCredentialsUpdated,
            jsonSerializerOptions: AtProtoJsonSerializerOptions,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (response.Succeeded && (response.Result.Cids is null || response.Result.Cids.Count > (limit ?? 500)))
        {
            throw new InvalidDataException("The blob listing is missing or exceeds the requested page size.");
        }

        return new AtProtoHttpResult<PagedCidCollection>(
            result: response.Succeeded
                ? new PagedCidCollection(
                    WithoutNullEntries(response.Result.Cids, service, nameof(response.Result.Cids), loggerFactory),
                    response.Result.Cursor)
                : null,
            statusCode: response.StatusCode,
            httpResponseHeaders: response.HttpResponseHeaders,
            atErrorDetail: response.AtErrorDetail,
            rateLimit: response.RateLimit);
    }
}
