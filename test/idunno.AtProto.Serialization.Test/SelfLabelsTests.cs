// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.AtProto.Labels;

namespace idunno.AtProto.Serialization.Test;

public class SelfLabelsTests
{
    private readonly JsonSerializerOptions _jsonSerializerOptions = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void RequiredLabelValuesAcceptEmptyAndWhitespaceStrings(string value)
    {
        SelfLabel selfLabel = new(value);
        Label label = new(null, new Did("did:plc:ewvi7nxzyoun6zhxrhs64oiz"), "at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test", null, value, false, DateTimeOffset.UtcNow, null);

        Assert.Equal(value, JsonSerializer.Deserialize<SelfLabel>(
            JsonSerializer.Serialize(selfLabel, AtProtoServer.AtProtoJsonSerializerOptions), AtProtoServer.AtProtoJsonSerializerOptions)!.Value);
        Assert.Equal(value, JsonSerializer.Deserialize<Label>(
            JsonSerializer.Serialize(label, AtProtoServer.AtProtoJsonSerializerOptions), AtProtoServer.AtProtoJsonSerializerOptions)!.Value);
    }

    [Fact]
    public void LabelValuesStillRejectNullAndEnforceTheMaximumByteLength()
    {
        Did did = new("did:plc:ewvi7nxzyoun6zhxrhs64oiz");
        Assert.Throws<ArgumentNullException>(() => new SelfLabel(null!));
        Assert.Throws<ArgumentNullException>(() => new Label(null, did, "at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test", null, null!, false, DateTimeOffset.UtcNow, null));
        Assert.Equal(128, new SelfLabel(new string('a', 128)).Value.Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => new SelfLabel(new string('a', 129)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Label(null, did, "at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test", null, new string('a', 129), false, DateTimeOffset.UtcNow, null));
    }

    [Fact]
    public void SelfLabelsSerializesProperlyWithSourceGeneratedJsonContext()
    {
        List<SelfLabel> labels = [new("selfLabel")];

        SelfLabels selfLabels = new(labels);

        selfLabels.AddLabel("selfLabel2");

        string selfLabelsAsJson = JsonSerializer.Serialize(selfLabels, AtProtoServer.AtProtoJsonSerializerOptions);

        Assert.Equal("{\"$type\":\"com.atproto.label.defs#selfLabels\",\"values\":[{\"val\":\"selfLabel\"},{\"val\":\"selfLabel2\"}]}", selfLabelsAsJson);
    }

    [Fact]
    public void SelfLabelsSerializesProperlyWithNoSourceGeneration()
    {
        List<SelfLabel> labels = [new("selfLabel")];

        SelfLabels selfLabels = new(labels);

        selfLabels.AddLabel("selfLabel2");

        string selfLabelsAsJson = JsonSerializer.Serialize(selfLabels, _jsonSerializerOptions);

        Assert.Equal("{\"$type\":\"com.atproto.label.defs#selfLabels\",\"values\":[{\"val\":\"selfLabel\"},{\"val\":\"selfLabel2\"}]}", selfLabelsAsJson);
    }

    [Fact]
    public void SelfLabelsDeserializesProperlyWithSourceGeneratedJsonContext()
    {
        string selfLabelsAsJson = """
        {
            "$type":"com.atproto.label.defs#selfLabels",
            "values": [
                {
                    "val":"selfLabel"
                },
                {
                    "val":"selfLabel2"
                }
            ]
        }
        """;

        SelfLabels? selfLabels = JsonSerializer.Deserialize<SelfLabels>(selfLabelsAsJson, AtProtoServer.AtProtoJsonSerializerOptions);

        Assert.NotNull(selfLabels);
        Assert.NotNull(selfLabels.Values);
        Assert.Equal(2, selfLabels.Values.Count);

        Assert.True(selfLabels.Contains("selfLabel"));
        Assert.True(selfLabels.Contains("selfLabel2"));

        selfLabels = JsonSerializer.Deserialize<SelfLabels>(selfLabelsAsJson, _jsonSerializerOptions);

        Assert.NotNull(selfLabels);
        Assert.NotNull(selfLabels.Values);
        Assert.Equal(2, selfLabels.Values.Count);

        Assert.True(selfLabels.Contains("selfLabel"));
        Assert.True(selfLabels.Contains("selfLabel2"));
    }


    [Fact]
    public void SelfLabelsDeserializesProperlyWithNoSourceGeneration()
    {
        string selfLabelsAsJson = """
        {
            "$type":"com.atproto.label.defs#selfLabels",
            "values": [
                {
                    "val":"selfLabel"
                },
                {
                    "val":"selfLabel2"
                }
            ]
        }
        """;

        SelfLabels? selfLabels = JsonSerializer.Deserialize<SelfLabels>(selfLabelsAsJson, _jsonSerializerOptions);

        Assert.NotNull(selfLabels);
        Assert.NotNull(selfLabels.Values);
        Assert.Equal(2, selfLabels.Values.Count);

        Assert.True(selfLabels.Contains("selfLabel"));
        Assert.True(selfLabels.Contains("selfLabel2"));
    }

    private const string UnknownVariantJson = """{"$type":"com.example.labels#other","tags":[{"name":"a","weight":1}]}""";

    [Fact]
    public void UnknownVariantIsRetainedAndWrittenBackUnchanged()
    {
        SelfLabels? selfLabels = JsonSerializer.Deserialize<SelfLabels>(UnknownVariantJson, AtProtoServer.AtProtoJsonSerializerOptions);

        Assert.NotNull(selfLabels);
        Assert.True(selfLabels.IsUnknownVariant);
        Assert.Equal("com.example.labels#other", selfLabels.UnknownTypeDiscriminator);
        Assert.Empty(selfLabels.Values);
        Assert.False(selfLabels.Contains("a"));
        Assert.Equal(UnknownVariantJson, JsonSerializer.Serialize(selfLabels, AtProtoServer.AtProtoJsonSerializerOptions));
    }

    [Fact]
    public void UnknownVariantCannotBeModified()
    {
        SelfLabels selfLabels = JsonSerializer.Deserialize<SelfLabels>(UnknownVariantJson, AtProtoServer.AtProtoJsonSerializerOptions)!;

        Assert.Throws<InvalidOperationException>(() => selfLabels.AddLabel("label"));
        Assert.Throws<InvalidOperationException>(() => selfLabels.AddLabel(new SelfLabel("label")));
        Assert.Throws<InvalidOperationException>(() => selfLabels.RemoveLabel("label"));
        Assert.Throws<InvalidOperationException>(() => selfLabels.Values = [new SelfLabel("label")]);
    }

    [Fact]
    public void UnknownVariantsAreEqualOnlyWhenTheirJsonMatches()
    {
        SelfLabels first = JsonSerializer.Deserialize<SelfLabels>(UnknownVariantJson, AtProtoServer.AtProtoJsonSerializerOptions)!;
        SelfLabels second = JsonSerializer.Deserialize<SelfLabels>(UnknownVariantJson, AtProtoServer.AtProtoJsonSerializerOptions)!;
        SelfLabels different = JsonSerializer.Deserialize<SelfLabels>("""{"$type":"com.example.labels#other","tags":[]}""", AtProtoServer.AtProtoJsonSerializerOptions)!;

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.NotEqual(first, different);
        Assert.NotEqual(first, new SelfLabels());
        Assert.NotEqual(new SelfLabels(), first);
    }

    [Fact]
    public void KnownLabelsWithoutADiscriminatorAreStillRead()
    {
        SelfLabels? selfLabels = JsonSerializer.Deserialize<SelfLabels>("""{"values":[{"val":"label"}]}""", AtProtoServer.AtProtoJsonSerializerOptions);

        Assert.NotNull(selfLabels);
        Assert.False(selfLabels.IsUnknownVariant);
        Assert.True(selfLabels.Contains("label"));
    }

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""{"$type":1,"values":[]}""")]
    [InlineData("""{"$type":"com.atproto.label.defs#selfLabels"}""")]
    [InlineData("""{"$type":"com.atproto.label.defs#selfLabels","values":{}}""")]
    [InlineData("""{"$type":"com.atproto.label.defs#selfLabels","values":[null]}""")]
    [InlineData("""{"$type":"com.atproto.label.defs#selfLabels","values":[{}]}""")]
    [InlineData("""{"$type":"com.atproto.label.defs#selfLabels","values":[{"val":"1"},{"val":"2"},{"val":"3"},{"val":"4"},{"val":"5"},{"val":"6"},{"val":"7"},{"val":"8"},{"val":"9"},{"val":"10"},{"val":"11"}]}""")]
    public void InvalidSelfLabelsAreRejected(string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SelfLabels>(json, AtProtoServer.AtProtoJsonSerializerOptions));
    }

    [Fact]
    public void OverlongLabelValueIsRejectedAsInvalidJson()
    {
        string json = $$"""{"$type":"com.atproto.label.defs#selfLabels","values":[{"val":"{{new string('a', 129)}}"}]}""";

        JsonException exception = Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SelfLabels>(json, AtProtoServer.AtProtoJsonSerializerOptions));
        Assert.IsType<ArgumentOutOfRangeException>(exception.InnerException);
    }

    [Fact]
    public void ReferencePreservingOptionsWriteLabelsInlineAndRejectReferenceMetadata()
    {
        JsonSerializerOptions options = new(AtProtoServer.AtProtoJsonSerializerOptions)
        {
            ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.Preserve
        };

        Assert.Equal(
            "{\"$type\":\"com.atproto.label.defs#selfLabels\",\"values\":[{\"val\":\"label\"}]}",
            JsonSerializer.Serialize(new SelfLabels(new SelfLabel("label")), options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<SelfLabels>("""{"$id":"1","$type":"com.example.labels#other"}""", options));
    }
}
