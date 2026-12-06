// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.Embed;

/// <summary>
/// Represents a view over an <see cref="EmbeddedImages"/> record.
/// </summary>
public sealed record EmbeddedImagesView : EmbeddedView
{
    /// <summary>
    /// Creates a new instance of <see cref="EmbeddedImagesView"/>.
    /// </summary>
    /// <param name="images">The collection of embedded images in a post.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="images"/> is <see langword="null" />.</exception>
    [JsonConstructor]
    public EmbeddedImagesView(IReadOnlyList<EmbeddedImageView> images)
    {
        ArgumentNullException.ThrowIfNull(images);

        Images = images;
    }

    /// <summary>
    /// Gets the collection of embedded images.
    /// </summary>
    /// <exception cref="ArgumentNullException">The value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>Entries that the server supplies as <see langword="null"/> are discarded.</para>
    /// </remarks>
    [JsonInclude]
    [JsonRequired]
    public IReadOnlyList<EmbeddedImageView> Images
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = [.. value.Where(image => image is not null)];
        }
    }
}