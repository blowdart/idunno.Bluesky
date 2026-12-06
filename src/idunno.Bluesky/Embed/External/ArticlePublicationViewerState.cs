// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.Bluesky.Actor;

namespace idunno.Bluesky.Embed.External;

/// <summary>
/// Represents the state of a publication as it relates to the requesting account.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.embed.external#viewArticlePublicationViewerState</c> lexicon definition.</para>
/// </remarks>
public sealed record ArticlePublicationViewerState
{
    /// <summary>
    /// Gets the <see cref="AtUri"/> of the requesting account's subscription to the publication, if the account is subscribed.
    /// </summary>
    public AtUri? Subscription { get; init; }

    /// <summary>
    /// Gets up to three profiles of accounts the requesting account knows that subscribe to the publication, if any.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">The collection contains a <see langword="null"/> entry.</exception>
    public IReadOnlyCollection<ProfileViewBasic>? KnownSubscribers
    {
        get;
        init => field = ExternalViewCollection.Copy(value, nameof(KnownSubscribers));
    }

    /// <summary>
    /// Gets the number of accounts the requesting account knows that subscribe to the publication, if available.
    /// </summary>
    public int? KnownSubscriberCount { get; init; }
}
