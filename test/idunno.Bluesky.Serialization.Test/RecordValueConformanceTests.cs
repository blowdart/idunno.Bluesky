// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.Bluesky.Embed;
using idunno.Bluesky.Feed;
using idunno.Bluesky.Record;

namespace idunno.Bluesky.Serialization.Test;

public class RecordValueConformanceTests
{
    private const string Author = """
        { "did": "did:plc:hfgp6pj3akhqxntgqwramlbg", "handle": "blowdart.me" }
        """;

    private static string PostViewJson(string record, string extra = "") => $$"""
        {
            "uri": "at://did:plc:hfgp6pj3akhqxntgqwramlbg/app.bsky.feed.post/3l66cdbste424",
            "cid": "bafyreibtb55kfqsny3qk4c2puoqom4cu5zkpnp5xdwu5dud264b4efocyq",
            "author": {{Author}},
            "record": {{record}},
            "indexedAt": "2024-10-10T16:43:37.262Z"{{extra}}
        }
        """;

    private static string ViewRecordJson(string value, string extra = "") => $$"""
        {
            "uri": "at://did:plc:hfgp6pj3akhqxntgqwramlbg/app.bsky.feed.post/3l66cdbste424",
            "cid": "bafyreibtb55kfqsny3qk4c2puoqom4cu5zkpnp5xdwu5dud264b4efocyq",
            "author": {{Author}},
            "value": {{value}},
            "indexedAt": "2024-10-10T16:43:37.262Z"{{extra}}
        }
        """;

    private const string UnknownRecord = """
        { "$type": "com.example.unknown", "createdAt": "2024-10-10T16:43:37.262Z", "answer": 42 }
        """;

    private const string PostRecord = """
        { "$type": "app.bsky.feed.post", "createdAt": "2024-10-10T16:43:37.262Z", "text": "Hello" }
        """;

    [Fact]
    public void ViewRecordWithAnUnknownRecordTypePreservesTheRecordAndItsType()
    {
        ViewRecord? viewRecord = JsonSerializer.Deserialize<ViewRecord>(ViewRecordJson(UnknownRecord), BlueskyJsonSerializerOptions.Options);

        Assert.NotNull(viewRecord);
        UnknownBlueskyRecord unknown = Assert.IsType<UnknownBlueskyRecord>(viewRecord.Value);
        Assert.Equal("com.example.unknown", unknown.RecordType);
        Assert.NotNull(unknown.ExtensionData);
        Assert.Equal(42, unknown.ExtensionData["answer"].GetInt32());

        string serialized = JsonSerializer.Serialize(viewRecord, BlueskyJsonSerializerOptions.Options);
        using JsonDocument document = JsonDocument.Parse(serialized);
        JsonElement value = document.RootElement.GetProperty("value");
        Assert.Equal("com.example.unknown", value.GetProperty("$type").GetString());
        Assert.Equal(42, value.GetProperty("answer").GetInt32());
        Assert.Equal(1, value.EnumerateObject().Count(p => p.Name == "$type"));
    }

    [Fact]
    public void UnknownRecordValuesKeepLastDuplicateProperties()
    {
        const string record = """{"$type":"com.example.unknown","answer":1,"answer":2,"nested":{"value":1,"value":2}}""";
        PostView? postView = JsonSerializer.Deserialize<PostView>(PostViewJson(record), BlueskyJsonSerializerOptions.Options);

        Assert.NotNull(postView);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(postView, BlueskyJsonSerializerOptions.Options));
        JsonElement serialized = document.RootElement.GetProperty("record");
        Assert.Equal(2, serialized.GetProperty("answer").GetInt32());
        Assert.Equal(2, serialized.GetProperty("nested").GetProperty("value").GetInt32());
        Assert.Equal(1, serialized.EnumerateObject().Count(property => property.NameEquals("answer")));
        Assert.Equal("com.example.unknown", serialized.GetProperty("$type").GetString());
    }

#if NET10_0_OR_GREATER
    [Theory]
    [InlineData("""{"$type":"com.example.unknown","answer":1,"answer":2}""")]
    [InlineData("""{"$type":"com.example.unknown","nested":{"value":1,"value":2}}""")]
    public void UnknownRecordValuesRejectDuplicatesWhenDisabled(string record)
    {
        JsonSerializerOptions options = BlueskyJsonSerializerOptions.Create(configured => configured.AllowDuplicateProperties = false);

        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<PostView>(PostViewJson(record), options));
    }
#endif

    [Fact]
    public void ViewRecordWithAKnownRecordTypeDispatchesToTheTypedRecord()
    {
        ViewRecord? viewRecord = JsonSerializer.Deserialize<ViewRecord>(ViewRecordJson(PostRecord), BlueskyJsonSerializerOptions.Options);

        Assert.NotNull(viewRecord);
        Post post = Assert.IsType<Post>(viewRecord.Value);
        Assert.Equal("Hello", post.Text);
    }

    [Fact]
    public void ViewRecordWithAnIncompleteKnownRecordPreservesTheOriginalRecord()
    {
        const string incompletePost = """
            { "$type": "app.bsky.feed.post", "createdAt": "2024-10-10T16:43:37.262Z" }
            """;

        ViewRecord? viewRecord = JsonSerializer.Deserialize<ViewRecord>(ViewRecordJson(incompletePost), BlueskyJsonSerializerOptions.Options);

        Assert.NotNull(viewRecord);
        UnknownBlueskyRecord unknown = Assert.IsType<UnknownBlueskyRecord>(viewRecord.Value);
        Assert.Equal("app.bsky.feed.post", unknown.RecordType);
        Assert.Equal("2024-10-10T16:43:37.262Z", unknown.ExtensionData!["createdAt"].GetString());
    }

    [Fact]
    public void ViewRecordWithoutARecordTypeDeserializesAsABaseRecord()
    {
        ViewRecord? viewRecord = JsonSerializer.Deserialize<ViewRecord>(
            ViewRecordJson("""{ "createdAt": "2024-10-10T16:43:37.262Z", "answer": 42 }"""),
            BlueskyJsonSerializerOptions.Options);

        Assert.NotNull(viewRecord);
        Assert.IsType<BlueskyRecord>(viewRecord.Value);
    }

    [Fact]
    public void ViewRecordDiscardsNullLabelsAndEmbeds()
    {
        ViewRecord? viewRecord = JsonSerializer.Deserialize<ViewRecord>(
            ViewRecordJson(PostRecord, """, "labels": [ null ], "embeds": [ null ]"""),
            BlueskyJsonSerializerOptions.Options);

        Assert.NotNull(viewRecord);
        Assert.Empty(viewRecord.Labels!);
        Assert.Empty(viewRecord.Embeds!);
    }

    [Fact]
    public void PostViewWithAnUnknownRecordPreservesItsTypeAndProperties()
    {
        PostView? postView = JsonSerializer.Deserialize<PostView>(PostViewJson(UnknownRecord), BlueskyJsonSerializerOptions.Options);

        Assert.NotNull(postView);
        UnknownBlueskyRecord unknown = Assert.IsType<UnknownBlueskyRecord>(postView.RecordValue);
        Assert.Equal("com.example.unknown", unknown.RecordType);

        Assert.Equal(42, postView.RecordValue.ExtensionData!["answer"].GetInt32());
        Assert.False(postView.TryGetPost(out Post? post));
        Assert.Null(post);
        Assert.Throws<InvalidOperationException>(() => postView.Record);

        using JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(postView, BlueskyJsonSerializerOptions.Options));
        JsonElement serializedRecord = serialized.RootElement.GetProperty("record");
        Assert.Equal("com.example.unknown", serializedRecord.GetProperty("$type").GetString());
        Assert.Equal(42, serializedRecord.GetProperty("answer").GetInt32());
    }

    [Fact]
    public void PostViewWithoutARecordTypeUsesTheBaseRecord()
    {
        PostView? postView = JsonSerializer.Deserialize<PostView>(
            PostViewJson("""{ "createdAt": "2024-10-10T16:43:37.262Z", "answer": 42 }"""),
            BlueskyJsonSerializerOptions.Options);

        Assert.NotNull(postView);
        Assert.IsType<BlueskyRecord>(postView.RecordValue);
    }

    [Fact]
    public void PostViewWithAPostRecordExposesThePost()
    {
        PostView? postView = JsonSerializer.Deserialize<PostView>(PostViewJson(PostRecord), BlueskyJsonSerializerOptions.Options);

        Assert.NotNull(postView);
        Assert.True(postView.TryGetPost(out Post? post));
        Assert.Equal("Hello", post.Text);
        Assert.Same(post, postView.Record);
    }

    [Fact]
    public void RecordValueConverterSupportsConsumerOwnedSourceGeneration()
    {
        JsonSerializerOptions options = idunno.Bluesky.BlueskyJsonSerializerOptions.Create(
            options => options.TypeInfoResolverChain.Insert(0, ConsumerRecordValueContext.Default));
        const string json = """{"record":{"$type":"com.example.unknown","answer":42}}""";

        ConsumerRecordEnvelope? envelope = JsonSerializer.Deserialize<ConsumerRecordEnvelope>(json, options);

        Assert.NotNull(envelope);
        UnknownBlueskyRecord unknown = Assert.IsType<UnknownBlueskyRecord>(envelope.Record);
        Assert.Equal("com.example.unknown", unknown.RecordType);

        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(envelope, options));
        Assert.Equal("com.example.unknown", document.RootElement.GetProperty("record").GetProperty("$type").GetString());
    }

    [Fact]
    public void PostViewSupportsConsumerOwnedSourceGeneration()
    {
        JsonSerializerOptions options = idunno.Bluesky.BlueskyJsonSerializerOptions.Create(
            options => options.TypeInfoResolverChain.Insert(0, ConsumerRecordValueContext.Default));
        const string incompletePost = """
            {"$type":"app.bsky.feed.post","createdAt":"2024-10-10T16:43:37.262Z"}
            """;

        PostView? postView = JsonSerializer.Deserialize<PostView>(PostViewJson(incompletePost), options);

        Assert.NotNull(postView);
        Assert.Equal("app.bsky.feed.post", Assert.IsType<UnknownBlueskyRecord>(postView.RecordValue).RecordType);
        using JsonDocument document = JsonDocument.Parse(JsonSerializer.Serialize(postView, options));
        Assert.Equal("app.bsky.feed.post", document.RootElement.GetProperty("record").GetProperty("$type").GetString());
    }

    [Fact]
    public void PostViewReadsViewCountAndDiscardsNullLabels()
    {
        PostView? postView = JsonSerializer.Deserialize<PostView>(
            PostViewJson(PostRecord, """, "viewCount": 1234, "labels": [ null ]"""),
            BlueskyJsonSerializerOptions.Options);

        Assert.NotNull(postView);
        Assert.Equal(1234, postView.ViewCount);
        Assert.Empty(postView.Labels);
    }

    [Fact]
    public void PostViewReadsAndWritesEditedAt()
    {
        const string editedAt = "2026-11-23T19:28:58Z";
        PostView? postView = JsonSerializer.Deserialize<PostView>(
            PostViewJson(PostRecord, ", \"editedAt\": \"2026-11-23T19:28:58Z\""),
            BlueskyJsonSerializerOptions.Options);

        Assert.NotNull(postView);
        Assert.Equal(DateTimeOffset.Parse(editedAt), postView.EditedAt);

        using JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(postView, BlueskyJsonSerializerOptions.Options));
        Assert.Equal(DateTimeOffset.Parse(editedAt), serialized.RootElement.GetProperty("editedAt").GetDateTimeOffset());
    }

}

[JsonSerializable(typeof(ConsumerRecordEnvelope))]
[JsonSerializable(typeof(PostView))]
[JsonSerializable(typeof(idunno.Bluesky.Actor.ProfileViewBasic), TypeInfoPropertyName = "ActorProfileViewBasic")]
[JsonSerializable(typeof(idunno.Bluesky.Chat.Actor.ProfileViewBasic), TypeInfoPropertyName = "ChatActorProfileViewBasic")]
[JsonSerializable(typeof(IReadOnlyCollection<idunno.Bluesky.Actor.ProfileViewBasic>), TypeInfoPropertyName = "ActorProfileViewBasicCollection")]
[JsonSerializable(typeof(IReadOnlyCollection<idunno.Bluesky.Chat.Actor.ProfileViewBasic>), TypeInfoPropertyName = "ChatActorProfileViewBasicCollection")]
[JsonSerializable(typeof(idunno.Bluesky.Actor.ViewerState), TypeInfoPropertyName = "ActorViewerState")]
[JsonSerializable(typeof(idunno.Bluesky.Feed.ViewerState), TypeInfoPropertyName = "FeedViewerState")]
[JsonSerializable(typeof(idunno.Bluesky.View), TypeInfoPropertyName = "BlueskyBaseView")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.View), TypeInfoPropertyName = "BlueskyEmbedView")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.Gallery.View), TypeInfoPropertyName = "EmbedGalleryView")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.External.View), TypeInfoPropertyName = "ExternalView")]
[JsonSerializable(typeof(idunno.Bluesky.Embed.External.Source.View), TypeInfoPropertyName = "ExternalSourceView")]
[JsonSerializable(typeof(idunno.Bluesky.Chat.Embed.JoinLinkView), TypeInfoPropertyName = "ChatEmbedJoinLinkView")]
[JsonSerializable(typeof(idunno.Bluesky.Chat.Group.JoinLinkView), TypeInfoPropertyName = "ChatGroupJoinLinkView")]
[JsonSerializable(typeof(idunno.Bluesky.Chat.Actor.Declaration), TypeInfoPropertyName = "ChatActorDeclaration")]
[JsonSerializable(typeof(idunno.Bluesky.Notifications.Declaration), TypeInfoPropertyName = "NotificationDeclaration")]
internal sealed partial class ConsumerRecordValueContext : JsonSerializerContext;

internal sealed record ConsumerRecordEnvelope(
    [property: JsonConverter(typeof(idunno.Bluesky.Json.BlueskyRecordValueConverter))] BlueskyRecord Record);
