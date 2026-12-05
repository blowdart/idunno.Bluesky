// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using idunno.Bluesky.Chat;

namespace idunno.Bluesky.Json;

/// <summary>
/// Converts the <c>logs</c> array returned by <c>chat.bsky.convo.getLog</c>, retaining log kinds this library does not recognize.
/// </summary>
/// <remarks>
/// <para>Entries whose <c>$type</c> is declared as a <see cref="LogBase"/> variant are deserialized through the configured <see cref="LogBase"/>
/// contract, so their required fields are still enforced. Entries with any other string discriminator are returned as a <see cref="LogBase"/>
/// built directly from the JSON: <c>convoId</c> and <c>rev</c> populate <see cref="LogBase.ConversationId"/> and <see cref="LogBase.Revision"/>
/// when they are strings, and every other field, including <c>$type</c>, is kept in <see cref="LogBase.ExtensionData"/>.
/// This means a future log kind does not need to share the fields of today's kinds to be read, and cannot fail the rest of the page.</para>
/// <para>SDK JSON options omit the placeholder shared fields on writing, so absent or non-string values remain absent or in extension data.
/// Deserializing an isolated <see cref="LogBase"/> still uses its ordinary required-field contract; this fallback is specific to log pages.</para>
/// <para>An entry without a string <c>$type</c> is invalid for a lexicon union and is passed to the <see cref="LogBase"/> contract, which rejects it.</para>
/// </remarks>
internal sealed class ChatLogEntriesConverter : JsonConverter<ICollection<LogBase>>
{
    /// <summary>
    /// The <c>$type</c> values of the log kinds this library models, which are read through the <see cref="LogBase"/> contract.
    /// </summary>
    private static readonly HashSet<string> s_knownDiscriminators = GetKnownDiscriminators();

    /// <summary>
    /// Reads the array of log entries.
    /// </summary>
    /// <param name="reader">The JSON reader positioned at the start of the array.</param>
    /// <param name="typeToConvert">The type being converted.</param>
    /// <param name="options">The serializer options providing the <see cref="LogBase"/> contract.</param>
    /// <returns>The log entries, which may contain <see langword="null"/> entries when the server sent them.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The value is not an array, or a known log entry is invalid.</exception>
    public override ICollection<LogBase>? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        if (reader.TokenType == JsonTokenType.Null)
        {
            return null;
        }

        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException("The chat log must be an array.");
        }

        JsonTypeInfo typeInfo = options.GetTypeInfo(typeof(LogBase));

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
#if NET10_0_OR_GREATER
        if (!options.AllowDuplicateProperties)
        {
            AtProto.Json.TolerantPolymorphicConverter.ValidateNoDuplicateProperties(document.RootElement);
        }
#endif
        List<LogBase> entries = [];
        foreach (JsonElement element in document.RootElement.EnumerateArray())
        {
            entries.Add(ReadEntry(element, typeInfo)!);
        }

        return entries;
    }

    /// <summary>
    /// Writes the log entries through the configured <see cref="LogBase"/> contract.
    /// </summary>
    /// <param name="writer">The JSON writer.</param>
    /// <param name="value">The log entries to write.</param>
    /// <param name="options">The serializer options providing the <see cref="LogBase"/> contract.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    public override void Write(Utf8JsonWriter writer, ICollection<LogBase> value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        JsonTypeInfo typeInfo = options.GetTypeInfo(typeof(LogBase));

        writer.WriteStartArray();
        foreach (LogBase entry in value)
        {
            JsonSerializer.Serialize(writer, entry, typeInfo);
        }
        writer.WriteEndArray();
    }

    /// <summary>
    /// Reads the discriminators declared by the <see cref="JsonDerivedTypeAttribute"/>s on <see cref="LogBase"/>.
    /// </summary>
    /// <returns>The set of declared discriminators, compared ordinally.</returns>
    /// <remarks>
    /// <para>The attributes are read rather than <see cref="JsonTypeInfo.PolymorphismOptions"/> because the configured options wrap
    /// polymorphic contracts in a tolerant converter, which clears the polymorphism options on the resolved contract.
    /// Reading attributes from a statically known type is trimming and AOT safe.</para>
    /// </remarks>
    private static HashSet<string> GetKnownDiscriminators()
    {
        HashSet<string> result = [with(StringComparer.Ordinal)];
        foreach (JsonDerivedTypeAttribute attribute in typeof(LogBase).GetCustomAttributes(typeof(JsonDerivedTypeAttribute), inherit: false).Cast<JsonDerivedTypeAttribute>())
        {
            if (attribute.TypeDiscriminator is string discriminator)
            {
                result.Add(discriminator);
            }
        }

        return result;
    }

    /// <summary>
    /// Reads a single log entry.
    /// </summary>
    /// <param name="element">The JSON element for the entry.</param>
    /// <param name="typeInfo">The <see cref="LogBase"/> contract used for known and malformed entries.</param>
    /// <returns>The entry, or <see langword="null"/> when the server sent a JSON <see langword="null"/>.</returns>
    /// <exception cref="JsonException">A known or malformed entry is invalid.</exception>
    private static LogBase? ReadEntry(JsonElement element, JsonTypeInfo typeInfo)
    {
        if (element.ValueKind == JsonValueKind.Object &&
            element.TryGetProperty("$type", out JsonElement discriminator) &&
            discriminator.ValueKind == JsonValueKind.String &&
            !s_knownDiscriminators.Contains(discriminator.GetString()!))
        {
            return ReadUnknownEntry(element);
        }

        return (LogBase?)element.Deserialize(typeInfo);
    }

    /// <summary>
    /// Builds a <see cref="LogBase"/> for a log kind this library does not recognize, without applying the field requirements of known kinds.
    /// </summary>
    /// <param name="element">The JSON object for the entry, which has a string <c>$type</c>.</param>
    /// <returns>The entry, with every field other than string <c>convoId</c> and <c>rev</c> values retained in <see cref="LogBase.ExtensionData"/>.</returns>
    private static LogBase ReadUnknownEntry(JsonElement element)
    {
        string? conversationId = null;
        string? revision = null;
        Dictionary<string, JsonElement> extensionData = [];

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.NameEquals("convoId"))
            {
                conversationId = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                if (conversationId is null)
                {
                    extensionData[property.Name] = property.Value.Clone();
                }
                else
                {
                    extensionData.Remove(property.Name);
                }
            }
            else if (property.NameEquals("rev"))
            {
                revision = property.Value.ValueKind == JsonValueKind.String ? property.Value.GetString() : null;
                if (revision is null)
                {
                    extensionData[property.Name] = property.Value.Clone();
                }
                else
                {
                    extensionData.Remove(property.Name);
                }
            }
            else
            {
                extensionData[property.Name] = property.Value.Clone();
            }
        }

        LogBase result = new()
        {
            ConversationId = conversationId ?? string.Empty,
            Revision = revision ?? string.Empty,
            ExtensionData = extensionData
        };
        result.SetUnknownFieldPresence(conversationId is not null, revision is not null);
        return result;
    }
}
