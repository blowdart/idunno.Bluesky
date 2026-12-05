// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>
/// Converts the open space policy union, preserving policy kinds that this SDK does not recognize as <see cref="UnknownSpacePolicy"/>.
/// </summary>
/// <remarks>
/// <para><b>Why this is a converter and not <c>[JsonPolymorphic]</c>.</b> A space policy is an open Lexicon union, so a service may
/// return a policy <c>$type</c> this SDK does not know. <see cref="SpacePolicy"/> is abstract and has no extension data, so the SDK's
/// <c>IOpenLexiconUnion</c> adapter, which materializes the union base, cannot retain such a value, and built-in
/// <see cref="System.Text.Json"/> polymorphism would fail the whole response. <see cref="SpacePolicy"/> therefore carries
/// <c>[JsonConverter(typeof(SpacePolicyConverter))]</c> instead of <c>[JsonPolymorphic]</c> and <c>[JsonDerivedType]</c>.</para>
/// <para><b>Adding a known policy kind.</b> The discriminator map lives in this class. To add a policy kind, create the concrete type with
/// its own <c>[JsonPolymorphic]</c>/<c>[JsonDerivedType(typeof(Self), "nsid")]</c> pair (so it writes its <c>$type</c> when serialized
/// directly), add it to <em>both</em> <see cref="Read"/> and <see cref="Write"/>, register it in the SDK's
/// <c>SpaceSourceGenerationContext</c>, and add known and unknown variant tests through a containing object such as
/// <see cref="SpacePolicyRecord"/>. A kind added only to one method reads as <see cref="UnknownSpacePolicy"/> or fails to write.</para>
/// <para><b>Discriminator.</b> A policy without a nonempty string <c>$type</c> is rejected. Each known concrete type reads and writes its
/// own <c>$type</c> through its polymorphism attributes, so the converter passes the complete object to the concrete contract.</para>
/// <para><b>Reference handling.</b> Known policies are read and written through a nested serializer call, which starts its own reference
/// scope. Policies are therefore always written inline, without <c>$id</c>, through a cached copy of the caller's options with
/// <see cref="JsonSerializerOptions.ReferenceHandler"/> cleared. When the caller enables reference handling, <c>$id</c>, <c>$ref</c> or
/// <c>$values</c> inside a policy is rejected. See <c>devnotes/lexicon-open-unions.md</c>.</para>
/// <para>This converter is public so that a consumer's source-generated <see cref="JsonSerializerContext"/> can construct it.</para>
/// </remarks>
public sealed class SpacePolicyConverter : JsonConverter<SpacePolicy>
{
    /// <summary>
    /// The Lexicon discriminator for a <see cref="PersonalSpacePolicy"/>.
    /// </summary>
    private const string PersonalDiscriminator = "com.atproto.personalspace.policy";

    /// <summary>
    /// The Lexicon discriminator for a <see cref="MemberSpacePolicy"/>.
    /// </summary>
    private const string MemberDiscriminator = "com.atproto.memberspace.policy";

    /// <summary>
    /// The Lexicon discriminator for a <see cref="ManagedSpacePolicy"/>.
    /// </summary>
    private const string ManagedDiscriminator = "com.atproto.managedspace.policy";

    /// <summary>
    /// The description used in reference-metadata exception messages.
    /// </summary>
    internal const string PoliciesDescription = "Space policies";

    /// <summary>
    /// Initializes a new instance of the <see cref="SpacePolicyConverter"/> class.
    /// </summary>
    public SpacePolicyConverter()
    {
    }

    /// <summary>
    /// Reads a known space policy, or retains an unrecognized policy as an <see cref="UnknownSpacePolicy"/>.
    /// </summary>
    /// <param name="reader">The reader positioned at the policy.</param>
    /// <param name="typeToConvert">The type to convert.</param>
    /// <param name="options">The serializer options providing the known policies' contracts.</param>
    /// <returns>The policy that was read.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">
    /// Thrown when the policy is not a JSON object, has no nonempty string <c>$type</c>, contains reference metadata while reference
    /// handling is enabled, or is not a valid instance of its known policy type.
    /// </exception>
    public override SpacePolicy Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement value = InlineUnionConverterSupport.ApplyDuplicatePropertyPolicy(document.RootElement, options);
        string discriminator = GetDiscriminator(value);
        InlineUnionConverterSupport.RejectReferenceMetadata(value, options, PoliciesDescription);

        return discriminator switch
        {
            PersonalDiscriminator => DeserializeKnown<PersonalSpacePolicy>(value, options),
            MemberDiscriminator => DeserializeKnown<MemberSpacePolicy>(value, options),
            ManagedDiscriminator => DeserializeKnown<ManagedSpacePolicy>(value, options),
            _ => new UnknownSpacePolicy(value)
        };
    }

    /// <summary>
    /// Writes a known space policy with its <c>$type</c>, or an <see cref="UnknownSpacePolicy"/> as its original JSON.
    /// </summary>
    /// <param name="writer">The writer to write to.</param>
    /// <param name="value">The policy to write.</param>
    /// <param name="options">The serializer options providing the known policies' contracts.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">
    /// Thrown when the policy type is not supported, or an unknown policy contains reference metadata while reference handling is enabled.
    /// </exception>
    public override void Write(Utf8JsonWriter writer, SpacePolicy value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        switch (value)
        {
            case PersonalSpacePolicy personal:
                JsonSerializer.Serialize(writer, personal, InlineUnionConverterSupport.GetInlineTypeInfo<PersonalSpacePolicy>(options));
                break;
            case MemberSpacePolicy member:
                JsonSerializer.Serialize(writer, member, InlineUnionConverterSupport.GetInlineTypeInfo<MemberSpacePolicy>(options));
                break;
            case ManagedSpacePolicy managed:
                JsonSerializer.Serialize(writer, managed, InlineUnionConverterSupport.GetInlineTypeInfo<ManagedSpacePolicy>(options));
                break;
            case UnknownSpacePolicy unknown:
                InlineUnionConverterSupport.RejectReferenceMetadata(unknown.Value, options, PoliciesDescription);
                unknown.Value.WriteTo(writer);
                break;
            default:
                throw new JsonException($"The space policy type '{value.GetType()}' is not supported.");
        }
    }

    /// <summary>
    /// Gets the policy discriminator, validating that <paramref name="value"/> is an object with a nonempty string <c>$type</c>.
    /// </summary>
    /// <param name="value">The policy JSON.</param>
    /// <returns>The discriminator.</returns>
    /// <exception cref="JsonException">Thrown when the policy has no valid discriminator.</exception>
    internal static string GetDiscriminator(JsonElement value)
    {
        if (value.ValueKind is not JsonValueKind.Object ||
            !value.TryGetProperty("$type", out JsonElement discriminator) ||
            discriminator.ValueKind is not JsonValueKind.String ||
            discriminator.GetString() is not string typeDiscriminator ||
            string.IsNullOrWhiteSpace(typeDiscriminator))
        {
            throw new JsonException("A space policy must be an object with a nonempty string $type.");
        }

        return typeDiscriminator;
    }

    /// <summary>
    /// Deserializes a known policy through its own contract, which reads the <c>$type</c> declared by its polymorphism attributes.
    /// </summary>
    /// <typeparam name="T">The known policy type.</typeparam>
    /// <param name="value">The policy JSON, including its <c>$type</c>.</param>
    /// <param name="options">The caller's serializer options.</param>
    /// <returns>The known policy.</returns>
    /// <exception cref="JsonException">Thrown when the object is not a valid <typeparamref name="T"/>.</exception>
    private static T DeserializeKnown<T>(JsonElement value, JsonSerializerOptions options) where T : SpacePolicy =>
        value.Deserialize(InlineUnionConverterSupport.GetInlineTypeInfo<T>(options))
            ?? throw new JsonException($"A {typeof(T).Name} cannot be null.");
}

/// <summary>
/// Converts an <see cref="UnknownSpacePolicy"/> serialized through its own declared type, without losing its discriminator or fields.
/// </summary>
/// <remarks>
/// <para><see cref="UnknownSpacePolicy"/> has no settable properties: its whole JSON object is its value. Without this converter, serializing
/// a value declared as <see cref="UnknownSpacePolicy"/> would write the <c>Value</c> wrapper rather than the policy. Values declared as
/// <see cref="SpacePolicy"/> are handled by <see cref="SpacePolicyConverter"/> instead. Reference metadata is rejected exactly as it is there.</para>
/// <para>This converter is public so that a consumer's source-generated <see cref="JsonSerializerContext"/> can construct it.</para>
/// </remarks>
public sealed class UnknownSpacePolicyConverter : JsonConverter<UnknownSpacePolicy>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UnknownSpacePolicyConverter"/> class.
    /// </summary>
    public UnknownSpacePolicyConverter()
    {
    }

    /// <summary>
    /// Reads any policy object as an <see cref="UnknownSpacePolicy"/>.
    /// </summary>
    /// <param name="reader">The reader positioned at the policy.</param>
    /// <param name="typeToConvert">The type to convert.</param>
    /// <param name="options">The serializer options.</param>
    /// <returns>The policy that was read.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">
    /// Thrown when the policy is not an object with a nonempty string <c>$type</c>, or contains reference metadata while reference handling is enabled.
    /// </exception>
    public override UnknownSpacePolicy Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);

        using JsonDocument document = JsonDocument.ParseValue(ref reader);
        JsonElement value = InlineUnionConverterSupport.ApplyDuplicatePropertyPolicy(document.RootElement, options);
        SpacePolicyConverter.GetDiscriminator(value);
        InlineUnionConverterSupport.RejectReferenceMetadata(value, options, SpacePolicyConverter.PoliciesDescription);
        return new UnknownSpacePolicy(value);
    }

    /// <summary>
    /// Writes the policy's original JSON object.
    /// </summary>
    /// <param name="writer">The writer to write to.</param>
    /// <param name="value">The policy to write.</param>
    /// <param name="options">The serializer options.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="writer"/>, <paramref name="value"/> or <paramref name="options"/> is <see langword="null"/>.</exception>
    /// <exception cref="JsonException">Thrown when the policy contains reference metadata while reference handling is enabled.</exception>
    public override void Write(Utf8JsonWriter writer, UnknownSpacePolicy value, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(writer);
        ArgumentNullException.ThrowIfNull(value);
        ArgumentNullException.ThrowIfNull(options);

        InlineUnionConverterSupport.RejectReferenceMetadata(value.Value, options, SpacePolicyConverter.PoliciesDescription);
        value.Value.WriteTo(writer);
    }
}
