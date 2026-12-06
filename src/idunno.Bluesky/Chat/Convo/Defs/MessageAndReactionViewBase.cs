// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Base record for the open union carried in a conversation's <c>lastReaction</c>, whose only currently known variant is <see cref="MessageAndReactionView"/>.
/// </summary>
/// <remarks>
/// <para>Variants this library does not recognize are returned as an instance of this type, with their fields, including
/// their original <c>$type</c>, retained in <see cref="ExtensionData"/> so they can be serialized again unchanged.</para>
/// </remarks>
// Unknown variants are retained by the SDK's open-union adapter. See devnotes/lexicon-open-unions.md before changing this metadata.
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToNearestAncestor)]
[JsonDerivedType(typeof(MessageAndReactionView), typeDiscriminator: "chat.bsky.convo.defs#messageAndReactionView")]
public record MessageAndReactionViewBase : IOpenLexiconUnion
{
    /// <summary>
    /// Creates a new instance of <see cref="MessageAndReactionViewBase"/>.
    /// </summary>
    public MessageAndReactionViewBase()
    {
    }

    /// <summary>
    /// Gets or sets properties that are not represented by strongly typed members, including the fields of an unknown variant.
    /// </summary>
    [NotNull]
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "Must be writable for JSON deserialization.")]
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; } = new Dictionary<string, JsonElement>();
}
