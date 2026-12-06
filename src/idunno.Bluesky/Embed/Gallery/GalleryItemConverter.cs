// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;

namespace idunno.Bluesky.Embed.Gallery;

/// <summary>
/// Reads known <see cref="GalleryImage"/> items and preserves unrecognized <see cref="EmbeddedGallery"/> item variants.
/// </summary>
/// <remarks>
/// <para>This converter is public so a consumer's source-generated context can resolve the gallery-item contract.
/// When adding a recognized gallery item variant, update both <see cref="Read"/> and <see cref="Write"/>, and register the variant's
/// generated JSON metadata.</para>
/// <para>An item without <c>$type</c>, or with the <c>app.bsky.embed.gallery#image</c> discriminator, is read as a <see cref="GalleryImage"/>,
/// matching the behavior of the polymorphism attributes on that type. Any other discriminator is read as an <see cref="UnknownGalleryItem"/>
/// and written back unchanged.</para>
/// <para><b>Reference handling.</b> Like the gallery view's <see cref="ViewItemConverter"/>, items are always read and written inline through a
/// reference-free copy of the caller's options, so identity between individual items is not preserved and reference metadata inside an item
/// is rejected when the caller enables reference handling. See <c>devnotes/lexicon-open-unions.md</c>.</para>
/// </remarks>
public sealed class GalleryItemConverter : JsonConverter<IGalleryItem>
{
    /// <summary>
    /// The discriminator of the only gallery item variant this SDK recognizes.
    /// </summary>
    internal const string ImageDiscriminator = "app.bsky.embed.gallery#image";

    /// <summary>
    /// Describes gallery items in exception messages raised for reference metadata.
    /// </summary>
    private const string Description = "Gallery items";

    /// <summary>
    /// Initializes a new instance of the <see cref="GalleryItemConverter"/> class.
    /// </summary>
    public GalleryItemConverter()
    {
    }

    /// <summary>
    /// Reads a gallery item, retaining an unrecognized item as its original JSON.
    /// </summary>
    /// <param name="reader">The reader positioned at the item.</param>
    /// <param name="typeToConvert">The type to convert.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <returns>The recognized or preserved gallery item.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The item is not a JSON object, is not a valid image, or contains reference metadata when reference handling is enabled.</exception>
    public override IGalleryItem? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement element = InlineUnionConverterSupport.ApplyDuplicatePropertyPolicy(document.RootElement, options);

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("A gallery item must be a JSON object.");
        }

        InlineUnionConverterSupport.RejectReferenceMetadata(element, options, Description);

        if (element.TryGetProperty("$type", out JsonElement discriminator) &&
            discriminator.ValueKind == JsonValueKind.String &&
            discriminator.GetString() is string typeDiscriminator &&
            !string.Equals(typeDiscriminator, ImageDiscriminator, StringComparison.Ordinal))
        {
            return new UnknownGalleryItem(element.Clone(), typeDiscriminator);
        }

        return element.Deserialize(InlineUnionConverterSupport.GetInlineTypeInfo<GalleryImage>(options));
    }

    /// <summary>
    /// Writes a known gallery image, or an unrecognized item using its original JSON.
    /// </summary>
    /// <param name="writer">The writer to write to.</param>
    /// <param name="value">The gallery item to write.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The gallery item type is not supported, or a preserved item contains reference metadata when reference handling is enabled.</exception>
    public override void Write(Utf8JsonWriter writer, IGalleryItem value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        switch (value)
        {
            case UnknownGalleryItem unknownItem:
                InlineUnionConverterSupport.RejectReferenceMetadata(unknownItem.Value, options, Description);
                unknownItem.Value.WriteTo(writer);
                break;

            case GalleryImage image:
                JsonSerializer.Serialize(writer, image, InlineUnionConverterSupport.GetInlineTypeInfo<GalleryImage>(options));
                break;

            default:
                throw new JsonException($"The gallery item type '{value.GetType()}' is not supported.");
        }
    }
}
