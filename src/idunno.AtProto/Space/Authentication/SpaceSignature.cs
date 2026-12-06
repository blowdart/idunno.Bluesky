// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

using idunno.AtProto.Repo;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Verifies the HTTP message signature on a space-credential request.</summary>
public static class SpaceSignature
{
    private const string SignatureTag = "atproto-space-credential";

    /// <summary>Verifies that a request's credential and audience were signed by the specified P-256 key.</summary>
    /// <param name="headers">The request headers containing the authorization, audience and signature.</param>
    /// <param name="keyId">The expected P-256 <c>did:key</c> from the verified credential's confirmation claim.</param>
    /// <exception cref="ArgumentNullException"><paramref name="headers"/> or <paramref name="keyId"/> is <see langword="null"/>.</exception>
    /// <exception cref="SpaceSignatureException">The headers, key or signature are invalid.</exception>
    /// <remarks>
    /// <para>This verifies only the HTTP signature. The caller must independently verify the credential, its key
    /// binding, lifetime and audience. The signature does not cover the request method, URL or body and may be replayed.</para>
    /// </remarks>
    public static void Verify(HttpRequestHeaders headers, Did keyId)
    {
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(keyId);
        string authorization = RequiredValue(headers, "Authorization");
        string audience = RequiredValue(headers, "Atproto-Space-Audience");
        Dictionary<string, SpaceStructuredFields.Field> inputs = Parse(headers, "Signature-Input");
        Dictionary<string, SpaceStructuredFields.Field> signatures = Parse(headers, "Signature");
        KeyValuePair<string, SpaceStructuredFields.Field>[] tagged = [.. inputs.Where(pair =>
            pair.Value.Items is not null &&
            pair.Value.Parameters.TryGetValue("tag", out SpaceStructuredFields.Bare? tag) &&
            tag is { IsString: true, Text: SignatureTag })];

        if (tagged.Length != 1)
        {
            throw new SpaceSignatureException("The request must have exactly one space-credential signature.");
        }

        (string label, SpaceStructuredFields.Field input) = tagged[0];
        List<SpaceStructuredFields.Field> components = input.Items!;
        if (components.Count != 2 ||
            components[0].Value is not { IsString: true, Text: "authorization" } || components[0].Parameters.Count != 0 ||
            components[1].Value is not { IsString: true, Text: "atproto-space-audience" } || components[1].Parameters.Count != 0 ||
            input.Parameters.TryGetValue("keyid", out SpaceStructuredFields.Bare? keyParameter) && (!keyParameter.IsString || keyParameter.Text != keyId.Value) ||
            input.Parameters.TryGetValue("alg", out SpaceStructuredFields.Bare? algorithm) && (!algorithm.IsString || algorithm.Text != "ecdsa-p256-sha256") ||
            !signatures.TryGetValue(label, out SpaceStructuredFields.Field? signature) ||
            signature.Items is not null || signature.Parameters.Count != 0 || signature.Value?.Bytes is not byte[] bytes)
        {
            throw new SpaceSignatureException("The request has invalid covered components, parameters or signature bytes.");
        }

        if (!keyId.Value.StartsWith("did:key:z", StringComparison.Ordinal))
        {
            throw new SpaceSignatureException("The signature key must be a P-256 did:key.");
        }

        string signatureBase = $"\"authorization\": {authorization}\n\"atproto-space-audience\": {audience}\n" +
            $"\"@signature-params\": {input.SerializeMember()}";
        try
        {
            SigningKey key = SigningKeyVerifier.ParseKey(keyId.Value["did:key:".Length..]);
            if (key.JwtAlgorithm != "ES256")
            {
                throw new SpaceSignatureException("The signature key must use P-256.");
            }

            key.Verify(Encoding.UTF8.GetBytes(signatureBase), bytes, "space credential");
        }
        catch (Exception exception) when (exception is InvalidDataException or CryptographicException)
        {
            throw new SpaceSignatureException("The space-credential signature could not be verified.", exception);
        }
    }

    /// <summary>Reads one required non-empty request header without combining ambiguous values.</summary>
    private static string RequiredValue(HttpRequestHeaders headers, string name)
    {
        if (!headers.TryGetValues(name, out IEnumerable<string>? values))
        {
            throw new SpaceSignatureException($"The request is missing its {name} header.");
        }

        string[] entries = [.. values];
        if (entries.Length != 1 || string.IsNullOrWhiteSpace(entries[0]))
        {
            throw new SpaceSignatureException($"The request has an invalid {name} header.");
        }

        return entries[0].Trim();
    }

    /// <summary>Reads a structured signature dictionary and maps parse failures to the signature error.</summary>
    private static Dictionary<string, SpaceStructuredFields.Field> Parse(HttpRequestHeaders headers, string name)
    {
        if (!headers.TryGetValues(name, out IEnumerable<string>? values))
        {
            throw new SpaceSignatureException($"The request is missing its {name} header.");
        }

        try
        {
            return SpaceStructuredFields.Parse(string.Join(", ", values));
        }
        catch (InvalidDataException exception)
        {
            throw new SpaceSignatureException($"The request has a malformed {name} header.", exception);
        }
    }
}
