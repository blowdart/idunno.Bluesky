// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using idunno.AtProto.Json;

namespace idunno.Bluesky.Embed.Gallery;

/// <summary>
/// Reads known gallery images and preserves unrecognized gallery item variants.
/// </summary>
/// <remarks>
/// <para>This converter is public so a consumer's source-generated context can resolve the gallery-item contract.
/// When adding a recognized gallery variant, update both conversion paths and its generated JSON metadata.</para>
/// <para><b>Reference handling.</b> System.Text.Json does not apply <see cref="ReferenceHandler"/> to values handled by a
/// custom converter, and a nested <see cref="JsonSerializer"/> call made from inside a converter starts a new reference
/// scope rather than joining the caller's. Passing reference-preserving options to that nested call would emit
/// <c>$id</c> values that collide with the outer document, and would reject the declared <c>$type</c> property of
/// <see cref="ViewImage"/> as unsupported metadata. This converter therefore reads and writes known items through a
/// cached copy of the caller's options with <see cref="JsonSerializerOptions.ReferenceHandler"/> cleared. Gallery items
/// are always written inline: object identity between items is not preserved, and reference metadata (<c>$id</c>,
/// <c>$ref</c>, <c>$values</c>) inside an item is rejected when the caller enables reference handling. The enclosing
/// gallery <see cref="View"/> and its <c>items</c> collection still take part in the caller's reference handling.
/// See <c>devnotes/lexicon-open-unions.md</c>.</para>
/// </remarks>
public sealed class ViewItemConverter : JsonConverter<IGalleryViewItem>
{
    /// <summary>
    /// Caches reference-free copies of reference-preserving options so each caller's options are copied only once.
    /// </summary>
    /// <remarks>
    /// <para>Keys are held weakly, so a copy is collected with the options it was derived from.</para>
    /// </remarks>
    private static readonly ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> s_inlineOptions = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="ViewItemConverter"/> class.
    /// </summary>
    public ViewItemConverter()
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
    /// <exception cref="JsonException">The item is not a JSON object or is not a recognized image shape.</exception>
    public override IGalleryViewItem? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement element = InlineUnionConverterSupport.ApplyDuplicatePropertyPolicy(document.RootElement, options);

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("A gallery item must be a JSON object.");
        }

        if (!element.TryGetProperty("$type", out JsonElement discriminator) ||
            discriminator.ValueKind != JsonValueKind.String ||
            discriminator.GetString() is not string typeDiscriminator ||
            typeDiscriminator == ViewImage.Discriminator)
        {
            RejectReferenceMetadata(element, options);
            return element.Deserialize(GetViewImageTypeInfo(options));
        }

        RejectReferenceMetadata(element, options);
        return new UnknownGalleryViewItem(element.Clone(), typeDiscriminator);
    }

    /// <summary>
    /// Writes a known gallery image or an unrecognized item using its original JSON.
    /// </summary>
    /// <param name="writer">The writer to write to.</param>
    /// <param name="value">The gallery item to write.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <exception cref="ArgumentNullException"><paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">The gallery item type is not supported.</exception>
    public override void Write(Utf8JsonWriter writer, IGalleryViewItem value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        if (value is UnknownGalleryViewItem unknownViewItem)
        {
            RejectReferenceMetadata(unknownViewItem.Value, options);
            unknownViewItem.Value.WriteTo(writer);
            return;
        }

        if (value is ViewImage viewImage)
        {
            if (options.ReferenceHandler is not null && viewImage.ExtensionData is not null &&
                (viewImage.ExtensionData.ContainsKey("$id") || viewImage.ExtensionData.ContainsKey("$ref") || viewImage.ExtensionData.ContainsKey("$values")))
            {
                throw new JsonException("Gallery items are serialized inline and cannot contain reference metadata ($id, $ref or $values).");
            }

            JsonSerializer.Serialize(writer, viewImage, GetViewImageTypeInfo(options));
            return;
        }

        throw new JsonException($"The gallery item type '{value.GetType()}' is not supported.");
    }

    /// <summary>
    /// Gets the <see cref="ViewImage"/> contract to use for a nested, inline serializer call.
    /// </summary>
    /// <param name="options">The caller's serializer options.</param>
    /// <returns>The contract from <paramref name="options"/>, or from a reference-free copy when the caller enables reference handling.</returns>
    /// <remarks>
    /// <para>The copy keeps the caller's resolver chain, converters and other settings, so consumer-owned
    /// source-generated contexts continue to supply the metadata. Only the reference handler is removed.</para>
    /// </remarks>
    private static JsonTypeInfo<ViewImage> GetViewImageTypeInfo(JsonSerializerOptions options)
    {
        JsonSerializerOptions inlineOptions = options.ReferenceHandler is null
            ? options
            : s_inlineOptions.GetValue(options, static source => new JsonSerializerOptions(source) { ReferenceHandler = null });

        return (JsonTypeInfo<ViewImage>)inlineOptions.GetTypeInfo(typeof(ViewImage));
    }

    /// <summary>
    /// Rejects reference metadata inside a gallery item when the caller enables reference handling.
    /// </summary>
    /// <param name="element">The gallery item.</param>
    /// <param name="options">The caller's serializer options.</param>
    /// <exception cref="JsonException">Reference handling is enabled and <paramref name="element"/> contains <c>$id</c>, <c>$ref</c> or <c>$values</c>.</exception>
    /// <remarks>
    /// <para>This converter never writes reference metadata for items. Accepting it on read would either fail to resolve a
    /// <c>$ref</c>, or retain a stale <c>$id</c> in extension data and later write a duplicate identifier. The same check
    /// runs on write, because an item read without reference handling may carry such properties.</para>
    /// </remarks>
    private static void RejectReferenceMetadata(JsonElement element, JsonSerializerOptions options)
    {
        if (options.ReferenceHandler is not null &&
            (element.TryGetProperty("$id", out _) || element.TryGetProperty("$ref", out _) || element.TryGetProperty("$values", out _)))
        {
            throw new JsonException("Gallery items are serialized inline and cannot contain reference metadata ($id, $ref or $values).");
        }
    }
}
