// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.Bluesky.Actor;
using idunno.Bluesky.Feed;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace idunno.Bluesky.Graph;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>
/// Represents a view over a Starter Pack.
/// </summary>
public sealed record StarterPackView : StarterPackViewBasic
{
    /// <summary>
    /// Create a new instance of <see cref="StarterPackViewBasic"/>
    /// </summary>
    /// <param name="uri">The <see cref="AtUri"/> of the starter pack.</param>
    /// <param name="cid">The <see cref="AtProto.Cid"/> of the starter pack.</param>
    /// <param name="record">The record for the starter pack.</param>
    /// <param name="creator">The <see cref="ProfileViewBasic"/> of the starter pack creator.</param>
    /// <param name="listItemCount">The number of items in the list.</param>
    /// <param name="joinedWeekCount">The number of users who joined using the list in the last week.</param>
    /// <param name="joinedAllTimeCount">The overall number of users who joined using the list.</param>
    /// <param name="labels">Labels applied to the list.</param>
    /// <param name="indexedAt">The <see cref="DateTimeOffset"/> the list was indexed at.</param>
    /// <param name="list">A <see cref="ListViewBasic"/> over the starter pack.</param>
    /// <param name="listItemsSample">A collection of <see cref="ListItemView"/>s sampling the actors in the list.</param>
    /// <param name="feeds">A collection of <see cref="GeneratorView"/>s over any feeds in the list.</param>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when <paramref name="listItemsSample"/> contains more than 12 items.</exception>
    public StarterPackView(
        AtUri uri,
        Cid cid,
        StarterPack record,
        ProfileViewBasic creator,
        int listItemCount,
        int joinedWeekCount,
        int joinedAllTimeCount,
        IReadOnlyCollection<Label>? labels,
        DateTimeOffset indexedAt,
        ListViewBasic list,
        IReadOnlyCollection<ListItemView>? listItemsSample,
        IReadOnlyCollection<GeneratorView>? feeds) : base(uri, cid, record, creator, listItemCount, joinedWeekCount, joinedAllTimeCount, labels, indexedAt)
    {
        if (listItemsSample is not null)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(listItemsSample.Count, 12);
        }

        List = list;

        if (listItemsSample is not null)
        {
            ListItemsSample = new List<ListItemView>(listItemsSample).AsReadOnly();
        }
        else
        {
            ListItemsSample = [];
        }

        if (feeds is not null)
        {
            Feeds = new List<GeneratorView>(feeds).AsReadOnly();
        }
        else
        {
            Feeds = new List<GeneratorView>().AsReadOnly();
        }

    }

    /// <summary>
    /// Initializes a new instance from the serialized record value and view properties.
    /// </summary>
    /// <param name="uri">The starter pack URI.</param>
    /// <param name="cid">The starter pack content identifier.</param>
    /// <param name="record">The serialized starter pack record.</param>
    /// <param name="creator">The starter pack creator.</param>
    /// <param name="listItemCount">The number of list items.</param>
    /// <param name="joinedWeekCount">The number of recent joins.</param>
    /// <param name="joinedAllTimeCount">The total number of joins.</param>
    /// <param name="labels">Labels applied to the starter pack.</param>
    /// <param name="indexedAt">The indexing timestamp.</param>
    /// <param name="list">The list view.</param>
    /// <param name="listItemsSample">A sample of list items.</param>
    /// <param name="feeds">Feed views included in the starter pack.</param>
    [JsonConstructor]
    internal StarterPackView(
        AtUri uri,
        Cid cid,
        JsonElement record,
        ProfileViewBasic creator,
        int? listItemCount,
        int? joinedWeekCount,
        int? joinedAllTimeCount,
        IReadOnlyCollection<Label>? labels,
        DateTimeOffset indexedAt,
        ListViewBasic list,
        IReadOnlyCollection<ListItemView>? listItemsSample,
        IReadOnlyCollection<GeneratorView>? feeds) : base(uri, cid, record, creator, listItemCount, joinedWeekCount, joinedAllTimeCount, labels, indexedAt)
    {
        List = list;

        if (listItemsSample is not null)
        {
            ArgumentOutOfRangeException.ThrowIfGreaterThan(listItemsSample.Count, 12);
            ListItemsSample = new List<ListItemView>(listItemsSample).AsReadOnly();
        }
        else
        {
            ListItemsSample = [];
        }

        Feeds = feeds is null ? [] : new List<GeneratorView>(feeds).AsReadOnly();
    }

    /// <summary>
    /// Gets a <see cref="ListViewBasic"/> over the starter pack.
    /// </summary>
    public ListViewBasic List { get; init; }

    /// <summary>
    /// Gets a collection of <see cref="ListItemView"/>s sampling the actors in the list.
    /// </summary>
    public IReadOnlyCollection<ListItemView> ListItemsSample { get; init; }

    /// <summary>
    /// Gets a collection of <see cref="GeneratorView"/>s over any feeds in the list
    /// </summary>
    public IReadOnlyCollection<GeneratorView> Feeds { get; init; }
}