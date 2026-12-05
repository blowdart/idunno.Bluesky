// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

namespace idunno.Bluesky.Embed;

/// <summary>
/// Represents a view over an <see cref="EmbeddedExternal"/> record.
/// </summary>
public sealed record EmbeddedExternalView : EmbeddedView
{
    /// <summary>
    /// Creates a new instance of <see cref="EmbeddedExternalView"/>.
    /// </summary>
    /// <param name="external">The external view properties for the embedded media.</param>
    /// <exception cref="ArgumentNullException"><paramref name="external"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public EmbeddedExternalView(External.View external) : base()
    {
        ArgumentNullException.ThrowIfNull(external);

        External = external;
    }

    /// <summary>
    /// Gets the properties for this instance.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public External.View External { get; init; }

    /// <summary>
    /// Gets the typed view of the external content, if the server supplied one.
    /// </summary>
    /// <remarks>
    /// <para>This is an open union. Known variants deserialize as <see cref="External.ArticleView"/>, <see cref="External.ArticlePublicationView"/>,
    /// <see cref="External.GalleryView"/> or <see cref="External.LivestreamView"/>. Unrecognized variants deserialize as a base
    /// <see cref="Bluesky.View"/> whose <see cref="Bluesky.View.ExtensionData"/> retains the original <c>$type</c> and fields.</para>
    /// </remarks>
    public Bluesky.View? Data { get; init; }
}