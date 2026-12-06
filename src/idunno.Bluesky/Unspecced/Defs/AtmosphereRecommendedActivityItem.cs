// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Unspecced;
#pragma warning restore IDE0130

/// <summary>
/// A hydrated Standard.site article or Grain gallery recommended for Atmosphere activity.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereRecommendedActivity#item</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereRecommendedActivityItem
{
    /// <summary>
    /// Creates a new instance of <see cref="AtmosphereRecommendedActivityItem"/>.
    /// </summary>
    /// <param name="view">The hydrated view of the recommended record.</param>
    /// <param name="feedContext">Optional opaque context for the recommendation, to be passed back when submitting recommendation events.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="view"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public AtmosphereRecommendedActivityItem(View view, string? feedContext = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        View = view;
        FeedContext = feedContext;
    }

    /// <summary>
    /// Gets the hydrated view of the recommended record.
    /// </summary>
    /// <remarks>
    /// <para>This is an open union. Known variants deserialize as <see cref="Embed.External.ArticleView"/> or
    /// <see cref="Embed.External.GalleryView"/>. Unrecognized variants deserialize as a base <see cref="Bluesky.View"/> whose
    /// <see cref="Bluesky.View.ExtensionData"/> retains the original <c>$type</c> and fields.</para>
    /// </remarks>
    [JsonInclude]
    [JsonRequired]
    public View View { get; init; }

    /// <summary>
    /// Gets optional opaque context for the recommendation, to be passed back when submitting recommendation events.
    /// </summary>
    /// <remarks>
    /// <para>The lexicon limits this value to 2,000 characters. The value is reported by the server and is not validated on read.</para>
    /// </remarks>
    public string? FeedContext { get; init; }
}
