// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Cryptography;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Maintains a Spaces repository's set hash while records or operations are applied.</summary>
/// <remarks>
/// <para>Matching a commit verifies only the resulting state, not the authenticity of the commit or the completeness
/// and order of an operation history. Authenticate the commit separately and stage changes until the final match.</para>
/// </remarks>
public sealed class SpaceRepoCommit
{
    /// <summary>Initializes a new instance of the <see cref="SpaceRepoCommit"/> class with an empty repository.</summary>
    public SpaceRepoCommit() => SetHash = new SpaceLtHash();

    /// <summary>Initializes a new instance of the <see cref="SpaceRepoCommit"/> class from a persisted state.</summary>
    /// <param name="state">The previously persisted hash state.</param>
    /// <exception cref="ArgumentException">The state is not exactly <see cref="SpaceLtHash.StateLength"/> bytes.</exception>
    public SpaceRepoCommit(ReadOnlySpan<byte> state) => SetHash = new SpaceLtHash(state);

    /// <summary>Gets the mutable set hash backing this repository.</summary>
    public SpaceLtHash SetHash { get; }

    /// <summary>Builds a repository state from previously read records.</summary>
    /// <param name="records">The records to add.</param>
    /// <returns>A repository state containing the records.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="records"/> or one of its records is <see langword="null"/>.</exception>
    public static SpaceRepoCommit FromRecords(IEnumerable<SpaceRepoRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        SpaceRepoCommit result = new();
        foreach (SpaceRepoRecord record in records)
        {
            ArgumentNullException.ThrowIfNull(record);
            result.Add(record.Collection, record.Rkey, record.Cid);
        }

        return result;
    }

    /// <summary>Builds a repository state from serialized records.</summary>
    /// <param name="records">The records to add.</param>
    /// <returns>A repository state containing the records.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="records"/> or one of its records is <see langword="null"/>.</exception>
    public static SpaceRepoCommit FromRecords(IEnumerable<SpaceSerializedRecord> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        SpaceRepoCommit result = new();
        foreach (SpaceSerializedRecord record in records)
        {
            ArgumentNullException.ThrowIfNull(record);
            result.Add(record.Collection, record.Rkey, record.Cid);
        }

        return result;
    }

    /// <summary>Adds a record identity and content identifier to the repository state.</summary>
    /// <param name="collection">The record collection.</param>
    /// <param name="rkey">The record key.</param>
    /// <param name="cid">The record content identifier.</param>
    /// <returns>The current repository state.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    public SpaceRepoCommit Add(Nsid collection, RecordKey rkey, Cid cid)
    {
        ArgumentNullException.ThrowIfNull(cid);
        SetHash.Add($"{SpaceRecordPath.Format(collection, rkey)}/{cid}");
        return this;
    }

    /// <summary>Removes a record identity and content identifier from the repository state.</summary>
    /// <param name="collection">The record collection.</param>
    /// <param name="rkey">The record key.</param>
    /// <param name="cid">The record content identifier.</param>
    /// <returns>The current repository state.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    public SpaceRepoCommit Remove(Nsid collection, RecordKey rkey, Cid cid)
    {
        ArgumentNullException.ThrowIfNull(cid);
        SetHash.Remove($"{SpaceRecordPath.Format(collection, rkey)}/{cid}");
        return this;
    }

    /// <summary>Applies an operation by removing its previous CID and adding its new CID, when present.</summary>
    /// <param name="operation">The operation to apply.</param>
    /// <returns>The current repository state.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="operation"/> or its record identity is <see langword="null"/>.</exception>
    public SpaceRepoCommit ApplyOp(SpaceRepoOp operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(operation.Collection);
        ArgumentNullException.ThrowIfNull(operation.Rkey);
        if (operation.Prev is not null)
        {
            Remove(operation.Collection, operation.Rkey, operation.Prev);
        }

        if (operation.Cid is not null)
        {
            Add(operation.Collection, operation.Rkey, operation.Cid);
        }

        return this;
    }

    /// <summary>Applies repository operations in the order supplied.</summary>
    /// <param name="operations">The operations to apply.</param>
    /// <returns>The current repository state.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="operations"/> or one of its entries is <see langword="null"/>.</exception>
    public SpaceRepoCommit ApplyOps(IEnumerable<SpaceRepoOp> operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        foreach (SpaceRepoOp operation in operations)
        {
            ApplyOp(operation);
        }

        return this;
    }

    /// <summary>Checks whether the state matches a commit's digest without authenticating the commit.</summary>
    /// <param name="commit">The commit whose digest is compared.</param>
    /// <returns><see langword="true"/> if the digests match; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="commit"/> is <see langword="null"/>.</exception>
    public bool Matches(SpaceCommit commit)
    {
        ArgumentNullException.ThrowIfNull(commit);
        return commit.Data is not null && CryptographicOperations.FixedTimeEquals(SetHash.GetDigest(), commit.Data.ToBytes());
    }

    /// <summary>Creates an unauthenticated commit for the current state.</summary>
    /// <param name="space">The space reference.</param>
    /// <param name="repo">The repository DID.</param>
    /// <param name="rev">The repository revision.</param>
    /// <returns>The repository commit.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="space"/> identifies a record.</exception>
    public SpaceCommit ToCommit(SpaceAtUri space, Did repo, TimestampIdentifier rev)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        ArgumentNullException.ThrowIfNull(rev);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference, not a record URI, is required.", nameof(space));
        }

        return new SpaceCommit { Ver = 1, Repo = repo, Space = space, Rev = rev, Data = new Bytes(SetHash.GetDigest()) };
    }
}
