// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

namespace idunno.Bluesky.Embed.Gallery;

/// <summary>
/// Preserves an <see cref="EmbeddedGallery"/> item whose type is not recognized by this SDK.
/// </summary>
/// <remarks>
/// <para>The original JSON is retained and written back unchanged, so reading and re-writing a gallery record does not lose
/// items added by a later revision of the Lexicon. Two instances are equal when their discriminators and raw JSON text are equal.</para>
/// </remarks>
public sealed class UnknownGalleryItem : IGalleryItem, IEquatable<UnknownGalleryItem>
{
    /// <summary>
    /// Initializes a new instance of the <see cref="UnknownGalleryItem"/> class.
    /// </summary>
    /// <param name="value">The original JSON value for the gallery item.</param>
    /// <param name="typeDiscriminator">The original Lexicon discriminator.</param>
    /// <exception cref="ArgumentNullException"><paramref name="typeDiscriminator"/> is <see langword="null"/>.</exception>
    internal UnknownGalleryItem(JsonElement value, string typeDiscriminator)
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

    /// <summary>
    /// Determines whether the specified <see cref="UnknownGalleryItem"/> has the same discriminator and JSON as the current instance.
    /// </summary>
    /// <param name="other">The item to compare.</param>
    /// <returns><see langword="true"/> if the items are equal; otherwise <see langword="false"/>.</returns>
    public bool Equals(UnknownGalleryItem? other)
    {
        if (ReferenceEquals(this, other))
        {
            return true;
        }

        return other is not null &&
            string.Equals(TypeDiscriminator, other.TypeDiscriminator, StringComparison.Ordinal) &&
            string.Equals(Value.GetRawText(), other.Value.GetRawText(), StringComparison.Ordinal);
    }

    /// <summary>
    /// Determines whether the specified object is an <see cref="UnknownGalleryItem"/> equal to the current instance.
    /// </summary>
    /// <param name="obj">The object to compare.</param>
    /// <returns><see langword="true"/> if the objects are equal; otherwise <see langword="false"/>.</returns>
    public override bool Equals(object? obj) => Equals(obj as UnknownGalleryItem);

    /// <summary>
    /// Returns a hash code derived from the discriminator and raw JSON text.
    /// </summary>
    /// <returns>The hash code for the current instance.</returns>
    public override int GetHashCode() => HashCode.Combine(
        StringComparer.Ordinal.GetHashCode(TypeDiscriminator),
        StringComparer.Ordinal.GetHashCode(Value.GetRawText()));
}
