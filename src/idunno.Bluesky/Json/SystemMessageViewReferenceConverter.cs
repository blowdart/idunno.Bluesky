// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;
using idunno.Bluesky.Chat;

namespace idunno.Bluesky.Json;

/// <summary>
/// Converts a chat log <c>message</c> field that the lexicon declares as a direct reference to <c>chat.bsky.convo.defs#systemMessageView</c>.
/// </summary>
/// <remarks>
/// <para>A direct lexicon reference may omit <c>$type</c>, so a value without one is read as a <see cref="SystemMessageView"/>.
/// A value that carries a discriminator is read and written exactly as <see cref="MessageViewBaseConverter"/> would, which keeps
/// unknown variants intact.</para>
/// <para>Chat log variants whose <c>message</c> is a union, such as <c>logCreateMessage</c>, must not use this converter; a union value
/// without <c>$type</c> is invalid and continues to be rejected.</para>
/// </remarks>
internal sealed class SystemMessageViewReferenceConverter : JsonConverter<MessageViewBase>
{
    /// <summary>
    /// The converter used for values that carry a discriminator, and for writing.
    /// </summary>
    private static readonly MessageViewBaseConverter s_unionConverter = new();

    /// <summary>
    /// Reads a system message view, inferring its type when <c>$type</c> is absent.
    /// </summary>
    /// <param name="reader">The JSON reader positioned at the message view.</param>
    /// <param name="typeToConvert">The type being converted.</param>
    /// <param name="options">The serializer options providing nested type metadata.</param>
    /// <returns>The message view that was read.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The value is not a valid message view.</exception>
    public override MessageViewBase? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement element = InlineUnionConverterSupport.ApplyDuplicatePropertyPolicy(document.RootElement, options);

        if (element.ValueKind == JsonValueKind.Object && !element.TryGetProperty("$type", out _))
        {
            return (MessageViewBase?)DiscriminatedJson.Deserialize(element, options.GetTypeInfo(typeof(SystemMessageView)));
        }

        return MessageViewBaseConverter.ReadElement(element, options);
    }

    /// <summary>
    /// Writes the message view, including its discriminator.
    /// </summary>
    /// <param name="writer">The JSON writer.</param>
    /// <param name="value">The message view to write.</param>
    /// <param name="options">The serializer options providing nested type metadata.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">An unknown message view lacks its string discriminator.</exception>
    public override void Write(Utf8JsonWriter writer, MessageViewBase value, JsonSerializerOptions options) => s_unionConverter.Write(writer, value, options);
}
