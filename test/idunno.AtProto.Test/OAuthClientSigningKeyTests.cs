// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using Duende.IdentityModel.OidcClient;

using idunno.AtProto.Authentication;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace idunno.AtProto.Test;

[ExcludeFromCodeCoverage]
public class OAuthClientSigningKeyTests
{
    private const string ClientId = "https://client.test/oauth-client-metadata.json";

    private static readonly DateTimeOffset s_now = new(2025, 1, 2, 3, 4, 5, TimeSpan.Zero);

    [Theory]
    [InlineData(null, null)]
    [InlineData("imported", null)]
    [InlineData("imported", "override")]
    public void PrivateJwkImportPreservesThePemKeyAndProducesVerifiableAssertions(string? importedKeyId, string? overrideKeyId)
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        JsonObject jwk = CreatePrivateJwk(ecdsa);
        if (importedKeyId is not null)
        {
            jwk["kid"] = importedKeyId;
        }

        OAuthClientSigningKey key = OAuthClientSigningKey.FromJwk(jwk.ToJsonString(), overrideKeyId);
        OAuthClientSigningKey pemKey = OAuthClientSigningKey.FromPem(ecdsa.ExportPkcs8PrivateKeyPem());
        Assert.Equal(overrideKeyId ?? importedKeyId ?? pemKey.KeyId, key.KeyId);
        Assert.Equal(pemKey.X, key.X);
        Assert.Equal(pemKey.Y, key.Y);
        string[] assertion = key.CreateClientAssertion(
            clientId: ClientId,
            authority: new Uri("https://auth.example"),
            now: s_now,
            clockSkew: TimeSpan.Zero).Split('.');
        Assert.True(ecdsa.VerifyData(
            Encoding.ASCII.GetBytes($"{assertion[0]}.{assertion[1]}"),
            Base64UrlDecode(assertion[2]),
            HashAlgorithmName.SHA256));

        using JsonDocument exported = JsonDocument.Parse(key.ToPublicJwk());
        Assert.Equal(["alg", "crv", "kid", "kty", "use", "x", "y"], exported.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(key.KeyId, exported.RootElement.GetProperty("kid").GetString());
        Assert.Throws<ArgumentException>(() => OAuthClientSigningKey.FromJwk(key.ToPublicJwk()));
    }

    [Theory]
    [InlineData("kty", "RSA")]
    [InlineData("crv", "P-384")]
    [InlineData("alg", "ES384")]
    [InlineData("use", "enc")]
    [InlineData("kid", " ")]
    [InlineData("x", "not-base64url")]
    [InlineData("y", null)]
    [InlineData("d", null)]
    [InlineData("d", "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    public void PrivateJwkImportRejectsInvalidOrIncompatibleKeys(string member, string? value)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        JsonObject jwk = CreatePrivateJwk(key);
        if (value is null)
        {
            jwk.Remove(member);
        }
        else
        {
            jwk[member] = value;
        }

        Assert.ThrowsAny<ArgumentException>(() => OAuthClientSigningKey.FromJwk(jwk.ToJsonString()));
    }

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""["verify"]""")]
    [InlineData("""["sign","deriveKey"]""")]
    [InlineData("""["encrypt"]""")]
    public void PrivateJwkImportRejectsKeysNotRestrictedToSigning(string operations)
    {
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        JsonObject jwk = CreatePrivateJwk(key);
        jwk["key_ops"] = JsonNode.Parse(operations);

        Assert.Throws<ArgumentException>(() => OAuthClientSigningKey.FromJwk(jwk.ToJsonString()));
    }

    [Fact]
    public void PrivateJwkImportRejectsMismatchedPublicAndPrivateKeysAndDuplicateMembers()
    {
        using ECDsa first = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using ECDsa second = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        JsonObject jwk = CreatePrivateJwk(first);
        jwk["d"] = CreatePrivateJwk(second)["d"]!.DeepClone();
        Assert.ThrowsAny<ArgumentException>(() => OAuthClientSigningKey.FromJwk(jwk.ToJsonString()));
        string duplicated = CreatePrivateJwk(first).ToJsonString().Insert(1, "\"alg\":\"ES384\",");
        Assert.Throws<ArgumentException>(() => OAuthClientSigningKey.FromJwk(duplicated));
    }

    [Fact]
    public void GeneratedKeysAreDistinctAndTheirPublicExportsVerifyAssertions()
    {
        OAuthClientSigningKey first = OAuthClientSigningKey.Generate();
        OAuthClientSigningKey second = OAuthClientSigningKey.Generate("second");
        Assert.NotEqual(first.X, second.X);
        Assert.Equal("second", second.KeyId);
        using JsonDocument exported = JsonDocument.Parse(first.ToPublicJwk());
        using ECDsa publicKey = ECDsa.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = new ECPoint { X = Base64UrlDecode(first.X), Y = Base64UrlDecode(first.Y) }
        });
        string[] assertion = first.CreateClientAssertion(
            clientId: ClientId,
            authority: new Uri("https://auth.example"),
            now: s_now,
            clockSkew: TimeSpan.Zero).Split('.');
        Assert.True(publicKey.VerifyData(
            Encoding.ASCII.GetBytes($"{assertion[0]}.{assertion[1]}"),
            Base64UrlDecode(assertion[2]),
            HashAlgorithmName.SHA256));
        Assert.False(exported.RootElement.TryGetProperty("d", out _));
    }

    /// <summary>
    /// Exports a private key fixture without depending on the signing key import implementation.
    /// </summary>
    private static JsonObject CreatePrivateJwk(ECDsa key)
    {
        ECParameters parameters = key.ExportParameters(includePrivateParameters: true);

        return new JsonObject
        {
            ["kty"] = "EC",
            ["crv"] = "P-256",
            ["alg"] = "ES256",
            ["x"] = Base64UrlEncode(parameters.Q.X!),
            ["y"] = Base64UrlEncode(parameters.Q.Y!),
            ["d"] = Base64UrlEncode(parameters.D!)
        };
    }

    [Fact]
    public void ClientAssertionClockSkewDefaultsToThirtySeconds()
    {
        OAuthOptions options = new();

        Assert.Equal(TimeSpan.FromSeconds(30), OAuthOptions.DefaultClientAssertionClockSkew);
        Assert.Equal(OAuthOptions.DefaultClientAssertionClockSkew, options.ClientAssertionClockSkew);
    }

    [Fact]
    public void ClientAssertionClockSkewRejectsNegativeValues()
    {
        OAuthOptions options = new();

        Assert.Throws<ArgumentOutOfRangeException>(() => options.ClientAssertionClockSkew = TimeSpan.FromTicks(-1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(60)]
    public async Task ConfigureClientAssertionUsesTheConfiguredClockSkew(int clockSkewSeconds)
    {
        OAuthOptions options = new(ClientId)
        {
            ClientSigningKey = CreateKey(),
            ClientAssertionClockSkew = TimeSpan.FromSeconds(clockSkewSeconds)
        };
        FakeTimeProvider timeProvider = new(s_now);
        OAuthClient client = CreateOAuthClient(options, timeProvider);
        OidcClientOptions oidcOptions = new();
        client.ConfigureClientAssertion(oidcOptions, ClientId, new Uri("https://auth.example.com/"));

        Duende.IdentityModel.Client.ClientAssertion first = await oidcOptions.GetClientAssertionAsync();
        Assert.Equal(s_now.ToUnixTimeSeconds() - clockSkewSeconds, long.Parse(GetClaim(first.Value, "iat"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(s_now.ToUnixTimeSeconds() + 60, long.Parse(GetClaim(first.Value, "exp"), System.Globalization.CultureInfo.InvariantCulture));

        timeProvider.Advance(TimeSpan.FromSeconds(5));
        Duende.IdentityModel.Client.ClientAssertion second = await oidcOptions.GetClientAssertionAsync();
        Assert.Equal(s_now.ToUnixTimeSeconds() + 5 - clockSkewSeconds, long.Parse(GetClaim(second.Value, "iat"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(s_now.ToUnixTimeSeconds() + 65, long.Parse(GetClaim(second.Value, "exp"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.NotEqual(GetClaim(first.Value, "jti"), GetClaim(second.Value, "jti"));
    }

    [Fact]
    public void FromPemUsesTheThumbprintOfThePublicKeyAsTheKeyId()
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ECParameters publicParameters = ecdsa.ExportParameters(includePrivateParameters: false);

        OAuthClientSigningKey key = OAuthClientSigningKey.FromPem(ecdsa.ExportPkcs8PrivateKeyPem());

        string x = Base64UrlEncode(publicParameters.Q.X!);
        string y = Base64UrlEncode(publicParameters.Q.Y!);
        string expectedKeyId = Base64UrlEncode(SHA256.HashData(Encoding.UTF8.GetBytes(
            $$"""{"crv":"P-256","kty":"EC","x":"{{x}}","y":"{{y}}"}""")));

        Assert.Equal(x, key.X);
        Assert.Equal(y, key.Y);
        Assert.Equal(expectedKeyId, key.KeyId);
        Assert.Equal("ES256", OAuthClientSigningKey.Algorithm);
        Assert.Equal("P-256", OAuthClientSigningKey.Curve);
    }

    [Fact]
    public void FromPemAcceptsSec1PrivateKeys()
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        OAuthClientSigningKey key = OAuthClientSigningKey.FromPem(ecdsa.ExportECPrivateKeyPem());

        Assert.Equal(Base64UrlEncode(ecdsa.ExportParameters(false).Q.X!), key.X);
    }

    [Fact]
    public void FromPemFileLoadsTheKeyFromAFile()
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, ecdsa.ExportPkcs8PrivateKeyPem());

            OAuthClientSigningKey key = OAuthClientSigningKey.FromPemFile(path, "custom-kid");

            Assert.Equal(Base64UrlEncode(ecdsa.ExportParameters(false).Q.X!), key.X);
            Assert.Equal("custom-kid", key.KeyId);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void FromPemFileThrowsWhenTheFileDoesNotExist()
    {
        string path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.pem");

        FileNotFoundException exception = Assert.Throws<FileNotFoundException>(() => OAuthClientSigningKey.FromPemFile(path));

        Assert.Equal(path, exception.FileName);
    }

    [Fact]
    public void FromPemUsesTheSpecifiedKeyId()
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        OAuthClientSigningKey key = OAuthClientSigningKey.FromPem(ecdsa.ExportPkcs8PrivateKeyPem(), "custom-kid");

        Assert.Equal("custom-kid", key.KeyId);
    }

    [Theory]
    [InlineData("P-256 public key")]
    [InlineData("P-384 private key")]
    [InlineData("RSA private key")]
    [InlineData("Encrypted P-256 private key")]
    [InlineData("not a pem")]
    [InlineData(" ")]
    public void FromPemRejectsKeysThatAreNotUnencryptedP256PrivateKeys(string pemCase)
    {
        string pem = InvalidPem(pemCase);

        ArgumentException exception = Assert.ThrowsAny<ArgumentException>(() => OAuthClientSigningKey.FromPem(pem));

        Assert.Equal("pem", exception.ParamName);
    }

    /// <summary>
    /// Creates the PEM for a <see cref="FromPemRejectsKeysThatAreNotUnencryptedP256PrivateKeys"/> case.
    /// </summary>
    /// <remarks>
    /// <para>
    ///   Keys are generated here rather than in the theory data, because a test case's ID includes its data, and Visual Studio
    ///   runs discovered cases by ID after enumerating the data again; newly generated keys would never match.
    /// </para>
    /// </remarks>
    private static string InvalidPem(string pemCase)
    {
        switch (pemCase)
        {
            case "P-256 public key":
            {
                using ECDsa p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                return p256.ExportSubjectPublicKeyInfoPem();
            }

            case "P-384 private key":
            {
                using ECDsa p384 = ECDsa.Create(ECCurve.NamedCurves.nistP384);
                return p384.ExportPkcs8PrivateKeyPem();
            }

            case "RSA private key":
            {
                using RSA rsa = RSA.Create(2048);
                return rsa.ExportPkcs8PrivateKeyPem();
            }

            case "Encrypted P-256 private key":
            {
                using ECDsa p256 = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                return p256.ExportEncryptedPkcs8PrivateKeyPem(
                    "password",
                    new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 1000));
            }

            default:
                return pemCase;
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void FromPemRejectsAnEmptyKeyId(string keyId)
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        Assert.ThrowsAny<ArgumentException>(() => OAuthClientSigningKey.FromPem(ecdsa.ExportPkcs8PrivateKeyPem(), keyId));
    }

    [Theory]
    [InlineData("https://auth.example.com", "https://auth.example.com")]
    [InlineData("https://auth.example.com/", "https://auth.example.com")]
    [InlineData("https://auth.example.com:8443", "https://auth.example.com:8443")]
    public void CreateClientAssertionProducesAVerifiableEs256Jwt(string authority, string expectedAudience)
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        OAuthClientSigningKey key = OAuthClientSigningKey.FromPem(ecdsa.ExportPkcs8PrivateKeyPem());

        string assertion = key.CreateClientAssertion(ClientId, new Uri(authority), s_now, OAuthOptions.DefaultClientAssertionClockSkew);

        string[] parts = assertion.Split('.');
        Assert.Equal(3, parts.Length);

        using JsonDocument header = JsonDocument.Parse(Base64UrlDecode(parts[0]));
        Assert.Equal("ES256", header.RootElement.GetProperty("alg").GetString());
        Assert.Equal("JWT", header.RootElement.GetProperty("typ").GetString());
        Assert.Equal(key.KeyId, header.RootElement.GetProperty("kid").GetString());

        using JsonDocument payload = JsonDocument.Parse(Base64UrlDecode(parts[1]));
        JsonElement claims = payload.RootElement;
        Assert.Equal(ClientId, claims.GetProperty("iss").GetString());
        Assert.Equal(ClientId, claims.GetProperty("sub").GetString());
        Assert.Equal(expectedAudience, claims.GetProperty("aud").GetString());
        Assert.False(string.IsNullOrWhiteSpace(claims.GetProperty("jti").GetString()));
        Assert.Equal(s_now.ToUnixTimeSeconds() - 30, claims.GetProperty("iat").GetInt64());
        Assert.Equal(s_now.ToUnixTimeSeconds() + 60, claims.GetProperty("exp").GetInt64());

        byte[] signature = Base64UrlDecode(parts[2]);
        Assert.Equal(64, signature.Length);
        Assert.True(ecdsa.VerifyData(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), signature, HashAlgorithmName.SHA256));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(29)]
    public void CreateClientAssertionIsValidWhenTheClientClockIsSlightlyAhead(int clientClockLeadSeconds)
    {
        OAuthClientSigningKey key = CreateKey();
        DateTimeOffset clientNow = s_now.AddSeconds(clientClockLeadSeconds);

        string assertion = key.CreateClientAssertion(ClientId, new Uri("https://auth.example.com"), clientNow, OAuthOptions.DefaultClientAssertionClockSkew);

        using JsonDocument payload = JsonDocument.Parse(Base64UrlDecode(assertion.Split('.')[1]));
        long issuedAt = payload.RootElement.GetProperty("iat").GetInt64();
        long expiresAt = payload.RootElement.GetProperty("exp").GetInt64();
        Assert.True(issuedAt < s_now.ToUnixTimeSeconds());
        Assert.True(expiresAt > s_now.ToUnixTimeSeconds());
        Assert.Equal(clientNow.ToUnixTimeSeconds() + 60, expiresAt);
    }

    [Fact]
    public void CreateClientAssertionUsesAUniqueJtiForEveryAssertion()
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        OAuthClientSigningKey key = OAuthClientSigningKey.FromPem(ecdsa.ExportPkcs8PrivateKeyPem());
        Uri authority = new("https://auth.example.com");

        string first = GetClaim(key.CreateClientAssertion(ClientId, authority, s_now, OAuthOptions.DefaultClientAssertionClockSkew), "jti");
        string second = GetClaim(key.CreateClientAssertion(ClientId, authority, s_now, OAuthOptions.DefaultClientAssertionClockSkew), "jti");

        Assert.NotEqual(first, second);
    }

    [Theory]
    [InlineData("http://localhost")]
    [InlineData("http://LOCALHOST/?scope=atproto")]
    public void ValidateRejectsASigningKeyForALocalhostClientId(string clientId)
    {
        OAuthOptions options = new(clientId)
        {
            ClientSigningKey = CreateKey()
        };

        Assert.Throws<ArgumentException>(options.Validate);
    }

    [Fact]
    public void ValidateRejectsASigningKeyPathForALocalhostClientId()
    {
        OAuthOptions options = new("http://localhost")
        {
            ClientSigningKeyPath = "client-signing-key.pem"
        };

        Assert.Throws<ArgumentException>(options.Validate);
    }

    [Fact]
    public void ValidateAcceptsASigningKeyForAPublishedClientId()
    {
        OAuthOptions options = new(ClientId)
        {
            ClientSigningKey = CreateKey()
        };

        options.Validate();
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ValidateRejectsAdditionalSigningKeysForALocalhostClientId(bool withKey, bool withPath)
    {
        OAuthOptions options = new("http://localhost");
        AddAdditionalKeys(options, withKey, withPath);

        Assert.Throws<ArgumentException>(options.Validate);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ValidateRejectsAdditionalSigningKeysWithoutAnActiveKey(bool withKey, bool withPath)
    {
        OAuthOptions options = new(ClientId);
        AddAdditionalKeys(options, withKey, withPath);

        Assert.Throws<ArgumentException>(options.Validate);
    }

    [Fact]
    public void ValidateRejectsSigningKeysWhichShareAKeyId()
    {
        OAuthOptions options = new(ClientId)
        {
            ClientSigningKey = CreateKey("shared")
        };
        options.AdditionalClientSigningKeys.Add(CreateKey("shared"));

        Assert.Throws<ArgumentException>(options.Validate);
    }

    [Fact]
    public void ValidateAcceptsAdditionalSigningKeysWithAnActiveKey()
    {
        OAuthOptions options = new(ClientId)
        {
            ClientSigningKey = CreateKey()
        };
        options.AdditionalClientSigningKeys.Add(CreateKey());
        options.AdditionalClientSigningKeyPaths.Add("previous-key.pem");

        options.Validate();
    }

    [Theory]
    [InlineData(null, "active", true)]
    [InlineData("active", "active", true)]
    [InlineData("previous", "previous", true)]
    [InlineData("unknown", null, false)]
    public void GetClientSigningKeySelectsTheSessionKey(string? sessionKeyId, string? expectedKeyId, bool expectedFound)
    {
        OAuthOptions options = new(ClientId)
        {
            ClientSigningKey = CreateKey("active")
        };
        options.AdditionalClientSigningKeys.Add(CreateKey("previous"));

        OAuthClientSigningKey? key = options.GetClientSigningKey(sessionKeyId, out bool found);

        Assert.Equal(expectedKeyId, key?.KeyId);
        Assert.Equal(expectedFound, found);
    }

    [Theory]
    [InlineData(null, "active")]
    [InlineData("previous", "previous")]
    public async Task ConfigureClientAssertionSignsWithTheSessionKey(string? sessionKeyId, string expectedKeyId)
    {
        OAuthOptions options = new(ClientId)
        {
            ClientSigningKey = CreateKey("active")
        };
        options.AdditionalClientSigningKeys.Add(CreateKey("previous"));
        OAuthClient client = CreateOAuthClient(options, new FakeTimeProvider(s_now));
        OidcClientOptions oidcOptions = new();

        string? usedKeyId = client.ConfigureClientAssertion(oidcOptions, ClientId, new Uri("https://auth.example.com/"), sessionKeyId);

        Duende.IdentityModel.Client.ClientAssertion assertion = await oidcOptions.GetClientAssertionAsync();
        Assert.Equal(expectedKeyId, usedKeyId);
        Assert.Equal(expectedKeyId, GetHeader(assertion.Value, "kid"));
    }

    [Fact]
    public void ConfigureClientAssertionRejectsARemovedSessionKeyInsteadOfUsingTheActiveKey()
    {
        OAuthOptions options = new(ClientId) { ClientSigningKey = CreateKey("active") };
        OAuthClient client = CreateOAuthClient(options, new FakeTimeProvider(s_now));
        OidcClientOptions oidcOptions = new();
        Func<Task<Duende.IdentityModel.Client.ClientAssertion>> originalFactory = oidcOptions.GetClientAssertionAsync;

        Assert.Throws<OAuthException>(() => client.ConfigureClientAssertion(
            oidcOptions: oidcOptions,
            clientId: ClientId,
            authority: new Uri("https://auth.example.com/"),
            signingKeyId: "removed"));
        Assert.Same(originalFactory, oidcOptions.GetClientAssertionAsync);
    }

    [Fact]
    public async Task ConfigureClientAssertionAddsAFreshAssertionForEachRequest()
    {
        OAuthClientSigningKey key = CreateKey();
        FakeTimeProvider timeProvider = new(s_now);
        OAuthClient client = CreateOAuthClient(new OAuthOptions(ClientId) { ClientSigningKey = key }, timeProvider);
        OidcClientOptions oidcOptions = new();

        client.ConfigureClientAssertion(oidcOptions, ClientId, new Uri("https://auth.example.com/"));

        Duende.IdentityModel.Client.ClientAssertion first = await oidcOptions.GetClientAssertionAsync();
        Duende.IdentityModel.Client.ClientAssertion second = await oidcOptions.GetClientAssertionAsync();

        Assert.Equal("urn:ietf:params:oauth:client-assertion-type:jwt-bearer", first.Type);
        Assert.Equal("https://auth.example.com", GetClaim(first.Value, "aud"));
        Assert.Equal(ClientId, GetClaim(first.Value, "iss"));
        Assert.NotEqual(GetClaim(first.Value, "jti"), GetClaim(second.Value, "jti"));
    }

    [Theory]
    [InlineData(true, "http://localhost?scope=atproto")]
    [InlineData(false, ClientId)]
    public void ConfigureClientAssertionDoesNothingForPublicClients(bool withKey, string clientId)
    {
        OAuthOptions options = new(ClientId)
        {
            ClientSigningKey = withKey ? CreateKey() : null
        };
        OAuthClient client = CreateOAuthClient(options, new FakeTimeProvider(s_now));
        OidcClientOptions oidcOptions = new();
        Func<Task<Duende.IdentityModel.Client.ClientAssertion>> defaultFactory = oidcOptions.GetClientAssertionAsync;

        client.ConfigureClientAssertion(oidcOptions, clientId, new Uri("https://auth.example.com/"));

        Assert.Same(defaultFactory, oidcOptions.GetClientAssertionAsync);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(10)]
    [InlineData(30)]
    [InlineData(60)]
    public void BuildRevocationFormAddsAClientAssertionForConfidentialClients(int clockSkewSeconds)
    {
        using AtProtoAgent agent = CreateAgent(new OAuthOptions(ClientId)
        {
            ClientAssertionClockSkew = TimeSpan.FromSeconds(clockSkewSeconds)
        });
        OAuthClientSigningKey key = CreateKey();

        Dictionary<string, string> form = new(agent.BuildRevocationForm("token", "refresh_token", ClientId, new Uri("https://auth.example.com/"), key));

        Assert.Equal("token", form["token"]);
        Assert.Equal("refresh_token", form["token_type_hint"]);
        Assert.Equal(ClientId, form["client_id"]);
        Assert.Equal("urn:ietf:params:oauth:client-assertion-type:jwt-bearer", form["client_assertion_type"]);
        Assert.Equal("https://auth.example.com", GetClaim(form["client_assertion"], "aud"));
        Assert.Equal(s_now.ToUnixTimeSeconds() - clockSkewSeconds, long.Parse(GetClaim(form["client_assertion"], "iat"), System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(s_now.ToUnixTimeSeconds() + 60, long.Parse(GetClaim(form["client_assertion"], "exp"), System.Globalization.CultureInfo.InvariantCulture));
    }

    [Theory]
    [InlineData(true, "http://localhost?scope=atproto")]
    [InlineData(false, ClientId)]
    public void BuildRevocationFormOmitsTheClientAssertionForPublicClients(bool withKey, string clientId)
    {
        using AtProtoAgent agent = CreateAgent();

        Dictionary<string, string> form = new(agent.BuildRevocationForm("token", "access_token", clientId, new Uri("https://auth.example.com/"), withKey ? CreateKey() : null));

        Assert.Equal(["token", "token_type_hint", "client_id"], form.Keys);
    }

    private static OAuthClientSigningKey CreateKey(string? keyId = null)
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        return OAuthClientSigningKey.FromPem(ecdsa.ExportPkcs8PrivateKeyPem(), keyId);
    }

    private static void AddAdditionalKeys(OAuthOptions options, bool withKey, bool withPath)
    {
        if (withKey)
        {
            options.AdditionalClientSigningKeys.Add(CreateKey());
        }

        if (withPath)
        {
            options.AdditionalClientSigningKeyPaths.Add("previous-key.pem");
        }
    }

    private static string GetHeader(string assertion, string name)
    {
        using JsonDocument header = JsonDocument.Parse(Base64UrlDecode(assertion.Split('.')[0]));

        return header.RootElement.GetProperty(name).GetString()!;
    }

    private static OAuthClient CreateOAuthClient(OAuthOptions options, TimeProvider timeProvider) =>
        new(httpClientConfigurator: httpClient => httpClient,
            innerHandlerFactory: () => new HttpClientHandler(),
            loggerFactory: null,
            options: options,
            timeProvider: timeProvider);

    private static AtProtoAgent CreateAgent(OAuthOptions? oAuthOptions = null) =>
        new(new Uri("https://example.com"),
            new AtProtoAgentOptions(NullLoggerFactory.Instance)
            {
                TimeProvider = new FakeTimeProvider(s_now),
                OAuthOptions = oAuthOptions
            });

    private static string GetClaim(string assertion, string claim)
    {
        using JsonDocument payload = JsonDocument.Parse(Base64UrlDecode(assertion.Split('.')[1]));
        JsonElement value = payload.RootElement.GetProperty(claim);

        return value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();
    }

    private static string Base64UrlEncode(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        string base64 = value.Replace('-', '+').Replace('_', '/');

        return Convert.FromBase64String(base64.PadRight(base64.Length + ((4 - (base64.Length % 4)) % 4), '='));
    }
}
