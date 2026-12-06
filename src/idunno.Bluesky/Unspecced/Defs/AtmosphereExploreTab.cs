// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto.Repo;
using idunno.Bluesky.Actor;
using idunno.Bluesky.Embed.External;
using idunno.Bluesky.Feed;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Unspecced;
#pragma warning restore IDE0130

/// <summary>
/// Represents curated Atmosphere Explore content.
/// </summary>
public sealed record AtmosphereExploreTab
{
    /// <summary>
    /// Gets the optional announcement banner.
    /// </summary>
    public AtmosphereAnnouncementBanner? AnnouncementBanner { get; init; }

    /// <summary>
    /// Gets the curated articles.
    /// </summary>
    /// <remarks>
    /// <para><see cref="RecommendationReadOnlyCollection{T}.RecommendationId"/> holds the section's optional <c>recIdStr</c> recommendation identifier.</para>
    /// </remarks>
    [JsonRequired]
    [JsonConverter(typeof(AtmosphereExploreListConverter<AtmosphereArticleItem>))]
    public RecommendationReadOnlyCollection<AtmosphereArticleItem> Articles
    {
        get;
        init => field = RequiredSection(value);
    } = new();

    /// <summary>
    /// Gets the curated publications.
    /// </summary>
    /// <remarks>
    /// <para><see cref="RecommendationReadOnlyCollection{T}.RecommendationId"/> holds the section's optional <c>recIdStr</c> recommendation identifier.</para>
    /// </remarks>
    [JsonRequired]
    [JsonConverter(typeof(AtmosphereExploreListConverter<AtmospherePublicationItem>))]
    public RecommendationReadOnlyCollection<AtmospherePublicationItem> Publications
    {
        get;
        init => field = RequiredSection(value);
    } = new();

    /// <summary>
    /// Gets the curated photo galleries.
    /// </summary>
    /// <remarks>
    /// <para><see cref="RecommendationReadOnlyCollection{T}.RecommendationId"/> holds the section's optional <c>recIdStr</c> recommendation identifier.</para>
    /// </remarks>
    [JsonRequired]
    [JsonConverter(typeof(AtmosphereExploreListConverter<AtmosphereGalleryItem>))]
    public RecommendationReadOnlyCollection<AtmosphereGalleryItem> Photos
    {
        get;
        init => field = RequiredSection(value);
    } = new();

    /// <summary>
    /// Gets the curated livestreams.
    /// </summary>
    /// <remarks>
    /// <para><see cref="RecommendationReadOnlyCollection{T}.RecommendationId"/> holds the section's optional <c>recIdStr</c> recommendation identifier.</para>
    /// </remarks>
    [JsonRequired]
    [JsonConverter(typeof(AtmosphereExploreListConverter<AtmosphereLivestreamItem>))]
    public RecommendationReadOnlyCollection<AtmosphereLivestreamItem> Livestreams
    {
        get;
        init => field = RequiredSection(value);
    } = new();

    /// <summary>
    /// Gets the curated applications.
    /// </summary>
    [JsonRequired]
    public IReadOnlyList<AtmosphereAppCard> Apps
    {
        get;
        init => field = RequiredItems(value);
    } = [];

    /// <summary>
    /// Copies a list of application cards, rejecting a <see langword="null"/> list or <see langword="null"/> entries.
    /// </summary>
    /// <typeparam name="T">The item type.</typeparam>
    /// <param name="items">The items to validate.</param>
    /// <returns>A read-only copy of <paramref name="items"/>.</returns>
    /// <exception cref="JsonException">Thrown when <paramref name="items"/> or one of its entries is <see langword="null"/>.</exception>
    private static System.Collections.ObjectModel.ReadOnlyCollection<T> RequiredItems<T>(IReadOnlyList<T> items)
    {
        if (items is null || items.Any(item => item is null))
        {
            throw new JsonException("Explore collections and their items must be non-null.");
        }

        return Array.AsReadOnly(items.ToArray());
    }

    /// <summary>
    /// Validates a curated section, rejecting a <see langword="null"/> section, <see langword="null"/> entries, or entries without a hydrated view.
    /// </summary>
    /// <typeparam name="T">The section's item type.</typeparam>
    /// <param name="section">The section to validate.</param>
    /// <returns><paramref name="section"/>.</returns>
    /// <exception cref="JsonException">Thrown when <paramref name="section"/>, one of its entries, or an entry's view is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>System.Text.Json assigns <see langword="null"/> without calling <see cref="AtmosphereExploreListConverter{T}"/> when the
    /// JSON value is <see langword="null"/>, and <see cref="JsonRequiredAttribute"/> only checks that a property is present, so these checks
    /// are needed as well as the converter's.</para>
    /// </remarks>
    private static RecommendationReadOnlyCollection<T> RequiredSection<T>(RecommendationReadOnlyCollection<T> section)
    {
        if (section is null || section.Any(item => item is null
            or AtmosphereArticleItem { View: null }
            or AtmospherePublicationItem { View: null }
            or AtmosphereGalleryItem { View: null }
            or AtmosphereLivestreamItem { View: null }))
        {
            throw new JsonException("Explore sections, their items, and their items' hydrated views must be non-null.");
        }

        return section;
    }
}

/// <summary>
/// Represents a curated article.
/// </summary>
/// <param name="Featured">Deprecated. The AppView always returns <see langword="false"/>.</param>
/// <param name="View">The hydrated article.</param>
public sealed record AtmosphereArticleItem([property: JsonRequired] bool Featured, [property: JsonRequired] ArticleView View)
{
    /// <summary>
    /// Gets a strong reference to the Bluesky post associated with the article, as declared by its author, if any.
    /// </summary>
    /// <remarks>
    /// <para>The referenced post may not be available. Use <see cref="BlueskyPost"/> for the hydrated post.</para>
    /// </remarks>
    [JsonPropertyName("bskyPostRef")]
    public StrongReference? BlueskyPostReference { get; init; }

    /// <summary>
    /// Gets the hydrated Bluesky post associated with the article, if any.
    /// </summary>
    /// <remarks>
    /// <para>This is <see langword="null"/> when the post is unavailable to the viewer.</para>
    /// </remarks>
    [JsonPropertyName("viewBskyPost")]
    public PostView? BlueskyPost { get; init; }
}

/// <summary>
/// Represents a curated publication.
/// </summary>
/// <param name="Featured">Deprecated. The AppView always returns <see langword="false"/>.</param>
/// <param name="View">The hydrated publication.</param>
public sealed record AtmospherePublicationItem([property: JsonRequired] bool Featured, [property: JsonRequired] ArticlePublicationView View);

/// <summary>
/// Represents a curated photo gallery.
/// </summary>
/// <param name="Featured">Deprecated. The AppView always returns <see langword="false"/>.</param>
/// <param name="View">The hydrated gallery.</param>
public sealed record AtmosphereGalleryItem([property: JsonRequired] bool Featured, [property: JsonRequired] GalleryView View);

/// <summary>
/// Represents a curated livestream.
/// </summary>
/// <param name="Featured">Deprecated. The AppView always returns <see langword="false"/>.</param>
/// <param name="View">The hydrated livestream.</param>
public sealed record AtmosphereLivestreamItem([property: JsonRequired] bool Featured, [property: JsonRequired] LivestreamView View)
{
    /// <summary>
    /// Gets a strong reference to the Bluesky post that announced the livestream, as declared by its author, if any.
    /// </summary>
    /// <remarks>
    /// <para>The referenced post may not be available. Use <see cref="BlueskyPost"/> for the hydrated post.</para>
    /// </remarks>
    [JsonPropertyName("bskyPostRef")]
    public StrongReference? BlueskyPostReference { get; init; }

    /// <summary>
    /// Gets the hydrated Bluesky post that announced the livestream, if any.
    /// </summary>
    /// <remarks>
    /// <para>This is <see langword="null"/> when the post is unavailable to the viewer.</para>
    /// </remarks>
    [JsonPropertyName("viewBskyPost")]
    public PostView? BlueskyPost { get; init; }
}

/// <summary>
/// Represents an Atmosphere announcement banner.
/// </summary>
public sealed record AtmosphereAnnouncementBanner
{
    /// <summary>
    /// Gets the banner identifier.
    /// </summary>
    public string? Id { get; init; }

    /// <summary>
    /// Gets the banner title.
    /// </summary>
    public string? Title { get; init; }

    /// <summary>
    /// Gets the banner description.
    /// </summary>
    public string? Description { get; init; }

    /// <summary>
    /// Gets the destination URI.
    /// </summary>
    public Uri? Url { get; init; }

    /// <summary>
    /// Gets the banner image URI.
    /// </summary>
    public Uri? Image { get; init; }

    /// <summary>
    /// Gets the overlay color.
    /// </summary>
    public string? OverlayColor { get; init; }

    /// <summary>
    /// Gets the text color.
    /// </summary>
    public string? TextColor { get; init; }
}

/// <summary>
/// Represents a curated Atmosphere application.
/// </summary>
public sealed record AtmosphereAppCard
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
    /// Gets the application logo URI.
    /// </summary>
    public Uri? Logo { get; init; }

    /// <summary>
    /// Gets the background image URI.
    /// </summary>
    public Uri? BackgroundImage { get; init; }

    /// <summary>
    /// Gets the overlay color.
    /// </summary>
    public string? OverlayColor { get; init; }

    /// <summary>
    /// Gets the text color.
    /// </summary>
    public string? TextColor { get; init; }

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
    /// <para>This is <see langword="null"/> when no profile is configured for the application or the profile is unavailable.
    /// When it is present, <see cref="Logo"/> and <see cref="BackgroundImage"/> are the profile's avatar and banner.</para>
    /// </remarks>
    public ProfileViewDetailed? Profile { get; init; }
}
