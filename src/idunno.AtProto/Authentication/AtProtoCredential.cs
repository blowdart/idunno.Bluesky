// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Security.Claims;

namespace idunno.AtProto.Authentication;

/// <summary>
/// Base class for credentials to access an ATProto service.
/// </summary>
/// <param name="service">The service the credentials were issued from.</param>
/// <param name="authenticationType">The type of authentication.</param>
public abstract class AtProtoCredential(Uri service, AuthenticationType authenticationType)
{
    /// <summary>
    /// The type of authentication used to acquire the credentials.
    /// </summary>
    public AuthenticationType AuthenticationType { get; protected set; } = authenticationType;

    /// <summary>
    /// Gets the service the credentials were issued for.
    /// </summary>
    public Uri Service { get; protected set; } = service;

    /// <summary>
    /// Add authentication headers to the specified <paramref name="httpRequestMessage"/>.
    /// </summary>
    /// <param name="httpRequestMessage">The <see cref="HttpRequestMessage"/> to add authentication headers to.</param>
    public abstract void SetAuthenticationHeaders(HttpRequestMessage httpRequestMessage);

    /// <summary>
    /// Returns a static string to prevent sensitive information from being included in logs or error messages.
    /// </summary>
    /// <returns>A static string to prevent sensitive information from being included in logs or error messages.</returns>
    public override string ToString() => "[REDACTED]";

    /// <summary>
    /// Creates an appropriate AtProtoCredentials instance from the specified parameters.
    /// </summary>
    /// <param name="service">The service the credentials were issued from.</param>
    /// <param name="authenticationType">The type of authentication used to acquire the credentials.</param>
    /// <param name="accessToken">The opaque access token to use when authenticating to the service.</param>
    /// <param name="refreshToken">The opaque refresh token to use when requesting a new access token from the service.</param>
    /// <param name="dPoPProofKey">The string representation of the DPoP proof key to use when signing requests.</param>
    /// <param name="dPoPNonce">The string representation of the DPoP nonce to use when signing requests.</param>
    /// <param name="did">The DID supplied by the authentication response when creating access credentials.</param>
    /// <param name="expiresOn">The expiry supplied by the authentication response, if available.</param>
    /// <returns>An appropriate subtype of <see cref="AtProtoCredential"/>, depending on the combination of the specified parameters.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> is <see langword="null"/>.</exception>
    /// <exception cref="AtProtoException">Thrown when the combination of parameters does not match a known AtProtoCredentials subtype.</exception>
    /// <exception cref="ArgumentException">Thrown when required parameters for the specified <paramref name="authenticationType"/> are missing or invalid.</exception>
    public static AtProtoCredential Create(
        Uri service,
        AuthenticationType authenticationType,
        string? accessToken = null,
        string? refreshToken = null,
        string? dPoPProofKey = null,
        string? dPoPNonce = null,
        Did? did = null,
        DateTimeOffset? expiresOn = null)
    {
        ArgumentNullException.ThrowIfNull(service);

        switch (authenticationType)
        {
            case AuthenticationType.UsernamePassword:
            case AuthenticationType.UsernamePasswordAuthFactorToken:
                ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);

                if (!string.IsNullOrWhiteSpace(accessToken))
                {
                    return new AccessCredentials(service, authenticationType, accessToken, refreshToken, did, expiresOn);
                }
                else
                {
                    return new RefreshCredential(service, authenticationType, refreshToken);
                }

            case AuthenticationType.Service:
                ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);
                return new ServiceCredential(service, accessToken);

            case AuthenticationType.OAuth:
                ArgumentException.ThrowIfNullOrWhiteSpace(refreshToken);
                ArgumentException.ThrowIfNullOrWhiteSpace(dPoPProofKey);
                ArgumentException.ThrowIfNullOrWhiteSpace(dPoPNonce);

                if (!string.IsNullOrWhiteSpace(accessToken))
                {
                    return new DPoPAccessCredentials(
                        service: service,
                        accessToken: accessToken,
                        refreshToken: refreshToken,
                        dPoPProofKey: dPoPProofKey,
                        dPoPNonce: dPoPNonce,
                        did: did,
                        expiresOn: expiresOn);
                }
                else
                {
                    return new DPoPRefreshCredential(
                        service: service,
                        refreshToken: refreshToken,
                        dPoPProofKey: dPoPProofKey,
                        dPoPNonce: dPoPNonce);
                }

            default:
                throw new ArgumentException("Unknown authenticationType", nameof(authenticationType));
        }
    }

    /// <summary>
    /// Tries to create a <see cref="DPoPAccessCredentials"/> instance from the <paramref name="principal"/>.
    /// </summary>
    /// <param name="principal">The <see cref="ClaimsPrincipal"/> containing appropriate claims.</param>
    /// <param name="credentials">When this method returns, contains the <see cref="DPoPAccessCredentials"/> created from the claims in the specified <paramref name="principal"/>, or <see langword="null"/> if the creation failed.</param>
    /// <returns><see langword="true"/> if the <see cref="DPoPAccessCredentials"/> was successfully created; otherwise, <see langword="false"/>.</returns>
    public static bool TryCreate(ClaimsPrincipal principal, out DPoPAccessCredentials? credentials)
    {
        if (principal is null || principal.Identity is null || principal.Identities.Count() != 1)
        {
            credentials = null;
            return false;
        }

        if (principal.Identity is not ClaimsIdentity claimsIdentity)
        {
            credentials = null;
            return false;
        }

        if (!claimsIdentity.IsAuthenticated)
        {
            credentials = null;
            return false;
        }

        return TryCreate(claimsIdentity, out credentials);
    }

    /// <summary>
    /// Tries to create a <see cref="DPoPAccessCredentials"/> instance from the <paramref name="claimsIdentity"/>.
    /// </summary>
    /// <param name="claimsIdentity">The <see cref="ClaimsIdentity"/> containing appropriate claims.</param>
    /// <param name="credentials">When this method returns, contains the <see cref="DPoPAccessCredentials"/> created from the claims in the specified <paramref name="claimsIdentity"/>, or <see langword="null"/> if the creation failed.</param>
    /// <returns><see langword="true"/> if the <see cref="DPoPAccessCredentials"/> was successfully created; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// <para>The access token is treated as opaque; identity and expiry are read only from persisted claims.</para>
    /// <para>
    ///   The service <see cref="Uri"/> is taken from the issuer of the did claim and is required to be an absolute http or
    ///   https <see cref="Uri"/>, so that a hostile issuer cannot direct requests at another scheme.
    /// </para>
    /// </remarks>
    public static bool TryCreate(ClaimsIdentity claimsIdentity, out DPoPAccessCredentials? credentials)
    {
        if (claimsIdentity is null)
        {
            credentials = null;
            return false;
        }

        if (!claimsIdentity.IsAuthenticated)
        {
            credentials = null;
            return false;
        }

        string? didAsString = claimsIdentity.Claims?.FirstOrDefault(x => x.Type.Equals(AtProtoClaims.Did, StringComparison.Ordinal))?.Value;
        string? accessToken = claimsIdentity.Claims?.FirstOrDefault(x => x.Type.Equals(AtProtoClaims.AccessToken, StringComparison.Ordinal))?.Value;
        string? refreshToken = claimsIdentity.Claims?.FirstOrDefault(x => x.Type.Equals(AtProtoClaims.RefreshToken, StringComparison.Ordinal))?.Value;
        string? dPoPProofKey = claimsIdentity.Claims?.FirstOrDefault(x => x.Type.Equals(AtProtoClaims.DPoPProof, StringComparison.Ordinal))?.Value;
        string? dPoPNonce = claimsIdentity.Claims?.FirstOrDefault(x => x.Type.Equals(AtProtoClaims.DPoPNonce, StringComparison.Ordinal))?.Value;
        string? serviceAsString = claimsIdentity.Claims?.FirstOrDefault(x => x.Type.Equals(AtProtoClaims.Did, StringComparison.Ordinal))?.Issuer;

        if (didAsString is null ||
            accessToken is null ||
            refreshToken is null ||
            dPoPProofKey is null ||
            dPoPNonce is null ||
            serviceAsString is null)
        {
            credentials = null;
            return false;
        }

        if (!Did.TryParse(didAsString, out Did? did))
        {
            credentials = null;
            return false;
        }

        if (!Uri.TryCreate(
            serviceAsString,
            new UriCreationOptions(),
            out Uri? service) ||
            !service.IsAbsoluteUri ||
            (!service.Scheme.Equals(Uri.UriSchemeHttps, StringComparison.Ordinal) &&
             !service.Scheme.Equals(Uri.UriSchemeHttp, StringComparison.Ordinal)))
        {
            credentials = null;
            return false;
        }

        DPoPAccessCredentials createdCredentials;

        try
        {
            createdCredentials = new(
                service: service,
                did: did,
                accessToken: accessToken,
                refreshToken: refreshToken,
                dPoPProofKey: dPoPProofKey,
                dPoPNonce: dPoPNonce,
                expiresOn: DateTimeOffset.TryParse(
                    claimsIdentity.FindFirst(AtProtoClaims.AccessTokenExpiresOn)?.Value,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out DateTimeOffset expiresOn)
                    ? expiresOn
                    : null)
            {
                OAuthClientId = claimsIdentity.FindFirst(AtProtoClaims.OAuthClientId)?.Value,
                RequestedScope = claimsIdentity.FindFirst(AtProtoClaims.OAuthRequestedScope)?.Value,
                GrantedScope = claimsIdentity.FindFirst(AtProtoClaims.OAuthGrantedScope)?.Value,
                ClientSigningKeyId = claimsIdentity.FindFirst(AtProtoClaims.OAuthClientSigningKeyId)?.Value
            };
            Claim[] originNonces = [.. claimsIdentity.FindAll(AtProtoClaims.DPoPOriginNonce)];
            if (originNonces.Length != 0)
            {
                DPoPNonceStore nonces = new();
                nonces.Restore(originNonces.ToDictionary(claim => claim.Issuer, claim => claim.Value, StringComparer.Ordinal));
                ((IOriginBoundDPoPCredential)createdCredentials).NonceStore = nonces;
            }
        }
        catch (ArgumentException)
        {
            // The claim values are whatever persisted the identity wrote, so a value the credential constructor rejects
            // is an identity which cannot be used rather than a programming error on the part of the caller.
            credentials = null;
            return false;
        }

        credentials = createdCredentials;

        return true;
    }
}