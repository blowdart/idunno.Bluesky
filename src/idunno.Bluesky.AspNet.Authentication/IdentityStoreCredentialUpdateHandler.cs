// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

using idunno.AtProto.Authentication;
using idunno.AtProto.Events;

namespace idunno.Bluesky.AspNet.Authentication;

/// <summary>
/// Creates revision-aware callbacks that persist credential updates to one sign-in record, and reconciles revision
/// conflicts which do not represent a competing credential change.
/// </summary>
internal static class IdentityStoreCredentialUpdateHandler
{

    /// <summary>
    /// Creates a callback which serializes updates and advances its expected revision after each successful write.
    /// </summary>
    /// <param name="store">The identity store to update.</param>
    /// <param name="identity">The identity carrying the record key and current revision.</param>
    /// <param name="timeProvider">The clock used for OAuth expiry fallbacks.</param>
    /// <returns>A callback for an agent's credential updates.</returns>
    /// <remarks>
    /// <para>
    ///   The identity can be a snapshot taken before other agents in the same request persisted updates, such as a DPoP nonce
    ///   rotation, so the callback reconciles a revision conflict with <see cref="TryApply"/> rather than discarding the update.
    /// </para>
    /// </remarks>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The callback retains the gate for its lifetime, and the callback contract has no disposal hook.")]
    internal static Func<CredentialsUpdatedEventArgs, CancellationToken, Task> Create(
        IIdentityStore store,
        ClaimsIdentity identity,
        TimeProvider timeProvider)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(identity);
        ArgumentNullException.ThrowIfNull(timeProvider);

        Guid recordKey = IdentityStoreClaims.GetRecordKey(identity);
        long revision = IdentityStoreClaims.GetRevision(identity);
        List<CredentialLineage> bases = [CredentialLineage.FromIdentity(identity)];
        SemaphoreSlim gate = new(1, 1);

        return async (e, cancellationToken) =>
        {
            ArgumentNullException.ThrowIfNull(e);

            await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                long? appliedRevision;
                try
                {
                    appliedRevision = await TryApply(
                        store,
                        recordKey,
                        revision,
                        bases,
                        e.AccessCredentials,
                        timeProvider.GetUtcNow().AddHours(1),
                        cancellationToken).ConfigureAwait(false);
                }
                catch
                {
                    // A store can commit a write and then fail to report it, for example when a network call times out
                    // after the server applied it. The next update derives from these credentials if they were stored,
                    // so they are accepted as a basis as well as the last confirmed credentials until a write succeeds.
                    bases.Add(CredentialLineage.FromCredentials(e.AccessCredentials));
                    throw;
                }

                if (appliedRevision is long applied)
                {
                    revision = applied;
                    bases.Clear();
                    bases.Add(CredentialLineage.FromCredentials(e.AccessCredentials));
                }
            }
            finally
            {
                gate.Release();
            }
        };
    }

    /// <summary>
    /// Stores credentials derived from one of <paramref name="bases"/>, retrying at the current revision when the record has only
    /// changed in ways that do not compete with them.
    /// </summary>
    /// <param name="store">The identity store to update.</param>
    /// <param name="recordKey">The sign-in record to update.</param>
    /// <param name="expectedRevision">The revision the caller read.</param>
    /// <param name="bases">
    ///   The credentials the new credentials may have been derived from. This is normally the last credentials confirmed as stored,
    ///   plus any whose write failed in a way which leaves it unknown whether they were stored.
    /// </param>
    /// <param name="credentials">The new credentials.</param>
    /// <param name="missingExpiryFallback">The expiry to store when the credentials do not include one.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The revision the record has after the update, or <see langword="null"/> when the update was not applied.</returns>
    /// <remarks>
    /// <para>
    ///   A revision changes for any write, including a nonce-only update by another agent. Discarding a refresh because of such a
    ///   write would lose single-use refresh token rotation and leave a spent refresh token in the store. The update is therefore
    ///   retried at the current revision while the stored access token, refresh token and DPoP proof key still match one of
    ///   <paramref name="bases"/>, which means nobody else has changed the token pair this update supersedes. If they differ,
    ///   another caller has replaced the credentials and this update is stale, so it is abandoned.
    /// </para>
    /// <para>
    ///   There is no fixed retry limit, because a burst of nonce-only writes could otherwise exhaust it and discard a rotation.
    ///   Each retry requires another writer to have advanced the revision, and a conflict where the revision has not advanced
    ///   abandons the update, so the loop cannot spin without progress.
    /// </para>
    /// </remarks>
    internal static async Task<long?> TryApply(
        IIdentityStore store,
        Guid recordKey,
        long expectedRevision,
        IReadOnlyList<CredentialLineage> bases,
        AccessCredentials credentials,
        DateTimeOffset missingExpiryFallback,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(bases);
        ArgumentNullException.ThrowIfNull(credentials);

        long revision = expectedRevision;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (await store.TryUpdateCredentials(
                recordKey,
                revision,
                credentials,
                missingExpiryFallback,
                cancellationToken).ConfigureAwait(false))
            {
                return checked(revision + 1);
            }

            ClaimsIdentity? current = await store.GetIdentity(recordKey, cancellationToken).ConfigureAwait(false);
            if (current is null || !MatchesAny(bases, current))
            {
                return null;
            }

            long currentRevision = IdentityStoreClaims.GetRevision(current);
            if (currentRevision <= revision)
            {
                return null;
            }

            revision = currentRevision;
        }
    }

    /// <summary>
    /// Determines whether the stored identity still carries any of the credentials an update may descend from.
    /// </summary>
    private static bool MatchesAny(IReadOnlyList<CredentialLineage> bases, ClaimsIdentity current) => bases.Any(basis => basis.Matches(current));
}

/// <summary>
/// Identifies the token pair and proof key a credential update descends from.
/// </summary>
/// <remarks>
/// <para>This deliberately has no <see cref="object.ToString"/> override or record semantics, so the tokens it holds cannot leak into logs.</para>
/// </remarks>
internal sealed class CredentialLineage
{
    private readonly string? _accessToken;
    private readonly string? _refreshToken;
    private readonly string? _proofKey;

    private CredentialLineage(string? accessToken, string? refreshToken, string? proofKey)
    {
        _accessToken = accessToken;
        _refreshToken = refreshToken;
        _proofKey = proofKey;
    }

    /// <summary>
    /// Captures the credentials carried by a stored identity.
    /// </summary>
    /// <param name="identity">The stored identity.</param>
    /// <returns>The identity's credential lineage.</returns>
    internal static CredentialLineage FromIdentity(ClaimsIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);

        return new(
            identity.FindFirst(AtProtoClaims.AccessToken)?.Value,
            identity.FindFirst(AtProtoClaims.RefreshToken)?.Value,
            identity.FindFirst(AtProtoClaims.DPoPProof)?.Value);
    }

    /// <summary>
    /// Captures the lineage of credentials which have just been stored.
    /// </summary>
    /// <param name="credentials">The stored credentials.</param>
    /// <returns>The credentials' lineage.</returns>
    internal static CredentialLineage FromCredentials(AccessCredentials credentials)
    {
        ArgumentNullException.ThrowIfNull(credentials);

        return new(
            credentials.AccessToken,
            credentials.RefreshToken,
            (credentials as IDPoPBoundCredential)?.DPoPProofKey);
    }

    /// <summary>
    /// Determines whether a stored identity still carries the credentials this lineage was captured from.
    /// </summary>
    /// <param name="identity">The stored identity to compare.</param>
    /// <returns><see langword="true"/> when the access token, refresh token and proof key all match.</returns>
    internal bool Matches(ClaimsIdentity identity)
    {
        CredentialLineage stored = FromIdentity(identity);

        // Every comparison is evaluated so the time taken does not reveal which secret differed.
        bool accessTokenMatches = SecretEquals(_accessToken, stored._accessToken);
        bool refreshTokenMatches = SecretEquals(_refreshToken, stored._refreshToken);
        bool proofKeyMatches = SecretEquals(_proofKey, stored._proofKey);

        return accessTokenMatches && refreshTokenMatches && proofKeyMatches;
    }

    private static bool SecretEquals(string? left, string? right)
    {
        if (left is null || right is null)
        {
            return left is null && right is null;
        }

        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));
    }
}