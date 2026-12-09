// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Claims;

using idunno.AtProto.Authentication;

namespace idunno.AtProto.Test;

[ExcludeFromCodeCoverage]
public class CredentialTests
{
    private static readonly Uri s_service = new("https://service.test/");
    private static readonly Did s_did = new("did:plc:abcdefghijklmnopqrstuvwx");
    private static readonly Did s_secondDid = new("did:plc:zyxwvutsrqponmlkjihgfedc");
    private static readonly DateTimeOffset s_expiry = new(2026, 1, 1, 1, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AccessCredentialsKeepOpaqueTokensAndSeparateAuthenticationMetadata()
    {
        AccessCredentials credential = new(
            service: s_service,
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: "opaque access token",
            refreshToken: "opaque refresh token",
            did: s_did,
            expiresOn: s_expiry)
        {
            AccessToken = "replacement token that is not a JWT"
        };

        Assert.Equal("replacement token that is not a JWT", credential.AccessToken);
        Assert.Equal(s_did, credential.Did);
        Assert.Equal(s_expiry, credential.ExpiresOn);
    }

    [Fact]
    public void AccessTokenCredentialsKeepOpaqueTokensAndSeparateAuthenticationMetadata()
    {
        AccessTokenCredential credential = new(
            service: s_service,
            did: s_did,
            accessToken: "opaque access token",
            expiresOn: s_expiry)
        {
            AccessToken = "replacement token that is not a JWT"
        };

        Assert.Equal("replacement token that is not a JWT", credential.AccessToken);
        Assert.Equal(s_did, credential.Did);
        Assert.Equal(s_expiry, credential.ExpiresOn);
    }

    [Theory]
    [InlineData("opaque-service-token", "another-opaque-token")]
    [InlineData("a.b.c", "not a jwt")]
    public void ServiceCredentialsHoldAndReplaceOpaqueTokensWithoutParsingThem(string originalToken, string replacementToken)
    {
        ServiceCredential credential = new(s_service, originalToken);

        Assert.Equal(originalToken, credential.AccessToken);

        credential.AccessToken = replacementToken;

        Assert.Equal(replacementToken, credential.AccessToken);

        using HttpRequestMessage request = new(HttpMethod.Get, s_service);
        credential.SetAuthenticationHeaders(request);

        Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
        Assert.Equal(replacementToken, request.Headers.Authorization?.Parameter);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void ServiceCredentialsRejectEmptyTokensAndKeepTheirPreviousToken(string token)
    {
        Assert.Throws<ArgumentException>(() => new ServiceCredential(s_service, token));

        ServiceCredential credential = new(s_service, "opaque-service-token");

        Assert.Throws<ArgumentException>(() => credential.AccessToken = token);
        Assert.Equal("opaque-service-token", credential.AccessToken);
    }

    [Fact]
    public void AccessCredentialsRejectEmptyReplacementTokensWithoutChangingMetadata()
    {
        AccessCredentials credential = new(
            s_service,
            AuthenticationType.UsernamePassword,
            "opaque access token",
            "opaque refresh token",
            s_did,
            s_expiry);

        Assert.Throws<ArgumentException>(() => credential.AccessToken = " ");

        Assert.Equal("opaque access token", credential.AccessToken);
        Assert.Equal(s_did, credential.Did);
        Assert.Equal(s_expiry, credential.ExpiresOn);
    }

    [Fact]
    public void AClaimsIdentityRestoresOpaqueTokenAndMetadataWithoutInspectingTheToken()
    {
        ClaimsIdentity identity = CreateClaimsIdentity(
            accessToken: "not a JWT",
            expiresOn: s_expiry);

        Assert.True(AtProtoCredential.TryCreate(identity, out DPoPAccessCredentials? credentials));

        Assert.NotNull(credentials);
        Assert.Equal("not a JWT", credentials.AccessToken);
        Assert.Equal(s_did, credentials.Did);
        Assert.Equal(s_expiry, credentials.ExpiresOn);
        Assert.Equal(s_service, credentials.Service);
    }

    [Fact]
    public void AClaimsIdentityWhoseDidClaimIsInvalidIsRejected()
    {
        Assert.False(
            AtProtoCredential.TryCreate(
                CreateClaimsIdentity(didClaim: "not-a-did"),
                out DPoPAccessCredentials? credentials));

        Assert.Null(credentials);
    }

    [Fact]
    public void AClaimsIdentityWhoseDidClaimIssuerIsNotAnAbsoluteHttpUriIsRejected()
    {
        Assert.False(
            AtProtoCredential.TryCreate(
                CreateClaimsIdentity(issuer: "javascript:alert(1)"),
                out DPoPAccessCredentials? credentials));

        Assert.Null(credentials);
    }

    [Fact]
    public void AClaimsIdentityWithMissingExpiryRestoresWithoutAnExpiry()
    {
        Assert.True(AtProtoCredential.TryCreate(CreateClaimsIdentity(), out DPoPAccessCredentials? credentials));

        Assert.NotNull(credentials);
        Assert.Equal(DateTimeOffset.MaxValue, credentials.ExpiresOn);
    }

    [Fact]
    public void AccessCredentialsRejectEmptyAccessTokens()
    {
        Assert.Throws<ArgumentException>(
            () => new AccessCredentials(
                s_service,
                AuthenticationType.UsernamePassword,
                " ",
                "opaque refresh token",
                s_did));
    }

    [Fact]
    public void DPoPAccessCredentialsRejectEmptyAccessTokens()
    {
        Assert.Throws<ArgumentException>(
            () => new DPoPAccessCredentials(s_service, " ", "refresh", "proof", "nonce", s_did));
    }

    private static ClaimsIdentity CreateClaimsIdentity(
        string didClaim = "did:plc:abcdefghijklmnopqrstuvwx",
        string issuer = "https://service.test/",
        string accessToken = "opaque access token",
        DateTimeOffset? expiresOn = null)
    {
        List<Claim> claims =
        [
            new(AtProtoClaims.Did, didClaim, ClaimValueTypes.String, issuer),
            new(AtProtoClaims.AccessToken, accessToken, ClaimValueTypes.String, issuer),
            new(AtProtoClaims.RefreshToken, "opaque refresh token", ClaimValueTypes.String, issuer),
            new(AtProtoClaims.DPoPProof, "proof", ClaimValueTypes.String, issuer),
            new(AtProtoClaims.DPoPNonce, "nonce", ClaimValueTypes.String, issuer)
        ];

        if (expiresOn is not null)
        {
            claims.Add(new Claim(
                AtProtoClaims.AccessTokenExpiresOn,
                expiresOn.Value.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ClaimValueTypes.String,
                issuer));
        }

        return new ClaimsIdentity(claims, "Test");
    }
}
