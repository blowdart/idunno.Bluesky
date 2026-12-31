// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;

using idunno.AtProto;
using idunno.Bluesky.Graph;

namespace idunno.Bluesky;

public partial class BlueskyAgent
{
    /// <summary>
    /// Enumerates public relationships between one account, and a list of other accounts.
    /// </summary>
    /// <param name="actor">The <see cref="AtIdentifier"/> of the actor whose follows should be enumerated.</param>
    /// <param name="others">A list of other accounts to be related back to <paramref name="actor"/>.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="actor"/> or <paramref name="others"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="others"/> contains more than 30 identifiers, contains a <see langword="null"/> entry,
    /// or contains an identifier that is neither a <see cref="Handle"/> nor a <see cref="Did"/>.
    /// </exception>
    public async Task<AtProtoHttpResult<RelationshipMap>> GetRelationships(
        AtIdentifier actor,
        ICollection<AtIdentifier> others,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentNullException.ThrowIfNull(others);

        // Resolve handles in others through the agent, so its configured redirect policy applies to them.
        return await BlueskyServer.GetRelationshipsCore(
            actor: actor,
            others: others,
            service: AuthenticatedOrUnauthenticatedServiceUri,
            accessCredentials: Credentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken,
            resolveHandle: ResolveHandle).ConfigureAwait(false);
    }

    /// <summary>
    /// Enumerates public relationships between the current account, and a list of other accounts.
    /// </summary>
    /// <param name="others">A list of other accounts to be related back to current actor.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="others"/> is <see langword="null"/>.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the agent is not authenticated.</exception>
    public async Task<AtProtoHttpResult<RelationshipMap>> GetRelationships(
        ICollection<AtIdentifier> others)
    {
        if (!HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        ArgumentNullException.ThrowIfNull(others);

        return await GetRelationships(
            RequireAccountDid(),
            others,
            cancellationToken: default).ConfigureAwait(false);
    }

    /// <summary>
    /// Enumerates public relationships between the current account, and a list of other accounts.
    /// </summary>
    /// <param name="others">A list of other accounts to be related back to current actor.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="others"/> is <see langword="null"/>.</exception>
    /// <exception cref="AuthenticationRequiredException">Thrown when the agent is not authenticated.</exception>
    public async Task<AtProtoHttpResult<RelationshipMap>> GetRelationships(
        ICollection<AtIdentifier> others,
        CancellationToken cancellationToken)
    {
        if (!HasCredentials)
        {
            throw new AuthenticationRequiredException();
        }

        ArgumentNullException.ThrowIfNull(others);

        return await GetRelationships(
            RequireAccountDid(),
            others,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Calls app.bsky.graph.getRelationships for <paramref name="actor"/> without specifying any other accounts to relate it to.
    /// </summary>
    /// <param name="actor">The <see cref="AtIdentifier"/> of the primary account.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="actor"/> is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>The lexicon makes <c>others</c> optional. This overload omits the <c>others</c> query parameter entirely, so the returned
    /// <see cref="RelationshipMap"/> identifies <paramref name="actor"/> and contains no relationships.</para>
    /// </remarks>
    [SuppressMessage(
        "ApiDesign",
        "RS0026:Do not add multiple public overloads with optional parameters",
        Justification = "The shipped overloads require others; this overload exists because the lexicon makes others optional, and its required AtIdentifier parameter keeps the overloads unambiguous.")]
    public async Task<AtProtoHttpResult<RelationshipMap>> GetRelationships(
        AtIdentifier actor,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);

        return await BlueskyServer.GetRelationships(
            actor,
            service: AuthenticatedOrUnauthenticatedServiceUri,
            accessCredentials: Credentials,
            httpClient: HttpClient,
            onCredentialsUpdated: InternalOnCredentialsUpdatedCallBack,
            loggerFactory: LoggerFactory,
            maximumResponseSize: MaximumResponseSize,
            cancellationToken: cancellationToken).ConfigureAwait(false);
    }
}
