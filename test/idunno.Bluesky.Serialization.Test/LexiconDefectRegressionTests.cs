// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.AtProto;
using idunno.Bluesky.Actor;
using idunno.Bluesky.Actor.Model;
using idunno.Bluesky.AgeAssurance;
using idunno.Bluesky.Chat;
using idunno.Bluesky.Embed;
using idunno.Bluesky.Embed.External;
using idunno.Bluesky.Embed.Gallery;
using idunno.Bluesky.Feed;
using idunno.Bluesky.Graph;
using idunno.Bluesky.Unspecced;
using idunno.Bluesky.Video.Model;

namespace idunno.Bluesky.Serialization.Test;

[ExcludeFromCodeCoverage]
public class LexiconDefectRegressionTests
{
    private const string DidValue = "did:plc:ewvi7nxzyoun6zhxrhs64oiz";
    private const string Cid = "bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu";

    private static readonly JsonSerializerOptions s_options = BlueskyServer.BlueskyJsonSerializerOptions;

    [Fact]
    public void ExternalViewsReadProviderIdentifiersViewerStatesAndNewFields()
    {
        const string json = """
            {"$type":"app.bsky.embed.external#view",
            "external":{"uri":"https://example.com/","title":"Title","description":"Description"},
            "data":{"$type":"app.bsky.embed.external#viewGallery","providerId":"grain.social","uri":"https://example.com/gallery",
            "title":"Gallery","description":"Description","items":[],"photoCount":7,
            "viewer":{"like":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.like/one","knownLikers":[],"knownLikerCount":2}}}
            """;

        EmbeddedExternalView view = Assert.IsType<EmbeddedExternalView>(JsonSerializer.Deserialize<EmbeddedView>(json, s_options));

        GalleryView gallery = Assert.IsType<GalleryView>(view.Data);
        Assert.Equal("grain.social", gallery.ProviderId);
        Assert.Equal(7, gallery.PhotoCount);
        Assert.NotNull(gallery.Viewer);
        Assert.Equal(new AtUri($"at://{DidValue}/app.bsky.feed.like/one"), gallery.Viewer.Like);
        Assert.Equal(2, gallery.Viewer.KnownLikerCount);

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize<EmbeddedView>(view, s_options));
        JsonElement data = document.RootElement.GetProperty("data");
        Assert.Equal("app.bsky.embed.external#viewGallery", data.GetProperty("$type").GetString());
        Assert.Equal("grain.social", data.GetProperty("providerId").GetString());
        Assert.Equal(7, data.GetProperty("photoCount").GetInt32());
        Assert.Equal(2, data.GetProperty("viewer").GetProperty("knownLikerCount").GetInt32());
    }

    [Fact]
    public void ArticleAndPublicationViewerStatesAndLivestreamLastSeenRoundTrip()
    {
        const string article = """
            {"$type":"app.bsky.embed.external#viewArticle","providerId":"standard.site","uri":"https://example.com/a","title":"A","description":"D",
            "viewer":{"like":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.feed.like/a","knownLikers":[],"knownLikerCount":1},
            "publisher":{"$type":"app.bsky.embed.external#viewArticlePublication","providerId":"standard.site","uri":"https://example.com","title":"P","description":"D",
            "viewer":{"subscription":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/site.standard.graph.subscription/s","knownSubscribers":[],"knownSubscriberCount":3}}}
            """;
        const string livestream = """
            {"$type":"app.bsky.embed.external#viewLivestream","providerId":"stream.place","uri":"https://example.com/l","title":"L","description":"D",
            "active":true,"lastSeenAt":"2026-10-12T01:02:03Z"}
            """;

        ArticleView? articleView = JsonSerializer.Deserialize<ArticleView>(article, s_options);
        LivestreamView? livestreamView = JsonSerializer.Deserialize<LivestreamView>(livestream, s_options);

        Assert.NotNull(articleView);
        Assert.Equal("standard.site", articleView.ProviderId);
        Assert.Equal(1, articleView.Viewer?.KnownLikerCount);
        Assert.Equal("standard.site", articleView.Publisher?.ProviderId);
        Assert.Equal(3, articleView.Publisher?.Viewer?.KnownSubscriberCount);
        Assert.Equal(
            new AtUri($"at://{DidValue}/site.standard.graph.subscription/s"),
            articleView.Publisher?.Viewer?.Subscription);
        Assert.NotNull(livestreamView);
        Assert.Equal("stream.place", livestreamView.ProviderId);
        Assert.Equal(new DateTimeOffset(2026, 10, 12, 1, 2, 3, TimeSpan.Zero), livestreamView.LastSeenAt);

        using JsonDocument articleDocument = JsonDocument.Parse(JsonSerializer.Serialize(articleView, s_options));
        Assert.Equal(3, articleDocument.RootElement.GetProperty("publisher").GetProperty("viewer").GetProperty("knownSubscriberCount").GetInt32());
        using JsonDocument livestreamDocument = JsonDocument.Parse(JsonSerializer.Serialize(livestreamView, s_options));
        Assert.True(livestreamDocument.RootElement.TryGetProperty("lastSeenAt", out _));
    }

    [Fact]
    public void ExternalViewDataPreservesUnknownVariants()
    {
        const string json = """
            {"$type":"app.bsky.embed.external#view",
            "external":{"uri":"https://example.com/","title":"Title","description":"Description"},
            "data":{"$type":"app.bsky.embed.external#viewFuture","futureField":{"nested":[1,2]}}}
            """;

        EmbeddedExternalView view = Assert.IsType<EmbeddedExternalView>(JsonSerializer.Deserialize<EmbeddedView>(json, s_options));

        Assert.NotNull(view.Data);
        Assert.IsNotType<ArticleView>(view.Data);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize<EmbeddedView>(view, s_options));
        JsonElement data = document.RootElement.GetProperty("data");
        Assert.Equal("app.bsky.embed.external#viewFuture", data.GetProperty("$type").GetString());
        Assert.Equal(2, data.GetProperty("futureField").GetProperty("nested").GetArrayLength());
    }

    [Fact]
    public void FeedViewPostReadsAndWritesTheRequestIdentifier()
    {
        string json = $$"""
            {"post":{"uri":"at://{{DidValue}}/app.bsky.feed.post/one","cid":"{{Cid}}","author":{"did":"{{DidValue}}","handle":"bsky.app"},
            "record":{"$type":"app.bsky.feed.post","text":"hi","createdAt":"2026-10-12T00:00:00Z"},"indexedAt":"2026-10-12T00:00:00Z"},
            "feedContext":"context","reqId":"request-1"}
            """;

        FeedViewPost? post = JsonSerializer.Deserialize<FeedViewPost>(json, s_options);

        Assert.NotNull(post);
        Assert.Equal("request-1", post.RequestId);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(post, s_options));
        Assert.Equal("request-1", document.RootElement.GetProperty("reqId").GetString());
    }

    [Theory]
    [InlineData("app.bsky.feed.defs#contentModeVideo", GeneratorContentMode.Video)]
    [InlineData("app.bsky.feed.defs#contentModeUnspecified", GeneratorContentMode.Unspecified)]
    [InlineData("app.bsky.feed.defs#contentModeFuture", GeneratorContentMode.Unknown)]
    public void GeneratorViewContentModeRetainsTheWireValue(string wireValue, GeneratorContentMode expected)
    {
        string json = $$"""
            {"uri":"at://{{DidValue}}/app.bsky.feed.generator/test","cid":"{{Cid}}","did":"{{DidValue}}",
            "creator":{"did":"{{DidValue}}","handle":"bsky.app"},"displayName":"Feed","indexedAt":"2026-10-12T00:00:00Z",
            "contentMode":"{{wireValue}}"}
            """;

        GeneratorView? generator = JsonSerializer.Deserialize<GeneratorView>(json, s_options);

        Assert.NotNull(generator);
        Assert.Equal(expected, generator.ContentMode);
        Assert.Equal(wireValue, generator.ContentModeValue);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(generator, s_options));
        Assert.Equal(wireValue, document.RootElement.GetProperty("contentMode").GetString());
        Assert.False(document.RootElement.TryGetProperty("contentModeProjection", out _));
    }

    [Fact]
    public void StarterPackRecordReadsAndWritesDescriptionFacets()
    {
        const string json = """
            {"$type":"app.bsky.graph.starterpack","name":"Pack","description":"#tag",
            "descriptionFacets":[{"index":{"byteStart":0,"byteEnd":4},"features":[{"$type":"app.bsky.richtext.facet#tag","tag":"tag"}]}],
            "list":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.graph.list/one","createdAt":"2026-10-12T00:00:00Z"}
            """;

        StarterPack? starterPack = JsonSerializer.Deserialize<StarterPack>(json, s_options);

        Assert.NotNull(starterPack);
        Assert.NotNull(starterPack.DescriptionFacets);
        Assert.Single(starterPack.DescriptionFacets);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(starterPack, s_options));
        Assert.Single(document.RootElement.GetProperty("descriptionFacets").EnumerateArray());
    }

    [Fact]
    public void MessageReferenceUsesTheLexiconConversationIdentifierName()
    {
        MessageReference reference = new(new Did(DidValue), "convo", "message");

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(reference, s_options));

        Assert.Equal("convo", document.RootElement.GetProperty("convoId").GetString());
        Assert.False(document.RootElement.TryGetProperty("conversationId", out _));
        MessageReference? roundTrip = JsonSerializer.Deserialize<MessageReference>(document.RootElement, s_options);
        Assert.Equal("convo", roundTrip?.ConversationId);
    }

    [Fact]
    public void ConversationViewPreservesUnknownLastReactionVariants()
    {
        const string json = """
            {"id":"c","rev":"r","members":[],"muted":false,"unreadCount":0,
            "lastReaction":{"$type":"chat.bsky.convo.defs#futureReactionView","futureField":42}}
            """;

        ConversationView? conversation = JsonSerializer.Deserialize<ConversationView>(json, s_options);

        Assert.NotNull(conversation);
        Assert.Null(conversation.LastReaction);
        Assert.NotNull(conversation.LastReactionValue);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(conversation, s_options));
        JsonElement lastReaction = document.RootElement.GetProperty("lastReaction");
        Assert.Equal("chat.bsky.convo.defs#futureReactionView", lastReaction.GetProperty("$type").GetString());
        Assert.Equal(42, lastReaction.GetProperty("futureField").GetInt32());
    }

    [Fact]
    public void ProfileWithoutLabelsDoesNotWriteLabels()
    {
        const string json = """{"$type":"app.bsky.actor.profile","displayName":"Name"}""";

        Profile? profile = JsonSerializer.Deserialize<Profile>(json, s_options);

        Assert.NotNull(profile);
        Assert.Null(profile.Labels);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(profile, s_options));
        Assert.False(document.RootElement.TryGetProperty("labels", out _));
    }

    [Fact]
    public void BlockedAuthorReadsTheActorViewerState()
    {
        string json = $$$"""{"did":"{{{DidValue}}}","viewer":{"blocking":"at://{{{DidValue}}}/app.bsky.graph.block/one","blockedBy":false}}""";

        BlockedAuthor? author = JsonSerializer.Deserialize<BlockedAuthor>(json, s_options);

        Assert.NotNull(author);
        Assert.NotNull(author.ActorViewer);
        Assert.Equal(new AtUri($"at://{DidValue}/app.bsky.graph.block/one"), author.ActorViewer.Blocking);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(author, s_options));
        Assert.Equal($"at://{DidValue}/app.bsky.graph.block/one", document.RootElement.GetProperty("viewer").GetProperty("blocking").GetString());
    }

    [Fact]
    public void GetServicesResponseRetainsUnknownViewVariants()
    {
        const string json = """
            {"views":[{"$type":"app.bsky.labeler.defs#labelerViewFuture","futureField":{"value":42}}]}
            """;

        idunno.Bluesky.Labeler.Model.GetServicesResponse? response =
            JsonSerializer.Deserialize<idunno.Bluesky.Labeler.Model.GetServicesResponse>(json, s_options);

        Assert.NotNull(response);
        idunno.Bluesky.View unknownView = Assert.Single(response.Views);
        Assert.IsType<idunno.Bluesky.View>(unknownView);
        Assert.Equal("app.bsky.labeler.defs#labelerViewFuture", unknownView.ExtensionData!["$type"].GetString());

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(response, s_options));
        JsonElement written = document.RootElement.GetProperty("views")[0];
        Assert.Equal("app.bsky.labeler.defs#labelerViewFuture", written.GetProperty("$type").GetString());
        Assert.Equal(42, written.GetProperty("futureField").GetProperty("value").GetInt32());
    }

    [Fact]
    public void ListViewBasicDoesNotInventAListItemCount()
    {
        string json = $$"""{"uri":"at://{{DidValue}}/app.bsky.graph.list/one","cid":"{{Cid}}","name":"List","purpose":"app.bsky.graph.defs#curatelist"}""";

        ListViewBasic? list = JsonSerializer.Deserialize<ListViewBasic>(json, s_options);

        Assert.NotNull(list);
        Assert.Null(list.ListItemCount);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(list, s_options));
        Assert.False(document.RootElement.TryGetProperty("listItemCount", out _));
    }

    [Theory]
    [InlineData("", true)]
    [InlineData(""","hideRepliesByUnfollowed":false""", false)]
    [InlineData(""","hideRepliesByUnfollowed":true""", true)]
    public void FeedViewPreferenceAppliesTheLexiconDefaultForHideRepliesByUnfollowed(string property, bool expected)
    {
        string json = $$"""{"preferences":[{"$type":"app.bsky.actor.defs#feedViewPref","feed":"home"{{property}}}]}""";

        GetPreferencesResponse? response = JsonSerializer.Deserialize<GetPreferencesResponse>(json, s_options);

        Assert.NotNull(response);
        Preferences preferences = new(response.Preferences, false);
        Assert.Equal(expected, preferences.FeedViewPreferences["home"].HideRepliesByUnfollowed);
    }

    [Fact]
    public void ProfileAssociatedChatRoundTripsUnknownIncomingPolicies()
    {
        ProfileAssociatedChat? chat = JsonSerializer.Deserialize<ProfileAssociatedChat>("""{"allowIncoming":"future-policy"}""", s_options);

        Assert.NotNull(chat);
        Assert.Equal(AllowIncomingChat.Unknown, chat.AllowIncoming);
        Assert.Equal("future-policy", chat.AllowIncomingValue);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(chat, s_options));
        Assert.Equal("future-policy", document.RootElement.GetProperty("allowIncoming").GetString());
        Assert.Throws<JsonException>(() => new ProfileAssociatedChat(AllowIncomingChat.Unknown));
    }

    [Fact]
    public void AgeAssuranceConfigRegionRoundTripsUnknownPlatformsMethodsAndAccess()
    {
        const string json = """
            {"countryCode":"GB","minAccessAge":13,"platforms":["future-platform"],"additionalVerificationMethods":["future-method"],
            "rules":[{"$type":"app.bsky.ageassurance.defs#configRegionRuleDefault","access":"future-access"}]}
            """;

        ConfigRegion? region = JsonSerializer.Deserialize<ConfigRegion>(json, s_options);

        Assert.NotNull(region);
        Assert.Equal(["future-platform"], region.PlatformValues!);
        Assert.Equal(["future-method"], region.AdditionalVerificationMethodValues!);
        ConfigRegionRuleDefault rule = Assert.IsType<ConfigRegionRuleDefault>(Assert.Single(region.Rules));
        Assert.Equal(AgeAssuranceAccess.Unknown, rule.Access);
        Assert.Equal("future-access", rule.AccessValue);

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(region, s_options));
        Assert.Equal("future-platform", document.RootElement.GetProperty("platforms")[0].GetString());
        Assert.Equal("future-method", document.RootElement.GetProperty("additionalVerificationMethods")[0].GetString());
        Assert.Equal("future-access", document.RootElement.GetProperty("rules")[0].GetProperty("access").GetString());
        Assert.Equal("unknown", new ConfigRegionRuleDefault(AgeAssuranceAccess.Unknown).AccessValue);
    }

    [Fact]
    public void AgeAssuranceStatesRoundTripUnknownStatusAndAccess()
    {
        State? state = JsonSerializer.Deserialize<State>("""{"status":"future-status","access":"future-access"}""", s_options);
        AgeAssuranceState? unspeccedState = JsonSerializer.Deserialize<AgeAssuranceState>("""{"status":"future-status"}""", s_options);

        Assert.NotNull(state);
        Assert.Equal(AgeAssuranceStatus.Unknown, state.Status);
        Assert.Equal("future-status", state.StatusValue);
        Assert.Equal(AgeAssuranceAccess.Unknown, state.Access);
        Assert.Equal("future-access", state.AccessValue);
        Assert.NotNull(unspeccedState);
        Assert.Equal("future-status", unspeccedState.StatusValue);

        using JsonDocument stateDocument = JsonDocument.Parse(JsonSerializer.Serialize(state, s_options));
        Assert.Equal("future-status", stateDocument.RootElement.GetProperty("status").GetString());
        Assert.Equal("future-access", stateDocument.RootElement.GetProperty("access").GetString());
        Assert.False(stateDocument.RootElement.TryGetProperty("statusProjection", out _));
        using JsonDocument unspeccedDocument = JsonDocument.Parse(JsonSerializer.Serialize(unspeccedState, s_options));
        Assert.Equal("future-status", unspeccedDocument.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void GalleryRecordPreservesUnknownItems()
    {
        const string json = """
            {"$type":"app.bsky.embed.gallery","items":[
            {"$type":"app.bsky.embed.gallery#image","image":{"$type":"blob","ref":{"$link":"bafkreibjfgx2gprinfvicegelk5kosd6y2frmqpqzwqkg7usac74l3t2v4"},"mimeType":"image/png","size":10},
            "alt":"alt","aspectRatio":{"width":1,"height":1}},
            {"$type":"app.bsky.embed.gallery#video","futureField":{"nested":true}}]}
            """;

        EmbeddedGallery gallery = Assert.IsType<EmbeddedGallery>(JsonSerializer.Deserialize<EmbeddedBase>(json, s_options));

        Assert.Single(gallery.Items);
        Assert.Equal(2, gallery.ItemsForJson.Count);
        UnknownGalleryItem unknown = Assert.IsType<UnknownGalleryItem>(gallery.ItemsForJson[1]);
        Assert.Equal("app.bsky.embed.gallery#video", unknown.TypeDiscriminator);

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize<EmbeddedBase>(gallery, s_options));
        JsonElement written = document.RootElement.GetProperty("items")[1];
        Assert.Equal("app.bsky.embed.gallery#video", written.GetProperty("$type").GetString());
        Assert.True(written.GetProperty("futureField").GetProperty("nested").GetBoolean());
    }

    [Theory]
    [InlineData(typeof(Like), """{"$type":"app.bsky.feed.like","createdAt":"2026-10-12T00:00:00Z"}""")]
    [InlineData(typeof(Repost), """{"$type":"app.bsky.feed.repost","createdAt":"2026-10-12T00:00:00Z"}""")]
    [InlineData(typeof(ListView), """{"uri":"at://did:plc:ewvi7nxzyoun6zhxrhs64oiz/app.bsky.graph.list/one","cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu","creator":{"did":"did:plc:ewvi7nxzyoun6zhxrhs64oiz","handle":"bsky.app"},"name":"List","purpose":"app.bsky.graph.defs#curatelist"}""")]
    public void LexiconRequiredPropertiesAreEnforced(Type type, string json)
    {
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize(json, type, s_options));
    }

    [Theory]
    [InlineData(""","progress":0""", 0)]
    [InlineData(""","progress":55""", 55)]
    [InlineData("", null)]
    public void VideoJobStatusDoesNotInventProgress(string property, int? expected)
    {
        string json = $$"""{"jobId":"job","did":"{{DidValue}}","state":"JOB_STATE_CREATED"{{property}}}""";

        JobStatusWireFormat? status = JsonSerializer.Deserialize<JobStatusWireFormat>(json, s_options);

        Assert.NotNull(status);
        Assert.Equal(expected, status.Progress);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(status, s_options));
        Assert.Equal(expected is not null, document.RootElement.TryGetProperty("progress", out _));
    }
}
