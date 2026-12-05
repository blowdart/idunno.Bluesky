// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

using idunno.AtProto;
using idunno.Bluesky.Feed.Gates;
using idunno.Bluesky.Graph;

namespace idunno.Bluesky.Feed;

/// <summary>
/// Represents a thread gate, rules that set who can reply to a post.
/// If a thread gate record is present but empty, then nobody can reply.
/// </summary>
/// <remarks>
/// <para>See <see href="https://docs.bsky.app/docs/tutorials/thread-gates"/> for documentation.</para>
/// </remarks>
public record ThreadGateView
{
    /// <summary>
    /// Creates a new instance of <see cref="ThreadGateView"/> with the specified parameters.
    /// </summary>
    /// <param name="uri">The optional <see cref="AtUri"/> of the thread gate.</param>
    /// <param name="cid">The optional <see cref="AtProto.Cid">content identifier</see> of the thread gate.</param>
    /// <param name="record">The optional raw record for the thread gate.</param>
    /// <param name="lists">The optional collection of rules for the thread gate.</param>
    [JsonConstructor]
    public ThreadGateView(
        AtUri? uri,
        Cid? cid,
        JsonElement? record,
        IReadOnlyCollection<ListViewBasic>? lists)
    {
        Uri = uri;
        Cid = cid;
        Record = record;
        Lists = lists;
    }

    /// <summary>
    /// Gets the <see cref="AtUri"/> of the thread gate.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public AtUri? Uri { get; init; }

    /// <summary>
    /// Gets the The <see cref="AtProto.Cid">content identifier</see> of the thread gate.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public Cid? Cid { get; init; }

    /// <summary>
    /// Gets the record for the <see cref="ThreadGate"/>.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Record { get; init; }

    /// <summary>
    /// Gets the collection of rules for the thread gate.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyCollection<ListViewBasic>? Lists { get; init; }
}