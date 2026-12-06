// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Admin;
using idunno.AtProto.Json;
using idunno.AtProto.Repo;

namespace idunno.AtProto.Moderation;

/// <summary>
/// Converts the open <c>com.atproto.moderation.createReport</c> subject union, preserving subject kinds that this SDK
/// does not recognize as <see cref="UnknownSubject"/>.
/// </summary>
/// <remarks>
/// <para><b>Why this is a converter and not <c>[JsonPolymorphic]</c>.</b> The report subject is an open Lexicon union, so a
/// service may return a <c>$type</c> this SDK does not know. <see cref="SubjectType"/> is abstract and has no extension data, so
/// the SDK's <c>IOpenLexiconUnion</c> adapter, which materializes the union base, cannot retain such a value. Built-in
/// <see cref="System.Text.Json"/> polymorphism would instead fail the whole response. <see cref="SubjectType"/> therefore carries
/// <c>[JsonConverter(typeof(SubjectTypeConverter))]</c> instead of <c>[JsonPolymorphic]</c> and <c>[JsonDerivedType]</c>;
/// <see cref="System.Text.Json"/> does not allow both on the same type.</para>
/// <para><b>Adding a known subject kind.</b> The discriminator map lives in this class, not in attributes on
/// <see cref="SubjectType"/>. To add a subject kind, update <em>both</em> <see cref="Read"/> and <see cref="Write"/>, register the
/// new concrete type in the SDK's <c>SourceGenerationContext</c>, and add known and unknown variant tests through
/// <see cref="ModerationReport"/>. A kind added only to one method reads or writes as <see cref="UnknownSubject"/> or fails.</para>
/// <para><b>Scope.</b> The attribute applies only when the declared type is <see cref="SubjectType"/>. Serializing a value whose
/// declared type is <see cref="StrongReference"/> or <see cref="RepoReference"/> uses that type's own contract and writes no
/// <c>$type</c>, which is what other Lexicons that embed a <c>com.atproto.repo.strongRef</c> require.</para>
/// <para><b>Missing discriminator.</b> A subject without a string <c>$type</c> is rejected: the Lexicon union requires one, and
/// the kind cannot be inferred safely.</para>
/// <para><b>Reference handling.</b> Known subjects are read and written through a nested serializer call. Such a call starts its
/// own reference scope, so subjects are always written inline, without <c>$id</c>, through a cached copy of the caller's options with
/// <see cref="JsonSerializerOptions.ReferenceHandler"/> cleared, using the shared <c>InlineUnionConverterSupport</c> helper. When the caller enables reference handling, <c>$id</c>, <c>$ref</c>
/// or <c>$values</c> inside a subject is rejected. Other <c>$</c>-prefixed properties on a known subject are discarded because the
/// known subject types have no extension data. See <c>devnotes/lexicon-open-unions.md</c>.</para>
/// <para>This converter is public so that a consumer's source-generated <see cref="JsonSerializerContext"/> can construct it.</para>
/// </remarks>
public sealed class SubjectTypeConverter : JsonConverter<SubjectType>
{
    /// <summary>
    /// The Lexicon discriminator for a <see cref="StrongReference"/> subject.
    /// </summary>
    private const string StrongReferenceDiscriminator = "com.atproto.repo.strongRef";

    /// <summary>
    /// The Lexicon discriminator for a <see cref="RepoReference"/> subject.
    /// </summary>
    private const string RepoReferenceDiscriminator = "com.atproto.admin.defs#repoRef";

    /// <summary>
    /// The description used in reference-metadata exception messages.
    /// </summary>
    private const string SubjectsDescription = "Moderation subjects";

    /// <summary>
    /// Initializes a new instance of the <see cref="SubjectTypeConverter"/> class.
    /// </summary>
    public SubjectTypeConverter()
    {
    }

    /// <summary>
    /// Reads a known subject, or retains an unrecognized subject as an <see cref="UnknownSubject"/>.
    /// </summary>
    /// <param name="reader">The reader positioned at the subject.</param>
    /// <param name="typeToConvert">The type to convert.</param>
    /// <param name="options">The serializer options providing the known subjects' contracts.</param>
    /// <returns>The subject that was read.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">
    /// Thrown when the subject is not a JSON object, has no string <c>$type</c>, contains reference metadata while reference
    /// handling is enabled, or is not a valid instance of its known subject type.
    /// </exception>
    public override SubjectType? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement element = InlineUnionConverterSupport.ApplyDuplicatePropertyPolicy(document.RootElement, options);

        if (element.ValueKind != JsonValueKind.Object ||
            !element.TryGetProperty("$type", out JsonElement discriminator) ||
            discriminator.ValueKind != JsonValueKind.String ||
            discriminator.GetString() is not string typeDiscriminator)
        {
            throw new JsonException("A moderation subject must be a JSON object with a string $type discriminator.");
        }

        InlineUnionConverterSupport.RejectReferenceMetadata(element, options, SubjectsDescription);

        return typeDiscriminator switch
        {
            StrongReferenceDiscriminator => DeserializeKnown<StrongReference>(element, options),
            RepoReferenceDiscriminator => DeserializeKnown<RepoReference>(element, options),
            _ => new UnknownSubject(element, typeDiscriminator)
        };
    }

    /// <summary>
    /// Writes a known subject preceded by its <c>$type</c>, or an <see cref="UnknownSubject"/> as its original JSON.
    /// </summary>
    /// <param name="writer">The writer to write to.</param>
    /// <param name="value">The subject to write.</param>
    /// <param name="options">The serializer options providing the known subjects' contracts.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">
    /// Thrown when the subject type is not supported, or an unknown subject contains reference metadata while reference handling is enabled.
    /// </exception>
    public override void Write(Utf8JsonWriter writer, SubjectType value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        switch (value)
        {
            case StrongReference strongReference:
                SerializeKnown(writer, StrongReferenceDiscriminator, strongReference, options);
                break;

            case RepoReference repoReference:
                SerializeKnown(writer, RepoReferenceDiscriminator, repoReference, options);
                break;

            case UnknownSubject unknownSubject:
                InlineUnionConverterSupport.RejectReferenceMetadata(unknownSubject.Value, options, SubjectsDescription);
                unknownSubject.Value.WriteTo(writer);
                break;

            default:
                throw new JsonException($"The moderation subject type '{value.GetType()}' is not supported.");
        }
    }

    /// <summary>
    /// Deserializes a known subject from <paramref name="element"/> after removing its <c>$</c>-prefixed properties.
    /// </summary>
    /// <typeparam name="T">The known subject type.</typeparam>
    /// <param name="element">The subject JSON object, including its <c>$type</c>.</param>
    /// <param name="options">The caller's serializer options.</param>
    /// <returns>The known subject.</returns>
    /// <exception cref="JsonException">Thrown when the object is not a valid <typeparamref name="T"/>.</exception>
    /// <remarks>
    /// <para><c>$type</c> must be removed because the concrete contracts do not declare it. Other <c>$</c>-prefixed properties are
    /// removed as well: the known subject types have no extension data, and the built-in serializer rejects unrecognized
    /// <c>$</c>-prefixed properties when it reads metadata.</para>
    /// </remarks>
    private static T DeserializeKnown<T>(JsonElement element, JsonSerializerOptions options) where T : SubjectType
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            foreach (JsonProperty property in element.EnumerateObject().Where(static property => !property.Name.StartsWith('$')))
            {
                property.WriteTo(writer);
            }
            writer.WriteEndObject();
        }

        return JsonSerializer.Deserialize(buffer.WrittenSpan, InlineUnionConverterSupport.GetInlineTypeInfo<T>(options))
            ?? throw new JsonException($"A {typeof(T).Name} moderation subject cannot be null.");
    }

    /// <summary>
    /// Writes a known subject as a JSON object whose first property is its <c>$type</c>.
    /// </summary>
    /// <typeparam name="T">The known subject type.</typeparam>
    /// <param name="writer">The writer to write to.</param>
    /// <param name="discriminator">The Lexicon discriminator for <typeparamref name="T"/>.</param>
    /// <param name="value">The subject to write.</param>
    /// <param name="options">The caller's serializer options.</param>
    private static void SerializeKnown<T>(Utf8JsonWriter writer, string discriminator, T value, JsonSerializerOptions options) where T : SubjectType
    {
        byte[] json = JsonSerializer.SerializeToUtf8Bytes(value, InlineUnionConverterSupport.GetInlineTypeInfo<T>(options));
        using JsonDocument document = JsonDocument.Parse(json);

        writer.WriteStartObject();
        writer.WriteString("$type", discriminator);
        foreach (JsonProperty property in document.RootElement.EnumerateObject().Where(static property => !property.NameEquals("$type")))
        {
            property.WriteTo(writer);
        }
        writer.WriteEndObject();
    }

}
