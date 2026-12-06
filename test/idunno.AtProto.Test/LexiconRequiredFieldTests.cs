// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.AtProto.Labels;
using idunno.AtProto.Repo;
using idunno.AtProto.Repo.Models;

namespace idunno.AtProto.Test;

public class LexiconRequiredFieldTests
{
    private const string Blob = """{"$type":"blob","ref":{"$link":"bafkreie5737gdxlw5i64vzichcalba3z2v5n6icifvx5xytvske7mr3hpm"},"mimeType":"image/png","size":10}""";

    [Fact]
    public void UploadBlobResponseRequiresBlob()
    {
        Assert.NotNull(JsonSerializer.Deserialize($$"""{"blob":{{Blob}}}""", SourceGenerationContext.Default.CreateBlobResponse)?.Blob);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize("{}", SourceGenerationContext.Default.CreateBlobResponse));
    }

    [Theory]
    [InlineData("""{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/3kzmmwnqk2s2b","value":{"$type":"app.bsky.feed.post"}}""", true)]
    [InlineData("""{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/3kzmmwnqk2s2b"}""", false)]
    public void RawRepositoryRecordRequiresValue(string json, bool valid)
    {
        if (valid)
        {
            Assert.NotNull(JsonSerializer.Deserialize<AtProtoRepositoryRecord>(json, AtProtoJsonSerializerOptions.Options)?.Value);
        }
        else
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<AtProtoRepositoryRecord>(json, AtProtoJsonSerializerOptions.Options));
        }
    }

    [Theory]
    [InlineData("""{"identifier":"spam","severity":"alert","blurs":"content","locales":[]}""", true)]
    [InlineData("""{"identifier":"spam","severity":"alert","blurs":"content"}""", false)]
    public void LabelValueDefinitionRequiresLocales(string json, bool valid)
    {
        if (valid)
        {
            Assert.Empty(JsonSerializer.Deserialize<LabelValueDefinition>(json, AtProtoJsonSerializerOptions.Options)!.Locales);
        }
        else
        {
            Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<LabelValueDefinition>(json, AtProtoJsonSerializerOptions.Options));
        }
    }
}
