// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;

namespace idunno.Bluesky.Unspecced;

/// <summary>
/// Represents a thread item in a post thread.
/// </summary>
/// <remarks>
/// <para>
/// A thread item whose <c>$type</c> discriminator is not one of the types known to this version of the SDK
/// deserializes to a bare <see cref="ThreadItemValue"/> rather than causing the containing response to fail.
/// Its discriminator and unrecognized fields are retained in <see cref="ExtensionData"/>.
/// </para>
/// </remarks>
// Known variants use the standard polymorphism metadata; see devnotes/lexicon-open-unions.md.
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(ThreadItemPost), "app.bsky.unspecced.defs#threadItemPost")]
[JsonDerivedType(typeof(ThreadItemNoUnauthenticated), "app.bsky.unspecced.defs#threadItemNoUnauthenticated")]
[JsonDerivedType(typeof(ThreadItemNotFound), "app.bsky.unspecced.defs#threadItemNotFound")]
[JsonDerivedType(typeof(ThreadItemBlocked), "app.bsky.unspecced.defs#threadItemBlocked")]
public record ThreadItemValue : IOpenLexiconUnion
{
    /// <summary>
    /// Gets or sets the JSON fields not represented by the selected thread item type.
    /// </summary>
    /// <value>The unrecognized fields, including the discriminator of an unknown variant.</value>
    [NotNull]
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "JSON extension data must be writable for deserialization.")]
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; } = new Dictionary<string, JsonElement>();
}
