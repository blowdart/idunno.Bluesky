// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.ComponentModel.DataAnnotations;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Repo;
using idunno.AtProto.Space;

using Microsoft.Extensions.Time.Testing;

namespace idunno.AtProto.Test;

public class SpaceAuthenticationTests
{
    [Theory]
    [InlineData("""{"$type":"org.example.space.count","count":1}""")]
    [InlineData("""{"count":1,"$type":"org.example.space.count"}""")]
    public void SchemaUsesCallerMetadataForPolymorphicRecordValues(string json)
    {
        SpaceRecordSchema<SpaceSchemaTestRecord> schema = new(
            collection: new Nsid("org.example.space.count"),
            typeInfo: SpaceSchemaTestContext.Default.SpaceSchemaTestRecord,
            validate: _ => []);
        using JsonDocument document = JsonDocument.Parse(json);

        SpaceRecordValidation result = schema.Classify(document.RootElement);

        Assert.Equal(SpaceRecordValidity.Valid, result.Validity);
        Assert.Equal(1, Assert.IsType<SpaceSchemaTestRecord>(result.Value).Count);
        Assert.Empty(result.Errors);
    }

    [Theory]
    [InlineData("""{"$type":"org.example.space.count","count":"invalid"}""")]
    [InlineData("""{"$type":"org.example.space.count"}""")]
    public void SchemaDeserializationFailuresAreInvalidRatherThanValidEmptyValues(string json)
    {
        SpaceRecordSchema<SpaceSchemaTestRecord> schema = new(
            collection: new Nsid("org.example.space.count"),
            typeInfo: SpaceSchemaTestContext.Default.SpaceSchemaTestRecord,
            validate: _ => []);
        using JsonDocument document = JsonDocument.Parse(json);

        SpaceRecordValidation result = schema.Classify(document.RootElement);

        Assert.Equal(SpaceRecordValidity.Invalid, result.Validity);
        Assert.Null(result.Value);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void ExportMatchesTheOfficialAtProtoMacVector()
    {
        using ECDiffieHellman sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = Convert.FromHexString("2f18b059576a0ec5a17121c0fe7ec8f00ea86f7b046fa3889ac8f21f89dbd484"),
            Q = DecodePoint("04d804370b7e24b94749eb1dc8df6d4d4a5d75f9effad01739ebcad5c54a40d57aaa8b4190fc124dbde2e4f1e1d1b012a3bc4038157dc29b55533a932306d8d38d")
        });
        using ECDiffieHellman recipient = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = Convert.FromHexString("62c3868357a464f8461d03aa0182c7cebcde841036aea7230ddc7339f1088346"),
            Q = DecodePoint("046c6bb9e1976402c692fef72552f4aaeedd83a5e5079de3d7ae732da0f397b15921fb9c52c9866affc8e29c0271a35937023a9245982ec18bab1eb157cf16fc33")
        });
        byte[] secret = SpaceCrypto.Export(
            sender: sender,
            recipient: recipient,
            info: "atproto-mac"u8,
            exporterContext: [],
            length: 32);

        // The recipient-side vector is in @atproto/space's kem.test.ts.
        Assert.Equal(Convert.FromHexString("2060e0558d1b34c10086bc137f849bb79ba59fcdc30544418e35c9cd301f0d0d"), secret);
    }

    [Theory]
    [InlineData("""{"$type":"org.example.space.plan","text":"plan"}""", SpaceRecordValidity.Valid)]
    [InlineData("""{"$type":"org.example.space.plan","text":""}""", SpaceRecordValidity.Invalid)]
    [InlineData("""{"$type":"org.example.other","text":"plan"}""", SpaceRecordValidity.Invalid)]
    [InlineData("""{"text":"plan"}""", SpaceRecordValidity.Invalid)]
    public void SchemasRequireDiscriminatorsAndExplicitValidation(string json, SpaceRecordValidity expected)
    {
        SpaceRecordSchema<AtProtoRecord> schema = new(
            collection: new Nsid("org.example.space.plan"),
            typeInfo: SpaceSchemaTestContext.Default.AtProtoRecord,
            validate: record => record.ExtensionData?["text"].GetString() is { Length: > 0 } ? [] :
                [new ValidationResult("Text is required.", ["text"])]);
        using JsonDocument document = JsonDocument.Parse(json);
        SpaceSchema registry = new(schema);
        SpaceRecordValidation classified = registry.Classify(schema.Collection, document.RootElement);

        Assert.Equal(expected, classified.Validity);
        Assert.Equal(SpaceRecordValidity.UnknownCollection, registry.Classify(new Nsid("org.example.unknown"), document.RootElement).Validity);
        if (expected == SpaceRecordValidity.Valid)
        {
            Assert.Empty(classified.Errors);
            Assert.Equal("plan", schema.Deserialize(document.RootElement).ExtensionData!["text"].GetString());
        }
        else
        {
            Assert.Null(classified.Value);
            Assert.NotEmpty(classified.Errors);
            Assert.Throws<ValidationException>(() => schema.Deserialize(document.RootElement));
        }
    }

    private static readonly SpaceAtUri s_space = new("at:space/did:plc:owner/app.bsky.bookmark/test");

    [Theory]
    [InlineData("", "8cf837d5bf1994f0fac3ee1faa671d07e9a38b7f6153bdbb8a66b90159ef7d13")]
    [InlineData("00", "3c7708f8ae1f510f4439fa514deb1c7ece7a29085a2e8270a84b6ad6481cc0b4")]
    [InlineData("54657374436f6e74657874", "f53fb127f67dabf35b14fae14b53e6ce5c49e572f95eb4ef7a3b3cb9cd85f12b")]
    public void ExportMatchesRfc9180P256ExportOnlyVectors(string exporterContext, string expected)
    {
        using ECDiffieHellman sender = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            D = Convert.FromHexString("2f18b059576a0ec5a17121c0fe7ec8f00ea86f7b046fa3889ac8f21f89dbd484"),
            Q = DecodePoint("04d804370b7e24b94749eb1dc8df6d4d4a5d75f9effad01739ebcad5c54a40d57aaa8b4190fc124dbde2e4f1e1d1b012a3bc4038157dc29b55533a932306d8d38d")
        });
        using ECDiffieHellman recipient = ECDiffieHellman.Create(new ECParameters
        {
            Curve = ECCurve.NamedCurves.nistP256,
            Q = DecodePoint("046c6bb9e1976402c692fef72552f4aaeedd83a5e5079de3d7ae732da0f397b15921fb9c52c9866affc8e29c0271a35937023a9245982ec18bab1eb157cf16fc33")
        });
        byte[] secret = SpaceCrypto.Export(
            sender: sender,
            recipient: recipient,
            info: Convert.FromHexString("4f6465206f6e2061204772656369616e2055726e"),
            exporterContext: Convert.FromHexString(exporterContext),
            length: 32);

        Assert.Equal(Convert.FromHexString(expected), secret);
    }

    [Theory]
    [InlineData("sig=( \"authorization\"   \"atproto-space-audience\" );tag=\"atproto-space-credential\"", "sig=(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\"")]
    [InlineData("rev=00042, data=:AAE=:, flag=?1", "rev=42, data=:AAE=:, flag")]
    [InlineData("other=(token;active=?1);value=-00.010;date=@00012", "other=(token;active);value=-0.01;date=@12")]
    [InlineData("other=%\"%e2%82%ac%22\";value=\"a\\\\b\"", "other=%\"%e2%82%ac%22\";value=\"a\\\\b\"")]
    public void StructuredFieldsNormalizeForSignatureVerification(string input, string expected)
    {
        Assert.Equal(expected, SpaceStructuredFields.Serialize(SpaceStructuredFields.Parse(input)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("sig=:AA=:,")]
    [InlineData("sig=:AA=:, sig=:BB=:")]
    [InlineData("sig=(\"header\");tag=\"a\";tag=\"b\"")]
    [InlineData("sig=(\"header\";sf=\"bad\") garbage")]
    [InlineData("sig=(\"header\"")]
    [InlineData("sig=\"invalid\\q\"")]
    [InlineData("sig=:A A=:")]
    [InlineData("sig=?2")]
    [InlineData("sig=1.1234")]
    [InlineData("sig=1234567890123456")]
    [InlineData("sig=%\"%ff\"")]
    public void MalformedStructuredFieldsAreRejected(string input)
    {
        Assert.Throws<InvalidDataException>(() => SpaceStructuredFields.Parse(input));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("keyless")]
    [InlineData("extra-parameters")]
    [InlineData("metadata-parameter")]
    [InlineData("wrong-key")]
    [InlineData("wrong-algorithm")]
    [InlineData("wrong-component")]
    [InlineData("extra-component")]
    [InlineData("missing-sf")]
    [InlineData("false-sf")]
    [InlineData("duplicate-tag")]
    [InlineData("token-tag")]
    [InlineData("token-component")]
    [InlineData("token-uri")]
    [InlineData("token-key")]
    [InlineData("altered-uri")]
    [InlineData("altered-cid")]
    [InlineData("duplicate-metadata")]
    [InlineData("signature-parameter")]
    public void MacVerificationEnforcesTheRecordProfileInsteadOfOnlyCheckingTheHash(string mutation)
    {
        using ECDiffieHellman key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Did share = SpaceCrypto.ToDidKey(key.ExportParameters(false));
        SpaceAtUri uri = new(
            spaceDid: s_space.SpaceDid,
            spaceType: s_space.SpaceType,
            spaceKey: s_space.SpaceKey,
            authorDid: new Did("did:plc:writer"),
            collection: new Nsid("app.bsky.bookmark"),
            recordKey: new RecordKey("record"));
        Cid cid = Cid.FromDagCbor([0xa0]);
        byte[] secret = new byte[32];
        string metadata = $"uri=\"{uri}\", cid=\"{cid}\"";
        string parameters = $"(\"atproto-space-record\";sf);keyid=\"{share}\";tag=\"atproto-space-record\";alg=\"hmac-sha256\"";
        switch (mutation)
        {
            case "keyless": parameters = "(\"atproto-space-record\";sf);tag=\"atproto-space-record\""; break;
            case "extra-parameters": parameters += ";created=123;nonce=\"example\""; break;
            case "metadata-parameter": metadata = $"uri=\"{uri}\";example, cid=\"{cid}\""; break;
            case "wrong-key": parameters = parameters.Replace(share.Value, "did:key:wrong", StringComparison.Ordinal); break;
            case "wrong-algorithm": parameters = parameters.Replace("hmac-sha256", "hmac-sha512", StringComparison.Ordinal); break;
            case "wrong-component": parameters = parameters.Replace("(\"atproto-space-record\"", "(\"another\"", StringComparison.Ordinal); break;
            case "extra-component": parameters = parameters.Replace(";sf)", ";sf \"another\")", StringComparison.Ordinal); break;
            case "missing-sf": parameters = parameters.Replace(";sf", "", StringComparison.Ordinal); break;
            case "false-sf": parameters = parameters.Replace(";sf", ";sf=?0", StringComparison.Ordinal); break;
            case "token-tag": parameters = parameters.Replace("tag=\"atproto-space-record\"", "tag=atproto-space-record", StringComparison.Ordinal); break;
            case "token-component": parameters = parameters.Replace("(\"atproto-space-record\"", "(atproto-space-record", StringComparison.Ordinal); break;
            case "token-key": parameters = parameters.Replace($"keyid=\"{share}\"", $"keyid={share}", StringComparison.Ordinal); break;
            case "token-uri": metadata = $"uri={uri}, cid=\"{cid}\""; break;
            case "altered-uri": metadata = $"uri=\"{s_space}\", cid=\"{cid}\""; break;
            case "altered-cid": metadata = $"uri=\"{uri}\", cid=\"wrong\""; break;
            case "duplicate-metadata": metadata += $", cid=\"{cid}\""; break;
        }

        using HttpResponseMessage response = new();
        response.Headers.Add("Atproto-Space-Record", metadata);
        response.Headers.Add("Signature-Input", "changed=" + parameters +
            (mutation == "duplicate-tag" ? ", second=" + parameters : ""));
        byte[] signature = HMACSHA256.HashData(secret, Encoding.ASCII.GetBytes($"\"atproto-space-record\";sf: {metadata}\n\"@signature-params\": {parameters}"));
        response.Headers.Add("Signature", "changed=:" + Convert.ToBase64String(signature) + ":" +
            (mutation == "signature-parameter" ? ";unexpected" : ""));
        if (mutation is "valid" or "keyless" or "extra-parameters" or "metadata-parameter")
        {
            SpaceResponseMac.Verify(
                headers: response.Headers,
                keyShare: share,
                secret: secret,
                uri: uri,
                cid: cid);
        }
        else
        {
            SpaceMacException exception = Assert.Throws<SpaceMacException>(() => SpaceResponseMac.Verify(
                headers: response.Headers,
                keyShare: share,
                secret: secret,
                uri: uri,
                cid: cid));
            Assert.Equal("InvalidSpaceMac", exception.Code);
            if (mutation == "duplicate-metadata")
            {
                Assert.IsType<InvalidDataException>(exception.InnerException);
            }
        }
    }

    [Fact]
    public void LiveTamperedCommitIsRejectedWhenItsRevisionDiffersFromMetadata()
    {
        // Only the MAC was retained from the live response; identifiers, revisions, digest and key share are substitutes.
        const string fixture = """
            {
              "signature": "mac=:RYNXA62fIp9mcHFzUV1bg1PIs/z796YIkHflBGBclfg=:",
              "signedRevision": "3k4duaz5vfs2c",
              "response": {
                "commit": {
                  "ver": 1,
                  "repo": "did:plc:fixture",
                  "space": "at:space/did:plc:fixture/app.bsky.bookmark/fixture",
                  "rev": "3k4duaz5vfs2b",
                  "data": { "$bytes": "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" }
                }
              }
            }
            """;
        using JsonDocument document = JsonDocument.Parse(fixture);
        JsonElement root = document.RootElement;
        SpaceCommit commit = JsonSerializer.Deserialize<SpaceCommit>(
            root.GetProperty("response").GetProperty("commit"),
            AtProtoJsonSerializerOptions.Default) ?? throw new InvalidDataException("The captured commit could not be deserialized.");
        using ECDiffieHellman key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Did share = SpaceCrypto.ToDidKey(key.ExportParameters(false));
        using HttpResponseMessage response = new();
        response.Headers.Add("Signature-Input", SpaceCommitResponseMac.Request(share) + ";alg=\"hmac-sha256\"");
        response.Headers.Add("Signature", root.GetProperty("signature").GetString());
        response.Headers.Add(
            "Atproto-Space-Commit",
            $"ver=1, repo=\"{commit.Repo}\", space=\"{commit.Space}\", rev=\"{root.GetProperty("signedRevision").GetString()}\", data=:{Convert.ToBase64String(commit.Data.ToBytes())}:");

        SpaceMacException exception = Assert.Throws<SpaceMacException>(() => SpaceCommitResponseMac.Verify(
            headers: response.Headers,
            keyShare: share,
            secret: new byte[32],
            space: commit.Space,
            repo: commit.Repo,
            commit: commit));
        Assert.Equal("InvalidSpaceMac", exception.Code);
        Assert.Equal("The response commit does not match its authenticated metadata.", exception.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CommitMacAcceptsKnownSignatureAndRejectsChangedSignature(bool tamper)
    {
        Did repo = new("did:plc:writer");
        SpaceCommit commit = new()
        {
            Ver = 1,
            Repo = repo,
            Space = s_space,
            Rev = new("3k4duaz5vfs2b"),
            Data = new Bytes(Convert.ToBase64String(new byte[32]))
        };
        using ECDiffieHellman key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Did share = SpaceCrypto.ToDidKey(key.ExportParameters(false));
        byte[] secret = new byte[32];
        string metadata = $"ver=1, repo=\"{repo}\", space=\"{s_space}\", rev=\"{commit.Rev}\", data=:{Convert.ToBase64String(commit.Data.ToBytes())}:";
        string parameters = $"(\"atproto-space-commit\";sf);keyid=\"{share}\";tag=\"atproto-space-commit\";alg=\"hmac-sha256\"";
        byte[] mac = HMACSHA256.HashData(
            secret,
            Encoding.ASCII.GetBytes($"\"atproto-space-commit\";sf: {metadata}\n\"@signature-params\": {parameters}"));
        if (tamper)
        {
            mac[0] ^= 1;
        }

        using HttpResponseMessage response = new();
        response.Headers.Add("Atproto-Space-Commit", metadata);
        response.Headers.Add("Signature-Input", "mac=" + parameters);
        response.Headers.Add("Signature", "mac=:" + Convert.ToBase64String(mac) + ":");
        if (tamper)
        {
            SpaceMacException exception = Assert.Throws<SpaceMacException>(() => SpaceCommitVerifier.Verify(
                commit: commit,
                space: s_space,
                repo: repo,
                keyShare: share,
                secret: secret,
                headers: response.Headers));
            Assert.Equal("InvalidSpaceMac", exception.Code);
            Assert.Equal("The response commit MAC is invalid.", exception.Message);
        }
        else
        {
            SpaceCommitVerifier.Verify(
                commit: commit,
                space: s_space,
                repo: repo,
                keyShare: share,
                secret: secret,
                headers: response.Headers);
        }
    }

    [Theory]
    [InlineData("keyless")]
    [InlineData("extra-parameters")]
    [InlineData("metadata-parameter")]
    [InlineData("extra-metadata")]
    [InlineData("changed-parameter")]
    [InlineData("wrong-key")]
    [InlineData("wrong-algorithm")]
    public void CommitMacChecksOptionalAndAdditionalSignedParameters(string mutation)
    {
        Did repo = new("did:plc:writer");
        SpaceCommit commit = new()
        {
            Ver = 1,
            Repo = repo,
            Space = s_space,
            Rev = new("3k4duaz5vfs2b"),
            Data = new Bytes(Convert.ToBase64String(new byte[32]))
        };
        using ECDiffieHellman key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Did share = SpaceCrypto.ToDidKey(key.ExportParameters(false));
        string metadata = $"ver=1, repo=\"{repo}\", space=\"{s_space}\", rev=\"{commit.Rev}\", data=:{Convert.ToBase64String(commit.Data.ToBytes())}:";
        string parameters = $"(\"atproto-space-commit\";sf);keyid=\"{share}\";tag=\"atproto-space-commit\";alg=\"hmac-sha256\"";
        switch (mutation)
        {
            case "keyless": parameters = "(\"atproto-space-commit\";sf);tag=\"atproto-space-commit\""; break;
            case "extra-parameters": parameters += ";created=123;nonce=\"example\""; break;
            case "metadata-parameter": metadata = metadata.Replace("ver=1", "ver=1;example", StringComparison.Ordinal); break;
            case "extra-metadata": metadata += ", extra=\"value\""; break;
            case "changed-parameter": parameters += ";created=123"; break;
            case "wrong-key": parameters = parameters.Replace(share.Value, "did:key:wrong", StringComparison.Ordinal); break;
            case "wrong-algorithm": parameters = parameters.Replace("hmac-sha256", "hmac-sha512", StringComparison.Ordinal); break;
        }

        byte[] secret = new byte[32];
        byte[] mac = HMACSHA256.HashData(
            secret,
            Encoding.ASCII.GetBytes($"\"atproto-space-commit\";sf: {metadata}\n\"@signature-params\": {parameters}"));
        if (mutation == "changed-parameter")
        {
            parameters = parameters.Replace("created=123", "created=124", StringComparison.Ordinal);
        }

        using HttpResponseMessage response = new();
        response.Headers.Add("Atproto-Space-Commit", metadata);
        response.Headers.Add("Signature-Input", "other=" + parameters);
        response.Headers.Add("Signature", "other=:" + Convert.ToBase64String(mac) + ":");

        if (mutation is "keyless" or "extra-parameters" or "metadata-parameter" or "extra-metadata")
        {
            SpaceCommitResponseMac.Verify(
                headers: response.Headers,
                keyShare: share,
                secret: secret,
                space: s_space,
                repo: repo,
                commit: commit);
        }
        else
        {
            Assert.Throws<SpaceMacException>(() =>
                SpaceCommitResponseMac.Verify(
                    headers: response.Headers,
                    keyShare: share,
                    secret: secret,
                    space: s_space,
                    repo: repo,
                    commit: commit));
        }
    }

    [Theory]
    [InlineData("version")]
    [InlineData("repo")]
    [InlineData("space")]
    [InlineData("data")]
    public void CommitVerificationRejectsInvalidIdentityAndVersionAsRepositoryErrors(string mutation)
    {
        Did repo = new("did:plc:writer");
        SpaceCommit commit = new()
        {
            Ver = mutation == "version" ? 2 : 1,
            Repo = mutation == "repo" ? new Did("did:plc:other") : repo,
            Space = mutation == "space" ? new SpaceAtUri("at:space/did:plc:owner/app.bsky.bookmark/other") : s_space,
            Rev = new("3k4duaz5vfs2b"),
            Data = new Bytes(Convert.ToBase64String(new byte[mutation == "data" ? 31 : 32]))
        };
        using HttpResponseMessage response = new();
        using ECDiffieHellman key = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
        Did share = SpaceCrypto.ToDidKey(key.ExportParameters(false));

        SpaceRepoVerificationException exception = Assert.Throws<SpaceRepoVerificationException>(() => SpaceCommitResponseMac.Verify(
            headers: response.Headers,
            keyShare: share,
            secret: new byte[32],
            space: s_space,
            repo: repo,
            commit: commit));
        Assert.Equal("InvalidSpaceRepo", exception.Code);
    }

    [Fact]
    public void InvalidKemDocumentRetainsTheUnderlyingFailure()
    {
        SpaceKemException exception = Assert.Throws<SpaceKemException>(() =>
            SpaceCrypto.CreateKemKey(null, new Did("did:plc:writer")));

        Assert.Equal("InvalidKemKey", exception.Code);
        Assert.IsType<InvalidDataException>(exception.InnerException);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidOrCancelledStarHeaderDisposesItsStream(bool cancel)
    {
        using MemoryStream stream = new([0x2a, 0x6c, 0x01, 0x00]);
        using HttpResponseMessage response = new();
        using CancellationTokenSource cancellation = new();
        if (cancel)
        {
            cancellation.Cancel();
        }

        Task read() => SpaceRepoReader.VerifyAsync(
            stream: stream,
            headers: response.Headers,
            keyShare: s_space.SpaceDid,
            secret: new byte[32],
            space: s_space,
            repo: new Did("did:plc:writer"),
            cancellationToken: cancellation.Token);
        if (cancel)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(read);
        }
        else
        {
            await Assert.ThrowsAsync<StarParseException>(read);
        }

        Assert.False(stream.CanRead);
    }

    [Fact]
    public void CredentialSignsTheAuthorizationAndExactAudienceAndExpiresItsKey()
    {
        FakeTimeProvider clock = CreateClock();
        ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        ECParameters publicKey = key.ExportParameters(false);
        using SpaceCredential credential = CreateCredential(key, clock);
        using HttpRequestMessage request = new(HttpMethod.Get, "https://example.com/xrpc/com.atproto.space.listRecords");
        Did audience = new("did:plc:writer");
        credential.SignRequest(request, s_space, audience);
        string authorization = Assert.Single(request.Headers.GetValues("Authorization"));
        string input = Assert.Single(request.Headers.GetValues("Signature-Input"));
        Assert.Equal("Atproto-Space-Credential test-token", authorization);
        Assert.Equal("did:plc:writer", Assert.Single(request.Headers.GetValues("Atproto-Space-Audience")));
        const string parameters = "(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\"";
        Assert.Equal("sig=" + parameters, input);
        SpaceSignature.Verify(request.Headers, credential.KeyId);
        byte[] signature = Convert.FromBase64String(Assert.Single(request.Headers.GetValues("Signature"))[5..^1]);
        string signed = $"\"authorization\": {authorization}\n\"atproto-space-audience\": {audience}\n\"@signature-params\": {parameters}";
        using ECDsa verifier = ECDsa.Create(publicKey);
        Assert.True(verifier.VerifyData(
            data: Encoding.ASCII.GetBytes(signed),
            signature: signature,
            hashAlgorithm: HashAlgorithmName.SHA256,
            signatureFormat: DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.False(verifier.VerifyData(
            data: Encoding.ASCII.GetBytes(signed.Replace("did:plc:writer", "did:plc:other", StringComparison.Ordinal)),
            signature: signature,
            hashAlgorithm: HashAlgorithmName.SHA256,
            signatureFormat: DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        Assert.False(credential.IsExpired);

        clock.Advance(TimeSpan.FromMinutes(10));

        Assert.True(credential.IsExpired);
        Assert.False(credential.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => key.SignData("test"u8, HashAlgorithmName.SHA256));
        Assert.Throws<InvalidOperationException>(() => credential.EnsureUsable(s_space));
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("extra-parameters")]
    [InlineData("wrong-key")]
    [InlineData("wrong-algorithm")]
    [InlineData("wrong-component")]
    [InlineData("duplicate-tag")]
    [InlineData("bad-signature")]
    [InlineData("altered-audience")]
    [InlineData("changed-parameter")]
    [InlineData("missing-authorization")]
    [InlineData("duplicate-audience")]
    [InlineData("signature-parameter")]
    [InlineData("invalid-key")]
    public void CredentialSignatureEnforcesTheProfileAndUsesTheOfficialError(string mutation)
    {
        using ECDsa signingKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        Did keyId = SpaceCrypto.ToDidKey(signingKey.ExportParameters(false));
        const string authorization = "Atproto-Space-Credential test-token";
        string audience = "did:plc:writer";
        string parameters = "(\"authorization\" \"atproto-space-audience\");tag=\"atproto-space-credential\"";
        switch (mutation)
        {
            case "extra-parameters": parameters += ";created=123;nonce=\"example\""; break;
            case "wrong-key": parameters += ";keyid=\"did:key:wrong\""; break;
            case "wrong-algorithm": parameters += ";alg=\"hmac-sha256\""; break;
            case "wrong-component": parameters = parameters.Replace("authorization", "@method", StringComparison.Ordinal); break;
            case "changed-parameter": parameters += ";created=123"; break;
        }

        string signatureBase = $"\"authorization\": {authorization}\n\"atproto-space-audience\": {audience}\n\"@signature-params\": {parameters}";
        byte[] signature = signingKey.SignData(
            data: Encoding.UTF8.GetBytes(signatureBase),
            hashAlgorithm: HashAlgorithmName.SHA256,
            signatureFormat: DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        if (mutation == "bad-signature")
        {
            signature[0] ^= 1;
        }
        else if (mutation == "changed-parameter")
        {
            parameters = parameters.Replace("created=123", "created=124", StringComparison.Ordinal);
        }
        else if (mutation == "altered-audience")
        {
            audience = "did:plc:other";
        }

        using HttpRequestMessage request = new();
        if (mutation != "missing-authorization")
        {
            request.Headers.Add("Authorization", authorization);
        }

        request.Headers.Add("Atproto-Space-Audience", audience);
        if (mutation == "duplicate-audience")
        {
            request.Headers.Add("Atproto-Space-Audience", "did:plc:other");
        }

        request.Headers.Add("Signature-Input", "renamed=" + parameters +
            (mutation == "duplicate-tag" ? ", other=" + parameters : ""));
        request.Headers.Add("Signature", "renamed=:" + Convert.ToBase64String(signature) + ":" +
            (mutation == "signature-parameter" ? ";unexpected" : ""));
        if (mutation is "valid" or "extra-parameters")
        {
            SpaceSignature.Verify(request.Headers, keyId);
        }
        else
        {
            SpaceSignatureException exception = Assert.Throws<SpaceSignatureException>(() =>
                SpaceSignature.Verify(request.Headers, mutation == "invalid-key" ? new Did("did:plc:writer") : keyId));
            Assert.Equal("BadSpaceSignature", exception.Code);
        }
    }

    [Fact]
    public void CredentialSignatureDoesNotCoverMethodOrUrl()
    {
        FakeTimeProvider clock = CreateClock();
        using SpaceCredential credential = CreateCredential(ECDsa.Create(ECCurve.NamedCurves.nistP256), clock);
        using HttpRequestMessage request = new(HttpMethod.Get, "https://example.com/first");
        credential.SignRequest(request, s_space, new Did("did:plc:writer"));
        request.Method = HttpMethod.Post;
        request.RequestUri = new Uri("https://example.com/second");

        SpaceSignature.Verify(request.Headers, credential.KeyId);
    }

    [Fact]
    public void CredentialSigningRejectsWrongScopeAndExistingHeadersWithoutAddingAProof()
    {
        FakeTimeProvider clock = CreateClock();
        using SpaceCredential credential = CreateCredential(ECDsa.Create(ECCurve.NamedCurves.nistP256), clock);
        using HttpRequestMessage request = new();
        Did audience = new("did:plc:writer");
        Assert.Throws<ArgumentException>(() =>
            credential.SignRequest(request, new SpaceAtUri("at:space/did:plc:owner/app.bsky.bookmark/other"), audience));
        request.Headers.Add("Signature", "existing=:AA==:");

        Assert.Throws<InvalidOperationException>(() => credential.SignRequest(request, s_space, audience));
        Assert.False(request.Headers.Contains("Authorization"));
        Assert.False(request.Headers.Contains("Atproto-Space-Audience"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DisposingCredentialRejectsMetadataButReportsDisposal(bool expired)
    {
        FakeTimeProvider clock = CreateClock();
        ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        using SpaceCredential credential = CreateCredential(key, clock);
        if (expired)
        {
            clock.Advance(TimeSpan.FromMinutes(10));
        }

        Assert.False(credential.IsDisposed);
        Assert.Equal(expired, credential.IsExpired);
        credential.Dispose();
        credential.Dispose();

        Assert.True(credential.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => credential.Space);
        Assert.Throws<ObjectDisposedException>(() => credential.KeyId);
        Assert.Throws<ObjectDisposedException>(() => credential.IssuedAt);
        Assert.Throws<ObjectDisposedException>(() => credential.ExpiresAt);
        Assert.Throws<ObjectDisposedException>(() => credential.TokenId);
        Assert.Throws<ObjectDisposedException>(() => credential.SpaceRev);
        Assert.Throws<ObjectDisposedException>(() => credential.IsExpired);
        Assert.Throws<ObjectDisposedException>(() => credential.EnsureUsable(s_space));
        Assert.Throws<ObjectDisposedException>(() => key.SignData("test"u8, HashAlgorithmName.SHA256));
    }

    [Fact]
    public void RenewedCredentialIsIndependentOfThePreviousCredential()
    {
        FakeTimeProvider clock = CreateClock();
        using SpaceCredential first = CreateCredential(ECDsa.Create(ECCurve.NamedCurves.nistP256), clock);
        using SpaceCredential second = CreateCredential(ECDsa.Create(ECCurve.NamedCurves.nistP256), clock);
        Assert.NotEqual(first.KeyId, second.KeyId);
        first.Dispose();
        Assert.Throws<ObjectDisposedException>(() => first.EnsureUsable(s_space));
        second.EnsureUsable(s_space);
        Assert.Throws<ArgumentException>(() => second.EnsureUsable(new SpaceAtUri("at:space/did:plc:owner/app.bsky.bookmark/another")));
    }

    [Fact]
    public async Task DelegationIsConsumedByOnlyOneConcurrentAuthorizationAttempt()
    {
        FakeTimeProvider clock = CreateClock();
        using SpaceDelegationToken delegation = new(
            token: "token",
            space: s_space,
            issuer: new Did("did:plc:user"),
            expiresAt: clock.GetUtcNow().AddMinutes(1),
            clock: clock);
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<bool> Consume()
        {
            await start.Task;
            try
            {
                return delegation.Consume(s_space) == "token";
            }
            catch (InvalidOperationException)
            {
                return false;
            }
        }

        Task<bool>[] attempts = [Consume(), Consume()];
        start.SetResult();
        Assert.Single(await Task.WhenAll(attempts), succeeded => succeeded);
        Assert.True(delegation.IsUsed);
        Assert.False(delegation.IsDisposed);
    }

    [Fact]
    public void WrongSpaceDoesNotConsumeDelegationAndExpirationPreventsUse()
    {
        FakeTimeProvider clock = CreateClock();
        using SpaceDelegationToken token = new(
            token: "token",
            space: s_space,
            issuer: new Did("did:plc:user"),
            expiresAt: clock.GetUtcNow().AddMinutes(1),
            clock: clock);
        Assert.Throws<ArgumentException>(() => token.Consume(new SpaceAtUri("at:space/did:plc:owner/app.bsky.bookmark/other")));
        Assert.False(token.IsUsed);
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.True(token.IsExpired);
        Assert.Throws<InvalidOperationException>(() => token.Consume(s_space));
        Assert.True(token.IsUsed);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void DisposingDelegationRejectsMetadataButReportsDisposal(bool consumed, bool expired)
    {
        FakeTimeProvider clock = CreateClock();
        Did issuer = new("did:plc:user");
        DateTimeOffset expiresAt = clock.GetUtcNow().AddMinutes(1);
        using SpaceDelegationToken token = new(
            token: "token",
            space: s_space,
            issuer: issuer,
            expiresAt: expiresAt,
            clock: clock);

        if (consumed)
        {
            Assert.Equal("token", token.Consume(s_space));
        }
        else if (expired)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            Assert.Throws<InvalidOperationException>(() => token.Consume(s_space));
        }
        else
        {
            Assert.False(token.IsUsed);
        }

        Assert.False(token.IsDisposed);
        Assert.Equal(expired, token.IsExpired);
        Assert.Equal(s_space, token.Space);
        Assert.Equal(issuer, token.Issuer);
        Assert.Equal(expiresAt, token.ExpiresAt);
        Assert.Equal(consumed || expired, token.IsUsed);
        token.Dispose();
        token.Dispose();

        Assert.True(token.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => token.Space);
        Assert.Throws<ObjectDisposedException>(() => token.Issuer);
        Assert.Throws<ObjectDisposedException>(() => token.ExpiresAt);
        Assert.Throws<ObjectDisposedException>(() => token.IsExpired);
        Assert.Throws<ObjectDisposedException>(() => token.IsUsed);
        Assert.Throws<ObjectDisposedException>(() => token.Consume(s_space));
        Assert.Throws<ObjectDisposedException>(() => token.Consume(new SpaceAtUri("at:space/did:plc:owner/app.bsky.bookmark/other")));
    }

    [Fact]
    public async Task DisposalAndConsumptionOfDelegationAreAtomic()
    {
        FakeTimeProvider clock = CreateClock();
        using SpaceDelegationToken token = new(
            token: "token",
            space: s_space,
            issuer: new Did("did:plc:user"),
            expiresAt: clock.GetUtcNow().AddMinutes(1),
            clock: clock);
        TaskCompletionSource start = new(TaskCreationOptions.RunContinuationsAsynchronously);

        async Task<string?> Consume()
        {
            await start.Task;
            try
            {
                return token.Consume(s_space);
            }
            catch (ObjectDisposedException)
            {
                return null;
            }
        }

        async Task Dispose()
        {
            await start.Task;
            token.Dispose();
        }

        Task<string?> consumption = Consume();
        Task disposal = Dispose();
        start.SetResult();
        string? consumed = await consumption;
        await disposal;

        Assert.True(consumed is null or "token");
        Assert.True(token.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => token.Consume(s_space));
    }

    /// <summary>Decodes an RFC vector's uncompressed P-256 public point.</summary>
    private static ECPoint DecodePoint(string hex)
    {
        byte[] point = Convert.FromHexString(hex);
        return new ECPoint { X = point[1..33], Y = point[33..65] };
    }

    /// <summary>Creates a fixed clock shared by token generation, lifetime checks and expiry timers.</summary>
    private static FakeTimeProvider CreateClock() => new(new DateTimeOffset(
        year: 2026,
        month: 11,
        day: 27,
        hour: 12,
        minute: 0,
        second: 0,
        offset: TimeSpan.Zero));

    /// <summary>Transfers a test key into a ten-minute credential using the fixed test clock.</summary>
    private static SpaceCredential CreateCredential(ECDsa key, FakeTimeProvider clock) => new(
        space: s_space,
        keyId: SpaceCrypto.ToDidKey(key.ExportParameters(false)),
        token: "test-token",
        key: key,
        issuedAt: clock.GetUtcNow(),
        expiresAt: clock.GetUtcNow().AddMinutes(10),
        tokenId: "test-id",
        spaceRev: null,
        clock: clock);
}

/// <summary>Provides reflection-free metadata for explicit space-schema tests.</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    AllowOutOfOrderMetadataProperties = true)]
[JsonSerializable(typeof(AtProtoRecord))]
[JsonSerializable(typeof(SpaceSchemaTestRecord))]
internal sealed partial class SpaceSchemaTestContext : JsonSerializerContext;

/// <summary>Exercises serializer-enforced shape constraints independently of application validation.</summary>
[JsonPolymorphic]
[JsonDerivedType(typeof(SpaceSchemaTestRecord), "org.example.space.count")]
internal record SpaceSchemaTestRecord : AtProtoRecord
{
    /// <summary>Gets the required numeric value.</summary>
    [JsonRequired]
    public required int Count { get; init; }
}
