// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Authentication;

/// <summary>
/// Defines AtProto specific claims for use in <see cref="System.Security.Claims.ClaimsIdentity"/>
/// </summary>
public static class AtProtoClaims
{
    /// <summary>
    /// The claim name for the effective OAuth client identifier.
    /// </summary>
    public const string OAuthClientId = "urn:atproto:oauth:client";

    /// <summary>
    /// The claim name for the space-separated scopes originally requested during OAuth login.
    /// </summary>
    public const string OAuthRequestedScope = "urn:atproto:oauth:scope";

    /// <summary>
    /// The claim name for the scope granted by the OAuth authorization server.
    /// </summary>
    public const string OAuthGrantedScope = "urn:atproto:oauth:granted-scope";

    /// <summary>
    /// The claim name for the identifier of the confidential client signing key an OAuth session authenticates with.
    /// </summary>
    public const string OAuthClientSigningKeyId = "urn:atproto:oauth:signingkey";

    /// <summary>
    /// The claim name for a <see cref="Did"/>.
    /// </summary>
    public const string Did = "urn:atproto:did";

    /// <summary>
    /// The claim name for an access token.
    /// </summary>
    public const string AccessToken = "urn:atproto:token:access";

    /// <summary>
    /// The claim name for the expiry of an access token.
    /// </summary>
    public const string AccessTokenExpiresOn = "urn:atproto:token:access-expires-on";

    /// <summary>
    /// The claim name for a refresh token.
    /// </summary>
    public const string RefreshToken = "urn:atproto:token:refresh";

    /// <summary>
    /// The claim name for a DPoPProof.
    /// </summary>
    public const string DPoPProof = "urn:atproto:dpop:proof";

    /// <summary>
    /// The claim name for a DPoPNonce.
    /// </summary>
    public const string DPoPNonce = "urn:atproto:dpop:nonce";

    /// <summary>
    /// The claim name for a DPoP nonce whose issuer identifies its HTTP origin.
    /// </summary>
    public const string DPoPOriginNonce = "urn:atproto:dpop:origin-nonce";
}
