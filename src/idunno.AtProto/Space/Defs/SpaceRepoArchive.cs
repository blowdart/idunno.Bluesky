// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Formats.Cbor;
using System.Text;
using System.Text.Json;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Contains an encoded record and its calculated content identifier for a repository archive.</summary>
public sealed class SpaceSerializedRecord
{
    private readonly byte[] _bytes;

    /// <summary>Initializes a new instance of the <see cref="SpaceSerializedRecord"/> class.</summary>
    /// <param name="collection">The record collection.</param>
    /// <param name="rkey">The record key.</param>
    /// <param name="bytes">The encoded record bytes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> or <paramref name="rkey"/> is <see langword="null"/>.</exception>
    /// <remarks><para>The bytes are copied and their CID is calculated, but their contents are not validated.</para></remarks>
    public SpaceSerializedRecord(Nsid collection, RecordKey rkey, ReadOnlyMemory<byte> bytes)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(rkey);
        Collection = collection;
        Rkey = rkey;
        _bytes = bytes.ToArray();
        Cid = Cid.FromDagCbor(_bytes);
    }

    /// <summary>Gets the record collection.</summary>
    public Nsid Collection { get; }

    /// <summary>Gets the record key.</summary>
    public RecordKey Rkey { get; }

    /// <summary>Gets the content identifier calculated from the encoded bytes.</summary>
    public Cid Cid { get; }

    /// <summary>Returns a copy of the encoded record bytes.</summary>
    /// <returns>A copy of the encoded record bytes.</returns>
    public byte[] GetBytes() => (byte[])_bytes.Clone();

    /// <summary>Gets the owned bytes for writing without exposing the mutable backing array.</summary>
    internal ReadOnlyMemory<byte> EncodedBytes => _bytes;
}

/// <summary>Serializes records and writes space repository STAR archives.</summary>
public static class SpaceRepoArchive
{
    /// <summary>Encodes a record map as canonical DAG-CBOR and calculates its CID.</summary>
    /// <param name="collection">The record collection.</param>
    /// <param name="rkey">The record key.</param>
    /// <param name="value">The record map in AT Protocol JSON form.</param>
    /// <returns>The encoded record and its calculated CID.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="collection"/> or <paramref name="rkey"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="value"/> is not a map.</exception>
    /// <exception cref="InvalidDataException"><paramref name="value"/> is outside the AT Protocol data model.</exception>
    public static SpaceSerializedRecord SerializeRecord(Nsid collection, RecordKey rkey, JsonElement value)
    {
        ArgumentNullException.ThrowIfNull(collection);
        ArgumentNullException.ThrowIfNull(rkey);
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("The record must be a map.", nameof(value));
        }

        byte[] encoded = DagCbor.FromJsonElement(value);
        if ((encoded[0] & 0xe0) != 0xa0)
        {
            throw new ArgumentException("The record must be a map, not a byte string or CID link.", nameof(value));
        }

        return new SpaceSerializedRecord(collection, rkey, encoded);
    }

    /// <summary>Writes a repository STAR archive from records supplied in canonical path order.</summary>
    /// <param name="destination">The stream to write to.</param>
    /// <param name="commit">The repository commit to include as metadata.</param>
    /// <param name="records">The encoded records in strictly increasing UTF-8 path order.</param>
    /// <param name="cancellationToken">A token that can cancel writing.</param>
    /// <returns>A task representing the write.</returns>
    /// <exception cref="ArgumentNullException">A required argument or record is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The commit has incomplete or invalid identity fields.</exception>
    /// <exception cref="SpaceRepoVerificationException">The record paths are duplicated or out of order.</exception>
    /// <remarks>
    /// <para>The destination remains open. On failure it may contain a partial archive. This method does not check the
    /// record bytes or the commit digest and does not authenticate the commit.</para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads accept synchronous and asynchronous record sequences.")]
    public static async Task WriteAsync(
        Stream destination,
        SpaceCommit commit,
        IEnumerable<SpaceSerializedRecord> records,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(records);
        byte[] metadata = EncodeMetadata(commit);
        await StarArchive.WriteHeaderAsync(destination, metadata, cancellationToken).ConfigureAwait(false);
        byte[]? previous = null;
        foreach (SpaceSerializedRecord record in records)
        {
            previous = await WriteRecordAsync(destination, record, previous, cancellationToken).ConfigureAwait(false);
        }

        await StarArchive.WriteEndAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes a repository STAR archive from an asynchronous sequence in canonical path order.</summary>
    /// <param name="destination">The stream to write to.</param>
    /// <param name="commit">The repository commit to include as metadata.</param>
    /// <param name="records">The encoded records in strictly increasing UTF-8 path order.</param>
    /// <param name="cancellationToken">A token that can cancel writing.</param>
    /// <returns>A task representing the write.</returns>
    /// <exception cref="ArgumentNullException">A required argument or record is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The commit has incomplete or invalid identity fields.</exception>
    /// <exception cref="SpaceRepoVerificationException">The record paths are duplicated or out of order.</exception>
    /// <remarks>
    /// <para>The destination remains open. On failure it may contain a partial archive. This method does not check the
    /// record bytes or the commit digest and does not authenticate the commit.</para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "The overloads accept synchronous and asynchronous record sequences.")]
    public static async Task WriteAsync(
        Stream destination,
        SpaceCommit commit,
        IAsyncEnumerable<SpaceSerializedRecord> records,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(commit);
        ArgumentNullException.ThrowIfNull(records);
        byte[] metadata = EncodeMetadata(commit);
        await StarArchive.WriteHeaderAsync(destination, metadata, cancellationToken).ConfigureAwait(false);
        byte[]? previous = null;
        await foreach (SpaceSerializedRecord record in records.WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            previous = await WriteRecordAsync(destination, record, previous, cancellationToken).ConfigureAwait(false);
        }

        await StarArchive.WriteEndAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Encodes the repository profile metadata as a canonical DAG-CBOR map.</summary>
    private static byte[] EncodeMetadata(SpaceCommit commit)
    {
        if (commit.Repo is null || commit.Space is null || commit.Space.IsRecord || commit.Rev is null || commit.Data is null)
        {
            throw new ArgumentException("The commit has incomplete or invalid identity fields.", nameof(commit));
        }

        CborWriter writer = new(CborConformanceMode.Canonical);
        writer.WriteStartMap(6);
        writer.WriteTextString("$type");
        writer.WriteTextString("atproto-space-repo");
        writer.WriteTextString("ver");
        writer.WriteInt32(commit.Ver);
        writer.WriteTextString("repo");
        writer.WriteTextString(commit.Repo.Value);
        writer.WriteTextString("space");
        writer.WriteTextString(commit.Space.ToString());
        writer.WriteTextString("rev");
        writer.WriteTextString(commit.Rev.Value);
        writer.WriteTextString("data");
        writer.WriteByteString(commit.Data.ToBytes());
        writer.WriteEndMap();
        return writer.Encode();
    }

    /// <summary>Checks path ordering and writes a single encoded record.</summary>
    private static async Task<byte[]> WriteRecordAsync(
        Stream destination,
        SpaceSerializedRecord record,
        byte[]? previous,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        byte[] path = Encoding.UTF8.GetBytes(SpaceRecordPath.Format(record.Collection, record.Rkey));
        if (previous is not null && path.AsSpan().SequenceCompareTo(previous) <= 0)
        {
            throw new SpaceRepoVerificationException("The STAR record paths are not in strictly increasing byte order.");
        }

        await StarArchive.WritePairAsync(
            stream: destination,
            key: path,
            value: record.EncodedBytes,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        return path;
    }
}
