// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;
using idunno.Bluesky.Chat;

namespace idunno.Bluesky.Json;

/// <summary>
/// Converts chat message-view union values, retaining unknown variants as extension data.
/// </summary>
/// <remarks>
/// <para>Known discriminators are mapped in both <see cref="Read"/> and <see cref="Write"/>.
/// When adding a message-view variant, update both mappings and register its source-generated JSON metadata.
/// Configure consumer-generated contexts with the SDK's JSON options so the nested contracts remain available.</para>
/// </remarks>
public sealed class MessageViewBaseConverter : JsonConverter<MessageViewBase>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MessageViewBaseConverter"/> class.
    /// </summary>
    public MessageViewBaseConverter()
    {
    }

    /// <summary>
    /// Reads a known or unknown message-view variant.
    /// </summary>
    /// <param name="reader">The JSON reader positioned at the message view.</param>
    /// <param name="typeToConvert">The type being converted.</param>
    /// <param name="options">The serializer options providing nested type metadata.</param>
    /// <returns>The message view that was read.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The message view lacks a string discriminator.</exception>
    public override MessageViewBase? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        return ReadElement(document.RootElement, options);
    }

    /// <summary>
    /// Reads a known or unknown message-view variant from a parsed JSON element.
    /// </summary>
    /// <param name="element">The JSON element containing the message view. Values retained from it are cloned, so the owning document may be disposed afterwards.</param>
    /// <param name="options">The serializer options providing nested type metadata.</param>
    /// <returns>The message view that was read.</returns>
    /// <exception cref="JsonException">The message view lacks a string discriminator.</exception>
    /// <remarks>
    /// <para>This is shared with <see cref="SystemMessageViewReferenceConverter"/>, which handles lexicon fields that reference a system message view directly
    /// and so may omit <c>$type</c>.</para>
    /// </remarks>
    internal static MessageViewBase? ReadElement(JsonElement element, JsonSerializerOptions options)
    {
        element = InlineUnionConverterSupport.ApplyDuplicatePropertyPolicy(element, options);

        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("$type", out JsonElement discriminator) ||
            discriminator.ValueKind != JsonValueKind.String)
        {
            throw new JsonException("A message view must have a string $type discriminator.");
        }

        Type? type = discriminator.GetString() switch
        {
            "chat.bsky.convo.defs#messageView" => typeof(MessageView),
            "chat.bsky.convo.defs#deletedMessageView" => typeof(DeletedMessageView),
            "chat.bsky.convo.defs#systemMessageView" => typeof(SystemMessageView),
            "chat.bsky.convo.defs#messageBeforeUserJoinedGroupView" => typeof(MessageBeforeUserJoinedGroupView),
            _ => null
        };

        if (type is null)
        {
            return new MessageViewBase
            {
                ExtensionData = element.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal)
            };
        }

        return (MessageViewBase?)DiscriminatedJson.Deserialize(element, options.GetTypeInfo(type));
    }

    /// <summary>
    /// Writes a known message view or the retained JSON for an unknown variant.
    /// </summary>
    /// <param name="writer">The JSON writer.</param>
    /// <param name="value">The message view to write.</param>
    /// <param name="options">The serializer options providing nested type metadata.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">An unknown message view lacks its string discriminator.</exception>
    public override void Write(Utf8JsonWriter writer, MessageViewBase value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        string? discriminator = value switch
        {
            MessageView => "chat.bsky.convo.defs#messageView",
            DeletedMessageView => "chat.bsky.convo.defs#deletedMessageView",
            SystemMessageView => "chat.bsky.convo.defs#systemMessageView",
            MessageBeforeUserJoinedGroupView => "chat.bsky.convo.defs#messageBeforeUserJoinedGroupView",
            _ => null
        };

        if (discriminator is not null)
        {
            DiscriminatedJson.Serialize(writer, discriminator, value, options.GetTypeInfo(value.GetType()));
        }
        else
        {
            if (value.ExtensionData is null ||
                !value.ExtensionData.TryGetValue("$type", out JsonElement type) ||
                type.ValueKind != JsonValueKind.String)
            {
                throw new JsonException("An unknown message view must retain its string $type discriminator.");
            }

            writer.WriteStartObject();
            foreach (KeyValuePair<string, JsonElement> property in value.ExtensionData)
            {
                writer.WritePropertyName(property.Key);
                property.Value.WriteTo(writer);
            }
            writer.WriteEndObject();
        }
    }
}
