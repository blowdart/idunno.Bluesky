// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Unspecced;
#pragma warning restore IDE0130

/// <summary>
/// Converts one of the Atmosphere Explore section lists (<c>#articleList</c>, <c>#publicationList</c>, <c>#galleryList</c> and
/// <c>#livestreamList</c> in <c>app.bsky.unspecced.getAtmosphereExploreTab</c>) to and from a
/// <see cref="RecommendationReadOnlyCollection{T}"/>.
/// </summary>
/// <typeparam name="T">The section's item type, for example <see cref="AtmosphereArticleItem"/>.</typeparam>
/// <remarks>
/// <para>
/// <b>Why this converter exists.</b> On the wire each section is an object, <c>{ "items": [ ... ], "recIdStr": "..." }</c>,
/// where <c>items</c> is required and <c>recIdStr</c> is an optional recommendation identifier. The SDK surfaces each section
/// as a <see cref="RecommendationReadOnlyCollection{T}"/>, the same type every other recommendation endpoint returns, so callers
/// can enumerate a section directly and read <see cref="RecommendationReadOnlyCollection{T}.RecommendationId"/> from it.
/// <see cref="RecommendationReadOnlyCollection{T}"/> is a collection, and System.Text.Json always reads and writes collections
/// as JSON arrays, so without this converter the wire object cannot be bound to it. Other recommendation endpoints avoid
/// a converter by mapping an internal response model in their <c>BlueskyServer</c> method, but these lists are nested
/// inside <see cref="AtmosphereExploreTab"/>, which callers may also serialize and deserialize directly, so the mapping
/// has to happen on the property itself.
/// </para>
/// <para>
/// <b>How it is applied.</b> Each <see cref="AtmosphereExploreTab"/> section property carries
/// <c>[JsonConverter(typeof(AtmosphereExploreListConverter&lt;TItem&gt;))]</c> with the item type closed. A closed converter
/// type is constructed directly by the source generator, so this is trimming and Native AOT safe. If you add a new section
/// with the same <c>{ items, recIdStr }</c> shape, annotate its property the same way and register both the item type and the
/// <see cref="RecommendationReadOnlyCollection{T}"/> of it in <see cref="SourceGenerationContext"/>. Item metadata is
/// resolved from the serializer options, so an item type that is not registered fails with a
/// <see cref="NotSupportedException"/> instead of falling back to reflection.
/// </para>
/// <para>
/// <b>Validation.</b> Reading enforces the lexicon: <c>items</c> must be present and must not be <see langword="null"/>,
/// and no item may be <see langword="null"/>. Each item's own required properties, such as <c>view</c>, are enforced by its
/// <see cref="JsonRequiredAttribute"/> metadata. Unknown properties on the list object are skipped, so new optional fields
/// the AppView adds do not break deserialization. Writing produces <c>items</c>, then <c>recIdStr</c> only when
/// <see cref="RecommendationReadOnlyCollection{T}.RecommendationId"/> is not <see langword="null"/>.
/// </para>
/// <para>
/// This converter is internal because it encodes the shape of a single unspecced endpoint. It is not a general
/// mechanism for custom lexicons; those should model a wrapper object as an ordinary record.
/// </para>
/// <para>
/// Neither this converter nor <see cref="RecommendationReadOnlyCollection{T}"/> may be marked <c>[Experimental]</c>. The
/// System.Text.Json source generator emits code in <see cref="SourceGenerationContext"/> that names both types, and generated
/// code cannot suppress the resulting experimental diagnostic, so the build would fail.
/// </para>
/// </remarks>
internal sealed class AtmosphereExploreListConverter<T> : JsonConverter<RecommendationReadOnlyCollection<T>>
{
    /// <summary>
    /// The JSON property name of the list's items.
    /// </summary>
    private const string ItemsPropertyName = "items";

    /// <summary>
    /// The JSON property name of the list's optional recommendation identifier.
    /// </summary>
    private const string RecommendationIdPropertyName = "recIdStr";

    /// <inheritdoc/>
    /// <exception cref="JsonException">Thrown when the JSON is not an object, when <c>items</c> is missing or <see langword="null"/>, or when an item is <see langword="null"/>.</exception>
    public override RecommendationReadOnlyCollection<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException($"Expected an Atmosphere Explore list object, found {reader.TokenType}.");
        }

        JsonTypeInfo<T> itemTypeInfo = (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));
        List<T>? items = null;
        string? recommendationId = null;

        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject)
            {
                if (items is null)
                {
                    throw new JsonException($"An Atmosphere Explore list is missing the required '{ItemsPropertyName}' property.");
                }

                return new RecommendationReadOnlyCollection<T>(items, recommendationId);
            }

            if (reader.TokenType != JsonTokenType.PropertyName)
            {
                throw new JsonException($"Expected a property name, found {reader.TokenType}.");
            }

            if (reader.ValueTextEquals(ItemsPropertyName))
            {
                reader.Read();
                items = ReadItems(ref reader, itemTypeInfo);
            }
            else if (reader.ValueTextEquals(RecommendationIdPropertyName))
            {
                reader.Read();
                recommendationId = reader.TokenType switch
                {
                    JsonTokenType.Null => null,
                    JsonTokenType.String => reader.GetString(),
                    _ => throw new JsonException($"'{RecommendationIdPropertyName}' must be a string.")
                };
            }
            else
            {
                reader.Read();
                reader.Skip();
            }
        }

        throw new JsonException("Unexpected end of JSON while reading an Atmosphere Explore list.");
    }

    /// <inheritdoc/>
    public override void Write(Utf8JsonWriter writer, RecommendationReadOnlyCollection<T> value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);

        JsonTypeInfo<T> itemTypeInfo = (JsonTypeInfo<T>)options.GetTypeInfo(typeof(T));

        writer.WriteStartObject();
        writer.WritePropertyName(ItemsPropertyName);
        writer.WriteStartArray();
        foreach (T item in value)
        {
            JsonSerializer.Serialize(writer, item, itemTypeInfo);
        }

        writer.WriteEndArray();

        if (value.RecommendationId is not null)
        {
            writer.WriteString(RecommendationIdPropertyName, value.RecommendationId);
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// Reads the <c>items</c> array, rejecting a <see langword="null"/> array or <see langword="null"/> entries.
    /// </summary>
    /// <param name="reader">The reader, positioned on the value of <c>items</c>.</param>
    /// <param name="itemTypeInfo">The source-generated metadata for <typeparamref name="T"/>.</param>
    /// <returns>The items.</returns>
    /// <exception cref="JsonException">Thrown when the value is not an array or an entry is <see langword="null"/>.</exception>
    private static List<T> ReadItems(ref Utf8JsonReader reader, JsonTypeInfo<T> itemTypeInfo)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
        {
            throw new JsonException($"'{ItemsPropertyName}' must be an array.");
        }

        List<T> items = [];
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            T item = JsonSerializer.Deserialize(ref reader, itemTypeInfo)
                ?? throw new JsonException($"'{ItemsPropertyName}' entries must not be null.");
            items.Add(item);
        }

        return items;
    }
}
