// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.Bluesky.Actor;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Unspecced;
#pragma warning restore IDE0130

/// <summary>
/// Represents a curated Atmosphere application returned by <c>app.bsky.unspecced.getAtmosphereApps</c>.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereApps#appCard</c> lexicon definition. It differs from
/// <see cref="AtmosphereAppCard"/>, which is returned by the Atmosphere Explore tab: it has a <see cref="Banner"/> rather than a
/// background image and has no overlay or text colors.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereApp
{
    /// <summary>
    /// Gets the application identifier.
    /// </summary>
    public string? Id { get; init; }

    /// <summary>
    /// Gets the application title.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>
    /// Gets the application description.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Gets the application logo URI, using the application account's avatar when one is available.
    /// </summary>
    public Uri? Logo { get; init; }

    /// <summary>
    /// Gets the application banner URI, using the application account's banner when one is available.
    /// </summary>
    public Uri? Banner { get; init; }

    /// <summary>
    /// Gets the application URI.
    /// </summary>
    public Uri? Url { get; init; }

    /// <summary>
    /// Gets the application category.
    /// </summary>
    public string? Category { get; init; }

    /// <summary>
    /// Gets the application's Bluesky account profile, if any.
    /// </summary>
    /// <remarks>
    /// <para>This is <see langword="null"/> when no profile is configured for the application or the profile is unavailable.</para>
    /// </remarks>
    public ProfileViewDetailed? Profile { get; init; }
}
