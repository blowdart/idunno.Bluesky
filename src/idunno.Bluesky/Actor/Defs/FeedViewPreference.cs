// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Actor;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// A user's <see cref="Preference"/>s controlling how posts in feeds are displayed.
/// </summary>
public sealed record class FeedViewPreference : Preference, IJsonOnDeserialized
{
    /// <summary>
    /// Creates a new instance of <see cref="FeedViewPreference"/>.
    /// </summary>
    /// <param name="feed">The URI of the feed, or an identifier which describes the feed.</param>
    /// <param name="hideReplies">Flag indicating whether to hide replies in the feed.</param>
    /// <param name="hideRepliesByUnfollowed">Flag indicating whether to hide replies in the feed if they are not by followed users.</param>
    /// <param name="hideRepliesByLikeCount">Minimum number of likes a reply must have in the feed before being shown.</param>
    /// <param name="hideReposts">Flag indicating whether to hide reposts in the feed.</param>
    /// <param name="hideQuotePosts">Flag indicating whether to hide quote posts in the feed.</param>
    public FeedViewPreference(string feed, bool hideReplies, bool hideRepliesByUnfollowed, int? hideRepliesByLikeCount, bool hideReposts, bool hideQuotePosts)
    {
        Feed = feed;
        HideReplies = hideReplies;
        HideRepliesByUnfollowed = hideRepliesByUnfollowed;
        HideRepliesByLikeCount = hideRepliesByLikeCount;
        HideReposts = hideReposts;
        HideQuotePosts = hideQuotePosts;
    }

    /// <summary>
    /// Creates a new instance of <see cref="FeedViewPreference"/> for deserialization.
    /// </summary>
    /// <remarks>
    /// <para>This is the JSON constructor. <c>app.bsky.actor.defs#feedViewPref</c> declares a default of <see langword="true"/>
    /// for <c>hideRepliesByUnfollowed</c>, so a preference that omits it must read as <see langword="true"/>. The lexicon default
    /// is applied by <see cref="IJsonOnDeserialized.OnDeserialized"/> rather than here, because source-generated metadata
    /// assigns init-only properties after construction and would overwrite a value seeded by this constructor. The other flags
    /// have no lexicon default and read as <see langword="false"/> when omitted. <see cref="Feed"/> is required, so the
    /// placeholder assigned here is always overwritten.</para>
    /// </remarks>
    [JsonConstructor]
    internal FeedViewPreference()
    {
        Feed = string.Empty;
    }

    /// <summary>
    /// The lexicon default for <see cref="HideRepliesByUnfollowed"/> when the value is omitted.
    /// </summary>
    private const bool DefaultHideRepliesByUnfollowed = true;

    /// <summary>
    /// Gets the URI of the feed, or an identifier which describes the feed.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public string Feed { get; init; }

    /// <summary>
    /// Flag indicating whether to hide replies in the feed.
    /// </summary>
    [JsonInclude]
    public bool HideReplies { get; init; }

    /// <summary>
    /// Flag indicating whether to hide replies in the feed if they are not by followed users.
    /// </summary>
    /// <remarks>
    /// <para>When the preference omits this value it reads as <see langword="true"/>, the lexicon default.</para>
    /// </remarks>
    [JsonIgnore]
    // .NET 8/9 source generation still binds ignored init-only members as constructor parameters, so the name must not collide with the wire property.
    [JsonPropertyName("hideRepliesByUnfollowedProjection")]
    [SuppressMessage("Major Code Smell", "S2292:Trivial properties should be auto-implemented", Justification = "IJsonOnDeserialized.OnDeserialized must assign the value after deserialization, which an init-only auto-property does not allow.")]
    public bool HideRepliesByUnfollowed
    {
        get => _hideRepliesByUnfollowed;
        init => _hideRepliesByUnfollowed = value;
    }

    /// <summary>
    /// Holds the value of <see cref="HideRepliesByUnfollowed"/>.
    /// </summary>
    private bool _hideRepliesByUnfollowed;

    /// <summary>
    /// Holds the <c>hideRepliesByUnfollowed</c> value read from JSON, or <see langword="null"/> when the JSON omitted it.
    /// </summary>
    /// <remarks>
    /// <para>This is only meaningful during deserialization. <see cref="IJsonOnDeserialized.OnDeserialized"/> uses it to tell an
    /// omitted value, which takes the lexicon default, from an explicit <see langword="false"/>.</para>
    /// </remarks>
    private bool? _hideRepliesByUnfollowedFromJson;

    /// <summary>
    /// Gets or sets the <c>hideRepliesByUnfollowed</c> wire value.
    /// </summary>
    /// <remarks>
    /// <para>Writing serializes the current value of <see cref="HideRepliesByUnfollowed"/>. Reading records the wire value without
    /// changing the public property, which is settled in <see cref="IJsonOnDeserialized.OnDeserialized"/> after every other
    /// member has been assigned.</para>
    /// </remarks>
    [JsonInclude]
    [JsonPropertyName("hideRepliesByUnfollowed")]
    internal bool HideRepliesByUnfollowedForJson
    {
        get => _hideRepliesByUnfollowed;
        set => _hideRepliesByUnfollowedFromJson = value;
    }

    /// <summary>
    /// Gets the minimum number of likes a reply must have in the feed before being shown
    /// </summary>
    [JsonInclude]
    public int? HideRepliesByLikeCount { get; init; }

    /// <summary>
    /// Flag indicating whether to hide reposts in the feed.
    /// </summary>
    [JsonInclude]
    public bool HideReposts { get; init; }

    /// <summary>
    /// Flag indicating whether to hide quote posts in the feed.
    /// </summary>
    [JsonInclude]
    public bool HideQuotePosts { get; init; }

    /// <summary>
    /// Applies the lexicon default for <c>hideRepliesByUnfollowed</c> once deserialization has finished.
    /// </summary>
    /// <remarks>
    /// <para>The wire value, if present, wins; otherwise <see cref="HideRepliesByUnfollowed"/> becomes <see langword="true"/>.
    /// Running last means any placeholder the serializer assigned to the init-only property is replaced.</para>
    /// </remarks>
    void IJsonOnDeserialized.OnDeserialized()
    {
        _hideRepliesByUnfollowed = _hideRepliesByUnfollowedFromJson ?? DefaultHideRepliesByUnfollowed;
        _hideRepliesByUnfollowedFromJson = null;
    }
}