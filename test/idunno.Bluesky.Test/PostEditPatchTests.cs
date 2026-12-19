// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Nodes;

using idunno.Bluesky.Feed;

namespace idunno.Bluesky.Test;

public class PostEditPatchTests
{
    [Fact]
    public void ApplyPreservesCapturedTimestampAndUnmodeledImageFields()
    {
        JsonObject wire = JsonNode.Parse(
            """
            {"$type":"app.bsky.feed.post","text":"Original","createdAt":"2026-12-15T17:23:43.563Z",
             "embed":{"images":[{"alt":"Old","futureField":{"value":true}}]}}
            """)!.AsObject();
        JsonObject before = JsonNode.Parse(
            """
            {"$type":"app.bsky.feed.post","text":"Original","createdAt":"2026-12-15T17:23:43.563+00:00",
             "embed":{"images":[{"alt":"Old"}]}}
            """)!.AsObject();
        JsonObject after = (JsonObject)before.DeepClone();
        after["text"] = "Corrected";
        after["embed"]!["images"]![0]!["alt"] = "New";

        JsonObject updated = (JsonObject)wire.DeepClone();
        PostEditPatch.Apply(before, after, updated);

        Assert.True(PostEditPatch.IsAllowed(wire, updated));
        Assert.Equal("Corrected", updated["text"]!.GetValue<string>());
        Assert.Equal("New", updated["embed"]!["images"]![0]!["alt"]!.GetValue<string>());
        Assert.Equal("2026-12-15T17:23:43.563Z", updated["createdAt"]!.GetValue<string>());
        Assert.True(updated["embed"]!["images"]![0]!["futureField"]!["value"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData("""{"facets":[{"index":{"byteStart":4,"byteEnd":9},"features":[{"uri":"https://example.test"}]}],"labels":{"values":[{"val":"nudity"},{"val":"porn"}]}}""", true)]
    [InlineData("""{"facets":[{"index":{"byteStart":4,"byteEnd":9},"features":[{"uri":"https://other.test"}]}],"labels":{"values":[{"val":"nudity"}]}}""", false)]
    [InlineData("""{"facets":[{"index":{"byteStart":4,"byteEnd":9},"features":[{"uri":"https://example.test"}]}],"labels":{"values":[{"val":"porn"}]}}""", false)]
    public void IsAllowedPermitsMovingFacetsAndAddingButNotRemovingLabels(string json, bool allowed)
    {
        JsonObject original = JsonNode.Parse(
            """
            {"facets":[{"index":{"byteStart":0,"byteEnd":5},"features":[{"uri":"https://example.test"}]}],
             "labels":{"values":[{"val":"nudity"}]}}
            """)!.AsObject();

        Assert.Equal(allowed, PostEditPatch.IsAllowed(original, JsonNode.Parse(json)!.AsObject()));
    }
}
