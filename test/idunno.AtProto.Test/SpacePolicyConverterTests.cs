// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Space;

namespace idunno.AtProto.Test;

[ExcludeFromCodeCoverage]
public class SpacePolicyConverterTests
{
    private const string MemberPolicy = """{"$type":"com.atproto.memberspace.policy","publicRead":true,"publishMembers":false}""";

    private const string PersonalPolicy = """{"$type":"com.atproto.personalspace.policy"}""";

    private const string ManagedPolicy = """{"$type":"com.atproto.managedspace.policy","managingApp":"did:web:app.example#space","publishPolicy":true}""";

    private static readonly JsonSerializerOptions s_options = AtProtoJsonSerializerOptions.Create(options =>
        options.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull);

    private const string FuturePolicy = """{"$type":"com.example.futurespace.policy","nested":{"values":[1,null]}}""";

    [Theory]
    [InlineData(MemberPolicy, typeof(MemberSpacePolicy))]
    [InlineData(PersonalPolicy, typeof(PersonalSpacePolicy))]
    [InlineData(ManagedPolicy, typeof(ManagedSpacePolicy))]
    [InlineData(FuturePolicy, typeof(UnknownSpacePolicy))]
    public void PoliciesRoundTripThroughTheBaseType(string json, Type expectedType)
    {
        SpacePolicy policy = JsonSerializer.Deserialize<SpacePolicy>(json, s_options)!;

        Assert.IsType(expectedType, policy);
        Assert.Equal(json, JsonSerializer.Serialize(policy, s_options));
    }

    [Fact]
    public void KnownPoliciesAcceptATrailingDiscriminator()
    {
        MemberSpacePolicy policy = Assert.IsType<MemberSpacePolicy>(JsonSerializer.Deserialize<SpacePolicy>(
            """{"publicRead":true,"$type":"com.atproto.memberspace.policy"}""",
            s_options));

        Assert.True(policy.PublicRead);
    }

    [Theory]
    [InlineData(MemberPolicy)]
    [InlineData(PersonalPolicy)]
    [InlineData(ManagedPolicy)]
    [InlineData(FuturePolicy)]
    public void ReferencePreservingOptionsWritePoliciesInline(string json)
    {
        JsonSerializerOptions options = new(s_options) { ReferenceHandler = ReferenceHandler.Preserve };
        SpacePolicyRecord record = new() { Policy = JsonSerializer.Deserialize<SpacePolicy>(json, s_options)! };

        string written = JsonSerializer.Serialize(record, options);

        using JsonDocument document = JsonDocument.Parse(written);
        Assert.Equal(json, document.RootElement.GetProperty("policy").GetRawText());
        SpacePolicyRecord roundTripped = JsonSerializer.Deserialize<SpacePolicyRecord>(written, options)!;
        Assert.Equal(json, JsonSerializer.Serialize(roundTripped.Policy, s_options));
    }

    [Theory]
    [InlineData("$id")]
    [InlineData("$ref")]
    [InlineData("$values")]
    public void ReferencePreservingOptionsRejectReferenceMetadataInsidePolicies(string metadataName)
    {
        JsonSerializerOptions options = new(s_options) { ReferenceHandler = ReferenceHandler.Preserve };

        foreach (string json in new[] { MemberPolicy, FuturePolicy })
        {
            string withMetadata = json.Insert(1, $"\"{metadataName}\":\"1\",");
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SpacePolicy>(withMetadata, options));
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UnknownSpacePolicy>(withMetadata, options));
        }

        SpacePolicy unknown = JsonSerializer.Deserialize<SpacePolicy>(
            FuturePolicy.Insert(1, $"\"{metadataName}\":\"1\","),
            s_options)!;
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(unknown, options));
        Assert.Throws<JsonException>(() => JsonSerializer.Serialize((UnknownSpacePolicy)unknown, options));
    }

    [Theory]
    [InlineData("""{"publicRead":true}""")]
    [InlineData("""{"$type":"","publicRead":true}""")]
    [InlineData("""{"$type":7}""")]
    [InlineData("""["com.atproto.memberspace.policy"]""")]
    public void InvalidPoliciesAreRejected(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SpacePolicy>(json, s_options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<UnknownSpacePolicy>(json, s_options));
    }
}
