// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using idunno.AtProto;
using idunno.AtProto.Repo;
using idunno.Bluesky.Actor;
using idunno.Bluesky.Chat;
using idunno.Bluesky.Chat.Convo.Model;
using idunno.Bluesky.Chat.Group.Model;
using idunno.Bluesky.Drafts;
using idunno.Bluesky.Embed;
using idunno.Bluesky.Feed;
using idunno.Bluesky.Feed.Gates;
using idunno.Bluesky.Graph;
using idunno.Bluesky.Labeler;
using idunno.Bluesky.Notifications.PreferenceTypes;
using idunno.Bluesky.Record;
using idunno.Bluesky.RichText;

namespace idunno.Bluesky.Serialization.Test;

public class LexiconAuditRegressionTests
{
    private static readonly JsonSerializerOptions s_options = BlueskyJsonSerializerOptions.Default;
    private const string GeneratorJson = """
        {"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.generator/test",
        "cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu",
        "did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz",
        "creator":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"},
        "displayName":"","descriptionFacets":[{"index":{"byteStart":0,"byteEnd":1},
        "features":[{"$type":"app.bsky.richtext.facet#tag","tag":"x"}]}],
        "indexedAt":"2026-10-12T00:00:00Z"}
        """;

    [Theory]
    [InlineData("""{"$type":"chat.bsky.convo.defs#logFuture","future":1}""")]
    [InlineData("""{"$type":"chat.bsky.convo.defs#logFuture","convoId":"","rev":""}""")]
    [InlineData("""{"$type":"chat.bsky.convo.defs#logFuture","convoId":"c","rev":"r","future":{"x":1}}""")]
    [InlineData("""{"$type":"chat.bsky.convo.defs#logFuture","convoId":42,"rev":null}""")]
    [InlineData("""{"$type":"chat.bsky.convo.defs#logFuture","convoId":null,"rev":["r"]}""")]
    public void UnknownChatLogRoundTripsThroughResponseAndAsIndividualEntry(string entryJson)
    {
        string responseJson = $$"""{"logs":[{{entryJson}}]}""";
        GetLogResponse response = Assert.IsType<GetLogResponse>(JsonSerializer.Deserialize<GetLogResponse>(responseJson, s_options));
        LogBase entry = Assert.Single(response.Logs);

        JsonNode? expected = JsonNode.Parse(entryJson);
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(JsonSerializer.Serialize(entry, s_options))));
        Assert.True(JsonNode.DeepEquals(expected, JsonNode.Parse(JsonSerializer.Serialize(entry, BlueskyJsonSerializerOptions.CreateWriteOptions(_ => { })))));
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(responseJson), JsonNode.Parse(JsonSerializer.Serialize(response, s_options))));
    }

    [Fact]
    public void UpdatingUnknownChatLogFieldsDoesNotChangeTheOriginalOrDuplicateRawFields()
    {
        const string json = """{"logs":[{"$type":"future","convoId":42,"rev":null}]}""";
        GetLogResponse response = Assert.IsType<GetLogResponse>(JsonSerializer.Deserialize<GetLogResponse>(json, s_options));
        LogBase original = Assert.Single(response.Logs);
        LogBase updated = original with { ConversationId = "c", Revision = "r" };

        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"$type":"future","convoId":"c","rev":"r"}"""),
            JsonNode.Parse(JsonSerializer.Serialize(updated, s_options))));
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse("""{"$type":"future","convoId":42,"rev":null}"""),
            JsonNode.Parse(JsonSerializer.Serialize(original, s_options))));
    }

    [Theory]
    [InlineData("""{"$type":"future","convoId":"first","convoId":12}""", """{"$type":"future","convoId":12}""")]
    [InlineData("""{"$type":"future","rev":12,"rev":"last"}""", """{"$type":"future","rev":"last"}""")]
    public void UnknownChatLogDuplicateFieldsUseTheLastValueWhenAllowed(string entryJson, string expectedJson)
    {
        GetLogResponse response = Assert.IsType<GetLogResponse>(
            JsonSerializer.Deserialize<GetLogResponse>($$"""{"logs":[{{entryJson}}]}""", s_options));
        Assert.True(JsonNode.DeepEquals(
            JsonNode.Parse(expectedJson),
            JsonNode.Parse(JsonSerializer.Serialize(Assert.Single(response.Logs), s_options))));
    }

#if NET10_0_OR_GREATER
    [Theory]
    [InlineData("""{"$type":"future","rev":"first","rev":"last"}""")]
    [InlineData("""{"$type":"future","payload":{"x":1,"x":2}}""")]
    public void UnknownChatLogRejectsDuplicatesWhenDisabled(string entryJson)
    {
        JsonSerializerOptions options = BlueskyJsonSerializerOptions.Create(configured => configured.AllowDuplicateProperties = false);
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<GetLogResponse>($$"""{"logs":[{{entryJson}}]}""", options));
    }
#endif

    [Theory]
    [InlineData(typeof(Post), """{"text":""}""")]
    [InlineData(typeof(Post), """{"createdAt":"2026-10-12T00:00:00Z"}""")]
    [InlineData(typeof(Post), """{"text":null,"createdAt":"2026-10-12T00:00:00Z"}""")]
    [InlineData(typeof(Like), """{"subject":{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu"}}""")]
    [InlineData(typeof(Follow), """{"subject":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"}""")]
    [InlineData(typeof(FilterablePreference), """{}""")]
    [InlineData(typeof(FilterablePreference), """{"include":"all","list":false}""")]
    [InlineData(typeof(FilterablePreference), """{"include":"all","push":false}""")]
    [InlineData(typeof(FilterablePreference), """{"list":false,"push":false}""")]
    [InlineData(typeof(BlockedPost), """{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","blocked":true}""")]
    [InlineData(typeof(BlockedPost), """{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","author":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"}}""")]
    [InlineData(typeof(BlockedPost), """{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","blocked":true,"author":null}""")]
    [InlineData(typeof(Chat.Embed.JoinLinkView), """{}""")]
    [InlineData(typeof(Chat.Group.InvalidJoinLinkPreviewView), """{}""")]
    [InlineData(typeof(Chat.Group.InvalidJoinLinkPreviewView), """{"code":null}""")]
    [InlineData(typeof(Chat.Group.DisabledJoinLinkPreviewView), """{"code":null}""")]
    [InlineData(typeof(Chat.Group.JoinLinkPreviewView), """{"convoId":null,"code":"","name":"","owner":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"},"memberCount":0,"memberLimit":10,"requireApproval":false,"joinRule":""}""")]
    [InlineData(typeof(idunno.Bluesky.Embed.Gallery.View), """{}""")]
    [InlineData(typeof(idunno.Bluesky.Embed.Gallery.View), """{"items":null}""")]
    [InlineData(typeof(MessageView), """{}""")]
    [InlineData(typeof(MessageView), """{"id":"","rev":"","text":"","sentAt":"2026-10-12T00:00:00Z"}""")]
    [InlineData(typeof(MessageView), """{"id":"","rev":"","text":"","sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"}}""")]
    [InlineData(typeof(Post), """{"text":null,"createdAt":"2026-10-12T00:00:00Z","embed":{"$type":"app.bsky.embed.external","external":{"uri":"https://example.com","title":"","description":""}}}""")]
    public void MissingOrNullRequiredPropertiesAreRejected(Type type, string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, type, s_options));
    }

    [Theory]
    [InlineData(typeof(ConversationView), """{"id":"","rev":"","members":[null],"muted":false,"unreadCount":0}""")]
    [InlineData(typeof(MessageView), """{"id":"","rev":"","text":"","facets":[null],"sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z"}""")]
    [InlineData(typeof(MessageView), """{"id":"","rev":"","text":"","reactions":[null],"sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z"}""")]
    [InlineData(typeof(BlockedPost), """{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","blocked":false,"author":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"}}""")]
    [InlineData(typeof(Chat.Actor.ProfileViewBasic), """{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app","labels":[null]}""")]
    [InlineData(typeof(idunno.Bluesky.Embed.Gallery.View), """{"items":[null]}""")]
    [InlineData(typeof(VerificationState), """{"verifications":[null],"verifiedStatus":"valid","trustedVerifierStatus":"none"}""")]
    [InlineData(typeof(Chat.Group.Model.GetJoinLinkPreviewsResponse), """{"joinLinkPreviews":[null]}""")]
    [InlineData(typeof(Chat.Group.Model.AddMembersResponse), """{"convo":{"id":"","rev":"","members":[],"muted":false,"unreadCount":0},"addedMembers":[null]}""")]
    [InlineData(typeof(Facet), """{"index":{"byteStart":0,"byteEnd":0},"features":[null]}""")]
    [InlineData(typeof(MessageView), """{"id":"","rev":"","text":"","facets":[{"index":{"byteStart":0,"byteEnd":0},"features":[null]}],"sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z"}""")]
    [InlineData(typeof(ConversationView), """{"id":"","rev":"","members":[{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app","labels":[null]}],"muted":false,"unreadCount":0}""")]
    [InlineData(typeof(CreateMessage), """{"convoId":"","rev":"","message":{"$type":"chat.bsky.convo.defs#messageView","id":"","rev":"","text":"","sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z"},"relatedProfiles":[null]}""")]
    public void InvalidNestedValuesAreRejected(Type type, string json)
    {
        Assert.Throws<ArgumentException>(() => JsonSerializer.Deserialize(json, type, s_options));
    }

    [Fact]
    public void FacetFeatureCollectionsRejectNullEntriesAndRetainEmptyArrays()
    {
        ByteSlice index = new(0, 0);

        Assert.Throws<ArgumentException>(() => new Facet(index, [null!]));
        Assert.Throws<ArgumentException>(() => new Facet(index, []) { Features = [null!] });
        Facet facet = new(index, []);
        Assert.Empty(facet.Features);
        Assert.Empty(JsonSerializer.Deserialize<Facet>(JsonSerializer.Serialize(facet, s_options), s_options)!.Features);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public void DraftStringsPreserveEmptyAndWhitespaceValues(string value)
    {
        DraftPost draft = new(value);
        DraftEmbedCaption caption = new(value, "en");

        Assert.Equal(value, JsonSerializer.Deserialize<DraftPost>(JsonSerializer.Serialize(draft, s_options), s_options)!.Text);
        Assert.Equal(value, JsonSerializer.Deserialize<DraftEmbedCaption>(JsonSerializer.Serialize(caption, s_options), s_options)!.Content);
    }

    [Fact]
    public void EmbeddedOnlyPostsWriteTheRequiredEmptyText()
    {
        Post post = new(null, embeddedRecord: new EmbeddedRecord(new StrongReference(
            new AtUri("at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test"),
            new Cid("bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu"))));

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(post, s_options));
        Assert.Equal(string.Empty, document.RootElement.GetProperty("text").GetString());
        Assert.Equal(string.Empty, JsonSerializer.Deserialize<Post>(document.RootElement, s_options)!.Text);
    }

    [Fact]
    public void GeneratorDescriptionsUseDescriptionFacetsAndAllowEmptyDisplayNames()
    {
        GeneratorView? generator = JsonSerializer.Deserialize<GeneratorView>(GeneratorJson, s_options);

        Assert.NotNull(generator);
        Assert.Equal(string.Empty, generator.DisplayName);
        Assert.Single(generator.Facets);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(generator, s_options));
        Assert.Single(document.RootElement.GetProperty("descriptionFacets").EnumerateArray());
        Assert.False(document.RootElement.TryGetProperty("facets", out _));
    }

    [Theory]
    [InlineData(
        """{"$type":"app.bsky.embed.record#view","record":{"$type":"app.bsky.feed.defs#generatorView","uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.generator/test","cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu","did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","creator":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"},"displayName":"Test","indexedAt":"2026-10-12T00:00:00Z"}}""",
        typeof(GeneratorView),
        "app.bsky.feed.defs#generatorView")]
    [InlineData(
        """{"$type":"app.bsky.embed.record#view","record":{"$type":"app.bsky.graph.defs#listView","uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.graph.list/test","cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu","creator":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"},"name":"Test","purpose":"app.bsky.graph.defs#curatelist","indexedAt":"2024-01-01T00:00:00.000Z"}}""",
        typeof(ListView),
        "app.bsky.graph.defs#listView")]
    [InlineData(
        """{"$type":"app.bsky.embed.record#view","record":{"$type":"app.bsky.labeler.defs#labelerView","uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.labeler.service/self","cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu","creator":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"},"indexedAt":"2026-10-12T00:00:00Z"}}""",
        typeof(LabelerView),
        "app.bsky.labeler.defs#labelerView")]
    [InlineData(
        """{"$type":"app.bsky.embed.record#view","record":{"$type":"app.bsky.graph.defs#starterPackViewBasic","uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.graph.starterpack/test","cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu","record":{},"creator":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"},"indexedAt":"2026-10-12T00:00:00Z"}}""",
        typeof(StarterPackViewBasic),
        "app.bsky.graph.defs#starterPackViewBasic")]
    public void EmbeddedRecordViewsRetainKnownViewTypes(string json, Type expectedType, string expectedDiscriminator)
    {
        EmbeddedView? embeddedView = JsonSerializer.Deserialize<EmbeddedView>(json, s_options);

        EmbeddedRecordView recordView = Assert.IsType<EmbeddedRecordView>(embeddedView);
        Assert.IsType(expectedType, recordView.Record);

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(embeddedView, s_options));
        Assert.Equal(expectedDiscriminator, document.RootElement.GetProperty("record").GetProperty("$type").GetString());
    }

    [Fact]
    public void GalleryViewItemsWriteKnownAndPreserveUnknownDiscriminators()
    {
        const string futureDiscriminator = "app.bsky.embed.gallery#viewFutureItem";
        const string json = """
            {"$type":"app.bsky.embed.gallery#view","items":[
            {"$type":"app.bsky.embed.gallery#viewImage","thumbnail":"/thumb","fullsize":"/fullsize","alt":"alt",
            "aspectRatio":{"width":1,"height":1},"futureImageField":{"value":42}},
            {"$type":"app.bsky.embed.gallery#viewFutureItem","futureProperty":{"nested":[1,false,null]}}]}
            """;

        idunno.Bluesky.Embed.Gallery.View? gallery = JsonSerializer.Deserialize<idunno.Bluesky.Embed.Gallery.View>(json, s_options);

        Assert.NotNull(gallery);
        idunno.Bluesky.Embed.Gallery.ViewImage image = Assert.IsType<idunno.Bluesky.Embed.Gallery.ViewImage>(gallery.Items.First());
        Assert.Equal("alt", image.AltText);
        Assert.Equal("app.bsky.embed.gallery#viewImage", image.TypeDiscriminator);
        Assert.Equal(42, image.ExtensionData?["futureImageField"].GetProperty("value").GetInt32());
        idunno.Bluesky.Embed.Gallery.UnknownGalleryViewItem unknownItem = Assert.IsType<idunno.Bluesky.Embed.Gallery.UnknownGalleryViewItem>(gallery.Items.Last());
        Assert.Equal(futureDiscriminator, unknownItem.TypeDiscriminator);

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(gallery, s_options));
        JsonElement[] items = [.. document.RootElement.GetProperty("items").EnumerateArray()];
        Assert.Equal("app.bsky.embed.gallery#viewImage", items[0].GetProperty("$type").GetString());
        Assert.Equal(42, items[0].GetProperty("futureImageField").GetProperty("value").GetInt32());
        Assert.Equal(futureDiscriminator, items[1].GetProperty("$type").GetString());
        Assert.Equal("[1,false,null]", items[1].GetProperty("futureProperty").GetProperty("nested").GetRawText());
    }

    [Fact]
    public void GalleryViewAcceptsEmptyItemsAndRejectsNullItems()
    {
        idunno.Bluesky.Embed.Gallery.View empty = new([]);
        Assert.Empty(empty.Items);
        Assert.Empty(new idunno.Bluesky.Embed.Gallery.View().Items);
        Assert.Throws<ArgumentException>(() => new idunno.Bluesky.Embed.Gallery.View([null!]));
        Assert.Throws<ArgumentException>(() => empty with { Items = [null!] });
    }

    [Theory]
    [InlineData("""{"$type":"app.bsky.richtext.facet#tag","tag":""}""", typeof(TagFacetFeature))]
    [InlineData("""{"$type":"app.bsky.richtext.facet#mention","did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"}""", typeof(MentionFacetFeature))]
    [InlineData("""{"$type":"app.bsky.richtext.facet#link","uri":"https://example.com"}""", typeof(LinkFacetFeature))]
    [InlineData("""{"$type":"app.example.facet#future","extra":{"value":1,"items":[false,null]}}""", typeof(FacetFeature))]
    public void FacetFeaturesPreserveTheirDiscriminatorsAndValues(string json, Type expectedType)
    {
        FacetFeature? feature = JsonSerializer.Deserialize<FacetFeature>(json, s_options);

        Assert.NotNull(feature);
        Assert.IsType(expectedType, feature);
        using JsonDocument original = JsonDocument.Parse(json);
        using JsonDocument roundTrip = JsonDocument.Parse(JsonSerializer.Serialize(feature, s_options));
        Assert.Equal(original.RootElement.GetRawText(), roundTrip.RootElement.GetRawText());
    }

    [Fact]
    public void ChatJoinLinkEmbedsDeserializeAndRoundTrip()
    {
        const string json = """
            {"id":"","rev":"","text":"","sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},
            "sentAt":"2026-10-12T00:00:00Z","embed":{"$type":"chat.bsky.embed.joinLink#view",
            "joinLinkPreview":{"$type":"chat.bsky.group.defs#invalidJoinLinkPreviewView","code":""}}}
            """;
        MessageView? message = JsonSerializer.Deserialize<MessageView>(json, s_options);

        Assert.NotNull(message);
        Assert.Null(message.Embed);
        Chat.Embed.JoinLinkView embed = Assert.IsType<Chat.Embed.JoinLinkView>(message.EmbeddedView);
        Assert.IsType<Chat.Group.InvalidJoinLinkPreviewView>(embed.JoinLinkPreview);
        MessageView? roundTrip = JsonSerializer.Deserialize<MessageView>(JsonSerializer.Serialize(message, s_options), s_options);
        Assert.NotNull(roundTrip);
        Assert.IsType<Chat.Embed.JoinLinkView>(roundTrip.EmbeddedView);
    }

    [Theory]
    [InlineData(typeof(CreateMessage), """
        {"$type":"chat.bsky.convo.defs#logCreateMessage","convoId":"","rev":"",
        "message":{"$type":"chat.bsky.convo.defs#messageView","id":"","rev":"","text":"",
        "sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z"}}
        """)]
    [InlineData(typeof(AddReaction), """
        {"$type":"chat.bsky.convo.defs#logAddReaction","convoId":"","rev":"",
        "message":{"$type":"chat.bsky.convo.defs#messageView","id":"","rev":"","text":"",
        "sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z"},
        "reaction":{"value":"x","sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"createdAt":"2026-10-12T00:00:00Z"}}
        """)]
    [InlineData(typeof(RemoveReaction), """
        {"$type":"chat.bsky.convo.defs#logRemoveReaction","convoId":"","rev":"",
        "message":{"$type":"chat.bsky.convo.defs#messageView","id":"","rev":"","text":"",
        "sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z"},
        "reaction":{"value":"x","sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"createdAt":"2026-10-12T00:00:00Z"}}
        """)]
    public void ChatLogVariantsAllowOmittedRelatedProfiles(Type type, string json)
    {
        MessageRelatedProfilesLogBase log = Assert.IsType<MessageRelatedProfilesLogBase>(
            JsonSerializer.Deserialize(json, type, s_options),
            exactMatch: false);

        Assert.Empty(log.RelatedProfiles);
    }

    [Fact]
    public void DeleteMessageLogBindsTheConversationIdentifier()
    {
        const string json = """
            {"$type":"chat.bsky.convo.defs#logDeleteMessage","convoId":"conversation","rev":"revision",
            "message":{"$type":"chat.bsky.convo.defs#messageView","id":"","rev":"","text":"",
            "sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z"}}
            """;

        DeleteMessage log = Assert.IsType<DeleteMessage>(JsonSerializer.Deserialize<LogBase>(json, s_options));
        Assert.Equal("conversation", log.ConversationId);
        Assert.Equal("revision", log.Revision);
        Assert.IsType<MessageView>(log.Message);
    }

    [Theory]
    [InlineData("""{"oldName":"old"}""", "old", null)]
    [InlineData("""{"newName":"new"}""", null, "new")]
    [InlineData("{}", null, null)]
    public void GroupEditSystemMessagesAllowOmittedNames(string json, string? oldName, string? newName)
    {
        EditGroupSystemMessage? message = JsonSerializer.Deserialize<EditGroupSystemMessage>(json, s_options);

        Assert.NotNull(message);
        Assert.Equal(oldName, message.OldName);
        Assert.Equal(newName, message.NewName);
    }

    [Fact]
    public void OpenLexiconUnionsRetainKnownAndUnknownDiscriminators()
    {
        AssertOpenUnionRoundTrip<ReasonBase>(
            """{"$type":"app.bsky.feed.defs#reasonPin"}""",
            typeof(ReasonPin),
            "app.bsky.feed.defs#reasonPin");
        AssertOpenUnionRoundTrip<ReasonBase>(
            """{"$type":"app.example.feed#futureReason","detail":{"value":1}}""",
            typeof(ReasonBase),
            "app.example.feed#futureReason");

        AssertOpenUnionRoundTrip<idunno.Bluesky.Feed.Gates.ThreadGateRule>(
            """{"$type":"app.bsky.feed.threadgate#mentionRule"}""",
            typeof(idunno.Bluesky.Feed.Gates.MentionRule),
            "app.bsky.feed.threadgate#mentionRule");
        AssertOpenUnionRoundTrip<idunno.Bluesky.Feed.Gates.ThreadGateRule>(
            """{"$type":"app.example.feed#futureThreadRule","detail":true}""",
            typeof(idunno.Bluesky.Feed.Gates.ThreadGateRule),
            "app.example.feed#futureThreadRule");

        AssertOpenUnionRoundTrip<idunno.Bluesky.Feed.Gates.PostGateRule>(
            """{"$type":"app.bsky.feed.postgate#disableRule"}""",
            typeof(idunno.Bluesky.Feed.Gates.DisableEmbeddingRule),
            "app.bsky.feed.postgate#disableRule");
        AssertOpenUnionRoundTrip<idunno.Bluesky.Feed.Gates.PostGateRule>(
            """{"$type":"app.example.feed#futurePostRule","detail":true}""",
            typeof(idunno.Bluesky.Feed.Gates.PostGateRule),
            "app.example.feed#futurePostRule");

        AssertOpenUnionRoundTrip<idunno.Bluesky.Chat.Actor.MemberKind>(
            """{"$type":"chat.bsky.actor.defs#directConvoMember"}""",
            typeof(idunno.Bluesky.Chat.Actor.DirectConversationMember),
            "chat.bsky.actor.defs#directConvoMember");
        AssertOpenUnionRoundTrip<idunno.Bluesky.Chat.Actor.MemberKind>(
            """{"$type":"chat.bsky.actor.defs#futureConvoMember","detail":true}""",
            typeof(idunno.Bluesky.Chat.Actor.MemberKind),
            "chat.bsky.actor.defs#futureConvoMember");

        AssertOpenUnionRoundTrip<ConversationKind>(
            """{"$type":"chat.bsky.convo.defs#directConvo"}""",
            typeof(DirectConversation),
            "chat.bsky.convo.defs#directConvo");
        AssertOpenUnionRoundTrip<ConversationKind>(
            """{"$type":"chat.bsky.convo.defs#futureConvoKind","detail":true}""",
            typeof(ConversationKind),
            "chat.bsky.convo.defs#futureConvoKind");

        AssertOpenUnionRoundTrip<SystemMessage>(
            """{"$type":"chat.bsky.convo.defs#systemMessageDataLockConvo","lockedBy":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"}}""",
            typeof(LockConversationSystemMessage),
            "chat.bsky.convo.defs#systemMessageDataLockConvo");
        AssertOpenUnionRoundTrip<SystemMessage>(
            """{"$type":"chat.bsky.convo.defs#systemMessageDataFuture","detail":true}""",
            typeof(SystemMessage),
            "chat.bsky.convo.defs#systemMessageDataFuture");

        AssertOpenUnionRoundTrip<LogBase>(
            """{"$type":"chat.bsky.convo.defs#logCreateMessage","convoId":"","rev":"","message":{"$type":"chat.bsky.convo.defs#messageView","id":"","rev":"","text":"","sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z"}}""",
            typeof(CreateMessage),
            "chat.bsky.convo.defs#logCreateMessage");
        AssertOpenUnionRoundTrip<LogBase>(
            """{"$type":"chat.bsky.convo.defs#logFutureEvent","convoId":"conversation","rev":"revision","future":true}""",
            typeof(LogBase),
            "chat.bsky.convo.defs#logFutureEvent");

        AssertOpenUnionRoundTrip<ConversationViewBase>(
            """{"$type":"chat.bsky.convo.defs#futureConvoView","future":true}""",
            typeof(ConversationViewBase),
            "chat.bsky.convo.defs#futureConvoView");
    }

    [Theory]
    [InlineData(typeof(EmbeddedBase))]
    [InlineData(typeof(EmbeddedMediaBase))]
    [InlineData(typeof(EmbeddedView))]
    [InlineData(typeof(idunno.Bluesky.Embed.View))]
    [InlineData(typeof(idunno.Bluesky.View))]
    [InlineData(typeof(PostViewBase))]
    [InlineData(typeof(RelationshipType))]
    [InlineData(typeof(Chat.Group.JoinLinkPreviewViewBase))]
    [InlineData(typeof(Unspecced.ThreadItemValue))]
    public void ReachableOpenUnionsPreserveUnknownDiscriminatorsAndPayloads(Type unionType)
    {
        const string json = """{"$type":"app.example.future#variant","nested":{"items":[1,false,null]}}""";

        object? value = JsonSerializer.Deserialize(json, unionType, s_options);
        Assert.IsType(unionType, value);
        using JsonDocument original = JsonDocument.Parse(json);
        using JsonDocument roundTrip = JsonDocument.Parse(JsonSerializer.Serialize(value, unionType, s_options));
        Assert.True(JsonElement.DeepEquals(original.RootElement, roundTrip.RootElement));
    }

    [Theory]
    [InlineData(typeof(Chat.Embed.JoinLink), """{"code":"example"}""")]
    [InlineData(typeof(Chat.Group.JoinLinkView), """{"code":"example","enabledStatus":"enabled","requireApproval":true,"joinRule":"open","createdAt":"2026-10-12T00:00:00Z"}""")]
    [InlineData(typeof(Embed.External.ArticleView), """{"uri":"https://example.com","title":"title","description":"description"}""")]
    public void ConcreteViewsAndRecordsAcceptTheirFieldsWithoutAUnionDiscriminator(Type valueType, string json)
    {
        object? value = JsonSerializer.Deserialize(json, valueType, s_options);

        Assert.IsType(valueType, value);
    }

    [Fact]
    public void NormalizingAnUnknownUnionDoesNotRequireAConcreteSiblingDiscriminator()
    {
        JsonSerializerOptions options = BlueskyJsonSerializerOptions.CreateReadOptions(configured =>
        {
            configured.TypeInfoResolverChain.Insert(0, ConsumerOpenUnionContext.Default);
            configured.ReferenceHandler = ReferenceHandler.Preserve;
        });
        const string json = """
            {"first":{"$type":"app.example.feed#futureRule","nested":{"value":1}},"second":{"code":"example"}}
            """;

        ConsumerConcreteEnvelope? envelope = JsonSerializer.Deserialize<ConsumerConcreteEnvelope>(json, options);

        Assert.NotNull(envelope);
        Assert.Equal("app.example.feed#futureRule", envelope.First?.ExtensionData?["$type"].GetString());
        Assert.Equal("example", envelope.Second?.Code);
    }

    [Fact]
    public void NestedOpenUnionsPreserveUnknownVariantsThroughContainingObjects()
    {
        const string future = """{"$type":"app.example.future#variant","nested":{"items":[1,false,null]}}""";
        string embeddedJson = $$"""{"$type":"app.bsky.embed.record#view","record":{{future}}}""";
        string messageJson = $$"""
            {"id":"","rev":"","text":"","sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},
            "sentAt":"2026-10-12T00:00:00Z","embed":{{future}}}
            """;
        string previewsJson = $$"""{"joinLinkPreviews":[{{future}}]}""";

        EmbeddedView embedded = Assert.IsType<EmbeddedRecordView>(JsonSerializer.Deserialize<EmbeddedView>(embeddedJson, s_options));
        MessageView message = Assert.IsType<MessageView>(JsonSerializer.Deserialize<MessageView>(messageJson, s_options));
        GetJoinLinkPreviewsResponse previews = Assert.IsType<GetJoinLinkPreviewsResponse>(
            JsonSerializer.Deserialize<GetJoinLinkPreviewsResponse>(previewsJson, s_options));

        using JsonDocument expected = JsonDocument.Parse(future);
        using JsonDocument serializedEmbed = JsonDocument.Parse(JsonSerializer.Serialize(embedded, s_options));
        using JsonDocument serializedMessage = JsonDocument.Parse(JsonSerializer.Serialize(message, s_options));
        using JsonDocument serializedPreviews = JsonDocument.Parse(JsonSerializer.Serialize(previews, s_options));
        Assert.True(JsonElement.DeepEquals(expected.RootElement, serializedEmbed.RootElement.GetProperty("record")));
        Assert.True(JsonElement.DeepEquals(expected.RootElement, serializedMessage.RootElement.GetProperty("embed")));
        Assert.True(JsonElement.DeepEquals(expected.RootElement, serializedPreviews.RootElement.GetProperty("joinLinkPreviews")[0]));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void RecordWithMediaViewReadsItsConcreteRecordReference(bool includeRecordDiscriminator, bool unknownInnerRecord)
    {
        string discriminator = includeRecordDiscriminator ? "\"$type\":\"app.bsky.embed.record#view\"," : string.Empty;
        string innerRecord = unknownInnerRecord
            ? """{"$type":"app.example.embed#futureView","nested":{"items":[1,false,null]}}"""
            : """
                {"$type":"app.bsky.embed.record#viewNotFound",
                "uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/example","notFound":true}
                """;
        string json = $$$"""
            {"$type":"app.bsky.embed.recordWithMedia#view",
            "record":{ {{{discriminator}}} "record":{{{innerRecord}}}},
            "media":{"$type":"app.bsky.embed.gallery#view","items":[]}}
            """;

        EmbeddedRecordWithMediaView view = Assert.IsType<EmbeddedRecordWithMediaView>(
            JsonSerializer.Deserialize<EmbeddedView>(json, s_options));
        EmbeddedRecordView record = Assert.IsType<EmbeddedRecordView>(view.Record);
        Assert.IsType(unknownInnerRecord ? typeof(View) : typeof(ViewNotFound), record.Record);
        Assert.Same(record, ((EmbeddedRecordView)view).Record);
        Assert.IsType<idunno.Bluesky.Embed.Gallery.View>(view.Media);

        string serialized = JsonSerializer.Serialize<EmbeddedView>(view, s_options);
        using JsonDocument original = JsonDocument.Parse(innerRecord);
        using JsonDocument roundTrip = JsonDocument.Parse(serialized);
        Assert.True(JsonElement.DeepEquals(original.RootElement, roundTrip.RootElement.GetProperty("record").GetProperty("record")));
        EmbeddedRecordWithMediaView reread = Assert.IsType<EmbeddedRecordWithMediaView>(
            JsonSerializer.Deserialize<EmbeddedView>(serialized, s_options));
        Assert.IsType(unknownInnerRecord ? typeof(View) : typeof(ViewNotFound), reread.Record.Record);
    }

    [Fact]
    public void JoinLinkPreviewConstructorsAcceptEmptyStringsAndRejectNulls()
    {
        Assert.Equal(string.Empty, new Chat.Group.InvalidJoinLinkPreviewView(string.Empty).Code);
        Assert.Equal(string.Empty, new Chat.Group.DisabledJoinLinkPreviewView(string.Empty).Code);
        Assert.Throws<ArgumentNullException>("code", () => new Chat.Group.InvalidJoinLinkPreviewView(null!));
        Assert.Throws<ArgumentNullException>("code", () => new Chat.Group.DisabledJoinLinkPreviewView(null!));
    }

    [Fact]
    public void EmbeddedRecordViewsRequireInitializedValues()
    {
        EmbeddedRecordView record = new(new View());
        EmbeddedRecordWithMediaView view = new(record, new idunno.Bluesky.Embed.Gallery.View());

        Assert.Same(record, view.Record);
        Assert.Same(record, ((EmbeddedRecordView)view).Record);
        Assert.Throws<InvalidOperationException>(() => new EmbeddedRecordView().Record);
        Assert.Throws<InvalidOperationException>(() => new EmbeddedRecordWithMediaView().Record);
        Assert.Throws<InvalidOperationException>(() => new EmbeddedRecordWithMediaView().Media);
        Assert.Throws<ArgumentNullException>("record", () => new EmbeddedRecordView(null!));
        Assert.Throws<ArgumentNullException>("record", () => new EmbeddedRecordWithMediaView(null!, view.Media));
        Assert.Throws<ArgumentNullException>("media", () => new EmbeddedRecordWithMediaView(record, null!));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<EmbeddedView>(
            """{"$type":"app.bsky.embed.recordWithMedia#view","media":{"$type":"app.bsky.embed.gallery#view","items":[]}}""",
            s_options));
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<EmbeddedView>(
            """{"$type":"app.bsky.embed.recordWithMedia#view","record":null,"media":{"$type":"app.bsky.embed.gallery#view","items":[]}}""",
            s_options));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RecordWithMediaViewPreservesReferencesAcrossItsNestedRecord(bool separateWriteOptions)
    {
        static void Configure(JsonSerializerOptions configured)
        {
            configured.TypeInfoResolverChain.Insert(0, ConsumerOpenUnionContext.Default);
            configured.ReferenceHandler = ReferenceHandler.Preserve;
        }

        JsonSerializerOptions readOptions = BlueskyJsonSerializerOptions.CreateReadOptions(Configure);
        JsonSerializerOptions writeOptions = separateWriteOptions ? BlueskyJsonSerializerOptions.CreateWriteOptions(Configure) : readOptions;
        View shared = JsonSerializer.Deserialize<View>(
            """{"$type":"app.example.embed#futureView","nested":{"items":[1,false,null]}}""", readOptions)!;
        ConsumerEmbeddedReferenceEnvelope input = new()
        {
            Embed = new EmbeddedRecordWithMediaView(new EmbeddedRecordView(shared), new idunno.Bluesky.Embed.Gallery.View()),
            Shared = shared
        };

        string json = JsonSerializer.Serialize(input, writeOptions);
        ConsumerEmbeddedReferenceEnvelope? output = JsonSerializer.Deserialize<ConsumerEmbeddedReferenceEnvelope>(json, readOptions);

        Assert.NotNull(output);
        EmbeddedRecordWithMediaView embed = Assert.IsType<EmbeddedRecordWithMediaView>(output.Embed);
        Assert.Same(embed.Record.Record, output.Shared);
        Assert.Equal("app.example.embed#futureView", output.Shared!.ExtensionData!["$type"].GetString());
        Assert.Contains("\"$ref\"", json, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GalleryViewItemsAreWrittenInlineWhenReferencesArePreserved(bool separateWriteOptions)
    {
        static void Configure(JsonSerializerOptions configured)
        {
            configured.TypeInfoResolverChain.Insert(0, ConsumerOpenUnionContext.Default);
            configured.ReferenceHandler = ReferenceHandler.Preserve;
        }

        JsonSerializerOptions readOptions = BlueskyJsonSerializerOptions.CreateReadOptions(Configure);
        JsonSerializerOptions writeOptions = separateWriteOptions ? BlueskyJsonSerializerOptions.CreateWriteOptions(Configure) : readOptions;
        idunno.Bluesky.Embed.Gallery.View source = JsonSerializer.Deserialize<idunno.Bluesky.Embed.Gallery.View>(
            """
            {"items":[
            {"$type":"app.bsky.embed.gallery#viewImage","thumbnail":"/thumb","fullsize":"/fullsize","alt":"alt","aspectRatio":{"width":1,"height":1}},
            {"$type":"app.bsky.embed.gallery#viewFutureItem","futureProperty":true}]}
            """,
            s_options)!;
        idunno.Bluesky.Embed.Gallery.ViewImage image = Assert.IsType<idunno.Bluesky.Embed.Gallery.ViewImage>(source.Items.First());
        source.Items.Add(image);
        ConsumerGalleryReferenceEnvelope input = new() { Gallery = source, SameGallery = source };

        string json = JsonSerializer.Serialize(input, writeOptions);
        ConsumerGalleryReferenceEnvelope? output = JsonSerializer.Deserialize<ConsumerGalleryReferenceEnvelope>(json, readOptions);

        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement[] items = [.. document.RootElement.GetProperty("gallery").GetProperty("items").GetProperty("$values").EnumerateArray()];
        Assert.Equal(3, items.Length);
        Assert.Equal("2", document.RootElement.GetProperty("sameGallery").GetProperty("$ref").GetString());
        Assert.All(items, item => Assert.False(item.TryGetProperty("$id", out _) || item.TryGetProperty("$ref", out _)));
        Assert.Equal("app.bsky.embed.gallery#viewImage", items[2].GetProperty("$type").GetString());
        Assert.NotNull(output);
        Assert.Same(output.Gallery, output.SameGallery);
        idunno.Bluesky.Embed.Gallery.IGalleryViewItem[] outputItems = [.. output.Gallery!.Items];
        Assert.Equal("alt", Assert.IsType<idunno.Bluesky.Embed.Gallery.ViewImage>(outputItems[0]).AltText);
        Assert.Equal("app.bsky.embed.gallery#viewFutureItem", Assert.IsType<idunno.Bluesky.Embed.Gallery.UnknownGalleryViewItem>(outputItems[1]).TypeDiscriminator);
        Assert.Equal("alt", Assert.IsType<idunno.Bluesky.Embed.Gallery.ViewImage>(outputItems[2]).AltText);
        Assert.NotSame(outputItems[0], outputItems[2]);
    }

    [Theory]
    [InlineData("""{"$id":"9","$type":"app.bsky.embed.gallery#viewImage","thumbnail":"/t","fullsize":"/f","alt":"a","aspectRatio":{"width":1,"height":1}}""")]
    [InlineData("""{"$ref":"1"}""")]
    [InlineData("""{"$type":"app.bsky.embed.gallery#viewFutureItem","$id":"9"}""")]
    public void GalleryViewItemsRejectReferenceMetadataWhenReferencesArePreserved(string item)
    {
        JsonSerializerOptions options = BlueskyJsonSerializerOptions.CreateReadOptions(configured =>
        {
            configured.TypeInfoResolverChain.Insert(0, ConsumerOpenUnionContext.Default);
            configured.ReferenceHandler = ReferenceHandler.Preserve;
        });

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<idunno.Bluesky.Embed.Gallery.View>(
            $$"""{"$id":"1","items":[{{item}}]}""",
            options));
    }

    [Theory]
    [InlineData("""{"$type":"app.bsky.embed.gallery#viewImage","thumbnail":"/t","fullsize":"/f","alt":"a","aspectRatio":{"width":1,"height":1},"$id":"9"}""")]
    [InlineData("""{"$type":"app.bsky.embed.gallery#viewFutureItem","$ref":"1"}""")]
    public void GalleryViewItemsReadWithoutReferencesCannotBeWrittenWithStaleReferenceMetadata(string item)
    {
        idunno.Bluesky.Embed.Gallery.View gallery = JsonSerializer.Deserialize<idunno.Bluesky.Embed.Gallery.View>($$"""{"items":[{{item}}]}""", s_options)!;
        JsonSerializerOptions options = BlueskyJsonSerializerOptions.CreateWriteOptions(configured =>
        {
            configured.TypeInfoResolverChain.Insert(0, ConsumerOpenUnionContext.Default);
            configured.ReferenceHandler = ReferenceHandler.Preserve;
        });

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(gallery, options));
        Assert.Contains("\"$", JsonSerializer.Serialize(gallery, s_options), StringComparison.Ordinal);
    }

    [Fact]
    public void ThreadGateRuleSupportsAConsumerOwnedSourceGeneratedContext()
    {
        JsonSerializerOptions options = new() { TypeInfoResolver = ConsumerOpenUnionContext.Default };
        const string json = """{"$type":"app.bsky.feed.threadgate#mentionRule"}""";

        ThreadGateRule? rule = JsonSerializer.Deserialize<ThreadGateRule>(json, options);

        Assert.IsType<MentionRule>(rule);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(rule, options));
        Assert.Equal("app.bsky.feed.threadgate#mentionRule", document.RootElement.GetProperty("$type").GetString());
    }

    [Theory]
    [InlineData(false, """{"$type":"app.bsky.feed.threadgate#mentionRule"}""", typeof(MentionRule))]
    [InlineData(false, """{"$type":"app.example.feed#futureRule","nested":{"items":[1,null]}}""", typeof(ThreadGateRule))]
    [InlineData(true, """{"$type":"app.bsky.feed.threadgate#mentionRule"}""", typeof(MentionRule))]
    [InlineData(true, """{"$type":"app.example.feed#futureRule","nested":{"items":[1,null]}}""", typeof(ThreadGateRule))]
    public void OpenUnionWorksWithConsumerGeneratedContractsAndSdkOptions(bool useAgent, string json, Type expectedType)
    {
        JsonOptions customOptions = new();
        customOptions.JsonSerializerOptions.TypeInfoResolverChain.Insert(0, ConsumerOpenUnionContext.Default);
        using BlueskyAgent agent = new(new BlueskyAgentOptions(loggerFactory: null, httpJsonOptions: customOptions));
        JsonSerializerOptions options = useAgent
            ? agent.JsonOptions.JsonSerializerOptions
            : BlueskyJsonSerializerOptions.Create(configured => configured.TypeInfoResolverChain.Insert(0, ConsumerOpenUnionContext.Default));

        ThreadGateRule rule = Assert.IsType<ThreadGateRule>(
            JsonSerializer.Deserialize<ThreadGateRule>(json, options), exactMatch: false);
        Assert.IsType(expectedType, rule);
        using JsonDocument original = JsonDocument.Parse(json);
        using JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(rule, options));
        Assert.Equal(original.RootElement.GetProperty("$type").GetString(), serialized.RootElement.GetProperty("$type").GetString());
        if (expectedType == typeof(ThreadGateRule))
        {
            Assert.True(JsonElement.DeepEquals(original.RootElement, serialized.RootElement));
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void OpenUnionPreservesSharedReferencesWithConsumerGeneratedContracts(bool unknown, bool separateWriteOptions)
    {
        static void Configure(JsonSerializerOptions configured)
        {
            configured.TypeInfoResolverChain.Insert(0, ConsumerOpenUnionContext.Default);
            configured.ReferenceHandler = ReferenceHandler.Preserve;
        }

        JsonSerializerOptions options = BlueskyJsonSerializerOptions.CreateReadOptions(Configure);
        JsonSerializerOptions writeOptions = separateWriteOptions ? BlueskyJsonSerializerOptions.CreateWriteOptions(Configure) : options;
        ThreadGateRule rule = unknown
            ? JsonSerializer.Deserialize<ThreadGateRule>(
                """{"$type":"app.example.feed#futureRule","nested":{"items":[1,null]}}""", options)!
            : new MentionRule();
        ConsumerUnionEnvelope value = new() { First = rule, Second = rule };

        string json = JsonSerializer.Serialize(value, writeOptions);
        ConsumerUnionEnvelope? roundTrip = JsonSerializer.Deserialize<ConsumerUnionEnvelope>(json, options);

        Assert.NotNull(roundTrip);
        Assert.IsType(unknown ? typeof(ThreadGateRule) : typeof(MentionRule), roundTrip.First);
        Assert.Same(roundTrip.First, roundTrip.Second);
        Assert.Contains("\"$ref\"", json, StringComparison.Ordinal);
        if (unknown)
        {
            Assert.Equal("app.example.feed#futureRule", roundTrip.First!.ExtensionData!["$type"].GetString());
            Assert.Equal("[1,null]", roundTrip.First.ExtensionData["nested"].GetProperty("items").GetRawText());
        }
    }

    [Theory]
    [InlineData("""{"$id":"1","first":{"$id":"2","$type":"app.bsky.feed.threadgate#mentionRule"},"second":{"$ref":"2"}}""", typeof(MentionRule))]
    [InlineData("""{"$id":"1","first":{"$id":"2","$type":"app.example.feed#futureRule","value":1},"second":{"$ref":"2"}}""", typeof(ThreadGateRule))]
    public void OpenUnionResolvesIncomingReferenceMetadata(string json, Type expectedType)
    {
        JsonSerializerOptions options = BlueskyJsonSerializerOptions.CreateReadOptions(configured =>
        {
            configured.TypeInfoResolverChain.Insert(0, ConsumerOpenUnionContext.Default);
            configured.ReferenceHandler = ReferenceHandler.Preserve;
        });

        ConsumerUnionEnvelope? result = JsonSerializer.Deserialize<ConsumerUnionEnvelope>(json, options);

        Assert.NotNull(result);
        Assert.IsType(expectedType, result.First);
        Assert.Same(result.First, result.Second);
    }

    [Theory]
    [InlineData(typeof(ReasonBase), "{}")]
    [InlineData(typeof(ThreadGateRule), """{"$type":null}""")]
    [InlineData(typeof(LogBase), """{"$type":1,"convoId":"c","rev":"r"}""")]
    [InlineData(typeof(LogBase), """{"$type":"future","rev":"r"}""")]
    [InlineData(typeof(LogBase), """{"$type":"future","convoId":"c"}""")]
    [InlineData(typeof(LogBase), """{"$type":"future","convoId":null,"rev":"r"}""")]
    [InlineData(typeof(LogBase), """{"$type":"future","convoId":"c","rev":null}""")]
    [InlineData(typeof(EmbeddedBase), "{}")]
    [InlineData(typeof(idunno.Bluesky.View), """{"$type":null}""")]
    public void OpenUnionRejectsMissingOrInvalidRequiredFields(Type unionType, string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, unionType, s_options));
    }

    [Theory]
    [InlineData(typeof(ReasonBase))]
    [InlineData(typeof(ThreadGateRule))]
    [InlineData(typeof(PostGateRule))]
    [InlineData(typeof(Chat.Actor.MemberKind))]
    [InlineData(typeof(ConversationKind))]
    [InlineData(typeof(SystemMessage))]
    [InlineData(typeof(LogBase))]
    [InlineData(typeof(ConversationViewBase))]
    public void OpenUnionVariantsHaveSourceGeneratedMetadata(Type unionType)
    {
        JsonTypeInfo? root = SourceGenerationContext.Default.GetTypeInfo(unionType);
        Assert.NotNull(root?.PolymorphismOptions);

        foreach (JsonDerivedType variant in root.PolymorphismOptions.DerivedTypes)
        {
            Assert.NotNull(SourceGenerationContext.Default.GetTypeInfo(variant.DerivedType));
            Assert.NotNull(s_options.GetTypeInfo(variant.DerivedType));
        }
    }

    [Theory]
    [InlineData(typeof(ReasonBase), """{"$type":"future","value":1,"value":2}""")]
    [InlineData(typeof(LogBase), """{"$type":"future","convoId":"c","rev":"r","value":1,"value":2}""")]
    public void UnknownUnionVariantsRejectDuplicatePropertiesAsInvalidJson(Type unionType, string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, unionType, s_options));
    }

    private static void AssertOpenUnionRoundTrip<TBase>(string json, Type expectedType, string expectedDiscriminator)
        where TBase : class
    {
        TBase? value = JsonSerializer.Deserialize<TBase>(json, s_options);

        Assert.NotNull(value);
        Assert.IsType(expectedType, value, exactMatch: false);

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(value, s_options));
        Assert.Equal(expectedDiscriminator, document.RootElement.GetProperty("$type").GetString());
        if (expectedType == typeof(TBase))
        {
            using JsonDocument original = JsonDocument.Parse(json);
            Assert.True(JsonElement.DeepEquals(original.RootElement, document.RootElement));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ChatMessageAdaptersPreserveExtraFieldsAndRecordEmbeds(bool useBase)
    {
        const string json = """
            {"$type":"chat.bsky.convo.defs#messageView","id":"","rev":"","text":"",
            "sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},"sentAt":"2026-10-12T00:00:00Z",
            "future":{"items":[1,false,null]},
            "embed":{"$type":"app.bsky.embed.record#view","record":{"$type":"app.bsky.embed.record#viewNotFound",
            "uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","notFound":true}}}
            """;
        MessageView? message = useBase
            ? Assert.IsType<MessageView>(JsonSerializer.Deserialize<MessageViewBase>(json, s_options))
            : JsonSerializer.Deserialize<MessageView>(json, s_options);

        Assert.NotNull(message);
        Assert.IsType<EmbeddedRecordView>(message.Embed);
        Assert.Same(message.Embed, message.EmbeddedView);
        string serialized = useBase
            ? JsonSerializer.Serialize<MessageViewBase>(message, s_options)
            : JsonSerializer.Serialize(message, s_options);
        using JsonDocument document = JsonDocument.Parse(serialized);
        Assert.Equal("""{"items":[1,false,null]}""", document.RootElement.GetProperty("future").GetRawText());
        Assert.Equal("app.bsky.embed.record#view", document.RootElement.GetProperty("embed").GetProperty("$type").GetString());
    }

    [Fact]
    public void UnknownMessageViewsPreserveTheirDiscriminatorsAndFields()
    {
        const string json = """{"$type":"chat.example.defs#futureMessage","extra":{"items":[1,false,null]}}""";
        MessageViewBase? message = JsonSerializer.Deserialize<MessageViewBase>(json, s_options);

        Assert.NotNull(message);
        Assert.Equal(json, JsonSerializer.Serialize(message, s_options));
    }

    [Fact]
    public void DeclarationDispatchWorksForConcreteBaseAndEnvelopeReads()
    {
        const string json = """{"$type":"chat.bsky.actor.declaration","allowIncoming":""}""";

        Chat.Actor.Declaration? declaration = JsonSerializer.Deserialize<Chat.Actor.Declaration>(json, s_options);
        Assert.NotNull(declaration);
        Assert.IsType<Chat.Actor.Declaration>(JsonSerializer.Deserialize<BlueskyRecord>(json, s_options));
        string envelopeJson = $$"""
            {"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/chat.bsky.actor.declaration/self",
            "cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu","value":{{json}}}
            """;
        Assert.NotNull(JsonSerializer.Deserialize<AtProtoRepositoryRecord<Chat.Actor.Declaration>>(envelopeJson, s_options));
        using JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(declaration, s_options));
        Assert.Equal("chat.bsky.actor.declaration", serialized.RootElement.GetProperty("$type").GetString());
    }

    [Fact]
    public void ProfileAssociatedWritesTheExactFeedgensPropertyName()
    {
        ProfileAssociated? associated = JsonSerializer.Deserialize<ProfileAssociated>("""{"feedgens":2}""", s_options);

        Assert.NotNull(associated);
        Assert.Equal(2, associated.FeedGens);
        using JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(associated, s_options));
        Assert.Equal(2, serialized.RootElement.GetProperty("feedgens").GetInt32());
        Assert.False(serialized.RootElement.TryGetProperty("feedGens", out _));
    }

    [Fact]
    public void ViewPolymorphismMetadataResolvesAllRegisteredTypes()
    {
        Assert.NotNull(s_options.GetTypeInfo(typeof(View)));
        string json = GeneratorJson.Replace("\"displayName\"", "\"$type\":\"app.bsky.feed.defs#generatorView\",\"displayName\"", StringComparison.Ordinal);
        Assert.IsType<GeneratorView>(JsonSerializer.Deserialize<View>(json, s_options));
    }

    [Fact]
    public void LabelerViewsDeserializeThroughTheirViewBase()
    {
        string json = GeneratorJson.Replace("\"displayName\"", "\"$type\":\"app.bsky.labeler.defs#labelerView\",\"displayName\"", StringComparison.Ordinal);

        Assert.IsType<Labeler.LabelerView>(JsonSerializer.Deserialize<View>(json, s_options));
    }

    [Fact]
    public void RequiredBooleanValuesMayBeFalse()
    {
        FilterablePreference? preference = JsonSerializer.Deserialize<FilterablePreference>(
            """{"include":"all","list":false,"push":false}""", s_options);

        Assert.NotNull(preference);
        Assert.False(preference.List);
        Assert.False(preference.Push);
    }

    [Fact]
    public void AddMembersRequestUsesTheLexiconConversationField()
    {
        AddMembersRequest request = new("conversation-123", [new Did("did:plc:ewvi7nxzyoun6zhxrhs64oiz")]);

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(request, s_options));

        Assert.Equal("conversation-123", document.RootElement.GetProperty("convoId").GetString());
        Assert.False(document.RootElement.TryGetProperty("id", out _));
    }

    [Fact]
    public void OptionalChatLogAndGroupEditFieldsCanBeOmitted()
    {
        const string messageJson = """
            {"convoId":"conversation-123","rev":"revision-1","message":{"$type":"chat.bsky.convo.defs#messageView",
            "id":"message-1","rev":"revision-1","text":"hello","sender":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"},
            "sentAt":"2026-10-12T00:00:00Z"}}
            """;

        CreateMessage? message = JsonSerializer.Deserialize<CreateMessage>(messageJson, s_options);
        EditGroupSystemMessage? edit = JsonSerializer.Deserialize<EditGroupSystemMessage>("{}", s_options);

        Assert.NotNull(message);
        Assert.Empty(message.RelatedProfiles);
        Assert.NotNull(edit);
        Assert.Null(edit.OldName);
        Assert.Null(edit.NewName);
    }

    [Fact]
    public void UpdateAllReadStatusCanBeOmitted()
    {
        UpdateAllReadRequest? request = JsonSerializer.Deserialize<UpdateAllReadRequest>("{}", s_options);

        Assert.NotNull(request);
        Assert.Null(request.Status);
    }

    [Fact]
    public void BlockedPostsPreserveTheirAuthorAndRequiredFlag()
    {
        const string json = """{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","blocked":true,"author":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"}}""";
        BlockedPost? post = JsonSerializer.Deserialize<BlockedPost>(json, s_options);

        Assert.NotNull(post);
        Assert.True(post.Blocked);
        Assert.Equal("did:plc:ewvi7nxzyoun6zhxrhs64oiz", post.Author.Did.Value);
        using JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(post, s_options));
        Assert.True(serialized.RootElement.GetProperty("blocked").GetBoolean());
        Assert.Equal(post.Author.Did.Value, serialized.RootElement.GetProperty("author").GetProperty("did").GetString());
    }

    [Fact]
    public void ThreadGateViewsAllowOmittedFieldsAndPreserveUnknownRecords()
    {
        const string json = """{"record":{"$type":"app.bsky.feed.threadgate","future":true}}""";

        ThreadGateView? view = JsonSerializer.Deserialize<ThreadGateView>(json, s_options);

        Assert.NotNull(view);
        Assert.Null(view.Uri);
        Assert.Null(view.Cid);
        Assert.Null(view.Lists);
        Assert.Equal(json, JsonSerializer.Serialize(view, s_options));
    }

    [Fact]
    public void StarterPackViewsPreserveArbitraryRecordObjects()
    {
        const string json = """
            {"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.graph.starterpack/test",
            "cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu",
            "record":{"$type":"app.bsky.graph.starterpack","future":true},
            "creator":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"},
            "indexedAt":"2026-10-12T00:00:00Z"}
            """;

        StarterPackViewBasic? view = JsonSerializer.Deserialize<StarterPackViewBasic>(json, s_options);

        Assert.NotNull(view);
        Assert.True(view.Record.GetProperty("future").GetBoolean());
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(view, s_options));
        Assert.Equal("app.bsky.graph.starterpack", document.RootElement.GetProperty("record").GetProperty("$type").GetString());
        Assert.True(document.RootElement.GetProperty("record").GetProperty("future").GetBoolean());
    }

    [Theory]
    [InlineData(typeof(ViewNotFound), """{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","notFound":true}""", "notFound")]
    [InlineData(typeof(ViewDetached), """{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","detached":true}""", "detached")]
    [InlineData(typeof(ViewBlocked), """{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","blocked":true,"author":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz"}}""", "blocked")]
    [InlineData(typeof(NotFoundPost), """{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test","notFound":true}""", "notFound")]
    public void RequiredViewFlagsAreSerialized(Type type, string json, string propertyName)
    {
        object? value = JsonSerializer.Deserialize(json, type, s_options);

        Assert.NotNull(value);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(value, type, s_options));
        Assert.True(document.RootElement.GetProperty(propertyName).GetBoolean());
    }

    [Fact]
    public void OmittedOptionalCountsAndFlagsRemainAbsent()
    {
        const string postJson = """
            {"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.post/test",
            "cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu",
            "author":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"},
            "record":{"$type":"app.bsky.feed.post","text":"","createdAt":"2026-10-12T00:00:00Z"},
            "indexedAt":"2026-10-12T00:00:00Z"}
            """;

        PostView? post = JsonSerializer.Deserialize<PostView>(postJson, s_options);
        GeneratorView? generator = JsonSerializer.Deserialize<GeneratorView>(GeneratorJson, s_options);
        ProfileViewDetailed? profile = JsonSerializer.Deserialize<ProfileViewDetailed>(
            """{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"}""", s_options);
        ProfileAssociated? associated = JsonSerializer.Deserialize<ProfileAssociated>("{}", s_options);
        Assert.NotNull(post);
        Assert.Null(post.ReplyCount);
        Assert.Null(post.RepostCount);
        Assert.Null(post.LikeCount);
        Assert.Null(post.QuoteCount);
        Assert.Null(post.BookmarkCount);
        using JsonDocument postDocument = JsonDocument.Parse(JsonSerializer.Serialize(post, s_options));
        Assert.False(postDocument.RootElement.TryGetProperty("replyCount", out _));
        Assert.False(postDocument.RootElement.TryGetProperty("likeCount", out _));

        Assert.NotNull(generator);
        Assert.Null(generator.LikeCount);
        Assert.Null(generator.AcceptsInteractions);
        Assert.NotNull(profile);
        Assert.Null(profile.FollowersCount);
        Assert.Null(profile.FollowsCount);
        Assert.Null(profile.PostsCount);
        Assert.NotNull(associated);
        Assert.Null(associated.Lists);
        Assert.Null(associated.FeedGens);
        Assert.Null(associated.StarterPacks);
        Assert.Null(associated.Labeler);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void LabelerViewsPreserveAbsentAndExplicitLikeCounts(bool detailed, bool includeCount)
    {
        string json = $$"""
            {"$type":"app.bsky.labeler.defs#labelerView{{(detailed ? "Detailed" : "")}}",
            "uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.labeler.service/self",
            "cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu",
            "creator":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"},
            {{(detailed ? "\"policies\":{\"labelValues\":[]}," : "")}}
            {{(includeCount ? "\"likeCount\":0," : "")}}
            "indexedAt":"2026-10-12T00:00:00Z"}
            """;

        LabelerView? view = JsonSerializer.Deserialize<LabelerView>(json, s_options);

        Assert.NotNull(view);
        Assert.Equal(includeCount ? 0u : (uint?)null, view.LikeCount);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(view, s_options));
        Assert.Equal(includeCount, document.RootElement.TryGetProperty("likeCount", out _));
    }
}

/// <summary>
/// Provides source-generated union metadata without the SDK's resolver.
/// </summary>
[JsonSerializable(typeof(ThreadGateRule))]
[JsonSerializable(typeof(LogBase))]
[JsonSerializable(typeof(ConsumerUnionEnvelope))]
[JsonSerializable(typeof(ConsumerConcreteEnvelope))]
[JsonSerializable(typeof(ConsumerEmbeddedReferenceEnvelope))]
[JsonSerializable(typeof(ConsumerGalleryReferenceEnvelope))]
[JsonSerializable(typeof(idunno.Bluesky.Actor.ProfileViewBasic), TypeInfoPropertyName = "ActorProfileViewBasic")]
[JsonSerializable(typeof(IReadOnlyCollection<idunno.Bluesky.Actor.ProfileViewBasic>), TypeInfoPropertyName = "ActorProfileViewBasicReadOnlyCollection")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.View), TypeInfoPropertyName = "EmbedView")]
[JsonSerializable(typeof(idunno.Bluesky.View), TypeInfoPropertyName = "BlueskyView")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.Gallery.View), TypeInfoPropertyName = "EmbedGalleryView")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.External.View), TypeInfoPropertyName = "ExternalView")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.External.Source.View), TypeInfoPropertyName = "ExternalSourceView")]
[JsonSerializable(typeof(idunno.Bluesky.Chat.Group.JoinLinkView), TypeInfoPropertyName = "GroupJoinLinkView")]
[JsonSerializable(typeof(idunno.Bluesky.Actor.ViewerState), TypeInfoPropertyName = "ActorViewerState")]
[JsonSerializable(typeof(idunno.Bluesky.Chat.Actor.Declaration), TypeInfoPropertyName = "ChatActorDeclaration")]
internal sealed partial class ConsumerOpenUnionContext : JsonSerializerContext
{
}

internal sealed class ConsumerUnionEnvelope
{
    public ThreadGateRule? First { get; set; }

    public ThreadGateRule? Second { get; set; }
}

internal sealed class ConsumerConcreteEnvelope
{
    public ThreadGateRule? First { get; set; }

    public Chat.Embed.JoinLink? Second { get; set; }
}

internal sealed class ConsumerEmbeddedReferenceEnvelope
{
    public EmbeddedView? Embed { get; set; }

    public View? Shared { get; set; }
}

internal sealed class ConsumerGalleryReferenceEnvelope
{
    public idunno.Bluesky.Embed.Gallery.View? Gallery { get; set; }

    public idunno.Bluesky.Embed.Gallery.View? SameGallery { get; set; }
}
