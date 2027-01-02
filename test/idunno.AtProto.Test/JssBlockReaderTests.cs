// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers.Binary;
using System.Formats.Cbor;
using System.Text;
using System.Text.Json;

using idunno.AtProto.Jetstream;
using idunno.AtProto.Jetstream.Archive;

using ZstdSharp;

namespace idunno.AtProto.Test;

[ExcludeFromCodeCoverage]
public class JssBlockReaderTests
{
    private static readonly byte[] s_record = Convert.FromHexString("A164746573746178");
    private const string TestDid = "did:plc:g6ylltenitt4tp27bpwalh7b";
    private const string ExpectedCid = "bafyreiahoxao3topglxgvzelhwm6ldqudzmtvtljnlnyndtfvotpvgf6zm";

    [Theory]
    [InlineData(1, JetstreamCommitOperation.Create, false)]
    [InlineData(2, JetstreamCommitOperation.Update, false)]
    [InlineData(7, JetstreamCommitOperation.Create, true)]
    public void RecordRowsHaveAnOwnedLazyCid(byte kind, JetstreamCommitOperation operation, bool backfill)
    {
        JssRow row = Assert.Single(JssBlockReader.Decode(Block(kind, s_record)));
        JetstreamCommitEvent evt = Assert.IsType<JetstreamCommitEvent>(row.ToEvent());
        Assert.Equal(operation, evt.Commit.Operation);
        Assert.Equal(backfill, evt.IsSyncBackfill);
        Assert.Equal(42, evt.Sequence);
        Assert.Equal(123456, evt.TimeStamp);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddTicks(1234560), evt.WitnessedAt);
        Assert.Equal("x", evt.Commit.Record?.GetProperty("test").GetString());

#pragma warning disable CS0618 // Verify the compatibility conversion preserves the archive's deferred CID.
        JetstreamCommit converted = evt.Commit;
        Assert.False(converted.DeferredCid?.IsValueCreated);
#pragma warning restore CS0618
        Array.Fill(row.Payload, (byte)0);
        Assert.Equal(ExpectedCid, evt.Commit.Cid?.ToString());
        Assert.Same(evt.Commit.Cid, evt.Commit.Cid);
        Assert.Equal(ExpectedCid, converted.Cid?.ToString());
        Assert.Same(converted.Cid, converted.Cid);
        Assert.Same(evt.Commit.Cid, converted.Cid);
    }

    [Fact]
    public void DeleteRowsDoNotAcquireACid()
    {
        JssRow row = Assert.Single(JssBlockReader.Decode(Block(3, [])));
        JetstreamCommitEvent evt = Assert.IsType<JetstreamCommitEvent>(row.ToEvent());
        Assert.Equal(JetstreamCommitOperation.Delete, evt.Commit.Operation);
        Assert.Null(evt.Commit.Record);
        Assert.Null(evt.Commit.Cid);
    }

    [Fact]
    public void FutureKindsAreDeliveredAsUnknown()
    {
        JssRow row = Assert.Single(JssBlockReader.Decode(Block(99, [])));
        JetstreamEvent evt = Assert.IsType<JetstreamEvent>(row.ToEvent());
        Assert.Equal(JetStreamEventKind.Unknown, evt.Kind);
        Assert.Equal(42, evt.Sequence);
    }

    [Theory]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void MetadataRowsKeepTheirUpstreamSequenceSeparateFromTheArchiveCursor(byte kind)
    {
        CborWriter writer = new();
        writer.WriteStartMap(kind == 4 ? 3 : 4);
        writer.WriteTextString("did");
        writer.WriteTextString(TestDid);
        if (kind == 6)
        {
            writer.WriteTextString("rev");
            writer.WriteTextString("3mpksbjhx5s26");
        }

        writer.WriteTextString("seq");
        writer.WriteUInt64(33_900_000_000);
        writer.WriteTextString("time");
        writer.WriteTextString("2026-09-26T00:19:35Z");
        if (kind == 5)
        {
            writer.WriteTextString("active");
            writer.WriteBoolean(true);
        }
        writer.WriteEndMap();
        JetstreamEvent evt = Assert.Single(JssBlockReader.Decode(Block(kind, writer.Encode()))).ToEvent();
        Assert.Equal(42, evt.Sequence);
        switch (kind)
        {
            case 4:
                Assert.Equal(33_900_000_000UL,
                    Assert.IsType<JetstreamIdentity>(Assert.IsType<JetstreamIdentityEvent>(evt).Identity).Sequence);
                break;
            case 5:
                JetstreamAccountEvent account = Assert.IsType<JetstreamAccountEvent>(evt);
                Assert.Equal(33_900_000_000UL, Assert.IsType<JetstreamAccount>(account.Account).Sequence);
                Assert.True(account.Account.Active);
                break;
            case 6:
                Assert.Equal(33_900_000_000,
                    Assert.IsType<JetstreamSync>(Assert.IsType<JetstreamSyncEvent>(evt).Sync).Sequence);
                break;
        }
    }

    [Fact]
    public void CapturedArchiveLikesDecodeWithTheirOriginalContentIdentifiers()
    {
        using Stream fixture = typeof(JssBlockReaderTests).Assembly.GetManifestResourceStream(
            "idunno.AtProto.Test.Fixtures.JetstreamArchiveLikes.json")
            ?? throw new InvalidOperationException("The captured Jetstream fixture is missing.");
        using JsonDocument capture = JsonDocument.Parse(fixture);
        Assert.Equal(2, capture.RootElement.GetProperty("rows").GetArrayLength());
        foreach (JsonElement sample in capture.RootElement.GetProperty("rows").EnumerateArray())
        {
            long seq = sample.GetProperty("seq").GetInt64();
            long witnessed = sample.GetProperty("witnessedAt").GetInt64();
            string did = Assert.IsType<string>(sample.GetProperty("did").GetString());
            string collection = Assert.IsType<string>(sample.GetProperty("collection").GetString());
            string rkey = Assert.IsType<string>(sample.GetProperty("rkey").GetString());
            string rev = Assert.IsType<string>(sample.GetProperty("rev").GetString());
            byte[] payload = Convert.FromHexString(
                Assert.IsType<string>(sample.GetProperty("cbor").GetString()));
            JssRow row = Assert.Single(JssBlockReader.Decode(Block(
                kind: sample.GetProperty("kind").GetByte(), payload: payload, seq: seq,
                witnessedAt: witnessed, indexedAt: sample.GetProperty("indexedAt").GetInt64(),
                didValue: did, collectionValue: collection, rkeyValue: rkey, revValue: rev)));
            JetstreamCommitEvent evt = Assert.IsType<JetstreamCommitEvent>(row.ToEvent());

            Assert.Equal(seq, evt.Sequence);
            Assert.Equal(did, evt.Did?.Value);
            Assert.Equal(collection, evt.Commit.Collection.ToString());
            Assert.Equal(rkey, evt.Commit.RKey.ToString());
            Assert.Equal(rev, evt.Commit.Rev);
            Assert.Equal(DateTimeOffset.UnixEpoch.AddTicks(checked(witnessed * 10)), evt.WitnessedAt);
            Assert.Equal(Assert.IsType<string>(sample.GetProperty("cid").GetString()), evt.Commit.Cid?.ToString());
        }
    }

    [Fact]
    public void TruncatedColumnarDataIsRejected()
    {
        using Compressor compressor = new();
        byte[] frame = compressor.Wrap([1, 0, 0, 0]).ToArray();
        Assert.Throws<InvalidDataException>(() => JssBlockReader.Decode(frame));
    }

    [Fact]
    public void MaximumRowCountDecodes()
    {
        const int count = 8192;
        byte[] data = new byte[4 + count * 34];
        BinaryPrimitives.WriteUInt32LittleEndian(data, count);
        using Compressor compressor = new();
        byte[] frame = compressor.Wrap(data).ToArray();

        IReadOnlyList<JssRow> rows = JssBlockReader.Decode(frame);

        Assert.Equal(count, rows.Count);
        Assert.All(rows, row => Assert.Empty(row.Payload));
    }

    [Theory]
    [InlineData(8193U)]
    [InlineData(1_900_000U)]
    [InlineData(uint.MaxValue - 1)]
    public void ExcessiveRowCountIsRejectedBeforeAllocatingColumns(uint count)
    {
        byte[] data = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(data, count);
        using Compressor compressor = new();
        byte[] frame = compressor.Wrap(data).ToArray();

        InvalidDataException error = Assert.Throws<InvalidDataException>(() => JssBlockReader.Decode(frame));

        Assert.Contains("event count", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void VersionTwoBlocksDecodeSpacesAndScopeRows()
    {
        IReadOnlyList<JssRow> rows = JssBlockReader.Decode(V2Block(
            new V2Row(1, TestDid, Space, "app.bsky.feed.post", "3mfrqvim56e25", "3mpksbjhx5s26", s_record, Sequence: 10),
            new V2Row(3, TestDid, "", "app.bsky.feed.like", "3mfrqvim56e26", "3mpksbjhx5s27", [], Sequence: 11),
            new V2Row(8, TestDid, Space, "", "", "", Scope("repoRemoved", cause: "removed", lastKnownRev: "3mpksbjhx5s26"), Sequence: 12),
            new V2Row(8, "", OtherSpace, "", "", "", Scope("spaceDeleted"), Sequence: 13)), expectedVersion: 2);

        JetstreamCommitEvent created = Assert.IsType<JetstreamCommitEvent>(rows[0].ToEvent());
        Assert.Equal(new SpaceAtUri(Space), created.Space);
        Assert.Equal("app.bsky.feed.post", created.Commit.Collection.ToString());
        Assert.Equal("x", created.Commit.Record?.GetProperty("test").GetString());

        JetstreamCommitEvent deleted = Assert.IsType<JetstreamCommitEvent>(rows[1].ToEvent());
        Assert.Null(deleted.Space);

        JetstreamScopeEvent removed = Assert.IsType<JetstreamScopeEvent>(rows[2].ToEvent());
        Assert.Equal(JetStreamEventKind.Scope, removed.Kind);
        Assert.Equal(JetstreamScopeOperation.RepoRemoved, removed.Operation);
        Assert.Equal(TestDid, removed.Did?.Value);
        Assert.Equal(new SpaceAtUri(Space), removed.Space);
        Assert.Equal("removed", removed.Cause);
        Assert.Equal("3mpksbjhx5s26", removed.LastKnownRev);
        Assert.Equal(12, removed.Sequence);

        JetstreamScopeEvent spaceDeleted = Assert.IsType<JetstreamScopeEvent>(rows[3].ToEvent());
        Assert.Equal(JetstreamScopeOperation.SpaceDeleted, spaceDeleted.Operation);
        Assert.Null(spaceDeleted.Did);
        Assert.Equal(new SpaceAtUri(OtherSpace), spaceDeleted.Space);
        Assert.Null(spaceDeleted.Cause);
        Assert.Null(spaceDeleted.LastKnownRev);
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public void ABlockWhoseFormatDisagreesWithItsSegmentIsRejected(int blockVersion, int segmentVersion)
    {
        byte[] frame = blockVersion == 2
            ? V2Block(new V2Row(1, TestDid, "", "app.bsky.feed.like", "3mfrqvim56e25", "3mpksbjhx5s26", s_record))
            : Block(1, s_record);

        Assert.Throws<InvalidDataException>(() => JssBlockReader.Decode(frame, segmentVersion));
    }

    [Theory]
    [InlineData("unsupportedVersion")]
    [InlineData("truncatedEscape")]
    [InlineData("emptyDictionary")]
    [InlineData("firstEntryNotPublic")]
    [InlineData("duplicateEntry")]
    [InlineData("spaceIdOutOfRange")]
    public void MalformedVersionTwoBlocksAreRejected(string corruption)
    {
        byte[] body = V2Body([new V2Row(1, TestDid, Space, "app.bsky.feed.like", "3mfrqvim56e25", "3mpksbjhx5s26", s_record)]);
        switch (corruption)
        {
            case "unsupportedVersion":
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), 3);
                break;
            case "truncatedEscape":
                body = body[..8];
                break;
            case "emptyDictionary":
                BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(12), 0);
                break;
            case "firstEntryNotPublic":
                // The dictionary is "" then the space; make the first entry the space and the second empty.
                body = V2Body([new V2Row(1, TestDid, Space, "app.bsky.feed.like", "3mfrqvim56e25", "3mpksbjhx5s26", s_record)], dictionary: [Space, ""]);
                break;
            case "duplicateEntry":
                body = V2Body([new V2Row(1, TestDid, Space, "app.bsky.feed.like", "3mfrqvim56e25", "3mpksbjhx5s26", s_record)], dictionary: ["", Space, Space]);
                break;
            case "spaceIdOutOfRange":
                body = V2Body([new V2Row(1, TestDid, Space, "app.bsky.feed.like", "3mfrqvim56e25", "3mpksbjhx5s26", s_record)], spaceIdOverride: 7);
                break;
        }

        using Compressor compressor = new();
        Assert.Throws<InvalidDataException>(() => JssBlockReader.Decode(compressor.Wrap(body).ToArray(), 2));
    }

    [Fact]
    public void AVersionOneBlockCannotContainAScopeRow()
    {
        Assert.Throws<InvalidDataException>(() => JssBlockReader.Decode(Block(8, Scope("spaceDeleted"))));
    }

    [Theory]
    [InlineData("spaceDeletedWithAuthor")]
    [InlineData("repoRemovedWithoutAuthor")]
    [InlineData("unknownOperation")]
    [InlineData("unknownField")]
    [InlineData("nonStringValue")]
    [InlineData("withCollection")]
    [InlineData("withoutSpace")]
    [InlineData("recordSpace")]
    public void MalformedScopeRowsAreRejected(string corruption)
    {
        V2Row row = corruption switch
        {
            "spaceDeletedWithAuthor" => new V2Row(8, TestDid, Space, "", "", "", Scope("spaceDeleted")),
            "repoRemovedWithoutAuthor" => new V2Row(8, "", Space, "", "", "", Scope("repoRemoved")),
            "unknownOperation" => new V2Row(8, "", Space, "", "", "", Scope("spaceArchived")),
            "unknownField" => new V2Row(8, "", Space, "", "", "", Scope("spaceDeleted", extraField: true)),
            "nonStringValue" => new V2Row(8, "", Space, "", "", "", NonStringScope()),
            "withCollection" => new V2Row(8, "", Space, "app.bsky.feed.like", "", "", Scope("spaceDeleted")),
            "withoutSpace" => new V2Row(8, "", "", "", "", "", Scope("spaceDeleted")),
            "recordSpace" => new V2Row(8, "", Space + "/did:plc:member/app.bsky.feed.post/rkey", "", "", "", Scope("spaceDeleted")),
            _ => throw new ArgumentOutOfRangeException(nameof(corruption))
        };

        JssRow decoded = Assert.Single(JssBlockReader.Decode(V2Block(row), 2));

        Exception error = Assert.ThrowsAny<Exception>(decoded.ToEvent);
        Assert.True(error is InvalidDataException or JsonException, $"Unexpected {error.GetType()}: {error.Message}");
    }

    [Fact]
    public void AnIdentityRowInASpaceIsRejected()
    {
        JssRow row = Assert.Single(JssBlockReader.Decode(V2Block(new V2Row(4, TestDid, Space, "", "", "", s_record)), 2));

        Assert.Throws<InvalidDataException>(row.ToEvent);
    }

    private const string Space = "at:space/did:plc:owner/app.bsky.bookmark/self";
    private const string OtherSpace = "at:space/did:plc:owner/app.bsky.bookmark/other";

    private sealed record V2Row(
        byte Kind, string Did, string Space, string Collection, string Rkey, string Rev, byte[] Payload, long Sequence = 42);

    private static byte[] Scope(string operation, string? cause = null, string? lastKnownRev = null, bool extraField = false)
    {
        CborWriter writer = new(CborConformanceMode.Lax);
        writer.WriteStartMap(1 + (cause is null ? 0 : 1) + (lastKnownRev is null ? 0 : 1) + (extraField ? 1 : 0));
        if (cause is not null)
        {
            writer.WriteTextString("cause");
            writer.WriteTextString(cause);
        }

        if (extraField)
        {
            writer.WriteTextString("extra");
            writer.WriteTextString("value");
        }

        writer.WriteTextString("operation");
        writer.WriteTextString(operation);
        if (lastKnownRev is not null)
        {
            writer.WriteTextString("lastKnownRev");
            writer.WriteTextString(lastKnownRev);
        }

        writer.WriteEndMap();
        return writer.Encode();
    }

    private static byte[] NonStringScope()
    {
        CborWriter writer = new(CborConformanceMode.Lax);
        writer.WriteStartMap(2);
        writer.WriteTextString("cause");
        writer.WriteInt32(1);
        writer.WriteTextString("operation");
        writer.WriteTextString("spaceDeleted");
        writer.WriteEndMap();
        return writer.Encode();
    }

    private static byte[] V2Block(params V2Row[] rows)
    {
        using Compressor compressor = new();
        return compressor.Wrap(V2Body(rows)).ToArray();
    }

    private static byte[] V2Body(V2Row[] rows, string[]? dictionary = null, uint? spaceIdOverride = null)
    {
        string[] spaces = dictionary ?? ["", .. rows.Select(row => row.Space).Where(space => space.Length > 0).Distinct()];
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true);
        writer.Write(uint.MaxValue);
        writer.Write((ushort)2);
        writer.Write((ushort)0);
        writer.Write(checked((uint)rows.Length));
        writer.Write(checked((uint)spaces.Length));
        foreach (string space in spaces)
        {
            byte[] bytes = Encoding.UTF8.GetBytes(space);
            writer.Write(checked((ushort)bytes.Length));
            writer.Write(bytes);
        }

        foreach (V2Row row in rows)
        {
            writer.Write(checked((ulong)row.Sequence));
        }

        foreach (V2Row _ in rows)
        {
            writer.Write(123456L);
        }

        foreach (V2Row _ in rows)
        {
            writer.Write(0L);
        }

        foreach (V2Row row in rows)
        {
            writer.Write(row.Kind);
        }

        foreach (V2Row row in rows)
        {
            writer.Write(spaceIdOverride ?? (uint)Array.IndexOf(spaces, row.Space));
        }

        foreach (V2Row row in rows)
        {
            writer.Write(checked((ushort)Encoding.UTF8.GetByteCount(row.Collection)));
        }

        foreach (V2Row row in rows)
        {
            writer.Write(checked((ushort)Encoding.UTF8.GetByteCount(row.Did)));
        }

        foreach (V2Row row in rows)
        {
            writer.Write(checked((ushort)Encoding.UTF8.GetByteCount(row.Rkey)));
        }

        foreach (V2Row row in rows)
        {
            writer.Write(checked((byte)Encoding.UTF8.GetByteCount(row.Rev)));
        }

        foreach (V2Row row in rows)
        {
            writer.Write(checked((uint)row.Payload.Length));
        }

        foreach (V2Row row in rows)
        {
            writer.Write(Encoding.UTF8.GetBytes(row.Collection));
        }

        foreach (V2Row row in rows)
        {
            writer.Write(Encoding.UTF8.GetBytes(row.Did));
        }

        foreach (V2Row row in rows)
        {
            writer.Write(Encoding.UTF8.GetBytes(row.Rkey));
        }

        foreach (V2Row row in rows)
        {
            writer.Write(Encoding.UTF8.GetBytes(row.Rev));
        }

        foreach (V2Row row in rows)
        {
            writer.Write(row.Payload);
        }

        writer.Flush();
        return stream.ToArray();
    }

    private static byte[] Block(
        byte kind, byte[] payload, long seq = 42, long witnessedAt = 123456, long indexedAt = 0,
        string didValue = TestDid, string collectionValue = "app.bsky.feed.like",
        string rkeyValue = "3mfrqvim56e25", string revValue = "3mpksbjhx5s26")
    {
        using MemoryStream stream = new();
        using BinaryWriter writer = new(stream, Encoding.UTF8, leaveOpen: true);
        byte[] did = Encoding.UTF8.GetBytes(didValue);
        bool commit = kind is 1 or 2 or 3 or 7;
        byte[] collection = commit ? Encoding.UTF8.GetBytes(collectionValue) : [];
        byte[] rkey = commit ? Encoding.UTF8.GetBytes(rkeyValue) : [];
        byte[] rev = commit ? Encoding.UTF8.GetBytes(revValue) : [];
        writer.Write(1U);
        writer.Write(checked((ulong)seq));
        writer.Write(witnessedAt);
        writer.Write(indexedAt);
        writer.Write(kind);
        writer.Write(checked((byte)collection.Length));
        writer.Write(checked((ushort)did.Length));
        writer.Write(checked((byte)rkey.Length));
        writer.Write(checked((byte)rev.Length));
        writer.Write(checked((uint)payload.Length));
        writer.Write(collection);
        writer.Write(did);
        writer.Write(rkey);
        writer.Write(rev);
        writer.Write(payload);
        using Compressor compressor = new();
        return compressor.Wrap(stream.ToArray()).ToArray();
    }
}
