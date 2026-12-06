// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto;

public partial class AtProtoAgent
{
    /// <summary>
    /// Exports a space's state, such as its policy and member list, as a STAR archive for account migration.
    /// </summary>
    /// <param name="space">The space reference, not a record URI.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>A stream over the STAR archive and HTTP response metadata.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="space"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="space"/> addresses a record rather than a space.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <remarks>
    /// <para>The agent must be authenticated as the space authority. The returned stream owns the HTTP response and must be disposed.
    /// The archive is returned as received and is not verified.</para>
    /// <para>The endpoint may return <c>SpaceNotFound</c> or <c>NotAuthorized</c>.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<Stream>> ExportSpaceMeta(
        SpaceAtUri space,
        string? serviceProxy = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);

        if (!IsAuthenticated)
        {
            throw new AuthenticationRequiredException();
        }

        return await AtProtoServer.ExportSpaceMeta(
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

    /// <summary>
    /// Imports a space's state from a STAR archive produced by <see cref="ExportSpaceMeta(SpaceAtUri, string?, CancellationToken)"/>,
    /// for account migration.
    /// </summary>
    /// <param name="archive">The STAR archive contents.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The HTTP response metadata.</returns>
    /// <exception cref="ArgumentException"><paramref name="archive"/> is empty.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <remarks>
    /// <para>The agent must be authenticated as the space authority on the destination server. Import the space's state before
    /// importing the authority's space repository with <see cref="ImportSpaceRepo(ReadOnlyMemory{byte}, string?, CancellationToken)"/>.</para>
    /// <para>The endpoint may return <c>NotAuthorized</c>, <c>UnsupportedPolicy</c> or <c>InvalidSpaceMeta</c>.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<EmptyResponse>> ImportSpaceMeta(
        ReadOnlyMemory<byte> archive,
        string? serviceProxy = null,
        CancellationToken cancellationToken = default)
    {
        if (archive.IsEmpty)
        {
            throw new ArgumentException("The archive cannot be empty.", nameof(archive));
        }

        if (!IsAuthenticated)
        {
            throw new AuthenticationRequiredException();
        }

        return await AtProtoServer.ImportSpaceMeta(
            archive: archive,
            service: Service,
            accessCredentials: Credentials,
            httpClient: HttpClient,
            serviceProxy: serviceProxy,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Imports the authenticated account's space repository from a STAR archive, for account migration.
    /// </summary>
    /// <param name="archive">The STAR archive contents.</param>
    /// <param name="serviceProxy">The service proxy, if any.</param>
    /// <param name="cancellationToken">A token that can cancel the request.</param>
    /// <returns>The HTTP response metadata.</returns>
    /// <exception cref="ArgumentException"><paramref name="archive"/> is empty.</exception>
    /// <exception cref="AuthenticationRequiredException">The agent is not authenticated.</exception>
    /// <remarks>
    /// <para>The archive identifies the space and must contain the authenticated account's repository. If the account is the space
    /// authority, first import the space's state with <see cref="ImportSpaceMeta(ReadOnlyMemory{byte}, string?, CancellationToken)"/>.</para>
    /// <para>Importing replaces the account's existing repository in that space, including records absent from the archive.</para>
    /// <para>The endpoint may return <c>SpaceNotFound</c>, <c>InvalidRepoFile</c> or <c>RepoMismatch</c>.</para>
    /// </remarks>
    public async Task<AtProtoHttpResult<EmptyResponse>> ImportSpaceRepo(
        ReadOnlyMemory<byte> archive,
        string? serviceProxy = null,
        CancellationToken cancellationToken = default)
    {
        if (archive.IsEmpty)
        {
            throw new ArgumentException("The archive cannot be empty.", nameof(archive));
        }

        if (!IsAuthenticated)
        {
            throw new AuthenticationRequiredException();
        }

        return await AtProtoServer.ImportSpaceRepo(
            archive: archive,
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
