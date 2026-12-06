// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Creates and verifies the commit-MAC profile used by space synchronization endpoints.</summary>
internal static class SpaceCommitResponseMac
{
    private const string Profile = "atproto-space-commit";

    /// <summary>Builds a request for a fresh commit MAC bound to an ephemeral key share.</summary>
    internal static string Request(Did keyShare) =>
        $"mac=(\"{Profile}\";sf);keyid=\"{keyShare}\";tag=\"{Profile}\"";

    /// <summary>Authenticates a response commit and binds every signed field to the requested repository and space.</summary>
    internal static void Verify(
        HttpResponseHeaders headers,
        Did keyShare,
        ReadOnlySpan<byte> secret,
        SpaceAtUri space,
        Did repo,
        SpaceCommit commit)
    {
        if (commit is null || commit.Repo is null || commit.Space is null || commit.Rev is null || commit.Data is null ||
            commit.Ver != 1 || commit.Repo != repo || commit.Space != space || commit.Data.ToBytes().Length != 32)
        {
            throw new SpaceRepoVerificationException("The response commit does not identify the requested repository and space.");
        }

        Dictionary<string, SpaceStructuredFields.Field> inputs = SpaceMacHeaders.Parse(headers, "Signature-Input");
        Dictionary<string, SpaceStructuredFields.Field> signatures = SpaceMacHeaders.Parse(headers, "Signature");
        KeyValuePair<string, SpaceStructuredFields.Field>[] tagged = [.. inputs.Where(pair =>
            pair.Value.Items is not null &&
            pair.Value.Parameters.TryGetValue("tag", out SpaceStructuredFields.Bare? tag) &&
            tag is { IsString: true, Text: Profile })];

        if (tagged.Length != 1)
        {
            throw new SpaceMacException("The response must have exactly one commit-MAC signature.");
        }

        (string label, SpaceStructuredFields.Field input) = tagged[0];
        List<SpaceStructuredFields.Field> components = input.Items!;
        if (components.Count != 1 ||
            components[0].Value is not { IsString: true, Text: Profile } ||
            components[0].Parameters.Count != 1 ||
            !components[0].Parameters.TryGetValue("sf", out SpaceStructuredFields.Bare? structured) ||
            structured.Canonical != "?1" ||
            input.Parameters.ContainsKey("keyid") && !IsString(input.Parameters, "keyid", keyShare.Value) ||
            !IsString(input.Parameters, "tag", Profile) ||
            input.Parameters.TryGetValue("alg", out SpaceStructuredFields.Bare? algorithm) &&
                (!algorithm.IsString || algorithm.Text != "hmac-sha256") ||
            !signatures.TryGetValue(label, out SpaceStructuredFields.Field? signature) ||
            signature.Items is not null ||
            signature.Parameters.Count != 0 ||
            signature.Value?.Bytes is not byte[] mac)
        {
            throw new SpaceMacException("The response commit MAC has invalid covered components, parameters or signature bytes.");
        }

        Dictionary<string, SpaceStructuredFields.Field> metadata = SpaceMacHeaders.Parse(headers, "Atproto-Space-Commit");
        if (!IsInteger(metadata, "ver", commit.Ver) ||
            !IsString(metadata, "repo", repo.Value) ||
            !IsString(metadata, "space", space.ToString()) ||
            !IsString(metadata, "rev", commit.Rev.Value) ||
            !IsBytes(metadata, "data", commit.Data.ToBytes()))
        {
            throw new SpaceMacException("The response commit does not match its authenticated metadata.");
        }

        string signatureBase =
            $"\"{Profile}\";sf: {SpaceStructuredFields.Serialize(metadata)}\n\"@signature-params\": {input.SerializeMember()}";
        byte[] expected = HMACSHA256.HashData(secret, Encoding.ASCII.GetBytes(signatureBase));
        if (!CryptographicOperations.FixedTimeEquals(expected, mac))
        {
            throw new SpaceMacException("The response commit MAC is invalid.");
        }
    }

    /// <summary>Checks a required string-valued structured field without coercion.</summary>
    private static bool IsString(Dictionary<string, SpaceStructuredFields.Bare> fields, string name, string expected) =>
        fields.TryGetValue(name, out SpaceStructuredFields.Bare? value) &&
        value.IsString &&
        value.Text == expected;

    /// <summary>Checks a required string-valued structured field without coercion.</summary>
    private static bool IsString(Dictionary<string, SpaceStructuredFields.Field> fields, string name, string expected) =>
        fields.TryGetValue(name, out SpaceStructuredFields.Field? field) &&
        field.Items is null &&
        field.Value is { IsString: true } value &&
        value.Text == expected;

    /// <summary>Checks a required integer-valued structured field without coercion.</summary>
    private static bool IsInteger(Dictionary<string, SpaceStructuredFields.Field> fields, string name, int expected) =>
        fields.TryGetValue(name, out SpaceStructuredFields.Field? field) &&
        field.Items is null &&
        field.Value is { Bytes: null, IsString: false } value &&
        value.Canonical == expected.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Checks a required byte-sequence structured field against the expected data.</summary>
    private static bool IsBytes(Dictionary<string, SpaceStructuredFields.Field> fields, string name, ReadOnlySpan<byte> expected) =>
        fields.TryGetValue(name, out SpaceStructuredFields.Field? field) &&
        field.Items is null &&
        field.Value?.Bytes is byte[] bytes &&
        CryptographicOperations.FixedTimeEquals(bytes, expected);

}

/// <summary>Holds the ephemeral key share and secret for one authenticated commit request.</summary>
internal sealed class SpaceCommitMacContext : IDisposable
{
    private readonly SpaceAtUri _space;
    private readonly Did _repo;
    private readonly SpaceCredential? _credential;
    private byte[]? _secret;

    private SpaceCommitMacContext(SpaceAtUri space, Did repo, SpaceCredential? credential, Did keyShare, byte[] secret)
    {
        _space = space;
        _repo = repo;
        _credential = credential;
        KeyShare = keyShare;
        _secret = secret;
    }

    /// <summary>Gets the public key share included in the MAC request.</summary>
    internal Did KeyShare { get; }

    /// <summary>Gets the request-scoped secret while this context is active.</summary>
    internal ReadOnlyMemory<byte> Secret => _secret ?? throw new ObjectDisposedException(nameof(SpaceCommitMacContext));

    /// <summary>Resolves the repository's KEM key and creates one fresh, request-scoped HPKE secret.</summary>
    internal static async Task<SpaceCommitMacContext> CreateAsync(
        SpaceAtUri space,
        Did repo,
        SpaceCredential? credential,
        HttpClient httpClient,
        Uri? plcDirectory,
        CancellationToken cancellationToken)
    {
        DidDocument? document = await IdentityResolution.ResolveDidDocumentAsync(
            did: repo,
            plcDirectory: plcDirectory,
            httpClient: httpClient,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        using ECDiffieHellman recipient = SpaceCrypto.CreateKemKey(document, repo);
        using ECDiffieHellman ephemeral = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Did keyShare = SpaceCrypto.ToDidKey(ephemeral.ExportParameters(false));
        byte[] secret = SpaceCrypto.Export(
            sender: ephemeral,
            recipient: recipient,
            info: "atproto-mac"u8,
            exporterContext: [],
            length: 32);
        return new SpaceCommitMacContext(space, repo, credential, keyShare, secret);
    }

    /// <summary>Configures credential proof and a fresh commit-MAC request on an outgoing HTTP request.</summary>
    internal void ConfigureRequest(HttpRequestMessage request)
    {
        _credential?.SignRequest(request, _space, _repo);
        request.Headers.Add("Accept-Signature", SpaceCommitResponseMac.Request(KeyShare));
    }

    /// <summary>Verifies the returned commit while the request-scoped secret is still owned.</summary>
    internal void Verify(HttpResponseHeaders headers, SpaceCommit commit)
    {
        ObjectDisposedException.ThrowIf(_secret is null, this);
        SpaceCommitResponseMac.Verify(headers, KeyShare, _secret, _space, _repo, commit);
    }

    /// <summary>Erases the request-scoped HPKE secret.</summary>
    public void Dispose()
    {
        if (_secret is not null)
        {
            CryptographicOperations.ZeroMemory(_secret);
            _secret = null;
        }
    }
}
