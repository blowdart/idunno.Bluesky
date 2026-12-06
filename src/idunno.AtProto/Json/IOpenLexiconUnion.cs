// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.AtProto.Json;

/// <summary>
/// Marks a Lexicon union base that retains unknown variants as JSON extension data.
/// </summary>
/// <remarks>
/// <para>Apply <see cref="JsonPolymorphicAttribute"/> to a concrete, deserializable base class and register its
/// known variants with <see cref="JsonDerivedTypeAttribute"/>. Mark its readable and writable
/// <see cref="ExtensionData"/> property with <see cref="JsonExtensionDataAttribute"/>. Include the base, known
/// variants and any enclosing types in a source-generated JSON context.</para>
/// <para>Use <see cref="AtProtoJsonSerializerOptions.Create(Action{JsonSerializerOptions})"/> or the SDK's
/// equivalent Bluesky options with that context. The SDK retains an unknown <c>$type</c> and its payload in
/// <see cref="ExtensionData"/> while the built-in serializer continues to dispatch known variants. Plain
/// <see cref="JsonSerializerOptions"/> do not enable this behavior.</para>
/// <para>Derived classes inherit this opt-in. When a derived class registers only itself as a polymorphic
/// variant, it can also be read as a concrete object without a <c>$type</c>; its open-union base still
/// requires a discriminator when the value is read through that base.</para>
/// <para>The base contract must be able to represent every unknown variant: required base properties still
/// have to be present in its JSON. An unknown variant fails if the selected contract lacks readable and
/// writable extension data or its required fields are missing.</para>
/// </remarks>
public interface IOpenLexiconUnion
{
    /// <summary>
    /// Gets the extension data that retains unknown union fields and discriminators.
    /// </summary>
    /// <value>The JSON properties not otherwise represented by the union's selected contract.</value>
    IDictionary<string, JsonElement>? ExtensionData { get; }
}

/// <summary>
/// Preserves legacy metadata filtering for SDK union variants that previously discarded it.
/// </summary>
internal interface IOpenLexiconUnionMetadataPolicy
{
    /// <summary>
    /// Gets a value indicating whether to discard unknown metadata on the materialized variant.
    /// </summary>
    bool DiscardUnknownMetadata { get; }
}
