// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using idunno.AtProto.Repo;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Validates space tokens independently of ordinary service authentication tokens.</summary>
internal static class SpaceToken
{
    /// <summary>Reads an untrusted issuer solely to select the DID whose key must subsequently verify the token.</summary>
    internal static Did ReadIssuer(string token)
    {
        try
        {
            if (token.Length is 0 or > 8192)
            {
                throw new SpaceTokenException("The space token is empty or exceeds the supported size.");
            }

            string[] parts = token.Split('.');
            if (parts.Length != 3)
            {
                throw new SpaceTokenException("The space token must be a compact signed JWT.");
            }

            using JsonDocument document = JsonDocument.Parse(
                ServiceAuthentication.DecodeSegment(parts[1]),
                new JsonDocumentOptions { MaxDepth = 16 });
            ServiceAuthentication.ValidateObject(document.RootElement);
            if (!Did.TryParse(ReadString(document.RootElement, "iss", "BadJwtIss"), out Did? issuer))
            {
                throw new SpaceTokenException("The space token issuer is not a DID.", "BadJwtIss");
            }

            return issuer;
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or ArgumentException or FormatException)
        {
            throw new SpaceTokenException("The space token issuer could not be read.", exception);
        }
    }

    /// <summary>Verifies a delegation or credential token against the expected issuer and space.</summary>
    internal static async Task<(DateTimeOffset IssuedAt, DateTimeOffset ExpiresAt, string TokenId)> Verify(
        string token,
        SpaceAtUri space,
        Did issuer,
        Did? credentialKey,
        HttpClient httpClient,
        TimeProvider clock,
        Uri? plcDirectory,
        CancellationToken cancellationToken)
    {
        try
        {
            if (token.Length is 0 or > 8192)
            {
                throw new SpaceTokenException("The space token is empty or exceeds the supported size.");
            }

            string[] parts = token.Split('.');
            if (parts.Length != 3)
            {
                throw new SpaceTokenException("The space token must be a compact signed JWT.");
            }

            using JsonDocument headerDocument = JsonDocument.Parse(ServiceAuthentication.DecodeSegment(parts[0]), new JsonDocumentOptions { MaxDepth = 16 });
            using JsonDocument payloadDocument = JsonDocument.Parse(ServiceAuthentication.DecodeSegment(parts[1]), new JsonDocumentOptions { MaxDepth = 16 });
            JsonElement header = headerDocument.RootElement;
            JsonElement payload = payloadDocument.RootElement;
            ServiceAuthentication.ValidateObject(header);
            ServiceAuthentication.ValidateObject(payload);
            string type = credentialKey is null ? "atproto-space-delegation+jwt" : "atproto-space-credential+jwt";
            if (ReadString(header, "typ", "BadJwtType") != type)
            {
                throw new SpaceTokenException("The space token has the wrong type.", "BadJwtType");
            }

            string algorithm = ReadString(header, "alg", "BadJwt");
            if (ReadString(header, "kid", "BadJwt") != "#atproto" ||
                algorithm is not ("ES256" or "ES256K") ||
                header.TryGetProperty("jku", out _) || header.TryGetProperty("x5u", out _) ||
                header.TryGetProperty("jwk", out _) || header.TryGetProperty("crit", out _) || header.TryGetProperty("b64", out _) ||
                payload.TryGetProperty("lxm", out _))
            {
                throw new SpaceTokenException("The space token contains an unsupported header or claim.");
            }

            if (ReadString(payload, "iss", "BadJwtIss") != issuer.Value)
            {
                throw new SpaceTokenException("The space token issuer does not match the request.", "BadJwtIss");
            }

            if (ReadString(payload, "sub", "BadJwtSub") != space.ToString())
            {
                throw new SpaceTokenException("The space token subject does not match the request.", "BadJwtSub");
            }

            if (credentialKey is null)
            {
                if (ReadString(payload, "aud", "BadJwtAudience") != $"{space.SpaceDid}#atproto_pds")
                {
                    throw new SpaceTokenException("The delegation token has an invalid audience.", "BadJwtAudience");
                }

                if (payload.TryGetProperty("cnf", out _))
                {
                    throw new SpaceTokenException("The delegation token has an unexpected confirmation claim.", "BadJwtCnf");
                }
            }
            else
            {
                if (payload.TryGetProperty("aud", out _))
                {
                    throw new SpaceTokenException("The credential has an unexpected audience.", "BadJwtAudience");
                }

                if (!payload.TryGetProperty("cnf", out JsonElement confirmation) ||
                    confirmation.ValueKind != JsonValueKind.Object ||
                    ReadString(confirmation, "kid", "BadJwtCnf") != credentialKey.Value)
                {
                    throw new SpaceTokenException("The credential is not bound to the requested key.", "BadJwtCnf");
                }
            }

            DateTimeOffset issued = ServiceAuthentication.ReadTimestamp(payload, "iat");
            DateTimeOffset expires = ServiceAuthentication.ReadTimestamp(payload, "exp");
            string tokenId = ServiceAuthentication.ReadString(payload, "jti");
            if (string.IsNullOrWhiteSpace(tokenId) || tokenId.Length > 256)
            {
                throw new SpaceTokenException("The space token identifier is missing or too long.");
            }

            DateTimeOffset? notBefore = payload.TryGetProperty("nbf", out _) ? ServiceAuthentication.ReadTimestamp(payload, "nbf") : null;
            ValidateLifetime(issued: issued, expires: expires, notBefore: notBefore, delegation: credentialKey is null, clock: clock);
            DidDocument? document = await IdentityResolution.ResolveDidDocumentAsync(
                did: issuer,
                plcDirectory: plcDirectory,
                httpClient: httpClient,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            try
            {
                SigningKey key = SigningKeyVerifier.GetKey(document, issuer, SigningKeyVerifier.RepositorySigningKeyFragment);
                if (key.JwtAlgorithm != algorithm)
                {
                    throw new InvalidDataException("The space token algorithm does not match the issuer's signing key.");
                }

                key.Verify(Encoding.ASCII.GetBytes($"{parts[0]}.{parts[1]}"), ServiceAuthentication.DecodeSegment(parts[2]), "space token");
            }
            catch (Exception exception) when (exception is InvalidDataException or ArgumentException or FormatException or CryptographicException)
            {
                throw new SpaceTokenException("The space token signature could not be verified.", "BadJwtSignature", exception);
            }

            ValidateLifetime(issued: issued, expires: expires, notBefore: notBefore, delegation: credentialKey is null, clock: clock);
            return (issued, expires, tokenId);
        }
        catch (Exception exception) when (exception is InvalidDataException or JsonException or ArgumentException or FormatException)
        {
            throw new SpaceTokenException("The space token could not be verified.", exception);
        }
    }

    /// <summary>Reads a required claim and assigns its protocol-specific failure code.</summary>
    private static string ReadString(JsonElement value, string name, string code)
    {
        try
        {
            return ServiceAuthentication.ReadString(value, name);
        }
        catch (InvalidDataException exception)
        {
            throw new SpaceTokenException($"The space token requires a valid '{name}' claim.", code, exception);
        }
    }

    /// <summary>Rejects expired credentials, premature use and protocol-exceeding lifetimes.</summary>
    private static void ValidateLifetime(
        DateTimeOffset issued,
        DateTimeOffset expires,
        DateTimeOffset? notBefore,
        bool delegation,
        TimeProvider clock)
    {
        DateTimeOffset now = clock.GetUtcNow();
        if (now >= expires)
        {
            throw new SpaceTokenException("The space token has expired.", "JwtExpired");
        }

        if (expires <= issued || expires - issued > TimeSpan.FromMinutes(delegation ? 1 : 60) ||
            issued - now > TimeSpan.FromSeconds(5) ||
            notBefore is { } earliest && (earliest >= expires || earliest - now > TimeSpan.FromSeconds(5)))
        {
            throw new SpaceTokenException("The space token lifetime is invalid.");
        }
    }
}
