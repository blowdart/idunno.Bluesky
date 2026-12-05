// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.Embed.Gallery;

/// <summary>
/// Represents a recognized or preserved item in an <see cref="EmbeddedGallery"/> record.
/// </summary>
/// <remarks>
/// <para>The <c>items</c> property of <see href="https://github.com/bluesky-social/atproto/blob/main/lexicons/app/bsky/embed/gallery.json">app.bsky.embed.gallery</see>
/// is an open union. <see cref="GalleryImage"/> is the only variant this SDK recognizes; any other variant is read as an
/// <see cref="UnknownGalleryItem"/> so it is written back unchanged. See <c>devnotes/lexicon-open-unions.md</c>.</para>
/// </remarks>
[JsonConverter(typeof(GalleryItemConverter))]
public interface IGalleryItem
{
    /// <summary>
    /// Gets the Lexicon discriminator identifying the gallery item variant.
    /// </summary>
    string TypeDiscriminator { get; }
}
