// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json.Serialization;

using idunno.AtProto;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Unspecced;
#pragma warning restore IDE0130

/// <summary>
/// An unhydrated reference to a Standard.site article or Grain gallery recommended for Atmosphere activity.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereActivityRecommendations#item</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereActivityRecommendation
{
    /// <summary>
    /// Creates a new instance of <see cref="AtmosphereActivityRecommendation"/>.
    /// </summary>
    /// <param name="uri">The <see cref="AtUri"/> of the recommended record.</param>
    /// <param name="feedContext">Optional opaque context for the recommendation, to be passed back when submitting recommendation events.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="uri"/> is <see langword="null"/>.</exception>
    [JsonConstructor]
    public AtmosphereActivityRecommendation(AtUri uri, string? feedContext = null)
    {
        ArgumentNullException.ThrowIfNull(uri);
        Uri = uri;
        FeedContext = feedContext;
    }

    /// <summary>
    /// Gets the <see cref="AtUri"/> of the recommended record.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public AtUri Uri { get; init; }

    /// <summary>
    /// Gets optional opaque context for the recommendation, to be passed back when submitting recommendation events.
    /// </summary>
    /// <remarks>
    /// <para>The lexicon limits this value to 2,000 characters. The value is reported by the server and is not validated on read.</para>
    /// </remarks>
    public string? FeedContext { get; init; }
}
