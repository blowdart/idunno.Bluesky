// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.Embed.Gallery;

/// <summary>
/// Represents a recognized or preserved item in a gallery view.
/// </summary>
[JsonConverter(typeof(ViewItemConverter))]
public interface IGalleryViewItem
{
    /// <summary>
    /// Gets the Lexicon discriminator identifying the gallery item variant.
    /// </summary>
    string TypeDiscriminator { get; }
}
