// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Looks up the current CID for a record in a local repository.</summary>
/// <param name="collection">The record collection.</param>
/// <param name="rkey">The record key.</param>
/// <param name="cancellationToken">A token that can cancel the lookup.</param>
/// <returns>The record CID, or <see langword="null"/> when the record is absent.</returns>
public delegate Task<Cid?> SpaceRepoCidLookup(
    Nsid collection,
    RecordKey rkey,
    CancellationToken cancellationToken);

/// <summary>Associates a verified space record with the repository that contains it.</summary>
public sealed class SpaceAllRecordsItem
{
    /// <summary>Initializes a new instance of the <see cref="SpaceAllRecordsItem"/> class.</summary>
    /// <param name="repo">The repository that contains the record.</param>
    /// <param name="record">The verified repository record.</param>
    /// <param name="validation">The local schema classification, independent of integrity verification.</param>
    internal SpaceAllRecordsItem(Did repo, SpaceRepoRecord record, SpaceRecordValidation validation)
    {
        Repo = repo;
        Record = record;
        Validation = validation;
    }

    /// <summary>Gets the DID of the repository that contains the record.</summary>
    public Did Repo { get; }

    /// <summary>Gets the record from the completely verified repository snapshot.</summary>
    public SpaceRepoRecord Record { get; }

    /// <summary>Gets the local schema classification without discarding invalid or unknown records.</summary>
    public SpaceRecordValidation Validation { get; }
}

/// <summary>Describes a record's final change while synchronizing a repository.</summary>
public sealed class SpaceRepoChange
{
    /// <summary>Initializes a new instance of the <see cref="SpaceRepoChange"/> class.</summary>
    /// <param name="collection">The record collection.</param>
    /// <param name="rkey">The record key.</param>
    /// <param name="cid">The final record CID, or <see langword="null"/> when deleted.</param>
    /// <param name="prev">The original record CID, or <see langword="null"/> when created.</param>
    /// <param name="value">The final record value, or <see langword="null"/> when deleted.</param>
    internal SpaceRepoChange(Nsid collection, RecordKey rkey, Cid? cid, Cid? prev, JsonElement? value)
    {
        Collection = collection;
        Rkey = rkey;
        Cid = cid;
        Prev = prev;
        Value = value?.Clone();
    }

    /// <summary>Gets the record collection.</summary>
    public Nsid Collection { get; }

    /// <summary>Gets the record key.</summary>
    public RecordKey Rkey { get; }

    /// <summary>Gets the final record CID, or <see langword="null"/> when deleted.</summary>
    public Cid? Cid { get; }

    /// <summary>Gets the original record CID, or <see langword="null"/> when created.</summary>
    public Cid? Prev { get; }

    /// <summary>Gets the final record value, or <see langword="null"/> when deleted.</summary>
    public JsonElement? Value { get; }
}

/// <summary>Contains changes produced by incremental synchronization from a known repository state.</summary>
public sealed class SpaceRepoSyncResult
{
    private readonly byte[] _state;

    /// <summary>Initializes a new instance of the <see cref="SpaceRepoSyncResult"/> class.</summary>
    /// <param name="commit">The authenticated commit matching the resulting state.</param>
    /// <param name="state">The resulting LtHash state.</param>
    /// <param name="changes">The coalesced record changes since the supplied head.</param>
    internal SpaceRepoSyncResult(SpaceCommit commit, byte[] state, IReadOnlyList<SpaceRepoChange> changes)
    {
        Commit = commit;
        _state = (byte[])state.Clone();
        Changes = Array.AsReadOnly(changes.ToArray());
    }

    /// <summary>Gets the authenticated commit matching the resulting state.</summary>
    public SpaceCommit Commit { get; }

    /// <summary>Gets the resulting LtHash state for persistence.</summary>
    public ReadOnlyMemory<byte> State => _state;

    /// <summary>Gets the coalesced record changes since the supplied head.</summary>
    public IReadOnlyList<SpaceRepoChange> Changes { get; }
}

/// <summary>Contains the records and persisted LtHash state from a verified repository snapshot.</summary>
public sealed class SpaceRepoSnapshot
{
    private readonly byte[] _state;

    /// <summary>Initializes a new instance of the <see cref="SpaceRepoSnapshot"/> class.</summary>
    /// <param name="commit">The authenticated snapshot commit.</param>
    /// <param name="state">The snapshot's LtHash state.</param>
    /// <param name="records">The completely verified repository records.</param>
    internal SpaceRepoSnapshot(SpaceCommit commit, byte[] state, IReadOnlyList<SpaceRepoRecord> records)
    {
        Commit = commit;
        _state = (byte[])state.Clone();
        Records = Array.AsReadOnly(records.ToArray());
    }

    /// <summary>Gets the authenticated snapshot commit.</summary>
    public SpaceCommit Commit { get; }

    /// <summary>Gets the snapshot's LtHash state for persistence.</summary>
    public ReadOnlyMemory<byte> State => _state;

    /// <summary>Gets the completely verified repository records.</summary>
    public IReadOnlyList<SpaceRepoRecord> Records { get; }
}

/// <summary>Identifies how a repository was brought up to date by <see cref="SpaceSession.PullRepo"/>.</summary>
public enum SpaceRepoPullKind
{
    /// <summary>The host has no readable repository for this author.</summary>
    Empty,

    /// <summary>The repository was updated incrementally from the known head.</summary>
    Changes,

    /// <summary>The repository was read from a complete verified snapshot.</summary>
    Snapshot
}

/// <summary>Contains the result of bringing a repository up to date.</summary>
public sealed class SpaceRepoPullResult
{
    /// <summary>Initializes a new instance of the <see cref="SpaceRepoPullResult"/> class.</summary>
    /// <param name="kind">The synchronization outcome.</param>
    /// <param name="changes">The incremental changes, when <paramref name="kind"/> is <see cref="SpaceRepoPullKind.Changes"/>.</param>
    /// <param name="snapshot">The complete snapshot, when <paramref name="kind"/> is <see cref="SpaceRepoPullKind.Snapshot"/>.</param>
    internal SpaceRepoPullResult(SpaceRepoPullKind kind, SpaceRepoSyncResult? changes, SpaceRepoSnapshot? snapshot)
    {
        Kind = kind;
        Changes = changes;
        Snapshot = snapshot;
    }

    /// <summary>Gets how the repository was brought up to date.</summary>
    public SpaceRepoPullKind Kind { get; }

    /// <summary>Gets incremental changes when <see cref="Kind"/> is <see cref="SpaceRepoPullKind.Changes"/>.</summary>
    public SpaceRepoSyncResult? Changes { get; }

    /// <summary>Gets a complete snapshot when <see cref="Kind"/> is <see cref="SpaceRepoPullKind.Snapshot"/>.</summary>
    public SpaceRepoSnapshot? Snapshot { get; }

    /// <summary>Gets the empty-repository result.</summary>
    internal static SpaceRepoPullResult Empty { get; } = new(SpaceRepoPullKind.Empty, null, null);

    /// <summary>Creates a result containing incremental changes.</summary>
    internal static SpaceRepoPullResult FromChanges(SpaceRepoSyncResult changes) =>
        new(SpaceRepoPullKind.Changes, changes, null);

    /// <summary>Creates a result containing a complete snapshot.</summary>
    internal static SpaceRepoPullResult FromSnapshot(SpaceRepoSnapshot snapshot) =>
        new(SpaceRepoPullKind.Snapshot, null, snapshot);
}
