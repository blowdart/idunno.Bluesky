// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto;
using idunno.Bluesky.Actor;

namespace idunno.Bluesky.Embed.External;

/// <summary>
/// Represents the state of the gallery as it relates to the requesting account.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.embed.external#viewGalleryViewerState</c> lexicon definition.</para>
/// </remarks>
public sealed record GalleryViewerState
{
    /// <summary>
    /// Gets the <see cref="AtUri"/> of the requesting account's like of the gallery, if the account has liked it.
    /// </summary>
    public AtUri? Like { get; init; }

    /// <summary>
    /// Gets up to three profiles of accounts the requesting account knows that have liked the gallery, if any.
    /// </summary>
    /// <exception cref="System.Text.Json.JsonException">The collection contains a <see langword="null"/> entry.</exception>
    public IReadOnlyCollection<ProfileViewBasic>? KnownLikers
    {
        get;
        init => field = ExternalViewCollection.Copy(value, nameof(KnownLikers));
    }

    /// <summary>
    /// Gets the number of accounts the requesting account knows that have liked the gallery, if available.
    /// </summary>
    public int? KnownLikerCount { get; init; }
}
