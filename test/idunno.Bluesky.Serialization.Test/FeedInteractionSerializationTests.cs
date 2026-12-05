// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.Bluesky.Feed;

namespace idunno.Bluesky.Serialization.Test;

[ExcludeFromCodeCoverage]
public class FeedInteractionSerializationTests
{
#if NET9_0_OR_GREATER
    private static readonly JsonSerializerOptions s_respectingRequiredConstructorParameters = new(BlueskyServer.BlueskyJsonSerializerOptions)
    {
        RespectRequiredConstructorParameters = true
    };
#endif

    [Fact]
    public void InteractionRoundTripsWithTheLexiconPropertyNames()
    {
        string json = """
        {
            "item": "at://did:plc:hfgp6pj3akhqxntgqwramlbg/app.bsky.feed.post/3lcf6ry7xy22x",
            "event": "app.bsky.feed.defs#interactionQuote",
            "viewContext": "feed",
            "payload": { "position": 3 },
            "feedContext": "ctx-1",
            "reqId": "request-1"
        }
        """;

        Interaction? interaction = JsonSerializer.Deserialize<Interaction>(json, BlueskyServer.BlueskyJsonSerializerOptions);

        Assert.NotNull(interaction);
        Assert.Equal(new AtUri("at://did:plc:hfgp6pj3akhqxntgqwramlbg/app.bsky.feed.post/3lcf6ry7xy22x"), interaction.Item);
        Assert.Equal(InteractionEvent.InteractionQuote, interaction.Event);
        Assert.Equal(InteractionViewContext.Feed, interaction.ViewContext);
        Assert.Equal(3, interaction.Payload!.Value.GetProperty("position").GetInt32());
        Assert.Equal("ctx-1", interaction.FeedContext);
        Assert.Equal("request-1", interaction.RequestId);

        using JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(interaction, BlueskyServer.BlueskyJsonSerializerOptions));
        Assert.Equal("request-1", serialized.RootElement.GetProperty("reqId").GetString());
        Assert.Equal("app.bsky.feed.defs#interactionQuote", serialized.RootElement.GetProperty("event").GetString());
        Assert.Equal("feed", serialized.RootElement.GetProperty("viewContext").GetString());
    }

    [Fact]
    public void InteractionMapsUnrecognisedEventAndViewContextValuesToUnknown()
    {
        string json = """{ "event": "app.bsky.feed.defs#interactionFuture", "viewContext": "future" }""";

        Interaction? interaction = JsonSerializer.Deserialize<Interaction>(json, BlueskyServer.BlueskyJsonSerializerOptions);

        Assert.NotNull(interaction);
        Assert.Equal(InteractionEvent.Unknown, interaction.Event);
        Assert.Equal(InteractionViewContext.Unknown, interaction.ViewContext);
    }

    [Fact]
    public void InteractionPreservesUnrecognisedEventAndViewContextValues()
    {
        const string eventValue = "app.bsky.feed.defs#interactionFuture";
        const string viewContextValue = "future";
        Interaction? interaction = JsonSerializer.Deserialize<Interaction>(
            $$"""{"event":"{{eventValue}}","viewContext":"{{viewContextValue}}"}""",
            BlueskyServer.BlueskyJsonSerializerOptions);

        Assert.NotNull(interaction);
        Assert.Equal(InteractionEvent.Unknown, interaction.Event);
        Assert.Equal(eventValue, interaction.EventValue);
        Assert.Equal(InteractionViewContext.Unknown, interaction.ViewContext);
        Assert.Equal(viewContextValue, interaction.ViewContextValue);

        using JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(interaction, BlueskyServer.BlueskyJsonSerializerOptions));
        Assert.Equal(eventValue, serialized.RootElement.GetProperty("event").GetString());
        Assert.Equal(viewContextValue, serialized.RootElement.GetProperty("viewContext").GetString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InteractionRoundTripsWithCallerOwnedSourceGenerationMetadata(bool camelCase)
    {
        JsonSerializerOptions options = new()
        {
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            PropertyNamingPolicy = camelCase ? JsonNamingPolicy.CamelCase : null
        };
#if NET9_0_OR_GREATER
        options.RespectRequiredConstructorParameters = true;
#endif
        InteractionTestJsonContext context = new(options);
        using JsonDocument payload = JsonDocument.Parse("""{"position":3}""");
        Interaction interaction = new(
            item: new AtUri("at://did:plc:hfgp6pj3akhqxntgqwramlbg/app.bsky.feed.post/3lcf6ry7xy22x"),
            payload: payload.RootElement,
            feedContext: "context")
        {
            EventValue = "app.bsky.feed.defs#interactionFuture",
            ViewContextValue = "future"
        };

        string json = JsonSerializer.Serialize(interaction, context.Interaction);
        using JsonDocument serialized = JsonDocument.Parse(json);
        Assert.Equal("context", serialized.RootElement.GetProperty(camelCase ? "feedContext" : "FeedContext").GetString());
        Assert.False(serialized.RootElement.TryGetProperty("reqId", out _));

        Interaction? result = JsonSerializer.Deserialize(json, context.Interaction);
        Assert.NotNull(result);
        Assert.Equal(interaction.Item, result.Item);
        Assert.Equal(interaction.EventValue, result.EventValue);
        Assert.Equal(interaction.ViewContextValue, result.ViewContextValue);
        Assert.Equal(InteractionEvent.Unknown, result.Event);
        Assert.Equal(InteractionViewContext.Unknown, result.ViewContext);
        Assert.Equal(3, result.Payload!.Value.GetProperty("position").GetInt32());

        Interaction? empty = JsonSerializer.Deserialize("{}", context.Interaction);
        Assert.NotNull(empty);
        Assert.Null(empty.Event);
        Assert.Null(empty.ViewContext);
    }

    [Fact]
    public void InteractionAllowsMissingOptionalFields()
    {
        Interaction? interaction = JsonSerializer.Deserialize<Interaction>("{}", BlueskyServer.BlueskyJsonSerializerOptions);

        Assert.NotNull(interaction);
        Assert.Null(interaction.Event);
        Assert.Null(interaction.ViewContext);
        Assert.Null(interaction.Item);
    }

#if NET9_0_OR_GREATER
    [Fact]
    public void InteractionAllowsMissingFieldsWhenConstructorParametersAreRespected()
    {
        Interaction? interaction = JsonSerializer.Deserialize<Interaction>("{}", s_respectingRequiredConstructorParameters);

        Assert.NotNull(interaction);
        Assert.Null(interaction.Event);
        Assert.Null(interaction.ViewContext);
    }
#endif

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InteractionRejectsUnknownEnumsWithoutRawValuesDuringSerialization(bool unknownEvent)
    {
        Interaction interaction = unknownEvent
            ? new Interaction(@event: InteractionEvent.Unknown)
            : new Interaction(viewContext: InteractionViewContext.Unknown);

        Assert.Throws<JsonException>(() => JsonSerializer.Serialize(interaction, BlueskyServer.BlueskyJsonSerializerOptions));
    }
}

[JsonSerializable(typeof(Interaction))]
internal sealed partial class InteractionTestJsonContext : JsonSerializerContext;
