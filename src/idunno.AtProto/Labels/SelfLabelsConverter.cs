// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;

namespace idunno.AtProto.Labels;

/// <summary>
/// Converts a record's open <c>labels</c> union, preserving label variants that this SDK does not recognize.
/// </summary>
/// <remarks>
/// <para><b>Why this is a converter and not <c>[JsonPolymorphic]</c>.</b> Records such as an actor profile, post, feed generator or
/// list declare <c>labels</c> as an open Lexicon union whose only known variant is <c>com.atproto.label.defs#selfLabels</c>.
/// A future variant is valid data and must not make the whole record unreadable. <see cref="SelfLabels"/> is both the declared
/// property type and the only known variant, so the SDK's <c>IOpenLexiconUnion</c> adapter cannot be used: it would materialize the
/// unknown variant as <see cref="SelfLabels"/> and the built-in serializer would then write the known discriminator as well as the
/// retained one. Changing every record's <c>Labels</c> property to a new base type would break existing callers. <see cref="SelfLabels"/>
/// therefore carries <c>[JsonConverter(typeof(SelfLabelsConverter))]</c> instead of <c>[JsonPolymorphic]</c> and <c>[JsonDerivedType]</c>;
/// <see cref="System.Text.Json"/> does not allow both on the same type.</para>
/// <para><b>Reading.</b> A <c>$type</c> of <c>com.atproto.label.defs#selfLabels</c> is read as labels and requires a <c>values</c> array of
/// at most <see cref="SelfLabels.MaximumLabels"/> items. An object without <c>$type</c> is read the same way: the previous
/// <c>[JsonPolymorphic]</c> contract accepted it, and rejecting it now would break records that were previously readable. Any other
/// string <c>$type</c> is retained, with the whole object, as an instance whose <see cref="SelfLabels.IsUnknownVariant"/> is
/// <see langword="true"/>. A non-string <c>$type</c> is rejected.</para>
/// <para><b>Writing.</b> Known labels are written with their <c>$type</c> first, followed by <c>values</c>. An unknown variant is
/// written exactly as it was read.</para>
/// <para><b>Adding a known variant.</b> The discriminator map lives in this class, not in attributes. If the Lexicon gains a
/// variant that the SDK should model, decide how it is represented on <see cref="SelfLabels"/>, update <em>both</em> <see cref="Read"/>
/// and <see cref="Write"/>, register any new types in the SDK's <c>SourceGenerationContext</c>, and add known and unknown variant tests
/// through a containing record. See <c>devnotes/lexicon-open-unions.md</c>.</para>
/// <para><b>Reference handling.</b> Individual labels are read and written through a nested serializer call, which starts its own
/// reference scope. Labels are therefore always written inline, using the shared <c>InlineUnionConverterSupport</c> helper, and
/// <c>$id</c>, <c>$ref</c> or <c>$values</c> inside a labels object is rejected when the caller enables reference handling.
/// Other <c>$</c>-prefixed properties on a known labels object are discarded, as they were before.</para>
/// <para>This converter is public so that a consumer's source-generated <see cref="JsonSerializerContext"/> can construct it.</para>
/// </remarks>
public sealed class SelfLabelsConverter : JsonConverter<SelfLabels>
{
    /// <summary>
    /// The description used in reference-metadata exception messages.
    /// </summary>
    private const string LabelsDescription = "Self labels";

    /// <summary>
    /// Initializes a new instance of the <see cref="SelfLabelsConverter"/> class.
    /// </summary>
    public SelfLabelsConverter()
    {
    }

    /// <summary>
    /// Reads known self labels, or retains an unrecognized <c>labels</c> variant.
    /// </summary>
    /// <param name="reader">The reader positioned at the labels value.</param>
    /// <param name="typeToConvert">The type to convert.</param>
    /// <param name="options">The serializer options providing the <see cref="SelfLabel"/> contract.</param>
    /// <returns>The labels that were read.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">
    /// Thrown when the value is not a JSON object, its <c>$type</c> is not a string, it contains reference metadata while reference
    /// handling is enabled, or known labels are missing <c>values</c>, have more than <see cref="SelfLabels.MaximumLabels"/> items,
    /// or contain an invalid label.
    /// </exception>
    public override SelfLabels? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement element = InlineUnionConverterSupport.ApplyDuplicatePropertyPolicy(document.RootElement, options);

        if (element.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Self labels must be a JSON object.");
        }

        InlineUnionConverterSupport.RejectReferenceMetadata(element, options, LabelsDescription);

        if (element.TryGetProperty("$type", out JsonElement discriminator))
        {
            if (discriminator.ValueKind != JsonValueKind.String || discriminator.GetString() is not string typeDiscriminator)
            {
                throw new JsonException("The $type discriminator of self labels must be a string.");
            }

            if (!string.Equals(typeDiscriminator, SelfLabels.SelfLabelsDiscriminator, StringComparison.Ordinal))
            {
                return new SelfLabels(element, typeDiscriminator);
            }
        }

        if (!element.TryGetProperty("values", out JsonElement valuesElement) || valuesElement.ValueKind != JsonValueKind.Array)
        {
            throw new JsonException("Self labels require a 'values' array.");
        }

        if (valuesElement.GetArrayLength() > SelfLabels.MaximumLabels)
        {
            throw new JsonException($"Self labels cannot contain more than {SelfLabels.MaximumLabels} values.");
        }

        List<SelfLabel> values = [];
        try
        {
            foreach (JsonElement value in valuesElement.EnumerateArray())
            {
                values.Add(value.Deserialize(InlineUnionConverterSupport.GetInlineTypeInfo<SelfLabel>(options))
                    ?? throw new JsonException("A self label cannot be null."));
            }
        }
        catch (ArgumentException ex)
        {
            throw new JsonException("A self label is invalid.", ex);
        }

        return new SelfLabels(values);
    }

    /// <summary>
    /// Writes known self labels preceded by their <c>$type</c>, or an unknown variant as its original JSON.
    /// </summary>
    /// <param name="writer">The writer to write to.</param>
    /// <param name="value">The labels to write.</param>
    /// <param name="options">The serializer options providing the <see cref="SelfLabel"/> contract.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">Thrown when an unknown variant contains reference metadata while reference handling is enabled.</exception>
    public override void Write(Utf8JsonWriter writer, SelfLabels value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        if (value.IsUnknownVariant)
        {
            InlineUnionConverterSupport.RejectReferenceMetadata(value.UnknownVariant.Value, options, LabelsDescription);
            value.UnknownVariant.Value.WriteTo(writer);
            return;
        }

        writer.WriteStartObject();
        writer.WriteString("$type", SelfLabels.SelfLabelsDiscriminator);
        writer.WritePropertyName("values");
        writer.WriteStartArray();
        foreach (SelfLabel label in value.Values)
        {
            JsonSerializer.Serialize(writer, label, InlineUnionConverterSupport.GetInlineTypeInfo<SelfLabel>(options));
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
