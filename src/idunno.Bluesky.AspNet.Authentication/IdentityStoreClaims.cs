// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Claims;

using idunno.AtProto.Authentication;

namespace idunno.Bluesky.AspNet.Authentication;

/// <summary>
/// Keeps the private sign-in record metadata carried by stored identities.
/// </summary>
internal static class IdentityStoreClaims
{
    /// <summary>
    /// Identifies the sign-in record associated with a stored identity.
    /// </summary>
    internal const string RecordKey = "urn:bluesky:aspnet:record-key";

    /// <summary>
    /// Identifies the revision of a stored identity.
    /// </summary>
    internal const string Revision = "urn:bluesky:aspnet:record-revision";

    /// <summary>
    /// Marks a request principal whose credentials needed refreshing but could not be refreshed.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   The marker describes a single authenticated request. It is added to the principal the handler hydrates and is never
    ///   persisted, so any copy found in a stored identity is discarded when that identity is hydrated.
    /// </para>
    /// </remarks>
    internal const string CredentialRefreshFailed = "urn:bluesky:aspnet:credential-refresh-failed";

    /// <summary>
    /// Creates a request principal from a stored identity, setting the credential refresh failure marker as requested.
    /// </summary>
    /// <param name="identity">The stored identity.</param>
    /// <param name="credentialRefreshFailed">
    ///   <see langword="true"/> to mark the principal as carrying credentials which could not be refreshed; otherwise, <see langword="false"/>.
    /// </param>
    /// <returns>A principal holding a copy of the identity, carrying the marker only when <paramref name="credentialRefreshFailed"/> is set.</returns>
    internal static ClaimsPrincipal ToRequestPrincipal(ClaimsIdentity identity, bool credentialRefreshFailed)
    {
        ClaimsIdentity result = new(identity);
        foreach (Claim claim in result.FindAll(CredentialRefreshFailed).ToArray())
        {
            result.RemoveClaim(claim);
        }

        if (credentialRefreshFailed)
        {
            result.AddClaim(new Claim(CredentialRefreshFailed, bool.TrueString, ClaimValueTypes.Boolean));
        }

        return new ClaimsPrincipal(result);
    }

    /// <summary>
    /// Creates a stored identity for a newly allocated sign-in record.
    /// </summary>
    /// <param name="identity">The identity to store.</param>
    /// <param name="recordKey">The key generated for the record.</param>
    /// <returns>A copy of the identity carrying the private record metadata.</returns>
    internal static ClaimsIdentity ForNewRecord(ClaimsIdentity identity, Guid recordKey)
    {
        ClaimsIdentity result = new(identity);
        RemoveRecordMetadata(result);
        result.AddClaim(new Claim(RecordKey, recordKey.ToString("N"), ClaimValueTypes.String));
        result.AddClaim(new Claim(Revision, "0", ClaimValueTypes.Integer64));

        return result;
    }

    /// <summary>
    /// Reads the record key from a stored identity.
    /// </summary>
    /// <param name="identity">The stored identity.</param>
    /// <returns>The record key.</returns>
    /// <exception cref="InvalidOperationException">The identity has no valid record key claim.</exception>
    internal static Guid GetRecordKey(ClaimsIdentity identity)
    {
        string? value = identity.FindFirst(RecordKey)?.Value;
        if (!Guid.TryParseExact(value, "N", out Guid recordKey))
        {
            throw new InvalidOperationException("The stored identity has no valid sign-in record key.");
        }

        return recordKey;
    }

    /// <summary>
    /// Reads the revision from a stored identity.
    /// </summary>
    /// <param name="identity">The stored identity.</param>
    /// <returns>The record revision.</returns>
    /// <exception cref="InvalidOperationException">The identity has no valid record revision claim.</exception>
    internal static long GetRevision(ClaimsIdentity identity)
    {
        string? value = identity.FindFirst(Revision)?.Value;
        if (!long.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long revision) ||
            revision < 0)
        {
            throw new InvalidOperationException("The stored identity has no valid sign-in record revision.");
        }

        return revision;
    }

    /// <summary>
    /// Replaces credential claims while preserving application and sign-in record claims.
    /// </summary>
    /// <param name="identity">The identity whose credential claims are replaced.</param>
    /// <param name="credentials">The new credentials.</param>
    /// <returns>A copy of the identity containing the new credentials.</returns>
    internal static ClaimsIdentity WithCredentials(ClaimsIdentity identity, AccessCredentials credentials)
    {
        ClaimsIdentity result = new(identity);
        ClaimsIdentity credentialIdentity = IIdentityStore.BuildClaimsIdentity(credentials, identity.AuthenticationType);
        HashSet<string> credentialClaimTypes =
        [
            System.Security.Claims.ClaimTypes.NameIdentifier,
            AtProtoClaims.Did,
            AtProtoClaims.AccessToken,
            AtProtoClaims.RefreshToken,
            AtProtoClaims.AccessTokenExpiresOn,
            AtProtoClaims.DPoPOriginNonce,
            AtProtoClaims.OAuthClientId,
            AtProtoClaims.OAuthRequestedScope,
            AtProtoClaims.OAuthGrantedScope,
            AtProtoClaims.OAuthClientSigningKeyId,
            AtProtoClaims.DPoPProof,
            AtProtoClaims.DPoPNonce
        ];

        foreach (Claim claim in result.Claims
            .Where(claim => credentialClaimTypes.Contains(claim.Type))
            .ToArray())
        {
            result.RemoveClaim(claim);
        }

        result.AddClaims(credentialIdentity.Claims);

        return result;
    }

    /// <summary>
    /// Replaces credential claims and records the one-hour fallback when OAuth omits <c>expires_in</c>.
    /// </summary>
    /// <param name="identity">The identity whose credential claims are replaced.</param>
    /// <param name="credentials">The new credentials.</param>
    /// <param name="expiresOn">The expiry to store when the credentials do not include one.</param>
    /// <returns>A copy of the identity containing the new credentials and expiry metadata.</returns>
    internal static ClaimsIdentity WithCredentials(
        ClaimsIdentity identity,
        AccessCredentials credentials,
        DateTimeOffset expiresOn)
    {
        ClaimsIdentity result = WithCredentials(identity, credentials);
        if (credentials.ExpiresOn == DateTimeOffset.MaxValue)
        {
            result.AddClaim(new Claim(
                AtProtoClaims.AccessTokenExpiresOn,
                expiresOn.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ClaimValueTypes.String,
                credentials.Service.ToString()));
        }

        return result;
    }

    /// <summary>
    /// Adds the one-hour fallback expiry to a newly authenticated identity when OAuth omits <c>expires_in</c>.
    /// </summary>
    /// <param name="identity">The identity to copy.</param>
    /// <param name="expiresOn">The fallback expiry.</param>
    /// <returns>The identity with expiry metadata.</returns>
    internal static ClaimsIdentity WithExpiryFallback(ClaimsIdentity identity, DateTimeOffset expiresOn)
    {
        if (!AtProtoCredential.TryCreate(identity, out DPoPAccessCredentials? credentials) ||
            credentials is null ||
            credentials.ExpiresOn != DateTimeOffset.MaxValue)
        {
            return identity;
        }

        ClaimsIdentity result = new(identity);
        result.AddClaim(new Claim(
            AtProtoClaims.AccessTokenExpiresOn,
            expiresOn.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            ClaimValueTypes.String,
            credentials.Service.ToString()));

        return result;
    }

    /// <summary>
    /// Sets the revision claim on an identity copy.
    /// </summary>
    /// <param name="identity">The identity to copy.</param>
    /// <param name="revision">The revision to set.</param>
    /// <returns>The identity copy with the new revision.</returns>
    internal static ClaimsIdentity WithRevision(ClaimsIdentity identity, long revision)
    {
        ClaimsIdentity result = new(identity);
        foreach (Claim claim in result.FindAll(Revision).ToArray())
        {
            result.RemoveClaim(claim);
        }

        result.AddClaim(new Claim(Revision, revision.ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));

        return result;
    }

    private static void RemoveRecordMetadata(ClaimsIdentity identity)
    {
        foreach (Claim claim in identity.FindAll(RecordKey).Concat(identity.FindAll(Revision)).ToArray())
        {
            identity.RemoveClaim(claim);
        }
    }
}
