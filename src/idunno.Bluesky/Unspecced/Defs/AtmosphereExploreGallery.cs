// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Unspecced;
#pragma warning restore IDE0130

/// <summary>
/// An unhydrated reference to a Grain gallery recommended for Atmosphere Explore.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereExploreGalleryRecommendations#gallery</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereExploreGallery
{
    /// <summary>
    /// Creates a new instance of <see cref="AtmosphereExploreGallery"/>.
    /// </summary>
    /// <param name="uri">The <see cref="AtUri"/> of the recommended gallery.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="uri"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public AtmosphereExploreGallery(AtUri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        Uri = uri;
    }

    /// <summary>
    /// Gets the <see cref="AtUri"/> of the recommended gallery.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public AtUri Uri { get; init; }
}
