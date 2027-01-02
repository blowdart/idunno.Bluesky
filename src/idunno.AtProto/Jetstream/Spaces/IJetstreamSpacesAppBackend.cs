// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Space;

namespace idunno.AtProto.Jetstream.Spaces;

/// <summary>
/// The application side of a <c>jetstream-spaces</c> sidecar's control connection, which answers the sidecar's requests
/// for the application's catalogue of spaces and for authorization to read them.
/// </summary>
/// <remarks>
/// <para>The sidecar sends requests concurrently, so implementations must be thread safe. Each request has a deadline of
/// 12 seconds, after which, or when the connection closes, its cancellation token is cancelled. Pass the token on to
/// OAuth, storage and upstream calls.</para>
/// </remarks>
public interface IJetstreamSpacesAppBackend
{
    /// <summary>
    /// Gets every space in the application's catalogue, the spaces the sidecar should read.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token that is cancelled when the request's deadline passes or the connection closes.</param>
    /// <returns>The spaces in the catalogue, in any order.</returns>
    /// <remarks>
    /// <para>The <see cref="JetstreamSpacesAppClient"/> sorts and removes duplicates from the catalogue, derives its revision, and
    /// serves it to the sidecar a page at a time. It holds a catalogue for up to a minute, so every page of a listing comes from
    /// the same catalogue.</para>
    /// <para>Every entry must be a space, not a record in one, with a DID authority. If any entry is not, or this method throws,
    /// the sidecar is sent <see cref="JetstreamSpacesAppError.InternalServerError"/> and keeps the last catalogue it read; it
    /// asks again later.</para>
    /// <para>To stop the sidecar reading a space, leave it out of the catalogue. The sidecar withdraws it when it next reconciles.</para>
    /// </remarks>
    ValueTask<IReadOnlyCollection<SpaceAtUri>> ListManagedSpaces(CancellationToken cancellationToken);

    /// <summary>
    /// Authorizes the sidecar to read a space, by responding to <paramref name="request"/> with a fresh delegation, or refuses.
    /// </summary>
    /// <param name="request">The request to respond to.</param>
    /// <param name="cancellationToken">A cancellation token that is cancelled when the request's deadline passes or the connection closes.</param>
    /// <returns><see langword="null"/> if the request was responded to, otherwise the reason it was refused.</returns>
    /// <remarks>
    /// <para>To authorize the sidecar, check the space is still in the catalogue and that a grant, not excluded by
    /// <see cref="JetstreamSpacesAuthorizationRequest.ExcludeGrantIds"/>, covers reading it. Then, whilst still holding whatever
    /// guard protects those checks, call <see cref="JetstreamSpacesAuthorizationRequest.RespondAsync(SpaceDelegationToken, string, string?)"/>
    /// and return <see langword="null"/>. <see cref="JetstreamSpacesAuthorizationRequest.RespondAsync(SpaceDelegationToken, string, string?)"/>
    /// only returns once the response has been written, so a grant cannot be revoked between the checks and the sidecar
    /// receiving the delegation.</para>
    /// <para>A refusal returned after responding is ignored. Returning <see langword="null"/> without responding, or throwing,
    /// sends the sidecar <see cref="JetstreamSpacesAppError.InternalServerError"/>.</para>
    /// <para>Delegations are single use. Never cache or replay one.</para>
    /// </remarks>
    ValueTask<JetstreamSpacesAuthorizationRefusal?> Authorize(JetstreamSpacesAuthorizationRequest request, CancellationToken cancellationToken);
}
