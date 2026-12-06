// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Chat;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Represents the kind of a conversation.
/// </summary>
// The SDK preserves unknown union members without replacing these registrations. See devnotes/lexicon-open-unions.md.
[JsonPolymorphic(UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[JsonDerivedType(typeof(DirectConversation), typeDiscriminator: "chat.bsky.convo.defs#directConvo")]
[JsonDerivedType(typeof(GroupConversation), typeDiscriminator: "chat.bsky.convo.defs#groupConvo")]
public record ConversationKind : IOpenLexiconUnion
{
    /// <summary>
    /// A list of keys and element data that do not map to any strongly typed properties.
    /// </summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; } = new Dictionary<string, JsonElement>();

    /// <summary>
    /// The value used to identify a conversation between two actors when filtering conversations by kind.
    /// </summary>
    public const string Direct = "direct";

    /// <summary>
    /// The value used to identify a conversation between three or more actors when filtering conversations by kind.
    /// </summary>
    public const string Group = "group";
}