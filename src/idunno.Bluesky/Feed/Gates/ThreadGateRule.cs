// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;

namespace idunno.Bluesky.Feed.Gates;

/// <summary>
/// Base record for threadgate rules
/// </summary>
// The SDK preserves unknown union members without replacing these registrations. See devnotes/lexicon-open-unions.md.
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = false, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FailSerialization)]
[JsonDerivedType(typeof(MentionRule), typeDiscriminator: "app.bsky.feed.threadgate#mentionRule")]
[JsonDerivedType(typeof(FollowerRule), typeDiscriminator: "app.bsky.feed.threadgate#followerRule")]
[JsonDerivedType(typeof(FollowingRule), typeDiscriminator: "app.bsky.feed.threadgate#followingRule")]
[JsonDerivedType(typeof(ListRule), typeDiscriminator: "app.bsky.feed.threadgate#listRule")]
[SuppressMessage("Minor Code Smell", "S2094:Classes should not be empty", Justification = "Needed to discriminate on json type discriminator")]
public record ThreadGateRule : IOpenLexiconUnion, IOpenLexiconUnionMetadataPolicy
{
    /// <summary>
    /// A list of keys and element data that do not map to any strongly typed properties.
    /// </summary>
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; } = new Dictionary<string, JsonElement>();

    // Known rules historically discarded unknown metadata; the base must retain future variants' $type.
    bool IOpenLexiconUnionMetadataPolicy.DiscardUnknownMetadata => GetType() != typeof(ThreadGateRule);
}