// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.AtProto.Json;
using idunno.AtProto.Repo;
using idunno.Bluesky.Actor;
using idunno.Bluesky.Embed.External;
using idunno.Bluesky.Feed;

#pragma warning disable IDE0130 // Preserve the established namespace independently of folder layout.
namespace idunno.Bluesky.Unspecced;
#pragma warning restore IDE0130

/// <summary>
/// A page of the viewer's Atmosphere activity timeline, in the normalized version 2 shape.
/// </summary>
/// <remarks>
/// <para>This is the output of <c>app.bsky.unspecced.getAtmosphereTimelineV2</c>. Actor profiles are not repeated in each entry; look up an entry's actor
/// <see cref="Did"/> in <see cref="RelatedViews"/>.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereTimelineV2
{
    /// <summary>
    /// Gets the cursor to pass to retrieve the next page, if any.
    /// </summary>
    public string? Cursor { get; init; }

    /// <summary>
    /// Gets the activities and activity groups on this page, sorted newest first.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    /// <remarks>
    /// <para>Each entry is an open union; see <see cref="AtmosphereTimelineV2FeedItem"/>.</para>
    /// </remarks>
    [JsonRequired]
    public IReadOnlyCollection<AtmosphereTimelineV2FeedItem> Feed
    {
        get;
        init => field = ExternalViewCollection.Require(ExternalViewCollection.Copy(value, nameof(Feed)), nameof(Feed));
    } = [];

    /// <summary>
    /// Gets reusable views referenced by entries in <see cref="Feed"/>.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    /// <remarks>
    /// <para>Known variants deserialize as <see cref="ProfileViewBasic"/>. Each entry is an open union and requires a <c>$type</c>; unrecognized variants deserialize as a base <see cref="Bluesky.View"/> whose <see cref="Bluesky.View.ExtensionData"/> retains the original <c>$type</c> and fields.</para>
    /// </remarks>
    [JsonRequired]
    public IReadOnlyCollection<View> RelatedViews
    {
        get;
        init => field = ExternalViewCollection.Require(ExternalViewCollection.Copy(value, nameof(RelatedViews)), nameof(RelatedViews));
    } = [];
}

/// <summary>
/// Base type for an entry in a version 2 Atmosphere activity timeline page.
/// </summary>
/// <remarks>
/// <para>This is the open union of entries in the <c>app.bsky.unspecced.getAtmosphereTimelineV2</c> <c>feed</c>. Known variants deserialize as <see cref="AtmosphereTimelineV2ActivityItem"/>, <see cref="AtmosphereTimelineV2ActorGroup"/>, <see cref="AtmosphereTimelineV2SubjectGroup"/>.
/// Unrecognized variants deserialize as a base <see cref="AtmosphereTimelineV2FeedItem"/> whose <see cref="ExtensionData"/> retains the original
/// <c>$type</c> and fields, so clients can skip entries they do not recognize, as the lexicon requires.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
// This base retains future variants through the SDK's open-union adapter. See devnotes/lexicon-open-unions.md
// before changing its metadata. It declares no required properties so that any unknown variant can be represented.
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToNearestAncestor)]
[JsonDerivedType(typeof(AtmosphereTimelineV2ActivityItem), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimelineV2#activityItem")]
[JsonDerivedType(typeof(AtmosphereTimelineV2ActorGroup), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimelineV2#activityActorGroup")]
[JsonDerivedType(typeof(AtmosphereTimelineV2SubjectGroup), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimelineV2#activitySubjectGroup")]
public record AtmosphereTimelineV2FeedItem : IOpenLexiconUnion
{
    /// <summary>
    /// Creates a new instance of <see cref="AtmosphereTimelineV2FeedItem"/>.
    /// </summary>
    public AtmosphereTimelineV2FeedItem() { }

    /// <summary>
    /// Gets or sets the keys and element data that do not map to any strongly typed properties, including the original
    /// <c>$type</c> of an unrecognized variant.
    /// </summary>
    [NotNull]
    [SuppressMessage("Usage", "CA2227:Collection properties should be read only", Justification = "Must be writable for JSON deserialization.")]
    [JsonExtensionData]
    public IDictionary<string, JsonElement>? ExtensionData { get; set; } = new Dictionary<string, JsonElement>();
}

/// <summary>
/// A single activity in a version 2 Atmosphere activity timeline.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimelineV2#activityItem</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
[JsonPolymorphic(UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[JsonDerivedType(typeof(AtmosphereTimelineV2ActivityItem), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimelineV2#activityItem")]
public record AtmosphereTimelineV2ActivityItem : AtmosphereTimelineV2FeedItem
{
    /// <summary>
    /// Gets a strong reference to the activity record.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    [JsonPropertyName("ref")]
    public StrongReference Reference
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Reference));
    } = null!;

    /// <summary>
    /// Gets the <see cref="Nsid"/> of the collection the activity record belongs to.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Nsid Collection
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Collection));
    } = null!;

    /// <summary>
    /// Gets the date and time the activity was indexed.
    /// </summary>
    [JsonRequired]
    public DateTimeOffset IndexedAt { get; init; }

    /// <summary>
    /// Gets the <see cref="Did"/> of the actor who performed the activity.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Did Actor
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Actor));
    } = null!;

    /// <summary>
    /// Gets the subject of the activity.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public AtmosphereTimelineV2Subject Subject
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Subject));
    } = null!;

    /// <summary>
    /// Gets related activity on the same subject from the same page, if any.
    /// </summary>
    /// <exception cref="JsonException">The collection contains a <see langword="null"/> entry.</exception>
    public IReadOnlyCollection<AtmosphereTimelineV2RelatedActivity>? RelatedActivity
    {
        get;
        init => field = ExternalViewCollection.Copy(value, nameof(RelatedActivity));
    }
}

/// <summary>
/// An activity related to a version 2 Atmosphere activity item.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimelineV2#activityItemRelatedActivity</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereTimelineV2RelatedActivity
{
    /// <summary>
    /// Gets a strong reference to the related activity record.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    [JsonPropertyName("ref")]
    public StrongReference Reference
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Reference));
    } = null!;

    /// <summary>
    /// Gets the <see cref="Nsid"/> of the collection the related activity record belongs to.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Nsid Collection
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Collection));
    } = null!;

    /// <summary>
    /// Gets the date and time the related activity was indexed.
    /// </summary>
    [JsonRequired]
    public DateTimeOffset IndexedAt { get; init; }

    /// <summary>
    /// Gets the <see cref="Did"/> of the actor who performed the related activity.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Did Actor
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Actor));
    } = null!;
}

/// <summary>
/// The subject of one or more version 2 Atmosphere activities.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimelineV2#activitySubject</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereTimelineV2Subject
{
    /// <summary>
    /// Gets a strong reference to the subject record.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    [JsonPropertyName("ref")]
    public StrongReference Reference
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Reference));
    } = null!;

    /// <summary>
    /// Gets the hydrated view of the subject.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>Known variants deserialize as <see cref="ArticleView"/>, <see cref="ArticlePublicationView"/>, <see cref="GalleryView"/> or <see cref="LivestreamView"/>. This is an open union. Unrecognized variants deserialize as a base <see cref="Bluesky.View"/> whose <see cref="Bluesky.View.ExtensionData"/> retains the original <c>$type</c> and fields.</para>
    /// </remarks>
    [JsonRequired]
    public View View
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(View));
    } = null!;

    /// <summary>
    /// Gets a strong reference to the Bluesky post associated with the subject, if any.
    /// </summary>
    public StrongReference? BskyPostRef { get; init; }

    /// <summary>
    /// Gets the view of the Bluesky post associated with the subject, if any.
    /// </summary>
    public PostView? BskyPostView { get; init; }
}

/// <summary>
/// A group of activities by a single actor in a version 2 Atmosphere activity timeline.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimelineV2#activityActorGroup</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
[JsonPolymorphic(UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[JsonDerivedType(typeof(AtmosphereTimelineV2ActorGroup), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimelineV2#activityActorGroup")]
public record AtmosphereTimelineV2ActorGroup : AtmosphereTimelineV2FeedItem
{
    /// <summary>
    /// Gets the <see cref="Nsid"/> of the collection the grouped activity records belong to.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Nsid Collection
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Collection));
    } = null!;

    /// <summary>
    /// Gets the date and time the group was indexed.
    /// </summary>
    [JsonRequired]
    public DateTimeOffset IndexedAt { get; init; }

    /// <summary>
    /// Gets the <see cref="Did"/> of the actor whose activities are grouped.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Did Actor
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Actor));
    } = null!;

    /// <summary>
    /// Gets the subjects of the grouped activities.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    [JsonRequired]
    public IReadOnlyCollection<AtmosphereTimelineV2Subject> Subjects
    {
        get;
        init => field = ExternalViewCollection.Require(ExternalViewCollection.Copy(value, nameof(Subjects)), nameof(Subjects));
    } = [];

    /// <summary>
    /// Gets the grouped activities.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    [JsonRequired]
    public IReadOnlyCollection<AtmosphereTimelineV2ActorGroupActivity> Activities
    {
        get;
        init => field = ExternalViewCollection.Require(ExternalViewCollection.Copy(value, nameof(Activities)), nameof(Activities));
    } = [];
}

/// <summary>
/// An activity within a version 2 Atmosphere actor group.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimelineV2#activityActorGroupItem</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereTimelineV2ActorGroupActivity
{
    /// <summary>
    /// Gets a strong reference to the activity record.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    [JsonPropertyName("ref")]
    public StrongReference Reference
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Reference));
    } = null!;

    /// <summary>
    /// Gets the date and time the activity was indexed.
    /// </summary>
    [JsonRequired]
    public DateTimeOffset IndexedAt { get; init; }

    /// <summary>
    /// Gets the <see cref="AtUri"/> of the activity's subject, matching an entry in <see cref="AtmosphereTimelineV2ActorGroup.Subjects"/>.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public AtUri Subject
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Subject));
    } = null!;
}

/// <summary>
/// A group of activities about a single subject in a version 2 Atmosphere activity timeline.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimelineV2#activitySubjectGroup</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
[JsonPolymorphic(UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[JsonDerivedType(typeof(AtmosphereTimelineV2SubjectGroup), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimelineV2#activitySubjectGroup")]
public record AtmosphereTimelineV2SubjectGroup : AtmosphereTimelineV2FeedItem
{
    /// <summary>
    /// Gets the <see cref="Nsid"/> of the collection the grouped activity records belong to.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Nsid Collection
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Collection));
    } = null!;

    /// <summary>
    /// Gets the date and time the group was indexed.
    /// </summary>
    [JsonRequired]
    public DateTimeOffset IndexedAt { get; init; }

    /// <summary>
    /// Gets the subject the grouped activities refer to.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public AtmosphereTimelineV2Subject Subject
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Subject));
    } = null!;

    /// <summary>
    /// Gets the grouped activities.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    [JsonRequired]
    public IReadOnlyCollection<AtmosphereTimelineV2SubjectGroupActivity> Activities
    {
        get;
        init => field = ExternalViewCollection.Require(ExternalViewCollection.Copy(value, nameof(Activities)), nameof(Activities));
    } = [];
}

/// <summary>
/// An activity within a version 2 Atmosphere subject group.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimelineV2#activitySubjectGroupItem</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereTimelineV2SubjectGroupActivity
{
    /// <summary>
    /// Gets a strong reference to the activity record.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    [JsonPropertyName("ref")]
    public StrongReference Reference
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Reference));
    } = null!;

    /// <summary>
    /// Gets the date and time the activity was indexed.
    /// </summary>
    [JsonRequired]
    public DateTimeOffset IndexedAt { get; init; }

    /// <summary>
    /// Gets the <see cref="Did"/> of the actor who performed the activity.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Did Actor
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Actor));
    } = null!;
}
