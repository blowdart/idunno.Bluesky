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
/// A page of the viewer's Atmosphere activity timeline.
/// </summary>
/// <remarks>
/// <para>This is the output of <c>app.bsky.unspecced.getAtmosphereTimeline</c>.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereTimeline
{
    /// <summary>
    /// Gets the cursor to pass to retrieve the next page, if any.
    /// </summary>
    public string? Cursor { get; init; }

    /// <summary>
    /// Gets the activities and activity groups on this page.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    /// <remarks>
    /// <para>Each entry is an open union; see <see cref="AtmosphereTimelineFeedItem"/>.</para>
    /// </remarks>
    [JsonRequired]
    public IReadOnlyCollection<AtmosphereTimelineFeedItem> Feed
    {
        get;
        init => field = ExternalViewCollection.Require(ExternalViewCollection.Copy(value, nameof(Feed)), nameof(Feed));
    } = [];
}

/// <summary>
/// Base type for an entry in an Atmosphere activity timeline page.
/// </summary>
/// <remarks>
/// <para>This is the open union of entries in the <c>app.bsky.unspecced.getAtmosphereTimeline</c> <c>feed</c>. Known variants deserialize as <see cref="AtmosphereTimelineActivityItem"/>, <see cref="AtmosphereTimelineActorGroup"/>, <see cref="AtmosphereTimelineSubjectGroup"/>.
/// Unrecognized variants deserialize as a base <see cref="AtmosphereTimelineFeedItem"/> whose <see cref="ExtensionData"/> retains the original
/// <c>$type</c> and fields, so clients can skip entries they do not recognize, as the lexicon requires.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
// This base retains future variants through the SDK's open-union adapter. See devnotes/lexicon-open-unions.md
// before changing its metadata. It declares no required properties so that any unknown variant can be represented.
[JsonPolymorphic(IgnoreUnrecognizedTypeDiscriminators = true, UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToNearestAncestor)]
[JsonDerivedType(typeof(AtmosphereTimelineActivityItem), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimeline#activityItem")]
[JsonDerivedType(typeof(AtmosphereTimelineActorGroup), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimeline#activityActorGroup")]
[JsonDerivedType(typeof(AtmosphereTimelineSubjectGroup), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimeline#activitySubjectGroup")]
public record AtmosphereTimelineFeedItem : IOpenLexiconUnion
{
    /// <summary>
    /// Creates a new instance of <see cref="AtmosphereTimelineFeedItem"/>.
    /// </summary>
    public AtmosphereTimelineFeedItem() { }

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
/// A single activity in an Atmosphere activity timeline.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimeline#activityItem</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
[JsonPolymorphic(UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[JsonDerivedType(typeof(AtmosphereTimelineActivityItem), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimeline#activityItem")]
public record AtmosphereTimelineActivityItem : AtmosphereTimelineFeedItem
{
    /// <summary>
    /// Gets the record the activity refers to.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public AtmosphereTimelineActivityRecord Record
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Record));
    } = null!;

    /// <summary>
    /// Gets the <see cref="Nsid"/> of the collection the record belongs to.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Nsid Collection
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Collection));
    } = null!;

    /// <summary>
    /// Gets the viewer's relationship to the activity.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public AtmosphereTimelineViewerState ViewerState
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(ViewerState));
    } = null!;

    /// <summary>
    /// Gets related activity on the same subject, grouped by collection, if any.
    /// </summary>
    /// <exception cref="JsonException">The collection contains a <see langword="null"/> entry.</exception>
    public IReadOnlyCollection<AtmosphereTimelineRelatedGroup>? RelatedActivity
    {
        get;
        init => field = ExternalViewCollection.Copy(value, nameof(RelatedActivity));
    }

    /// <summary>
    /// Gets a strong reference to the Bluesky post associated with the record, if any.
    /// </summary>
    public StrongReference? BskyPostRef { get; init; }

    /// <summary>
    /// Gets the view of the Bluesky post associated with the record, if any.
    /// </summary>
    public PostView? ViewBskyPost { get; init; }

    /// <summary>
    /// Gets the hydrated view of the record, if any.
    /// </summary>
    /// <remarks>
    /// <para>Known variants deserialize as <see cref="ArticleView"/>, <see cref="ArticlePublicationView"/>, <see cref="GalleryView"/>, <see cref="LivestreamView"/> or <see cref="PostView"/>. This is an open union. Unrecognized variants deserialize as a base <see cref="Bluesky.View"/> whose <see cref="Bluesky.View.ExtensionData"/> retains the original <c>$type</c> and fields.</para>
    /// </remarks>
    public View? View { get; init; }
}

/// <summary>
/// A group of activities by a single actor in an Atmosphere activity timeline.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimeline#activityActorGroup</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
[JsonPolymorphic(UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[JsonDerivedType(typeof(AtmosphereTimelineActorGroup), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimeline#activityActorGroup")]
public record AtmosphereTimelineActorGroup : AtmosphereTimelineFeedItem
{
    /// <summary>
    /// Gets the identifier of the group.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public string Id
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Id));
    } = null!;

    /// <summary>
    /// Gets the <see cref="Nsid"/> of the collection the grouped records belong to.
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
    /// Gets the representative activity of the group.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public AtmosphereTimelineActivityItem Item
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Item));
    } = null!;

    /// <summary>
    /// Gets the <see cref="AtUri"/>s of the grouped records.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    [JsonRequired]
    public IReadOnlyCollection<AtUri> Uris
    {
        get;
        init => field = ExternalViewCollection.Require(ExternalViewCollection.Copy(value, nameof(Uris)), nameof(Uris));
    } = [];
}

/// <summary>
/// A group of activities about a single subject in an Atmosphere activity timeline.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimeline#activitySubjectGroup</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
[JsonPolymorphic(UnknownDerivedTypeHandling = JsonUnknownDerivedTypeHandling.FallBackToBaseType)]
[JsonDerivedType(typeof(AtmosphereTimelineSubjectGroup), typeDiscriminator: "app.bsky.unspecced.getAtmosphereTimeline#activitySubjectGroup")]
public record AtmosphereTimelineSubjectGroup : AtmosphereTimelineFeedItem
{
    /// <summary>
    /// Gets the identifier of the group.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public string Id
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Id));
    } = null!;

    /// <summary>
    /// Gets the <see cref="Nsid"/> of the collection the grouped records belong to.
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
    public AtmosphereTimelineSubject Subject
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Subject));
    } = null!;

    /// <summary>
    /// Gets the grouped activities.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    [JsonRequired]
    public IReadOnlyCollection<AtmosphereTimelineGroupItem> Activities
    {
        get;
        init => field = ExternalViewCollection.Require(ExternalViewCollection.Copy(value, nameof(Activities)), nameof(Activities));
    } = [];

    /// <summary>
    /// Gets the actors who performed the grouped activities.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    [JsonRequired]
    public IReadOnlyCollection<ProfileViewBasic> Actors
    {
        get;
        init => field = ExternalViewCollection.Require(ExternalViewCollection.Copy(value, nameof(Actors)), nameof(Actors));
    } = [];
}

/// <summary>
/// Identifies a record referred to by an Atmosphere activity.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimeline#activityRecord</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereTimelineActivityRecord
{
    /// <summary>
    /// Gets the <see cref="AtUri"/> of the record.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public AtUri Uri
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Uri));
    } = null!;

    /// <summary>
    /// Gets the <see cref="AtProto.Cid"/> of the record.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Cid Cid
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Cid));
    } = null!;

    /// <summary>
    /// Gets the date and time the record was indexed.
    /// </summary>
    [JsonRequired]
    public DateTimeOffset IndexedAt { get; init; }
}

/// <summary>
/// The viewer's relationship to an Atmosphere activity.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimeline#viewerState</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereTimelineViewerState
{
    /// <summary>
    /// Gets a flag indicating whether the viewer is subscribed to the activity's source.
    /// </summary>
    [JsonRequired]
    public bool Subscribed { get; init; }
}

/// <summary>
/// The subject of a group of Atmosphere activities.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimeline#activitySubject</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereTimelineSubject
{
    /// <summary>
    /// Gets the <see cref="AtUri"/> of the subject record.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public AtUri Uri
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Uri));
    } = null!;

    /// <summary>
    /// Gets the viewer's relationship to the subject.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public AtmosphereTimelineViewerState ViewerState
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(ViewerState));
    } = null!;

    /// <summary>
    /// Gets the hydrated view of the subject.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>Known variants deserialize as <see cref="ArticleView"/>, <see cref="ArticlePublicationView"/> or <see cref="GalleryView"/>. This is an open union. Unrecognized variants deserialize as a base <see cref="Bluesky.View"/> whose <see cref="Bluesky.View.ExtensionData"/> retains the original <c>$type</c> and fields.</para>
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
    public PostView? ViewBskyPost { get; init; }
}

/// <summary>
/// An activity within an Atmosphere activity group.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimeline#activityGroupItem</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereTimelineGroupItem
{
    /// <summary>
    /// Gets the record the activity refers to.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public AtmosphereTimelineActivityRecord Record
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Record));
    } = null!;

    /// <summary>
    /// Gets the <see cref="Nsid"/> of the collection the record belongs to.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Nsid Collection
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Collection));
    } = null!;
}

/// <summary>
/// Related Atmosphere activity from a single collection.
/// </summary>
/// <remarks>
/// <para>This is the <c>app.bsky.unspecced.getAtmosphereTimeline#activityRelatedGroup</c> lexicon definition.</para>
/// <para>The unspecced endpoint that returns this type remains experimental, but this type itself is not. It is serialized
/// through the source-generated <c>SourceGenerationContext</c>. The generated code names this type and cannot suppress an
/// experimental diagnostic, so marking it <c>[Experimental]</c> would break the build.</para>
/// </remarks>
public sealed record AtmosphereTimelineRelatedGroup
{
    /// <summary>
    /// Gets the <see cref="Nsid"/> of the collection the related records belong to.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/>.</exception>
    [JsonRequired]
    public Nsid Collection
    {
        get;
        init => field = ExternalViewCollection.Require(value, nameof(Collection));
    } = null!;

    /// <summary>
    /// Gets the related activities.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    [JsonRequired]
    public IReadOnlyCollection<AtmosphereTimelineGroupItem> Activities
    {
        get;
        init => field = ExternalViewCollection.Require(ExternalViewCollection.Copy(value, nameof(Activities)), nameof(Activities));
    } = [];

    /// <summary>
    /// Gets the actors who performed the related activities.
    /// </summary>
    /// <exception cref="JsonException">The value is <see langword="null"/> or contains a <see langword="null"/> entry.</exception>
    [JsonRequired]
    public IReadOnlyCollection<ProfileViewBasic> Actors
    {
        get;
        init => field = ExternalViewCollection.Require(ExternalViewCollection.Copy(value, nameof(Actors)), nameof(Actors));
    } = [];
}
