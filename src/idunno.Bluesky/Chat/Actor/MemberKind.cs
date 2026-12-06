// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;

namespace idunno.Bluesky.Chat.Actor;

/// <summary>Base class for different types of conversation members.</summary>
// The SDK preserves unknown union members without replacing these registrations. See devnotes/lexicon-open-unions.md.
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToNearestAncestor)]
[JsonDerivedType(typeof(DirectConversationMember), typeDiscriminator: "chat.bsky.actor.defs#directConvoMember")]
[JsonDerivedType(typeof(GroupConversationMember), typeDiscriminator: "chat.bsky.actor.defs#groupConvoMember")]
[JsonDerivedType(typeof(PastGroupConversationMember), typeDiscriminator: "chat.bsky.actor.defs#pastGroupConvoMember")]
public record MemberKind : IOpenLexiconUnion
{
    /// <summary>
    /// A list of keys and element data that do not map to any strongly typed properties.
    /// </summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; } = new Dictionary<string, JsonElement>();
}