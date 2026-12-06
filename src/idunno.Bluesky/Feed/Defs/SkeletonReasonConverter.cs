// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using idunno.AtProto.Json;

#pragma warning disable IDE0130 // Namespace follows the existing feed definition types.
namespace idunno.Bluesky.Feed;
#pragma warning restore IDE0130 // Namespace follows the existing feed definition types.

/// <summary>
/// Converts feed skeleton reasons while retaining unrecognized union variants.
/// </summary>
public sealed class SkeletonReasonConverter : JsonConverter<SkeletonReason>
{
    private const string RepostDiscriminator = "app.bsky.feed.defs#skeletonReasonRepost";
    private const string PinDiscriminator = "app.bsky.feed.defs#skeletonReasonPin";

    /// <summary>
    /// Initializes a new instance of the <see cref="SkeletonReasonConverter"/> class.
    /// </summary>
    public SkeletonReasonConverter()
    {
    }

    /// <summary>
    /// Reads a known or unrecognized skeleton reason.
    /// </summary>
    /// <param name="reader">The reader positioned at the reason.</param>
    /// <param name="typeToConvert">The type to convert.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <returns>The reason that was read.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The reason is not an object with a string <c>$type</c> discriminator.</exception>
    public override SkeletonReason? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement element = InlineUnionConverterSupport.ApplyDuplicatePropertyPolicy(document.RootElement, options);

        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("$type", out JsonElement discriminator) ||
            discriminator.ValueKind != JsonValueKind.String)
        {
            throw new JsonException("A feed skeleton reason must be an object with a string '$type' discriminator.");
        }

        string recordType = discriminator.GetString()!;

        if (recordType == RepostDiscriminator)
        {
            JsonTypeInfo<SkeletonReasonRepost> typeInfo = (JsonTypeInfo<SkeletonReasonRepost>)options.GetTypeInfo(typeof(SkeletonReasonRepost));
            return element.Deserialize(typeInfo);
        }

        if (recordType == PinDiscriminator)
        {
            JsonTypeInfo<SkeletonReasonPin> typeInfo = (JsonTypeInfo<SkeletonReasonPin>)options.GetTypeInfo(typeof(SkeletonReasonPin));
            return element.Deserialize(typeInfo);
        }

        Dictionary<string, JsonElement> properties = [];

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (property.Name != "$type")
            {
                properties[property.Name] = property.Value.Clone();
            }
        }

        return new SkeletonReason
        {
            RecordType = recordType,
            ExtensionData = properties
        };
    }

    /// <summary>
    /// Writes a known or unrecognized skeleton reason.
    /// </summary>
    /// <param name="writer">The writer to write to.</param>
    /// <param name="value">The reason to write.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The reason subtype is not supported.</exception>
    public override void Write(Utf8JsonWriter writer, SkeletonReason value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        string? discriminator = value switch
        {
            SkeletonReasonRepost => RepostDiscriminator,
            SkeletonReasonPin => PinDiscriminator,
            _ => null
        };

        if (discriminator is not null)
        {
            JsonElement element = JsonSerializer.SerializeToElement(value, options.GetTypeInfo(value.GetType()));
            writer.WriteStartObject();
            writer.WriteString("$type", discriminator);
            foreach (JsonProperty property in element.EnumerateObject().Where(property => !property.NameEquals("$type")))
            {
                property.WriteTo(writer);
            }
            writer.WriteEndObject();
            return;
        }

        if (value.RecordType is null)
        {
            throw new JsonException($"The skeleton reason type '{value.GetType()}' is not supported.");
        }

        writer.WriteStartObject();
        writer.WriteString("$type", value.RecordType);
        if (value.ExtensionData is not null)
        {
            foreach (KeyValuePair<string, JsonElement> property in value.ExtensionData)
            {
                writer.WritePropertyName(property.Key);
                property.Value.WriteTo(writer);
            }
        }
        writer.WriteEndObject();
    }
}
