// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.Bluesky.Actor;
using idunno.Bluesky.AgeAssurance;
using idunno.Bluesky.Chat;
using idunno.Bluesky.Embed.Gallery;
using idunno.Bluesky.Feed;
using idunno.Bluesky.Json;
using idunno.Bluesky.RichText;

namespace idunno.Bluesky.Serialization.Test;

public class DuplicatePropertyPolicyTests
{
    public static TheoryData<Type, string> OpenUnionJson => new()
    {
        { typeof(ConfigRegionRule), """{"$type":"future","value":1,"value":2,"nested":{"x":1,"x":2}}""" },
        { typeof(Preference), """{"$type":"future","value":1,"value":2,"nested":{"x":1,"x":2}}""" },
        { typeof(MessageViewBase), """{"$type":"future","value":1,"value":2,"nested":{"x":1,"x":2}}""" },
        { typeof(FacetFeature), """{"$type":"future","value":1,"value":2,"nested":{"x":1,"x":2}}""" },
        { typeof(SkeletonReason), """{"$type":"future","value":1,"value":2,"nested":{"x":1,"x":2}}""" },
        { typeof(IGalleryItem), """{"$type":"future","value":1,"value":2,"nested":{"x":1,"x":2}}""" },
        { typeof(IGalleryViewItem), """{"$type":"future","value":1,"value":2,"nested":{"x":1,"x":2}}""" }
    };

    public static TheoryData<Type, string> OpenUnionNestedDuplicateJson => new()
    {
        { typeof(ConfigRegionRule), """{"$type":"future","nested":{"x":1,"x":2}}""" },
        { typeof(Preference), """{"$type":"future","nested":{"x":1,"x":2}}""" },
        { typeof(MessageViewBase), """{"$type":"future","nested":{"x":1,"x":2}}""" },
        { typeof(FacetFeature), """{"$type":"future","nested":{"x":1,"x":2}}""" },
        { typeof(SkeletonReason), """{"$type":"future","nested":{"x":1,"x":2}}""" },
        { typeof(IGalleryItem), """{"$type":"future","nested":{"x":1,"x":2}}""" },
        { typeof(IGalleryViewItem), """{"$type":"future","nested":{"x":1,"x":2}}""" }
    };

    [Theory]
    [MemberData(nameof(OpenUnionJson))]
    public void UnknownOpenUnionVariantsKeepLastDuplicateValues(Type type, string json)
    {
        JsonSerializerOptions options = BlueskyJsonSerializerOptions.Default;
        object value = JsonSerializer.Deserialize(json, type, options)!;

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(value, type, options));
        JsonElement serialized = document.RootElement;
        Assert.Equal(2, serialized.GetProperty("value").GetInt32());
        Assert.Equal(2, serialized.GetProperty("nested").GetProperty("x").GetInt32());
        Assert.Equal(1, serialized.EnumerateObject().Count(property => property.NameEquals("value")));
    }

#if NET10_0_OR_GREATER
    [Theory]
    [MemberData(nameof(OpenUnionJson))]
    public void UnknownOpenUnionVariantsRejectDuplicatesWhenDisabled(Type type, string json)
    {
        JsonSerializerOptions options = BlueskyJsonSerializerOptions.Create(configured => configured.AllowDuplicateProperties = false);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, type, options));
    }

    [Theory]
    [MemberData(nameof(OpenUnionNestedDuplicateJson))]
    public void UnknownOpenUnionVariantsRejectNestedDuplicatesWhenDisabled(Type type, string json)
    {
        JsonSerializerOptions options = BlueskyJsonSerializerOptions.Create(configured => configured.AllowDuplicateProperties = false);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, type, options));
    }

    [Fact]
    public void LabelConverterRejectsNestedDuplicatesWhenDisabled()
    {
        JsonSerializerOptions options = idunno.AtProto.AtProtoJsonSerializerOptions.Create(configured => configured.AllowDuplicateProperties = false);
        const string json = """{"src":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","val":"test","cts":"2026-01-01T00:00:00Z","extra":{"value":1,"value":2}}""";

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<idunno.AtProto.Labels.Label>(json, options));
    }
#endif
}
