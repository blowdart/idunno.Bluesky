// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Authentication;
using System.Security.Claims;

using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication;

namespace Samples.BlazorAuthentication;

/// <summary>
/// Persists one circuit agent's credential updates to its sign-in record, without discarding rotations because of unrelated
/// writes and without writing to a session which has ended.
/// </summary>
/// <remarks>
/// <para>
///   Another request can store a nonce-only update while this circuit holds the refresh lock. That advances the revision without
///   replacing the token pair, so a conflicting write is retried at the current revision for as long as the stored tokens are the
///   ones this update descends from. Discarding it instead would lose a rotation whose superseded refresh token is now spent.
/// </para>
/// </remarks>
public sealed class CircuitCredentialWriter : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly IIdentityStore _store;
    private readonly Guid _recordKey;
    private readonly string? _proof;
    private readonly List<(string? AccessToken, string? RefreshToken)> _bases;
    private long _revision;

    /// <summary>
    /// Creates a writer for the sign-in record <paramref name="identity"/> was read from.
    /// </summary>
    /// <param name="store">The identity store.</param>
    /// <param name="identity">The stored identity the circuit agent was created from.</param>
    /// <param name="proof">The DPoP proof key the circuit's session was signed in with.</param>
    public CircuitCredentialWriter(IIdentityStore store, ClaimsIdentity identity, string? proof)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(identity);

        _store = store;
        _proof = proof;
        _recordKey = CircuitIdentityClaims.TryGetRecordKey(identity, out Guid recordKey)
            ? recordKey
            : throw new ArgumentException("The identity has no sign-in record key.", nameof(identity));
        _revision = CircuitIdentityClaims.GetRevision(identity);
        _bases = [(identity.FindFirst(AtProtoClaims.AccessToken)?.Value, identity.FindFirst(AtProtoClaims.RefreshToken)?.Value)];
    }

    /// <summary>
    /// Stores <paramref name="credentials"/> if they still descend from the stored credentials.
    /// </summary>
    /// <param name="credentials">The updated credentials.</param>
    /// <param name="missingExpiryFallback">The expiry to store when the credentials do not include one.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task which completes when the update has been stored, or abandoned because another caller replaced the tokens.</returns>
    /// <exception cref="AuthenticationException">Thrown when the session has been signed out or replaced, so the operation must stop.</exception>
    public async Task WriteAsync(AccessCredentials credentials, DateTimeOffset missingExpiryFallback, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(credentials);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            bool stored;
            try
            {
                stored = await TryStore(credentials, missingExpiryFallback, cancellationToken);
            }
            catch (Exception ex) when (ex is not AuthenticationException)
            {
                // The store may have applied the write before failing, so the next update can descend from these tokens.
                _bases.Add((credentials.AccessToken, credentials.RefreshToken));
                throw;
            }

            if (stored)
            {
                _bases.Clear();
                _bases.Add((credentials.AccessToken, credentials.RefreshToken));
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task<bool> TryStore(AccessCredentials credentials, DateTimeOffset missingExpiryFallback, CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await _store.TryUpdateCredentials(_recordKey, _revision, credentials, missingExpiryFallback, cancellationToken))
            {
                _revision++;
                return true;
            }

            ClaimsIdentity? current = await _store.GetIdentity(_recordKey, cancellationToken);

            // A missing record or a different proof key means the user signed out or signed in again, so the operation which
            // produced these credentials must not continue as if it were still authorized.
            if (current is null || current.FindFirst(AtProtoClaims.DPoPProof)?.Value != _proof)
            {
                throw CircuitBlueskyClient.SessionExpired();
            }

            string? accessToken = current.FindFirst(AtProtoClaims.AccessToken)?.Value;
            string? refreshToken = current.FindFirst(AtProtoClaims.RefreshToken)?.Value;
            if (!_bases.Contains((accessToken, refreshToken)))
            {
                // A competing refresh replaced the tokens first; its credentials win.
                return false;
            }

            long currentRevision = CircuitIdentityClaims.GetRevision(current);
            if (currentRevision <= _revision)
            {
                return false;
            }

            _revision = currentRevision;
        }
    }

    /// <summary>
    /// Releases the writer's gate.
    /// </summary>
    public void Dispose() => _gate.Dispose();
}
