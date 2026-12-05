// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.Bluesky.Chat;
using idunno.Bluesky.Embed;
using idunno.Bluesky.RichText;

namespace idunno.Bluesky.Json;

/// <summary>
/// Converts a chat message view while preserving its embedded view and extension data.
/// </summary>
/// <remarks>
/// <para>The converter uses an SDK-generated intermediate contract to bind the optional embedded view.
/// Configure consumer-generated contexts with the SDK's JSON options so that contract is available.</para>
/// </remarks>
public sealed class MessageViewConverter : JsonConverter<MessageView>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MessageViewConverter"/> class.
    /// </summary>
    public MessageViewConverter()
    {
    }

    /// <summary>
    /// Reads a chat message view.
    /// </summary>
    /// <param name="reader">The JSON reader positioned at the message.</param>
    /// <param name="typeToConvert">The type being converted.</param>
    /// <param name="options">The serializer options providing nested type metadata.</param>
    /// <returns>The message view that was read.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public override MessageView? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

#if NET11_0_OR_GREATER
        MessageViewData? data = JsonSerializer.Deserialize(ref reader, options.GetTypeInfo<MessageViewData>());

#else
        MessageViewData? data = (MessageViewData?)JsonSerializer.Deserialize(ref reader, options.GetTypeInfo(typeof(MessageViewData)));
#endif
        if (data is null)
        {
            return null;
        }

        return new MessageView(data.Id, data.Revision, data.Text, data.Facets, null, data.Reactions, data.Sender, data.SentAt)
        {
            EmbeddedView = data.EmbeddedView,
            ExtensionData = data.ExtensionData
        };
    }

    /// <summary>
    /// Writes a chat message view.
    /// </summary>
    /// <param name="writer">The JSON writer.</param>
    /// <param name="value">The message view to write.</param>
    /// <param name="options">The serializer options providing nested type metadata.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    public override void Write(Utf8JsonWriter writer, MessageView value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        MessageViewData data = new(value.Id, value.Revision, value.Text, value.Facets, value.EmbeddedView, value.Reactions, value.Sender, value.SentAt);
        if (value.ExtensionData is not null)
        {
            foreach (KeyValuePair<string, JsonElement> property in value.ExtensionData)
            {
                data.ExtensionData.Add(property.Key, property.Value);
            }
        }


#if NET11_0_OR_GREATER
        JsonSerializer.Serialize(writer, data, options.GetTypeInfo<MessageViewData>());
#else
        JsonSerializer.Serialize(writer, data, options.GetTypeInfo(typeof(MessageViewData)));
#endif
    }

    internal sealed record MessageViewData(
        [property: JsonRequired] string Id,
        [property: JsonRequired, JsonPropertyName("rev")] string Revision,
        [property: JsonRequired] string Text,
        IReadOnlyCollection<Facet>? Facets,
        [property: JsonPropertyName("embed")] EmbeddedView? EmbeddedView,
        IReadOnlyCollection<ReactionView>? Reactions,
        [property: JsonRequired] MessageViewSender Sender,
        [property: JsonRequired] DateTimeOffset SentAt)
    {
        [JsonExtensionData]
        public Dictionary<string, JsonElement> ExtensionData { get; set; } = [];
    }
}
