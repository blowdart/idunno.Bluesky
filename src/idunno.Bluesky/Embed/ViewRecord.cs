// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.AtProto.Repo;

using idunno.Bluesky.Actor;
using idunno.Bluesky.Record;

namespace idunno.Bluesky.Embed;

/// <summary>
/// A view projection over a record embedded in a Bluesky record.
/// </summary>

// See https://github.com/bluesky-social/atproto/blob/828f17f53a34fd1194cb37beaa0cc8db42023717/lexicons/app/bsky/embed/record.json for definition.

public sealed record ViewRecord : View
{
    /// <summary>
    /// Constructs a new instance of <see cref="ViewRecord"/>
    /// </summary>
    /// <param name="uri">The <see cref="AtUri"/> of the record.</param>
    /// <param name="cid">The <see cref="AtProto.Cid"/> of the record.</param>
    /// <param name="author">A <see cref="ProfileViewBasic"/> of the record author.</param>
    /// <param name="value">A <see cref="BlueskyRecord"/>.</param>
    /// <param name="labels">Any labels applied to the record.</param>
    /// <param name="replyCount">The number of replies to this post.</param>
    /// <param name="repostCount">The number of times this post has been reposted.</param>
    /// <param name="likeCount">The number of likes this record has.</param>
    /// <param name="quoteCount">The number of quotes this post has.</param>
    /// <param name="embeds">The views over any embeds the record has.</param>
    /// <param name="indexedAt">The <see cref="DateTimeOffset"/> the record was indexed on.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="uri"/>, <paramref name="cid"/>, <paramref name="author"/> or <paramref name="value"/> is <see langword="null" />.</exception>
    [JsonConstructor]
    public ViewRecord(
        AtUri uri,
        Cid cid,
        ProfileViewBasic author,
        BlueskyRecord value,
        IReadOnlyCollection<Label>? labels,
        int? replyCount,
        int? repostCount,
        int? likeCount,
        int? quoteCount,
        IReadOnlyCollection<EmbeddedView>? embeds,
        DateTimeOffset indexedAt)
    {
        ArgumentNullException.ThrowIfNull(uri);
        ArgumentNullException.ThrowIfNull(cid);
        ArgumentNullException.ThrowIfNull(author);
        ArgumentNullException.ThrowIfNull(value);

        Uri = uri;
        Cid = cid;

        Author = author;
        Labels = labels;
        ReplyCount = replyCount;
        RepostCount = repostCount;
        LikeCount = likeCount;
        QuoteCount = quoteCount;
        Embeds = embeds;
        IndexedAt = indexedAt;

        Value = value;
    }

    /// <summary>
    /// Gets the <see cref="AtUri"/> of the record.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public AtUri Uri { get; init; }

    /// <summary>
    /// Gets the <see cref="AtProto.Cid">Content Identifier</see> of the record.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public Cid Cid { get; init; }

    /// <summary>
    /// Gets a <see cref="StrongReference"/> for the record.
    /// </summary>
    /// <remarks>
    /// <para>The reference is derived from <see cref="Uri"/> and <see cref="Cid"/>, so it stays correct when either is changed by a <see langword="with" /> expression.</para>
    /// </remarks>
    [JsonIgnore]
    public StrongReference StrongReference => new(Uri, Cid);

    /// <summary>
    /// Gets the record author.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public ProfileViewBasic Author { get; init; }

    /// <summary>
    /// Gets the record itself.
    /// </summary>
    /// <remarks>
    /// <para>The lexicon declares the record as <c>unknown</c>. A record whose <c>$type</c> is not recognized by this library
    /// is returned as an <see cref="UnknownBlueskyRecord"/>, which preserves the original JSON.</para>
    /// </remarks>
    [JsonInclude]
    [JsonRequired]
    [JsonConverter(typeof(Json.BlueskyRecordValueConverter))]
    public BlueskyRecord Value { get; init; }

    /// <summary>
    /// Gets any labels applied to the record.
    /// </summary>
    /// <remarks>
    /// <para>Entries that the server supplies as <see langword="null"/> are discarded.</para>
    /// </remarks>
    [NotNull]
    [JsonInclude]
    public IReadOnlyCollection<Label>? Labels
    {
        get;
        init => field = NullEntryFilter.WithoutNullEntries(value);
    }

    /// <summary>
    /// Gets the number of replies to this post.
    /// </summary>
    [JsonInclude]
    public int? ReplyCount { get; init; }

    /// <summary>
    /// Gets the number of times this post has been reposted.
    /// </summary>
    [JsonInclude]
    public int? RepostCount { get; init; }

    /// <summary>
    /// Gets the number of likes this record has.
    /// </summary>
    [JsonInclude]
    public int? LikeCount { get; init; }

    /// <summary>
    /// Gets the number of quotes this post has.
    /// </summary>
    [JsonInclude]
    public int? QuoteCount { get; init; }

    /// <summary>
    /// Gets the 1-indexed position of this post within the contiguous OP thread, when it belongs to that thread.
    /// </summary>
    [JsonInclude]
    public int? OpThreadPostIndex { get; init; }

    /// <summary>
    /// Gets the total number of posts in the contiguous OP thread, when this post belongs to that thread.
    /// </summary>
    [JsonInclude]
    public int? OpThreadPostCount { get; init; }

    /// <summary>
    /// Gets views over any embeds the record has.
    /// </summary>
    /// <remarks>
    /// <para>Entries that the server supplies as <see langword="null"/> are discarded.</para>
    /// </remarks>
    [NotNull]
    [JsonInclude]
    public IReadOnlyCollection<EmbeddedView>? Embeds
    {
        get;
        init => field = NullEntryFilter.WithoutNullEntries(value);
    }

    /// <summary>
    /// Gets the <see cref="DateTimeOffset"/> the record was indexed on.
    /// </summary>
    [JsonInclude]
    [JsonRequired]
    public DateTimeOffset IndexedAt { get; init; }

    /// <summary>
    /// Gets the timestamp when the current version of the record was indexed, if it has been edited.
    /// </summary>
    [JsonInclude]
    public DateTimeOffset? EditedAt { get; init; }
}