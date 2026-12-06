// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

namespace idunno.Bluesky.Embed.Gallery;

/// <summary>
/// Represents a view over an embedded gallery in a post.
/// </summary>
public record View : EmbeddedView
{
    private List<IGalleryViewItem> _items = [];

    /// <summary>
    /// Initializes a new instance of the <see cref="View"/> class.
    /// </summary>
    [JsonConstructor]
    public View()
    {
        Items = [];
    }

    /// <summary>
    /// Creates a new instance of <see cref="View"/> from known image items.
    /// </summary>
    /// <param name="items">The collection of image items to include in the gallery view.</param>
    /// <exception cref="ArgumentNullException"><paramref name="items"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="items"/> contains a <see langword="null"/> entry.</exception>
    public View(ICollection<ViewImage> items)
    {
        ArgumentNullException.ThrowIfNull(items);

        Items = [.. items];
    }

    /// <summary>
    /// Gets or sets the collection of items included in the gallery view.
    /// </summary>
    /// <exception cref="ArgumentNullException">The collection is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The collection contains a <see langword="null"/> entry.</exception>
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "The property must remain settable so source-generated JSON contracts can resolve reference metadata.")]
    [JsonIgnore]
    public ICollection<IGalleryViewItem> Items
    {
        get => _items;
        set => SetItems(value);
    }

    /// <summary>
    /// Gets or sets the gallery items for JSON serialization.
    /// </summary>
    /// <exception cref="ArgumentNullException">The collection is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The collection contains a <see langword="null"/> entry.</exception>
    /// <remarks>
    /// <para>This property and <see cref="Items"/> share the same collection. Use <see cref="Items"/> in
    /// application code. The writable property lets source-generated JSON contracts populate the
    /// existing object so reference metadata can be resolved on the same serialization stack.</para>
    /// </remarks>
    [JsonPropertyName("items")]
    [JsonRequired]
    public IReadOnlyList<IGalleryViewItem> ItemsForJson
    {
        get => _items;
        set => SetItems(value);
    }

    /// <summary>
    /// Copies gallery items after rejecting null collections and entries.
    /// </summary>
    /// <param name="value">The collection of gallery items.</param>
    /// <exception cref="ArgumentNullException"><paramref name="value"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> contains a <see langword="null"/> entry.</exception>
    private void SetItems(IEnumerable<IGalleryViewItem> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        List<IGalleryViewItem> items = [.. value];
        if (items.Any(item => item is null))
        {
            throw new ArgumentException("Gallery items cannot contain null entries.", nameof(value));
        }

        _items = items;
    }
}