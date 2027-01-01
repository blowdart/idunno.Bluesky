// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;
using System.Text.Json;

using idunno.AtProto.Repo;
using idunno.AtProto.Space;
using idunno.DidPlcDirectory;

namespace idunno.AtProto.Test;

public class DidDocumentIdsTests
{
    private const string Did = "did:plc:ovvdbqad5ma7xcdwsfx4xsrv";
    private const string RepositoryKey = "zQ3shZ2CsY6mueGArXhDJWv6pcWMA5q68xVruo8p3qC4iXFau";

    [Theory]
    [InlineData("#atproto", true)]
    [InlineData(Did + "#atproto", true)]
    [InlineData("#atproto_pds", false)]
    [InlineData(Did + "#atproto_pds", false)]
    [InlineData("#atprot", false)]
    [InlineData("atproto", false)]
    [InlineData("did:plc:other#atproto", false)]
    [InlineData(Did + "atproto", false)]
    [InlineData(Did + "x#atproto", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void MatchesRelativeOrSameDidAbsoluteIdentifiers(string? id, bool expected) =>
        Assert.Equal(expected, DidDocumentIds.Matches(id, new Did(Did), "atproto"));

    [Theory]
    [InlineData(new[] { "#atproto_pds" }, "#atproto_pds")]
    [InlineData(new[] { "#other", Did + "#atproto_pds" }, Did + "#atproto_pds")]
    [InlineData(new[] { "#atproto_pds", null }, "#atproto_pds")]
    [InlineData(new[] { "#atproto_pds", Did + "#atproto_pds" }, null)]
    [InlineData(new[] { "#atproto_pds", "#atproto_pds" }, null)]
    [InlineData(new[] { "#other" }, null)]
    public void FindSingleReturnsOnlyAnUnambiguousMatch(string[] ids, string? expected) =>
        Assert.Equal(expected, DidDocumentIds.FindSingle(ids, id => id, new Did(Did), "atproto_pds"));

    [Theory]
    [InlineData("#atproto")]
    [InlineData(Did + "#atproto")]
    public void SigningKeyIsFoundByRelativeOrAbsoluteIdentifier(string id)
    {
        DidDocument document = CreateDocument((id, "Multikey", RepositoryKey));

        SigningKey key = SigningKeyVerifier.GetKey(document, new Did(Did), SigningKeyVerifier.RepositorySigningKeyFragment);

        Assert.Equal("ES256K", key.JwtAlgorithm);
    }

    [Fact]
    public void SigningKeyPublishedInBothFormsIsAmbiguous()
    {
        DidDocument document = CreateDocument(
            ("#atproto", "Multikey", RepositoryKey),
            (Did + "#atproto", "Multikey", RepositoryKey));

        Assert.Throws<InvalidDataException>(() =>
            SigningKeyVerifier.GetKey(document, new Did(Did), SigningKeyVerifier.RepositorySigningKeyFragment));
    }

    [Theory]
    [InlineData("#atproto_kem")]
    [InlineData(Did + "#atproto_kem")]
    public void KemKeyIsFoundByRelativeOrAbsoluteIdentifier(string id)
    {
        using ECDiffieHellman source = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        string kemKey = SpaceCrypto.ToDidKey(source.ExportParameters(false)).Value["did:key:".Length..];
        DidDocument document = CreateDocument(
            ("#atproto", "Multikey", RepositoryKey),
            (id, "Multikey", kemKey));

        using ECDiffieHellman key = SpaceCrypto.CreateKemKey(document, new Did(Did));

        Assert.Equal(source.ExportParameters(false).Q.X, key.ExportParameters(false).Q.X);
    }

    [Theory]
    [InlineData("https://plc.example")]
    [InlineData("https://localhost:2443")]
    [InlineData("http://localhost:2582")]
    [InlineData("http://127.0.0.1:2582")]
    [InlineData("http://[::1]:2582")]
    public void PlcDirectoryAcceptsHttpsOrLoopbackHttp(string uri)
    {
        DirectoryAgentOptions options = new()
        {
            PlcDirectoryUri = new Uri(uri)
        };

        Assert.Equal(new Uri(uri), options.PlcDirectoryUri);
    }

    [Theory]
    [InlineData("http://plc.example")]
    [InlineData("http://192.168.1.1:2582")]
    [InlineData("ftp://localhost")]
    public void PlcDirectoryRejectsOtherUris(string uri)
    {
        DirectoryAgentOptions options = new();

        Assert.Throws<ArgumentException>(() => options.PlcDirectoryUri = new Uri(uri));
    }

    private static DidDocument CreateDocument(params (string Id, string Type, string Key)[] methods)
    {
        string verificationMethods = string.Join(
            ",",
            methods.Select(method =>
                $$"""{"id":"{{method.Id}}","type":"{{method.Type}}","controller":"{{Did}}","publicKeyMultibase":"{{method.Key}}"}"""));

        return JsonSerializer.Deserialize<DidDocument>(
            $$"""{"id":"{{Did}}","verificationMethod":[{{verificationMethods}}]}""",
            AtProtoJsonSerializerOptions.Default)!;
    }
}
