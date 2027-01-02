// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace idunno.AtProto.Jetstream.Archive;

/// <summary>
/// Describes a page of the sealed Jetstream archive.
/// </summary>
public sealed record SnapshotPlan
{

    /// <summary>Gets the last sequence covered by this plan page.</summary>
    [JsonRequired]
    public required long PlannedThroughSeq { get; init; }

    /// <summary>Gets the sealed tip to pin for subsequent pages.</summary>
    [JsonRequired]
    public required long SealedTipSeq { get; init; }

    /// <summary>Gets the segments to download.</summary>
    /// <exception cref="JsonException">The archive plan's segments or a segment entry are <see langword="null"/>.</exception>
    [JsonRequired]
    public required IReadOnlyList<PlannedSegment> Segments
    {
        get;
        init
        {
            if (value is null || value.Any(segment => segment is null))
            {
                throw new JsonException("The archive plan segments cannot contain null.");
            }

            field = value;
        }
    } = [];

    /// <summary>Gets the planner statistics.</summary>
    /// <exception cref="JsonException">The archive plan's statistics are <see langword="null"/>.</exception>
    [JsonRequired]
    public required SnapshotPlanStats Stats
    {
        get;
        init => field = value ?? throw new JsonException("The archive plan statistics cannot be null.");
    } = null!;
}

/// <summary>
/// Describes a segment or selected block ranges in a snapshot plan.
/// </summary>
public sealed record PlannedSegment
{
    /// <summary>Gets the name of the segment.</summary>
    [JsonRequired]
    public required string Name { get; init; }

    /// <summary>Gets the zero-based segment index.</summary>
    [JsonRequired]
    public required long Index { get; init; }

    /// <summary>Gets the segment's hexadecimal metadata checksum.</summary>
    [JsonRequired]
    public required string Checksum { get; init; }

    /// <summary>Gets the first sequence in the segment.</summary>
    [JsonRequired]
    public required long MinSeq { get; init; }

    /// <summary>Gets the last sequence in the segment.</summary>
    [JsonRequired]
    public required long MaxSeq { get; init; }

    /// <summary>Gets the segment and block format version. An omitted or zero value means version 1.</summary>
    /// <exception cref="JsonException">The format version is negative.</exception>
    /// <remarks><para>The server reports this value; the SDK checks it against the segment data before decoding,
    /// and rejects versions it does not support.</para></remarks>
    public int FormatVersion
    {
        get;
        init => field = value switch
        {
            0 => 1,
            > 0 => value,
            _ => throw new JsonException("The archive segment format version cannot be negative.")
        };
    } = 1;

    /// <summary>Gets the download mode, either <c>blocks</c> or <c>segment</c>.</summary>
    [JsonRequired]
    public required string Mode { get; init; }

    /// <summary>Gets inclusive block ranges when <see cref="Mode"/> is <c>blocks</c>.</summary>
    /// <exception cref="JsonException">A block range in the archive plan is <see langword="null"/>.</exception>
    public IReadOnlyList<BlockRange>? Blocks
    {
        get;
        init
        {
            if (value?.Any(range => range is null) == true)
            {
                throw new JsonException("The archive plan block ranges cannot contain null.");
            }

            field = value;
        }
    }
}

/// <summary>
/// Describes an inclusive range of block indices.
/// </summary>
public sealed record BlockRange
{
    /// <summary>Gets the first block index.</summary>
    [JsonRequired]
    public required int First { get; init; }

    /// <summary>Gets the last block index.</summary>
    [JsonRequired]
    public required int Last { get; init; }
}

/// <summary>
/// Describes the work examined by the snapshot planner.
/// </summary>
public sealed record SnapshotPlanStats
{
    /// <summary>Gets the number of segments examined.</summary>
    [JsonRequired]
    public required long SegmentsExamined { get; init; }

    /// <summary>Gets the number of segments matched.</summary>
    [JsonRequired]
    public required long SegmentsMatched { get; init; }

    /// <summary>Gets the number of blocks matched.</summary>
    [JsonRequired]
    public required long BlocksMatched { get; init; }

    /// <summary>Gets the number of entries counted toward the page limit.</summary>
    [JsonRequired]
    public required long Entries { get; init; }
}

/// <summary>
/// Describes a page of sealed segments available on a Jetstream server.
/// </summary>
public sealed record SegmentList
{

    /// <summary>Gets the cursor for the following page, if any.</summary>
    public string? Cursor { get; init; }

    /// <summary>Gets the segments in this page.</summary>
    /// <exception cref="JsonException">The archive segment list or a segment entry is <see langword="null"/>.</exception>
    [JsonRequired]
    public required IReadOnlyList<SegmentInfo> Segments
    {
        get;
        init
        {
            if (value is null || value.Any(segment => segment is null))
            {
                throw new JsonException("The archive segment list cannot contain null.");
            }

            field = value;
        }
    } = [];
}

/// <summary>
/// Describes a sealed segment in the Jetstream archive.
/// </summary>
public sealed record SegmentInfo
{
    /// <summary>Gets the segment filename.</summary>
    [JsonRequired]
    public required string Name { get; init; }

    /// <summary>Gets the segment index.</summary>
    [JsonRequired]
    public required long Index { get; init; }

    /// <summary>Gets the segment size in bytes.</summary>
    [JsonRequired]
    public required long SizeBytes { get; init; }

    /// <summary>Gets the segment metadata checksum.</summary>
    [JsonRequired]
    public required string Checksum { get; init; }

    /// <summary>Gets the segment and block format version. An omitted or zero value means version 1.</summary>
    /// <exception cref="JsonException">The format version is negative.</exception>
    public int FormatVersion
    {
        get;
        init => field = value switch
        {
            0 => 1,
            > 0 => value,
            _ => throw new JsonException("The archive segment format version cannot be negative.")
        };
    } = 1;

    /// <summary>Gets the number of events in the segment.</summary>
    [JsonRequired]
    public required long EventCount { get; init; }

    /// <summary>Gets the first sequence.</summary>
    [JsonRequired]
    public required long MinSeq { get; init; }

    /// <summary>Gets the last sequence.</summary>
    [JsonRequired]
    public required long MaxSeq { get; init; }

    /// <summary>Gets the earliest witnessed time in Unix microseconds.</summary>
    [JsonRequired]
    public required long MinWitnessedAt { get; init; }

    /// <summary>Gets the latest witnessed time in Unix microseconds.</summary>
    [JsonRequired]
    public required long MaxWitnessedAt { get; init; }
}
