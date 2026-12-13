// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Security.Claims;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication.Events;

namespace idunno.Bluesky.AspNet.Authentication;

/// <summary>
/// Defines the methods needed to store an identity and its claims server side.
/// </summary>
/// <remarks>
/// <para>
///   Each browser sign-in is a separate record, identified by a record key, and carries a revision used to detect concurrent
///   updates. The authentication handler, agent factory and claims transformer read both from claims on the identities a store
///   returns, so a custom implementation must maintain them:
/// </para>
/// <list type="bullet">
///   <item>
///     <description>
///       <c>urn:bluesky:aspnet:record-key</c> holds the record key, formatted with the <c>"N"</c> <see cref="Guid"/> format
///       (32 lowercase hexadecimal digits with no separators).
///     </description>
///   </item>
///   <item>
///     <description>
///       <c>urn:bluesky:aspnet:record-revision</c> holds the revision as a non-negative <see cref="long"/> formatted with the
///       invariant culture.
///     </description>
///   </item>
/// </list>
/// <para>
///   <see cref="Add(ClaimsIdentity, CancellationToken)"/> generates a new record key, replaces any record key and revision claims
///   on the identity with that key and revision <c>0</c>, and stores it. <see cref="GetIdentity(Guid, CancellationToken)"/> returns
///   the identity with both claims as stored.
///   <see cref="TryUpdate(Guid, long, ClaimsIdentity, CancellationToken)"/> must, as a single atomic operation, compare the stored
///   revision with the expected revision and, only when they match, store the replacement identity with its revision claim set to
///   the expected revision plus one. Callers rely on a successful update advancing the revision by exactly one.
/// </para>
/// <para>
///   <see cref="Remove(Guid, CancellationToken)"/> must not race with an update so that an update which checked the revision before
///   the removal recreates the record afterwards, as that would make a signed out cookie usable again.
/// </para>
/// </remarks>
public interface IIdentityStore
{
    /// <summary>
    /// Gets or sets the <see cref="IdentityStoreEvents"/> the store raises as identities are stored and retrieved.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   This is set from <see cref="BlueskyAuthenticationOptions.IdentityStoreEvents"/> when the options for an
    ///   authentication scheme are built. It cannot be read from the options by a store's constructor, because the options
    ///   are configured named by scheme and a constructor only has access to the unnamed instance.
    /// </para>
    /// <para>
    ///   A store instance should not be shared between authentication schemes which configure different events, as the
    ///   scheme whose options are built last would win.
    /// </para>
    /// <para>
    ///   A store which does not serialize the identities it holds, such as <see cref="EphemeralIdentityStore"/>, has nothing
    ///   to hand to the events and may ignore this property.
    /// </para>
    /// </remarks>
    IdentityStoreEvents Events { get; set; }

    /// <summary>
    /// Adds the specified <see cref="ClaimsIdentity"/> as a new browser sign-in record.
    /// </summary>
    /// <param name="claimsIdentity">The <see cref="ClaimsIdentity"/> to add to the store.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task result contains the generated record key.</returns>
    Task<Guid> Add(ClaimsIdentity claimsIdentity, CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves the <see cref="ClaimsIdentity"/> for the specified sign-in record. If the record is not found, returns <see langword="null"/>.
    /// </summary>
    /// <param name="recordKey">The key of the sign-in record whose identity should be retrieved.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    Task<ClaimsIdentity?> GetIdentity(Guid recordKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the sign-in record with the specified key.
    /// </summary>
    /// <param name="recordKey">The key of the sign-in record to remove.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>The task object representing the asynchronous operation.</returns>
    Task Remove(Guid recordKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the identity for the specified record only when its revision still matches.
    /// </summary>
    /// <param name="recordKey">The key of the sign-in record to update.</param>
    /// <param name="expectedRevision">The revision the caller read before making the update.</param>
    /// <param name="identity">The replacement identity.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns><see langword="true"/> if the update was applied; otherwise <see langword="false"/> because the record was removed or its revision changed.</returns>
    Task<bool> TryUpdate(Guid recordKey, long expectedRevision, ClaimsIdentity identity, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks the specified sign-in record as starting the refresh token process.
    /// </summary>
    /// <param name="recordKey">The sign-in record to mark as being refreshed.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>
    ///   The task object representing the asynchronous operation. The task result contains a token identifying the caller's ownership of the refresh lock
    ///   if the caller can start a refresh flow; otherwise <see langword="null"/>.
    /// </returns>
    /// <remarks>
    /// <para>
    ///   Implementations must acquire the lock atomically. AT Proto refresh tokens can be single use, so if two callers are allowed to refresh the same
    ///   sign-in record concurrently the loser's refresh can fail against a token the winner has already consumed.
    /// </para>
    /// <para>
    ///   The returned token must be passed to <see cref="EndRefresh(Guid, string?, CancellationToken)"/> so that a caller can only release a lock it still
    ///   owns. Without it a caller whose lock had already expired and been re-acquired by someone else would release the new owner's lock.
    /// </para>
    /// </remarks>
    Task<string?> StartRefresh(Guid recordKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes the specified sign-in record from the list of records being refreshed.
    /// </summary>
    /// <param name="recordKey">The sign-in record whose refresh lock should be released.</param>
    /// <param name="refreshLockToken">The token returned by <see cref="StartRefresh(Guid, CancellationToken)"/> when the lock was acquired.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>
    ///   The task object representing the asynchronous operation. The task result contains <see langword="true"/> if the caller still owned the lock and it
    ///   was released; otherwise <see langword="false"/>.
    /// </returns>
    /// <remarks>
    /// <para>
    ///   Implementations must only release the lock if <paramref name="refreshLockToken"/> matches the token currently held against <paramref name="recordKey"/>,
    ///   otherwise a caller whose lock expired mid refresh would release a lock another caller has since acquired.
    /// </para>
    /// <para>
    ///   A <see langword="false"/> result means the caller's lock expired while it was refreshing and, if the refresh itself succeeded, that another caller
    ///   may have been refreshing the same sign-in record at the same time. Implementations should perform the comparison and the release as a single
    ///   atomic operation, so that the result reflects what actually happened rather than what was the case when the token was last read.
    /// </para>
    /// </remarks>
    Task<bool> EndRefresh(Guid recordKey, string? refreshLockToken, CancellationToken cancellationToken = default);

    /// <summary>
    /// Determines if the specified sign-in record is currently being refreshed.
    /// </summary>
    /// <param name="recordKey">The sign-in record to check.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns>A task that represents the asynchronous operation. The task result contains <see langword="true"/> if the specified record is currently being refreshed; otherwise, <see langword="false"/>.</returns>
    Task<bool> IsRefreshing(Guid recordKey, CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates credentials only while the sign-in record still has the expected revision.
    /// </summary>
    /// <param name="recordKey">The key of the sign-in record to update.</param>
    /// <param name="expectedRevision">The revision read by the caller.</param>
    /// <param name="credentials">The new credentials.</param>
    /// <param name="missingExpiryFallback">The fallback expiry to store when the OAuth response omitted <c>expires_in</c>.</param>
    /// <param name="cancellationToken">A cancellation token that can be used by other objects or threads to receive notice of cancellation.</param>
    /// <returns><see langword="true"/> if the update was applied; otherwise <see langword="false"/> because the record is missing or has changed.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="credentials"/> is <see langword="null"/>.</exception>
    /// <exception cref="CredentialException">The credentials do not belong to the sign-in record.</exception>
    async Task<bool> TryUpdateCredentials(
        Guid recordKey,
        long expectedRevision,
        AccessCredentials credentials,
        DateTimeOffset? missingExpiryFallback = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);

        ClaimsIdentity? storedIdentity = await GetIdentity(recordKey, cancellationToken).ConfigureAwait(false);
        if (storedIdentity is null ||
            IdentityStoreClaims.GetRecordKey(storedIdentity) != recordKey ||
            IdentityStoreClaims.GetRevision(storedIdentity) != expectedRevision)
        {
            return false;
        }

        string? storedDidValue = storedIdentity.FindFirst(AtProtoClaims.Did)?.Value;
        if (credentials.Did is not Did did ||
            storedDidValue is null ||
            !Did.TryParse(storedDidValue, out Did? storedDid) ||
            storedDid != did)
        {
            throw new CredentialException("The credentials do not belong to the sign-in record.");
        }

        ClaimsIdentity updatedIdentity = missingExpiryFallback is DateTimeOffset fallback
            ? IdentityStoreClaims.WithCredentials(storedIdentity, credentials, fallback)
            : IdentityStoreClaims.WithCredentials(storedIdentity, credentials);
        return await TryUpdate(recordKey, expectedRevision, updatedIdentity, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds a <see cref="ClaimsIdentity"/> from the specified <see cref="AccessCredentials"/>.
    /// </summary>
    /// <param name="credentials">The <see cref="AccessCredentials"/> to build an identity from.</param>
    /// <param name="scheme">The authentication scheme.</param>
    /// <returns>A <see cref="ClaimsIdentity"/> from the specified <see cref="AccessCredentials"/></returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="credentials"/> is <see langword="null" />.</exception>
    /// <exception cref="CredentialException">The credentials do not identify an account.</exception>
    static ClaimsIdentity BuildClaimsIdentity(AccessCredentials credentials, string? scheme = null)
    {
        ArgumentNullException.ThrowIfNull(credentials);

        Did did = credentials.Did ?? throw new CredentialException("The credentials do not identify an account.");
        scheme ??= BlueskyAuthenticationDefaults.AuthenticationScheme;

        List<Claim> claims =
        [
            // A stable, unique identifier for the authenticated user. ASP.NET Core antiforgery uses the
            // NameIdentifier claim to fingerprint the user in its tokens. Without it, antiforgery falls back to
            // hashing every claim, including the rotating access/refresh tokens and DPoP nonce, which makes a
            // token issued while signed in fail validation once those values change (an HTTP 400 on POST).
            new Claim(
                System.Security.Claims.ClaimTypes.NameIdentifier,
                did,
                ClaimValueTypes.String,
                credentials.Service.ToString()),
            new Claim(
                AtProtoClaims.Did,
                did,
                ClaimValueTypes.String,
                credentials.Service.ToString()),
            new Claim(
                AtProtoClaims.AccessToken,
                credentials.AccessToken,
                ClaimValueTypes.String,
                credentials.Service.ToString()),
            new Claim(
                AtProtoClaims.RefreshToken,
                credentials.RefreshToken,
                ClaimValueTypes.String,
                credentials.Service.ToString()),
        ];

        if (credentials.ExpiresOn != DateTimeOffset.MaxValue)
        {
            claims.Add(new Claim(
                AtProtoClaims.AccessTokenExpiresOn,
                credentials.ExpiresOn.ToString("O", CultureInfo.InvariantCulture),
                ClaimValueTypes.String,
                credentials.Service.ToString()));
        }

        if (credentials is DPoPAccessCredentials dPoPAccessCredentials)
        {
            foreach (KeyValuePair<string, string> nonce in dPoPAccessCredentials.DPoPNonces)
            {
                claims.Add(new Claim(AtProtoClaims.DPoPOriginNonce, nonce.Value, ClaimValueTypes.String, nonce.Key));
            }

            if (dPoPAccessCredentials.OAuthClientId is string clientId)
            {
                claims.Add(new Claim(AtProtoClaims.OAuthClientId, clientId, ClaimValueTypes.String, credentials.Service.ToString()));
            }

            if (dPoPAccessCredentials.RequestedScope is string requestedScope)
            {
                claims.Add(new Claim(AtProtoClaims.OAuthRequestedScope, requestedScope, ClaimValueTypes.String, credentials.Service.ToString()));
            }

            if (dPoPAccessCredentials.GrantedScope is string grantedScope)
            {
                claims.Add(new Claim(AtProtoClaims.OAuthGrantedScope, grantedScope, ClaimValueTypes.String, credentials.Service.ToString()));
            }

            if (dPoPAccessCredentials.ClientSigningKeyId is string clientSigningKeyId)
            {
                claims.Add(new Claim(AtProtoClaims.OAuthClientSigningKeyId, clientSigningKeyId, ClaimValueTypes.String, credentials.Service.ToString()));
            }

            claims.Add(
                new Claim(
                    AtProtoClaims.DPoPProof,
                    dPoPAccessCredentials.DPoPProofKey,
                    ClaimValueTypes.String,
                    credentials.Service.ToString()));
            claims.Add(
                new Claim(
                    AtProtoClaims.DPoPNonce,
                    dPoPAccessCredentials.DPoPNonce,
                    ClaimValueTypes.String,
                    credentials.Service.ToString()));
        }

        ClaimsIdentity identity = new(
            claims: claims,
            authenticationType: scheme);

        return identity;
    }
}
