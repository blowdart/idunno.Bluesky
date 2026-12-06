// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

namespace idunno.Bluesky.Embed.Gallery;

/// <summary>
/// Preserves a gallery item whose type is not recognized by this SDK.
/// </summary>
public sealed class UnknownGalleryViewItem : IGalleryViewItem
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UnknownGalleryViewItem"/> class.
    /// </summary>
    /// <param name="value">The original JSON value for the gallery item.</param>
    /// <param name="typeDiscriminator">The original Lexicon discriminator.</param>
    /// <exception cref="ArgumentNullException"><paramref name="typeDiscriminator"/> is <see langword="null"/>.</exception>
    internal UnknownGalleryViewItem(JsonElement value, string typeDiscriminator)
    {
        ArgumentNullException.ThrowIfNull(typeDiscriminator);

        Value = value;
        TypeDiscriminator = typeDiscriminator;
    }

    /// <summary>
    /// Gets the original JSON value for the gallery item.
    /// </summary>
    public JsonElement Value { get; }

    /// <inheritdoc/>
    public string TypeDiscriminator { get; }
}
