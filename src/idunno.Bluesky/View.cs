// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Json;

namespace idunno.Bluesky;

/// <summary>
/// Base class for views
/// </summary>
// This base and its polymorphic union descendants retain future variants through the SDK's
// open-union adapter. See devnotes/lexicon-open-unions.md before changing their metadata.
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToNearestAncestor)]
[JsonDerivedType(typeof(Feed.GeneratorView), typeDiscriminator: EmbeddedViewTypeDiscriminators.GeneratorView)]
[JsonDerivedType(typeof(Graph.ListViewBasic), typeDiscriminator: EmbeddedViewTypeDiscriminators.ListViewBasic)]
[JsonDerivedType(typeof(Graph.ListView), typeDiscriminator: EmbeddedViewTypeDiscriminators.ListView)]
[JsonDerivedType(typeof(Labeler.LabelerView), typeDiscriminator: EmbeddedViewTypeDiscriminators.LabelerView)]
[JsonDerivedType(typeof(Labeler.LabelerViewDetailed), typeDiscriminator: "app.bsky.labeler.defs#labelerViewDetailed")]
[JsonDerivedType(typeof(Graph.StarterPackViewBasic), typeDiscriminator: EmbeddedViewTypeDiscriminators.StarterPackViewBasic)]
[JsonDerivedType(typeof(Embed.ViewNotFound), typeDiscriminator: EmbeddedViewTypeDiscriminators.EmbedViewNotFound)]
[JsonDerivedType(typeof(Embed.ViewBlocked), typeDiscriminator: EmbeddedViewTypeDiscriminators.EmbedViewBlocked)]
[JsonDerivedType(typeof(Embed.ViewDetached), typeDiscriminator: EmbeddedViewTypeDiscriminators.EmbedViewDetached)]
[JsonDerivedType(typeof(Embed.ViewRecord), typeDiscriminator: EmbeddedViewTypeDiscriminators.ViewRecord)]
[JsonDerivedType(typeof(Embed.EmbeddedView), typeDiscriminator: EmbeddedViewTypeDiscriminators.EmbedView)]
[JsonDerivedType(typeof(Chat.Group.JoinLinkView), typeDiscriminator: "chat.bsky.group.defs#joinLinkView")]
[JsonDerivedType(typeof(Embed.External.ArticleView), typeDiscriminator: "app.bsky.embed.external#viewArticle")]
[JsonDerivedType(typeof(Embed.External.ArticlePublicationView), typeDiscriminator: "app.bsky.embed.external#viewArticlePublication")]
[JsonDerivedType(typeof(Embed.External.GalleryView), typeDiscriminator: "app.bsky.embed.external#viewGallery")]
[JsonDerivedType(typeof(Embed.External.LivestreamView), typeDiscriminator: "app.bsky.embed.external#viewLivestream")]
[JsonDerivedType(typeof(Feed.PostView), typeDiscriminator: "app.bsky.feed.defs#postView")]
[JsonDerivedType(typeof(Actor.ProfileViewBasic), typeDiscriminator: "app.bsky.actor.defs#profileViewBasic")]
[JsonDerivedType(typeof(Actor.ProfileView), typeDiscriminator: "app.bsky.actor.defs#profileView")]
[JsonDerivedType(typeof(Actor.ProfileViewDetailed), typeDiscriminator: "app.bsky.actor.defs#profileViewDetailed")]
public record View : IOpenLexiconUnion
{
    /// <summary>
    /// Creates a new instance of <see cref="View"/>.
    /// </summary>
    public View() { }

    /// <summary>
    /// A list of keys and element data that do not map to any strongly typed properties.
    /// </summary>
    [NotNull]
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "Must be writable for JSON deserialization.")]
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; } = new Dictionary<string, JsonElement>();
}