// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers.Binary;
using System.Text;
using System.Text.Json;

using ZstdSharp;

namespace idunno.AtProto.Jetstream.Archive;

internal static class JssBlockReader
{
    internal const int MaximumFrameSize = 16 * 1024 * 1024;
    private const int MaximumDecodedSize = 64 * 1024 * 1024;
    private const uint MaximumRows = 8192;
    private static readonly UTF8Encoding s_utf8 = new(false, true);

    /// <summary>
    /// The first four bytes of a format version 2 block body. A version 1 block starts with its event count, which is
    /// never this large, so the value identifies the format.
    /// </summary>
    private const uint VersionEscape = uint.MaxValue;

    /// <summary>
    /// Decompresses and decodes an archive block.
    /// </summary>
    /// <param name="compressed">The zstd compressed block frame.</param>
    /// <param name="expectedVersion">The format version of the segment the block came from.</param>
    /// <returns>The block's rows, in the order they were stored.</returns>
    /// <exception cref="InvalidDataException">The block is malformed, or its format version disagrees with <paramref name="expectedVersion"/>.</exception>
    internal static IReadOnlyList<JssRow> Decode(ReadOnlySpan<byte> compressed, int expectedVersion = 1)
    {
        using Decompressor decompressor = new();

        // The decompressed block is only read here, so it is used where it is rather than being copied.
        ReadOnlySpan<byte> data = decompressor.Unwrap(compressed, MaximumDecodedSize);
        if (data.Length < sizeof(uint))
        {
            throw new InvalidDataException("The Jetstream block has no event count.");
        }

        int version = 1;
        int pos = 0;
        if (BinaryPrimitives.ReadUInt32LittleEndian(data) == VersionEscape)
        {
            if (data.Length < 16 || BinaryPrimitives.ReadUInt16LittleEndian(data[4..]) != 2 ||
                BinaryPrimitives.ReadUInt16LittleEndian(data[6..]) != 0)
            {
                throw new InvalidDataException("The Jetstream block has an unsupported format version.");
            }

            version = 2;
            pos = 8;
        }

        if (version != expectedVersion)
        {
            throw new InvalidDataException("The Jetstream block format version disagrees with its segment.");
        }

        uint rowCount = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
        pos += 4;
        if (rowCount > MaximumRows)
        {
            throw new InvalidDataException("The Jetstream block event count exceeds the supported limit.");
        }

        int count = (int)rowCount;
        string[] spaces = [""];
        if (version == 2)
        {
            uint spaceCount = BinaryPrimitives.ReadUInt32LittleEndian(data[pos..]);
            pos += 4;
            if (spaceCount == 0 || spaceCount > rowCount + 1 || spaceCount * 2 > (uint)(data.Length - pos))
            {
                throw new InvalidDataException("The Jetstream block space dictionary is invalid.");
            }

            spaces = new string[spaceCount];
            HashSet<string> seen = [with(StringComparer.Ordinal)];
            for (int i = 0; i < spaces.Length; i++)
            {
                if (data.Length - pos < 2)
                {
                    throw new InvalidDataException("The Jetstream block space dictionary is truncated.");
                }

                int length = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
                pos += 2;
                if (length > data.Length - pos)
                {
                    throw new InvalidDataException("The Jetstream block space dictionary is truncated.");
                }

                spaces[i] = ReadString(data, ref pos, length);

                // Entry zero is the public namespace, and each space appears once.
                if (!seen.Add(spaces[i]) || (i == 0) != (spaces[i].Length == 0))
                {
                    throw new InvalidDataException("The Jetstream block space dictionary is invalid.");
                }
            }
        }

        int pathWidth = version == 2 ? 2 : 1;
        long fixedLength = (long)count * (8 + 8 + 8 + 1 + (version == 2 ? 4 : 0) + pathWidth + 2 + pathWidth + 1 + 4);
        if (fixedLength > data.Length - pos)
        {
            throw new InvalidDataException("The Jetstream block columns are truncated.");
        }

        int seqsPos = pos;
        int witnessedPos = seqsPos + count * 8;
        int indexedPos = witnessedPos + count * 8;
        int kindsPos = indexedPos + count * 8;
        int spaceIdsPos = kindsPos + count;
        int collectionLengthsPos = spaceIdsPos + (version == 2 ? count * 4 : 0);
        int didLengthsPos = collectionLengthsPos + count * pathWidth;
        int rkeyLengthsPos = didLengthsPos + count * 2;
        int revLengthsPos = rkeyLengthsPos + count * pathWidth;
        int payloadLengthsPos = revLengthsPos + count;
        pos = payloadLengthsPos + count * 4;

        long collectionSize = 0;
        long didSize = 0;
        long rkeySize = 0;
        long revSize = 0;
        long payloadSize = 0;
        for (int i = 0; i < count; i++)
        {
            collectionSize += ReadPathLength(data, collectionLengthsPos, i, pathWidth);
            didSize += BinaryPrimitives.ReadUInt16LittleEndian(data[(didLengthsPos + i * 2)..]);
            rkeySize += ReadPathLength(data, rkeyLengthsPos, i, pathWidth);
            revSize += data[revLengthsPos + i];
            payloadSize += BinaryPrimitives.ReadUInt32LittleEndian(data[(payloadLengthsPos + i * 4)..]);
        }

        if (collectionSize + didSize + rkeySize + revSize + payloadSize != data.Length - pos)
        {
            throw new InvalidDataException("The Jetstream block variable-length regions do not match the column sizes.");
        }
        int collectionPos = pos;
        int didPos = checked(collectionPos + (int)collectionSize);
        int rkeyPos = checked(didPos + (int)didSize);
        int revPos = checked(rkeyPos + (int)rkeySize);
        int payloadPos = checked(revPos + (int)revSize);
        List<JssRow> rows = [with(count)];
        for (int i = 0; i < count; i++)
        {
            byte kind = data[kindsPos + i];
            if (kind == JssRow.ScopeKind && version == 1)
            {
                throw new InvalidDataException("A format version 1 Jetstream block contains a scope row.");
            }

            string space = "";
            if (version == 2)
            {
                uint spaceId = BinaryPrimitives.ReadUInt32LittleEndian(data[(spaceIdsPos + i * 4)..]);
                if (spaceId >= spaces.Length)
                {
                    throw new InvalidDataException("A Jetstream block row refers to a space which is not in the block's dictionary.");
                }

                space = spaces[spaceId];
            }

            long seq = BinaryPrimitives.ReadInt64LittleEndian(data[(seqsPos + i * 8)..]);
            long witnessed = BinaryPrimitives.ReadInt64LittleEndian(data[(witnessedPos + i * 8)..]);
            long indexed = BinaryPrimitives.ReadInt64LittleEndian(data[(indexedPos + i * 8)..]);
            string collection = ReadString(data, ref collectionPos, ReadPathLength(data, collectionLengthsPos, i, pathWidth));
            string did = ReadString(data, ref didPos, BinaryPrimitives.ReadUInt16LittleEndian(data[(didLengthsPos + i * 2)..]));
            string rkey = ReadString(data, ref rkeyPos, ReadPathLength(data, rkeyLengthsPos, i, pathWidth));
            string rev = ReadString(data, ref revPos, data[revLengthsPos + i]);
            int payloadLength = checked((int)BinaryPrimitives.ReadUInt32LittleEndian(data[(payloadLengthsPos + i * 4)..]));

            // Each payload is copied out, so an event which is kept does not keep the whole decompressed block alive.
            byte[] payload = data.Slice(payloadPos, payloadLength).ToArray();
            payloadPos += payloadLength;
            rows.Add(new JssRow(seq, witnessed, indexed == 0 ? witnessed : indexed,
                kind, did, collection, rkey, rev, payload, space));
        }

        return rows;
    }

    /// <summary>
    /// Reads a collection or record key length, which is one byte wide in format version 1 and two in version 2.
    /// </summary>
    /// <param name="data">The decompressed block.</param>
    /// <param name="column">The offset of the length column.</param>
    /// <param name="row">The index of the row.</param>
    /// <param name="width">The width of each length in bytes.</param>
    /// <returns>The length.</returns>
    private static int ReadPathLength(ReadOnlySpan<byte> data, int column, int row, int width) =>
        width == 2 ? BinaryPrimitives.ReadUInt16LittleEndian(data[(column + row * 2)..]) : data[column + row];
    private static string ReadString(ReadOnlySpan<byte> data, ref int pos, int length)
    {
        string result = s_utf8.GetString(data.Slice(pos, length));
        pos += length;
        return result;
    }
}
internal sealed record JssRow(
    long Seq,
    long WitnessedAt,
    long IndexedAt,
    byte Kind,
    string Did,
    string Collection,
    string Rkey,
    string Rev,
    byte[] Payload,
    string Space = "")
{
    /// <summary>
    /// The stored kind of a scope row, which only format version 2 blocks contain.
    /// </summary>
    internal const byte ScopeKind = 8;

    internal JetStreamEventKind EventKind => Kind switch
    {
        1 or 2 or 3 or 7 => JetStreamEventKind.Commit,
        4 => JetStreamEventKind.Identity,
        5 => JetStreamEventKind.Account,
        6 => JetStreamEventKind.Sync,
        ScopeKind => JetStreamEventKind.Scope,
        _ => JetStreamEventKind.Unknown
    };

    /// <summary>
    /// Converts the row to the event a live stream would have delivered for it.
    /// </summary>
    /// <returns>The event.</returns>
    /// <exception cref="InvalidDataException">The row is malformed.</exception>
    /// <exception cref="JsonException">The row's payload or space is malformed.</exception>
    internal JetstreamEvent ToEvent()
    {
        DateTimeOffset witnessed = DateTimeOffset.UnixEpoch.AddTicks(checked(WitnessedAt * 10));
        long stamp = IndexedAt;
        if (Kind == ScopeKind)
        {
            return ToScopeEvent(witnessed, stamp);
        }

        // Only a scope row may be unattributed.
        Did did = new(Did);
        SpaceAtUri? space = Space.Length == 0 ? null : JetstreamSpaceCoordinates.ParseSpace(Space);
        if (space is not null && Kind is not (1 or 2 or 3 or 7 or 6))
        {
            throw new InvalidDataException("Only commit and sync archive rows can belong to a space.");
        }

        switch (Kind)
        {
            case 1 or 2 or 3 or 7:
                if (string.IsNullOrEmpty(Collection) || string.IsNullOrEmpty(Rkey) || string.IsNullOrEmpty(Rev) ||
                    (Kind == 3 ? Payload.Length != 0 : Payload.Length == 0))
                {
                    throw new InvalidDataException("The archive commit row is malformed.");
                }

                JetstreamCommit commit = new()
                {
                    Operation = Kind switch
                    {
                        2 => JetstreamCommitOperation.Update,
                        3 => JetstreamCommitOperation.Delete,
                        _ => JetstreamCommitOperation.Create
                    },
                    Collection = new Nsid(Collection),
                    RKey = new RecordKey(Rkey),
                    Rev = Rev,
                    Record = Kind == 3 ? null : DagCbor.ToJsonElement(Payload)
                };
                if (Kind != 3)
                {
                    commit.SetDagCborPayload(Payload);
                }

                return new JetstreamCommitEvent
                {
                    Did = did, Sequence = Seq, TimeStamp = stamp, WitnessedAt = witnessed,
                    Kind = JetStreamEventKind.Commit,
                    IsSyncBackfill = Kind == 7,
                    Commit = commit,
                    Space = space
                };
            case 4:
                return new JetstreamIdentityEvent
                {
                    Did = did, Sequence = Seq, TimeStamp = stamp, WitnessedAt = witnessed,
                    Kind = JetStreamEventKind.Identity,
                    Identity = Deserialize(Payload, SourceGenerationContext.Default.JetstreamIdentity)
                };
            case 5:
                return new JetstreamAccountEvent
                {
                    Did = did, Sequence = Seq, TimeStamp = stamp, WitnessedAt = witnessed,
                    Kind = JetStreamEventKind.Account,
                    Account = Deserialize(Payload, SourceGenerationContext.Default.JetstreamAccount)
                };
            case 6:
                return new JetstreamSyncEvent
                {
                    Did = did, Sequence = Seq, TimeStamp = stamp, WitnessedAt = witnessed,
                    Kind = JetStreamEventKind.Sync,
                    Sync = Deserialize(Payload, SourceGenerationContext.Default.JetstreamSync),
                    Space = space
                };
            default:
                return new JetstreamEvent
                {
                    Did = did, Sequence = Seq, TimeStamp = stamp, WitnessedAt = witnessed,
                    Kind = JetStreamEventKind.Unknown
                };
        }
    }

    /// <summary>
    /// Converts a scope row, whose payload is the canonical DAG-CBOR map of its operation, cause and last known revision.
    /// </summary>
    /// <param name="witnessed">When the row was witnessed.</param>
    /// <param name="stamp">The row's timestamp in Unix microseconds.</param>
    /// <returns>The scope event.</returns>
    /// <exception cref="InvalidDataException">The row has a collection, record key or revision, or its payload has unknown fields.</exception>
    /// <exception cref="JsonException">The row's space, operation or author is invalid.</exception>
    private JetstreamScopeEvent ToScopeEvent(DateTimeOffset witnessed, long stamp)
    {
        if (Space.Length == 0 || Collection.Length != 0 || Rkey.Length != 0 || Rev.Length != 0)
        {
            throw new InvalidDataException("The archive scope row is malformed.");
        }

        string? operation = null;
        string? cause = null;
        string? lastKnownRev = null;
        using (JsonDocument document = JsonDocument.Parse(DagCbor.ToJsonUtf8(Payload)))
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The archive scope payload is not a map.");
            }

            foreach (JsonProperty property in document.RootElement.EnumerateObject())
            {
                if (property.Value.ValueKind != JsonValueKind.String)
                {
                    throw new InvalidDataException("The archive scope payload has a value which is not a string.");
                }

                switch (property.Name)
                {
                    case "operation":
                        operation = property.Value.GetString();
                        break;
                    case "cause":
                        cause = property.Value.GetString();
                        break;
                    case "lastKnownRev":
                        lastKnownRev = property.Value.GetString();
                        break;
                    default:
                        throw new InvalidDataException("The archive scope payload has an unknown field.");
                }
            }
        }

        JetstreamScopeOperation scopeOperation = JetstreamSpaceCoordinates.ParseOperation(operation);
        if (scopeOperation == JetstreamScopeOperation.Unknown)
        {
            // The segment format only defines two operations, unlike the live stream, which may add more.
            throw new InvalidDataException("The archive scope row has an unknown operation.");
        }

        Did? author = Did.Length == 0 ? null : new Did(Did);
        JetstreamSpaceCoordinates.ValidateScopeAuthor(scopeOperation, author);
        return new JetstreamScopeEvent
        {
            Did = author, Sequence = Seq, TimeStamp = stamp, WitnessedAt = witnessed,
            Kind = JetStreamEventKind.Scope,
            Space = JetstreamSpaceCoordinates.ParseSpace(Space),
            Operation = scopeOperation,
            Cause = cause,
            LastKnownRev = lastKnownRev
        };
    }

    // Deserialized straight from the JSON, rather than through a JsonElement, which would parse the JSON into a document and copy it.
    private static T Deserialize<T>(byte[] bytes, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> typeInfo)
        where T : class =>
        JsonSerializer.Deserialize(DagCbor.ToJsonUtf8(bytes).Span, typeInfo) ??
        throw new JsonException("The archive event payload was empty.");
}
