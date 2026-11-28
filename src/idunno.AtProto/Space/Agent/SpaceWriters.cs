// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto.Space;

namespace idunno.AtProto;

public partial class AtProtoAgent
{
    /// <summary>Lists the latest updates to repositories in a space's writer set.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="credential">The live credential for the space.</param>
    /// <param name="limit">The maximum page size, from 1 to 1000, or <see langword="null"/> for the server default of 100.</param>
    /// <param name="cursor">An optional space revision from which to continue.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A page of writer updates and HTTP metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record, the authority cannot be resolved, or the credential has another scope.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The limit is outside 1 through 1000.</exception>
    /// <exception cref="InvalidOperationException">The credential has expired.</exception>
    /// <exception cref="ObjectDisposedException">The credential has been disposed.</exception>
    /// <exception cref="InvalidDataException">The service returned an invalid writer list.</exception>
    /// <remarks>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>RepoTakendown</c> or <c>RepoDeactivated</c>.</para>
    /// <para>Updates are ordered by space revision. Removed writers can be forgotten after 72 hours; restart without a cursor if the last revision is older.
    /// The listing is not response-MAC authenticated and does not prove completeness or freshness. No account session is forwarded.</para>
    /// </remarks>
    [Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
    public async Task<AtProtoHttpResult<PagedReadOnlyCollection<SpaceWriterUpdate>>> ListSpaceWriters(
        SpaceAtUri space,
        SpaceCredential credential,
        int? limit = null,
        string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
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
        (_, Uri service) = await ResolveSyncRepo(space.SpaceDid, cancellationToken).ConfigureAwait(false);
        return await AtProtoServer.ListSpaceWriters(
            space: space,
            credential: credential,
            service: service,
            httpClient: HttpClient,
            limit: limit,
            cursor: cursor,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes a repository from a space's writer set as the space authority.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="repo">The repository DID to remove.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The endpoint response and HTTP metadata.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <remarks><para>The endpoint may return <c>SpaceNotFound</c> or <c>NotAuthorized</c>. A subsequent authorized write adds the repository back. Removing a writer does not delete its records.</para></remarks>
    [Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
    public async Task<AtProtoHttpResult<EmptyResponse>> RemoveSpaceWriter(
        SpaceAtUri space,
        Did repo,
        string? serviceProxy = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        if (!IsAuthenticated)
        {
            throw new AuthenticationRequiredException();
        }

        return await AtProtoServer.RemoveSpaceWriter(
            space: space,
            repo: repo,
            service: Service,
            accessCredentials: Credentials,
            httpClient: HttpClient,
            serviceProxy: serviceProxy,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes the authenticated account's records in a space.</summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The endpoint response and HTTP metadata.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="space"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The space addresses a record.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <remarks><para>In the authority's repository, published space configuration records are retained. This operation does not remove other writers' records.</para></remarks>
    [Experimental("BSKYSpaces", UrlFormat = "https://bluesky.idunno.dev/docs/spaces.html")]
    public async Task<AtProtoHttpResult<EmptyResponse>> ClearSpaceRecords(
        SpaceAtUri space,
        string? serviceProxy = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (!IsAuthenticated)
        {
            throw new AuthenticationRequiredException();
        }

        return await AtProtoServer.ClearSpaceRecords(
            space: space,
            service: Service,
            accessCredentials: Credentials,
            httpClient: HttpClient,
            serviceProxy: serviceProxy,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
