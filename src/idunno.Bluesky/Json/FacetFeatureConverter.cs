// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;
using idunno.Bluesky.RichText;

namespace idunno.Bluesky.Json;

/// <summary>
/// Converts rich-text facet-feature union values, retaining unknown variants as extension data.
/// </summary>
/// <remarks>
/// <para>Known discriminators are mapped in both <see cref="Read"/> and <see cref="Write"/>.
/// When adding a facet-feature variant, update both mappings and register its source-generated JSON metadata.
/// Configure consumer-generated contexts with the SDK's JSON options so the nested contracts remain available.</para>
/// </remarks>
public sealed class FacetFeatureConverter : JsonConverter<FacetFeature>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="FacetFeatureConverter"/> class.
    /// </summary>
    public FacetFeatureConverter()
    {
    }

    /// <summary>
    /// Reads a known or unknown facet-feature variant.
    /// </summary>
    /// <param name="reader">The JSON reader positioned at the facet feature.</param>
    /// <param name="typeToConvert">The type being converted.</param>
    /// <param name="options">The serializer options providing nested type metadata.</param>
    /// <returns>The facet feature that was read.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The facet feature lacks a string discriminator.</exception>
    public override FacetFeature? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement element = InlineUnionConverterSupport.ApplyDuplicatePropertyPolicy(document.RootElement, options);

        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("$type", out JsonElement discriminator) ||
            discriminator.ValueKind != JsonValueKind.String)
        {
            throw new JsonException("A facet feature must be an object with a string $type discriminator.");
        }

        Type? type = discriminator.GetString() switch
        {
            "app.bsky.richtext.facet#mention" => typeof(MentionFacetFeature),
            "app.bsky.richtext.facet#link" => typeof(LinkFacetFeature),
            "app.bsky.richtext.facet#tag" => typeof(TagFacetFeature),
            _ => null
        };

        if (type is null)
        {
            return new FacetFeature
            {
                ExtensionData = element.EnumerateObject().ToDictionary(property => property.Name, property => property.Value.Clone(), StringComparer.Ordinal)
            };
        }

        return (FacetFeature?)DiscriminatedJson.Deserialize(element, options.GetTypeInfo(type));
    }

    /// <summary>
    /// Writes a known facet feature or the retained JSON for an unknown variant.
    /// </summary>
    /// <param name="writer">The JSON writer.</param>
    /// <param name="value">The facet feature to write.</param>
    /// <param name="options">The serializer options providing nested type metadata.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">An unknown facet feature lacks its string discriminator.</exception>
    public override void Write(Utf8JsonWriter writer, FacetFeature value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        string? discriminator = value switch
        {
            MentionFacetFeature => "app.bsky.richtext.facet#mention",
            LinkFacetFeature => "app.bsky.richtext.facet#link",
            TagFacetFeature => "app.bsky.richtext.facet#tag",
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
                throw new JsonException("An unknown facet feature must retain its string $type discriminator.");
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
