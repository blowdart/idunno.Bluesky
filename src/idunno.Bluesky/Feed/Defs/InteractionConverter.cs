// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using idunno.AtProto;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Feed;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Preserves open interaction values while serializing through a source-generated wire contract.
/// </summary>
public sealed class InteractionConverter : JsonConverter<Interaction>
{
    private static readonly ConditionalWeakTable<JsonSerializerOptions, JsonTypeInfo<WireInteraction>> s_wireTypeInfos = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="InteractionConverter"/> class.
    /// </summary>
    public InteractionConverter()
    {
    }

    /// <summary>
    /// Reads an interaction from JSON, preserving unrecognized event and view context values.
    /// </summary>
    /// <param name="reader">The reader.</param>
    /// <param name="typeToConvert">The type to convert.</param>
    /// <param name="options">The serialization options to use.</param>
    /// <returns>The interaction read from JSON, or <see langword="null"/>.</returns>
    public override Interaction? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        JsonTypeInfo<WireInteraction> typeInfo = GetWireTypeInfo(options);
        WireInteraction? wire = JsonSerializer.Deserialize(ref reader, typeInfo);
        if (wire is null)
        {
            return null;
        }

        return new Interaction(
            item: wire.Item,
            payload: wire.Payload,
            feedContext: wire.FeedContext,
            requestId: wire.RequestId)
        {
            EventValue = wire.Event,
            ViewContextValue = wire.ViewContext
        };
    }

    /// <summary>
    /// Writes an interaction to JSON, preserving unrecognized event and view context values.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="value">The interaction to write.</param>
    /// <param name="options">The serialization options to use.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/> or <paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">An unknown enumeration value has no corresponding raw value.</exception>
    public override void Write(Utf8JsonWriter writer, Interaction value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);

        if (value.Event == InteractionEvent.Unknown && value.EventValue is null)
        {
            throw new JsonException($"{nameof(InteractionEvent)}.{nameof(InteractionEvent.Unknown)} cannot be serialized without a raw event value.");
        }

        if (value.ViewContext == InteractionViewContext.Unknown && value.ViewContextValue is null)
        {
            throw new JsonException($"{nameof(InteractionViewContext)}.{nameof(InteractionViewContext.Unknown)} cannot be serialized without a raw view context value.");
        }

        WireInteraction wire = new(
            Item: value.Item,
            Event: value.EventValue,
            ViewContext: value.ViewContextValue,
            Payload: value.Payload,
            FeedContext: value.FeedContext,
            RequestId: value.RequestId);
        JsonTypeInfo<WireInteraction> typeInfo = GetWireTypeInfo(options);
        JsonSerializer.Serialize(writer, wire, typeInfo);
    }

    /// <summary>
    /// Creates metadata for the wire contract even when the caller uses its own source-generated context.
    /// </summary>
    private static JsonTypeInfo<WireInteraction> GetWireTypeInfo(JsonSerializerOptions options) =>
        s_wireTypeInfos.GetValue(options, static callerOptions =>
        {
            JsonSerializerOptions wireOptions = new(callerOptions);
            wireOptions.TypeInfoResolverChain.Add(SourceGenerationContext.Default);
            return (JsonTypeInfo<WireInteraction>)wireOptions.GetTypeInfo(typeof(WireInteraction));
        });

    /// <summary>
    /// Represents the interaction fields carried by the lexicon.
    /// </summary>
    /// <param name="Item">The AT URI of the feed item.</param>
    /// <param name="Event">The raw event value.</param>
    /// <param name="ViewContext">The raw view context value.</param>
    /// <param name="Payload">The optional application-defined payload.</param>
    /// <param name="FeedContext">The optional feed context.</param>
    /// <param name="RequestId">The optional feed request identifier.</param>
    internal sealed record WireInteraction(
        AtUri? Item = null,
        [property: JsonPropertyName("event")] string? Event = null,
        [property: JsonPropertyName("viewContext")] string? ViewContext = null,
        JsonElement? Payload = null,
        string? FeedContext = null,
        [property: JsonPropertyName("reqId")] string? RequestId = null);
}
