// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace idunno.AtProto.Json;

/// <summary>
/// Shared support for type-attached union converters that serialize their known variants through a nested serializer call.
/// </summary>
/// <remarks>
/// <para><b>Why this exists.</b> A converter such as <c>SubjectTypeConverter</c> or <c>SpacePolicyConverter</c> reads or writes a
/// known variant by calling <see cref="JsonSerializer"/> again with the caller's options. System.Text.Json does not apply reference
/// handling to values produced by a custom converter, and each nested call starts its own reference resolver. Passing reference-preserving
/// options to the nested call would therefore write an <c>$id</c> that collides with the outer document's identifiers and changes the
/// Lexicon wire shape, and on read would accept <c>$id</c>/<c>$ref</c> values that can never be resolved.</para>
/// <para>Such converters must instead write variants inline: use <see cref="GetInlineTypeInfo{T}"/> for every nested call, and call
/// <see cref="RejectReferenceMetadata"/> on the JSON object before reading it and before writing a preserved unknown value. The
/// containing object and collections still take part in the caller's reference handling; only identity between union values is not
/// preserved. See <c>devnotes/lexicon-open-unions.md</c>.</para>
/// </remarks>
internal static class InlineUnionConverterSupport
{
    /// <summary>
    /// Caches reference-free copies of reference-preserving options so each caller's options are copied only once.
    /// </summary>
    /// <remarks>
    /// <para>Keys are held weakly, so a copy is collected with the options it was derived from.</para>
    /// </remarks>
    private static readonly ConditionalWeakTable<JsonSerializerOptions, JsonSerializerOptions> s_inlineOptions = [];

    /// <summary>
    /// Applies the configured duplicate-property policy to a parsed JSON value.
    /// </summary>
    /// <param name="element">The JSON value to validate.</param>
    /// <param name="options">The serializer options in use.</param>
    /// <returns>A standalone JSON value with duplicate properties resolved to their last values.</returns>
    internal static JsonElement ApplyDuplicatePropertyPolicy(JsonElement element, JsonSerializerOptions options)
    {
        ValidateDuplicatePropertyPolicy(element, options);

#if NET10_0_OR_GREATER
        if (!options.AllowDuplicateProperties)
        {
            return element.Clone();
        }
#endif

        if (!ContainsDuplicateProperties(element))
        {
            return element.Clone();
        }

        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer, new JsonWriterOptions { MaxDepth = options.MaxDepth }))
        {
            WriteLastDuplicatePropertyValues(writer, element);
        }

        using JsonDocument document = JsonDocument.Parse(buffer.WrittenMemory, new JsonDocumentOptions { MaxDepth = options.MaxDepth });
        return document.RootElement.Clone();
    }

    /// <summary>
    /// Rejects duplicate properties when the serializer options disallow them.
    /// </summary>
    /// <param name="element">The JSON value to validate.</param>
    /// <param name="options">The serializer options in use.</param>
    internal static void ValidateDuplicatePropertyPolicy(JsonElement element, JsonSerializerOptions options)
    {
#if NET10_0_OR_GREATER
        if (!options.AllowDuplicateProperties)
        {
            TolerantPolymorphicConverter.ValidateNoDuplicateProperties(element);
        }
#endif
    }

    /// <summary>
    /// Gets the contract to use for a nested, inline serializer call.
    /// </summary>
    /// <typeparam name="T">The type to serialize or deserialize.</typeparam>
    /// <param name="options">The caller's serializer options.</param>
    /// <returns>The contract from <paramref name="options"/>, or from a reference-free copy when the caller enables reference handling.</returns>
    /// <remarks>
    /// <para>The copy keeps the caller's resolver chain, converters and other settings, so source-generated contracts and any contract
    /// modifiers still apply. Only <see cref="JsonSerializerOptions.ReferenceHandler"/> is removed.</para>
    /// </remarks>
    internal static JsonTypeInfo<T> GetInlineTypeInfo<T>(JsonSerializerOptions options)
    {
        JsonSerializerOptions inlineOptions = options.ReferenceHandler is null
            ? options
            : s_inlineOptions.GetValue(options, static source => new JsonSerializerOptions(source) { ReferenceHandler = null });

        return (JsonTypeInfo<T>)inlineOptions.GetTypeInfo(typeof(T));
    }

    /// <summary>
    /// Rejects reference metadata inside an inline union value when the caller enables reference handling.
    /// </summary>
    /// <param name="element">The union value's JSON object.</param>
    /// <param name="options">The caller's serializer options.</param>
    /// <param name="description">A description of the value for the exception message, for example "Moderation subjects".</param>
    /// <exception cref="JsonException">Thrown when reference handling is enabled and <paramref name="element"/> contains <c>$id</c>, <c>$ref</c> or <c>$values</c>.</exception>
    /// <remarks>
    /// <para>Inline values are never written with reference metadata. Accepting it on read would either fail to resolve a <c>$ref</c>, or retain
    /// a stale <c>$id</c> in a preserved unknown value and later write a duplicate identifier.</para>
    /// </remarks>
    internal static void RejectReferenceMetadata(JsonElement element, JsonSerializerOptions options, string description)
    {
        if (options.ReferenceHandler is not null &&
            element.ValueKind == JsonValueKind.Object &&
            (element.TryGetProperty("$id", out _) || element.TryGetProperty("$ref", out _) || element.TryGetProperty("$values", out _)))
        {
            throw new JsonException($"{description} are serialized inline and cannot contain reference metadata ($id, $ref or $values).");
        }
    }

    private static void WriteLastDuplicatePropertyValues(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                Dictionary<string, int> lastPositions = [with(StringComparer.Ordinal)];
                int position = 0;
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    lastPositions[property.Name] = position++;
                }

                writer.WriteStartObject();
                position = 0;
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (lastPositions[property.Name] == position)
                    {
                        writer.WritePropertyName(property.Name);
                        WriteLastDuplicatePropertyValues(writer, property.Value);
                    }
                    position++;
                }
                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (JsonElement item in element.EnumerateArray())
                {
                    WriteLastDuplicatePropertyValues(writer, item);
                }
                writer.WriteEndArray();
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }

    private static bool ContainsDuplicateProperties(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            HashSet<string> names = [with(StringComparer.Ordinal)];
            return element.EnumerateObject().Any(property =>
                !names.Add(property.Name) || ContainsDuplicateProperties(property.Value));
        }
        else if (element.ValueKind == JsonValueKind.Array)
        {
            return element.EnumerateArray().Any(ContainsDuplicateProperties);
        }

        return false;
    }
}
