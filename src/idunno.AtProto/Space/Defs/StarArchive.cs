// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Reads and writes the framing shared by Spaces STAR archive profiles.</summary>
internal static class StarArchive
{
    private static readonly byte[] s_magic = [0x2a, 0x6c, 0x01, 0x00];

    /// <summary>Reads and validates the common STAR metadata before a profile interprets it.</summary>
    internal static async Task<JsonElement> ReadMetadataAsync(Stream stream, int maximumLength, CancellationToken cancellationToken)
    {
        await ReadMagicAsync(stream, cancellationToken).ConfigureAwait(false);
        byte[] bytes = await ReadFrameAsync(stream, maximumLength, cancellationToken).ConfigureAwait(false);
        JsonElement metadata;
        try
        {
            metadata = DagCbor.ToJsonElement(bytes);
        }
        catch (InvalidDataException exception)
        {
            throw new StarParseException("The STAR metadata contains invalid DAG-CBOR.", exception);
        }

        if (metadata.ValueKind != JsonValueKind.Object ||
            !metadata.TryGetProperty("$type", out JsonElement type) ||
            type.ValueKind != JsonValueKind.String)
        {
            throw new StarParseException("The STAR metadata must be a map with a type.");
        }

        return metadata;
    }

    /// <summary>Reads a pair or the final marker, rejecting data after the archive.</summary>
    internal static async Task<(byte[] Key, byte[] Value)?> ReadPairAsync(
        Stream stream,
        int maximumKeyLength,
        int maximumValueLength,
        CancellationToken cancellationToken)
    {
        int control = await ReadByteAsync(stream, cancellationToken).ConfigureAwait(false);
        if (control == 0)
        {
            byte[] trailing = new byte[1];
            if (await stream.ReadAsync(trailing, cancellationToken).ConfigureAwait(false) != 0)
            {
                throw new StarParseException("The STAR archive contains data after its end marker.");
            }

            return null;
        }

        if (control != 1)
        {
            throw new StarParseException("The STAR archive contains an invalid pair control byte.");
        }

        byte[] key = await ReadFrameAsync(stream, maximumKeyLength, cancellationToken).ConfigureAwait(false);
        byte[] value = await ReadFrameAsync(stream, maximumValueLength, cancellationToken).ConfigureAwait(false);
        return (key, value);
    }

    /// <summary>Writes the STAR magic and its encoded metadata.</summary>
    internal static async Task WriteHeaderAsync(Stream stream, ReadOnlyMemory<byte> metadata, CancellationToken cancellationToken)
    {
        await stream.WriteAsync(s_magic, cancellationToken).ConfigureAwait(false);
        await WriteFrameAsync(stream, metadata, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes one STAR key/value pair.</summary>
    internal static async Task WritePairAsync(
        Stream stream,
        ReadOnlyMemory<byte> key,
        ReadOnlyMemory<byte> value,
        CancellationToken cancellationToken)
    {
        await stream.WriteAsync(new byte[] { 1 }, cancellationToken).ConfigureAwait(false);
        await WriteFrameAsync(stream, key, cancellationToken).ConfigureAwait(false);
        await WriteFrameAsync(stream, value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the end marker for a STAR archive.</summary>
    internal static async Task WriteEndAsync(Stream stream, CancellationToken cancellationToken) =>
        await stream.WriteAsync(new byte[] { 0 }, cancellationToken).ConfigureAwait(false);

    /// <summary>Writes a canonical length followed by a frame's bytes.</summary>
    private static async Task WriteFrameAsync(Stream stream, ReadOnlyMemory<byte> value, CancellationToken cancellationToken)
    {
        byte[] length = new byte[5];
        uint remaining = (uint)value.Length;
        int index = 0;
        while (remaining >= 0x80)
        {
            length[index++] = (byte)((remaining & 0x7f) | 0x80);
            remaining >>= 7;
        }

        length[index++] = (byte)remaining;
        await stream.WriteAsync(length.AsMemory(0, index), cancellationToken).ConfigureAwait(false);
        await stream.WriteAsync(value, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Checks the STAR magic at the beginning of an archive.</summary>
    internal static async Task ReadMagicAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] magic = new byte[s_magic.Length];
        await ReadExactlyAsync(stream, magic, cancellationToken).ConfigureAwait(false);
        if (!magic.AsSpan().SequenceEqual(s_magic))
        {
            throw new StarParseException("The response is not a STAR archive.");
        }
    }

    /// <summary>Reads a bounded STAR frame whose varint length is in canonical form.</summary>
    internal static async Task<byte[]> ReadFrameAsync(Stream stream, int maximumLength, CancellationToken cancellationToken)
    {
        ulong length = await ReadVarintAsync(stream, cancellationToken).ConfigureAwait(false);
        if (length > (ulong)maximumLength)
        {
            throw new StarParseException("A STAR frame exceeds its size limit.");
        }

        byte[] bytes = new byte[(int)length];
        await ReadExactlyAsync(stream, bytes, cancellationToken).ConfigureAwait(false);
        return bytes;
    }

    /// <summary>Reads one byte or reports a truncated STAR archive.</summary>
    internal static async Task<int> ReadByteAsync(Stream stream, CancellationToken cancellationToken)
    {
        byte[] single = new byte[1];
        int read = await stream.ReadAsync(single, cancellationToken).ConfigureAwait(false);
        if (read == 0)
        {
            throw new StarParseException("The STAR archive is truncated.");
        }

        return single[0];
    }

    /// <summary>Reads a canonical unsigned varint using no more than nine bytes.</summary>
    private static async Task<ulong> ReadVarintAsync(Stream stream, CancellationToken cancellationToken)
    {
        ulong value = 0;
        for (int index = 0; index < 9; index++)
        {
            int current = await ReadByteAsync(stream, cancellationToken).ConfigureAwait(false);
            value |= (ulong)(current & 0x7f) << (index * 7);
            if ((current & 0x80) == 0)
            {
                if (index > 0 && current == 0)
                {
                    throw new StarParseException("A STAR frame length uses a non-canonical varint.");
                }

                return value;
            }
        }

        throw new StarParseException("A STAR frame length varint is too long.");
    }

    /// <summary>Reads exactly the specified buffer or reports a truncated STAR archive.</summary>
    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int read = await stream.ReadAsync(buffer[offset..], cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                throw new StarParseException("The STAR archive is truncated.");
            }

            offset += read;
        }
    }
}
