// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Space;
using idunno.AtProto.Sync;

namespace idunno.AtProto;

public partial class AtProtoAgent
{
    /// <summary>Discovers a repository's host and streams a blob referenced in a space.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="cid">The content identifier of the blob, normally taken from the blob reference in a verified record.</param>
    /// <param name="credential">The live credential for this space.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A streamed blob whose content and response must be disposed by the caller.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record, <paramref name="cid"/> is not a CIDv1 raw-codec
    /// SHA-256 identifier, the repository cannot be resolved, or the credential has another scope.</exception>
    /// <exception cref="InvalidOperationException">The credential has expired.</exception>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>BlobNotFound</c>, <c>SpaceNotFound</c>, <c>RepoNotFound</c>,
    /// <c>RepoTakendown</c>, <c>RepoSuspended</c> or <c>RepoDeactivated</c>.</para>
    /// <para>The blob bytes are hashed as they are read and checked against <paramref name="cid"/> when the content
    /// stream reaches its end; a mismatch makes that read, and any later read, throw
    /// <see cref="SpaceRepoVerificationException"/>. Bytes are unverified until the stream has been read to its end
    /// without an exception. Verification proves the bytes match <paramref name="cid"/>, not that the identifier belongs to the
    /// space: take it from a record read with <see cref="GetSpaceRecord"/> rather than from <see cref="ListSpaceBlobs"/>.</para>
    /// <para>The server-supplied content type and length are untrusted. No account session is required or forwarded.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<BlobContent>> GetSpaceBlob(
        SpaceAtUri space,
        AtIdentifier repo,
        Cid cid,
        SpaceCredential credential,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(cid);
        ArgumentNullException.ThrowIfNull(credential);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference is required.", nameof(space));
        }

        SpaceBlobVerifyingStream.ThrowIfNotBlobCid(cid);
        credential.EnsureUsable(space);
        (Did did, Uri service) = await ResolveSyncRepo(repo, cancellationToken).ConfigureAwait(false);
        AtProtoHttpResult<BlobContent> result = await AtProtoServer.GetSpaceBlob(
            space: space,
            repo: did,
            cid: cid,
            credential: credential,
            service: service,
            httpClient: HttpClient,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);

        if (result.Result?.Content is SpaceBlobVerifyingStream verifyingStream)
        {
            verifyingStream.SetLogger(_logger);
        }

        return result;
    }

    /// <summary>Lists blob CIDs referenced by a repository in a space.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="credential">The live credential for this space.</param>
    /// <param name="limit">The maximum page size, between 1 and 1000. The server default is 500.</param>
    /// <param name="cursor">The optional pagination cursor.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A page of blob CIDs and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record, the repository cannot be resolved, or the credential has another scope.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The limit is outside 1 through 1000.</exception>
    /// <exception cref="InvalidOperationException">The credential has expired.</exception>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RepoNotFound</c>, <c>RepoTakendown</c>,
    /// <c>RepoSuspended</c>, <c>RepoDeactivated</c> or <c>InvalidCursor</c>.</para>
    /// <para>The listing is not response-MAC authenticated and does not prove completeness or freshness. A listed CID
    /// shows only that the server holds the blob, not that a record in the space references it.
    /// No account session is required or forwarded.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<PagedCidCollection>> ListSpaceBlobs(
        SpaceAtUri space,
        AtIdentifier repo,
        SpaceCredential credential,
        int? limit = null,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(credential);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference is required.", nameof(space));
        }

        if (limit is < 1 or > 1000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit), limit, "The limit must be between 1 and 1000.");
        }

        credential.EnsureUsable(space);
        (Did did, Uri service) = await ResolveSyncRepo(repo, cancellationToken).ConfigureAwait(false);
        return await AtProtoServer.ListSpaceBlobs(
            space: space,
            repo: did,
            credential: credential,
            service: service,
            httpClient: HttpClient,
            limit: limit,
            cursor: cursor,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
