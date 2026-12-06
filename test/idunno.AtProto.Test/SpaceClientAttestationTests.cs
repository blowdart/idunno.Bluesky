// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using idunno.AtProto.Authentication;
using idunno.AtProto.Space;

using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;

namespace idunno.AtProto.Test;

public class SpaceClientAttestationTests
{
    [Theory]
    [InlineData(true, 60)]
    [InlineData(false, 120)]
    public void ClientAttestationUsesThePublishedKeyAndOfficialClaims(bool useDefaultLifetime, int lifetimeSeconds)
    {
        const string clientId = "https://client.example.com/metadata.json";
        const string audience = "did:plc:owner#atproto_pds";
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero));
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        OAuthClientSigningKey key = OAuthClientSigningKey.FromPem(ecdsa.ExportPkcs8PrivateKeyPem(), "client-key");
        TimeSpan? lifetime = useDefaultLifetime ? null : TimeSpan.FromSeconds(lifetimeSeconds);

        string token = SpaceClientAttestation.Create(
            clientId: clientId,
            audience: audience,
            signingKey: key,
            expiresIn: lifetime,
            clock: clock);
        string[] parts = token.Split('.');
        Assert.Equal(3, parts.Length);
        using JsonDocument header = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[0]));
        using JsonDocument payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(parts[1]));
        Assert.Equal("ES256", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal("atproto-client-attestation+jwt", header.RootElement.GetProperty("typ").GetString());
        Assert.Equal("client-key", header.RootElement.GetProperty("kid").GetString());
        Assert.Equal(clientId, payload.RootElement.GetProperty("iss").GetString());
        Assert.Equal(clientId, payload.RootElement.GetProperty("sub").GetString());
        Assert.Equal(audience, payload.RootElement.GetProperty("aud").GetString());
        Assert.Equal(clock.GetUtcNow().ToUnixTimeSeconds(), payload.RootElement.GetProperty("iat").GetInt64());
        Assert.Equal(clock.GetUtcNow().ToUnixTimeSeconds() + lifetimeSeconds, payload.RootElement.GetProperty("exp").GetInt64());
        Assert.Matches("^[0-9a-f]{32}$", payload.RootElement.GetProperty("jti").GetString()!);
        Assert.True(ecdsa.VerifyData(
            data: Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"),
            signature: Base64UrlEncoder.DecodeBytes(parts[2]),
            hashAlgorithm: HashAlgorithmName.SHA256,
            signatureFormat: DSASignatureFormat.IeeeP1363FixedFieldConcatenation));

        string second = SpaceClientAttestation.Create(
            clientId: clientId,
            audience: audience,
            signingKey: key,
            expiresIn: lifetime,
            clock: clock);
        using JsonDocument secondPayload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(second.Split('.')[1]));
        Assert.NotEqual(payload.RootElement.GetProperty("jti").GetString(), secondPayload.RootElement.GetProperty("jti").GetString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1000)]
    [InlineData(500)]
    public void ClientAttestationRejectsInvalidLifetimes(int milliseconds)
    {
        OAuthClientSigningKey key = OAuthClientSigningKey.Generate();

        Assert.Throws<ArgumentOutOfRangeException>(() => SpaceClientAttestation.Create(
            clientId: "client",
            audience: "audience",
            signingKey: key,
            expiresIn: TimeSpan.FromMilliseconds(milliseconds)));
    }
}
