// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Space;

namespace idunno.AtProto;

public partial class AtProtoAgent
{
    /// <summary>Gets the authenticated latest commit for a repository in a space.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="credential">The live credential for this space.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The authenticated current commit and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space is a record URI, the repository cannot be resolved, or the credential has another scope.</exception>
    /// <exception cref="InvalidOperationException">The credential has expired.</exception>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    /// <exception cref="SpaceKemException">The repository KEM key is invalid.</exception>
    /// <exception cref="SpaceMacException">The response MAC cannot be verified.</exception>
    /// <exception cref="SpaceRepoVerificationException">The commit is invalid or identifies another repository or space.</exception>
    /// <exception cref="SpaceException">A Spaces response fails verification.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RepoNotFound</c>, <c>RepoTakendown</c>,
    /// <c>RepoSuspended</c> or <c>RepoDeactivated</c>. A fresh P-256 key share is used for every request.
    /// The commit MAC authenticates the commit but does not encrypt the response or provide transferable proof
    /// of authorship.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<SpaceCommit>> GetSpaceLatestCommit(
        SpaceAtUri space,
        AtIdentifier repo,
        SpaceCredential credential,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(credential);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference is required.", nameof(space));
        }

        credential.EnsureUsable(space);
        (Did did, Uri service) = await ResolveSyncRepo(repo, cancellationToken).ConfigureAwait(false);
        try
        {
            return await AtProtoServer.GetSpaceLatestCommitCore(
                space: space,
                repo: did,
                credential: credential,
                service: service,
                httpClient: HttpClient,
                loggerFactory: LoggerFactory,
                maximumResponseSize: MaximumResponseSize,
                plcDirectory: Options?.PlcDirectoryServer,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (SpaceException ex) when (SpaceMetrics.Default.RecordVerificationFailure(SpaceOperation.GetLatestCommit, ex, _logger))
        {
            throw;
        }
    }

    /// <summary>Streams and verifies the records in a repository's authenticated space snapshot.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="credential">The live credential for this space.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>An owned reader for the authenticated STAR archive.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space is a record URI, the repository cannot be resolved, or the credential has another scope.</exception>
    /// <exception cref="InvalidOperationException">The credential has expired.</exception>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    /// <exception cref="SpaceKemException">The repository KEM key is invalid.</exception>
    /// <exception cref="SpaceMacException">The response MAC cannot be verified.</exception>
    /// <exception cref="StarParseException">The archive framing or metadata is malformed.</exception>
    /// <exception cref="SpaceRepoVerificationException">The repository metadata or commit is invalid.</exception>
    /// <exception cref="SpaceException">A Spaces response fails verification.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RepoNotFound</c>, <c>RepoTakendown</c>,
    /// <c>RepoSuspended</c> or <c>RepoDeactivated</c>. The returned reader owns a live HTTP response and must
    /// be disposed. Record CIDs are calculated from the encoded bytes; the complete snapshot is checked against the
    /// authenticated commit only after full enumeration. Stage records until that check succeeds.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<SpaceRepoReader>> GetSpaceRepo(
        SpaceAtUri space,
        AtIdentifier repo,
        SpaceCredential credential,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(credential);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference is required.", nameof(space));
        }

        credential.EnsureUsable(space);
        (Did did, Uri service) = await ResolveSyncRepo(repo, cancellationToken).ConfigureAwait(false);
        try
        {
            AtProtoHttpResult<SpaceRepoReader> result = await AtProtoServer.GetSpaceRepoCore(
                space: space,
                repo: did,
                credential: credential,
                service: service,
                httpClient: HttpClient,
                maximumResponseSize: MaximumResponseSize,
                plcDirectory: Options?.PlcDirectoryServer,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            result.Result?.SetLogger(_logger);
            return result;
        }
        catch (SpaceException ex) when (SpaceMetrics.Default.RecordVerificationFailure(SpaceOperation.GetRepo, ex, _logger))
        {
            throw;
        }
        catch (StarParseException ex) when (SpaceMetrics.Default.RecordVerificationFailure(SpaceOperation.GetRepo, ex, _logger))
        {
            throw;
        }
    }

    /// <summary>Gets one authenticated page of operations for a repository in a space.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID or handle.</param>
    /// <param name="credential">The live credential for this space.</param>
    /// <param name="since">An optional revision after which to list operations.</param>
    /// <param name="limit">The maximum number of operations to return, from 1 through 1000.</param>
    /// <param name="cursor">An optional continuation cursor.</param>
    /// <param name="excludeValues"><see langword="true"/> to omit operation values; otherwise, <see langword="false"/>.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The operation page, its cursor and the authenticated current commit.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space is a record URI, the repository cannot be resolved, or the credential has another scope.</exception>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is outside 1 through 1000.</exception>
    /// <exception cref="InvalidOperationException">The credential has expired.</exception>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    /// <exception cref="SpaceKemException">The repository KEM key is invalid.</exception>
    /// <exception cref="SpaceMacException">The response MAC cannot be verified.</exception>
    /// <exception cref="SpaceRepoVerificationException">The operation page or commit is invalid.</exception>
    /// <exception cref="SpaceException">A Spaces response fails verification.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RepoNotFound</c>, <c>RepoTakendown</c>,
    /// <c>RepoSuspended</c>, <c>RepoDeactivated</c> or <c>InvalidCursor</c>. Each page authenticates its current
    /// commit, not the individual operations or completeness of the operation history. Syncers must apply the
    /// operations and compare the SHA-256 digest of their resulting LtHash with the data in a final authenticated
    /// commit.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<SpaceRepoOpsPage>> ListSpaceRepoOps(
        SpaceAtUri space,
        AtIdentifier repo,
        SpaceCredential credential,
        TimestampIdentifier? since = null,
        int? limit = null,
        string? cursor = null,
        bool excludeValues = false,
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
        try
        {
            return await AtProtoServer.ListSpaceRepoOpsCore(
                space: space,
                repo: did,
                credential: credential,
                service: service,
                httpClient: HttpClient,
                since: since,
                limit: limit,
                cursor: cursor,
                excludeValues: excludeValues,
                loggerFactory: LoggerFactory,
                maximumResponseSize: MaximumResponseSize,
                plcDirectory: Options?.PlcDirectoryServer,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (SpaceException ex) when (SpaceMetrics.Default.RecordVerificationFailure(SpaceOperation.ListRepoOps, ex, _logger))
        {
            throw;
        }
    }
}
