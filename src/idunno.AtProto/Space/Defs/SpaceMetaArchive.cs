// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Formats.Cbor;
using System.Text;
using System.Text.Json;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Contains one policy-defined state entry in a space metadata archive.</summary>
public sealed class SpacePolicyStateEntry
{
    /// <summary>Initializes a new instance of the <see cref="SpacePolicyStateEntry"/> class.</summary>
    /// <param name="key">The policy-defined entry key.</param>
    /// <param name="value">The entry value in AT Protocol JSON form.</param>
    /// <exception cref="ArgumentNullException"><paramref name="key"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="key"/> is reserved or <paramref name="value"/> is not a map.</exception>
    public SpacePolicyStateEntry(string key, JsonElement value)
    {
        ArgumentNullException.ThrowIfNull(key);
        if (key == "policy" || key.StartsWith("writer/", StringComparison.Ordinal))
        {
            throw new ArgumentException("The key is reserved for another archive section.", nameof(key));
        }

        if (value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("The policy state value must be a map.", nameof(value));
        }

        Key = key;
        Value = value.Clone();
    }

    /// <summary>Gets the policy-defined entry key.</summary>
    public string Key { get; }

    /// <summary>Gets the entry value in AT Protocol JSON form.</summary>
    public JsonElement Value { get; }
}

/// <summary>Contains the state of a writer in a space metadata archive.</summary>
public sealed class SpaceMetaWriter
{
    /// <summary>Initializes a new instance of the <see cref="SpaceMetaWriter"/> class.</summary>
    /// <param name="did">The writer's repository DID.</param>
    /// <param name="repoRev">The writer's repository revision.</param>
    /// <param name="data">The writer's repository data digest.</param>
    /// <param name="spaceRev">The writer's revision in the space.</param>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    public SpaceMetaWriter(Did did, TimestampIdentifier repoRev, Bytes data, TimestampIdentifier spaceRev)
    {
        ArgumentNullException.ThrowIfNull(did);
        ArgumentNullException.ThrowIfNull(repoRev);
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(spaceRev);
        Did = did;
        RepoRev = repoRev;
        Data = data;
        SpaceRev = spaceRev;
    }

    /// <summary>Gets the writer's repository DID.</summary>
    public Did Did { get; }

    /// <summary>Gets the writer's repository revision.</summary>
    public TimestampIdentifier RepoRev { get; }

    /// <summary>Gets the writer's repository data digest.</summary>
    public Bytes Data { get; }

    /// <summary>Gets the writer's revision in the space.</summary>
    public TimestampIdentifier SpaceRev { get; }
}

/// <summary>Contains the host-side policy, state and writers for one space.</summary>
/// <remarks><para>Metadata archives are not authenticated by this type. Protect and independently authenticate migration
/// data as appropriate. Reading collects the entire archive in memory.</para></remarks>
public sealed class SpaceMetaArchive
{
    private const int MaximumMetadataLength = 64 * 1024;
    private const int MaximumKeyLength = 4 * 1024;
    private const int MaximumValueLength = 1024 * 1024;
    private const string PolicyKey = "policy";
    private const string WriterPrefix = "writer/";
    private static readonly UTF8Encoding s_utf8 = new(false, true);

    /// <summary>Initializes a new instance of the <see cref="SpaceMetaArchive"/> class.</summary>
    /// <param name="space">The space reference.</param>
    /// <param name="policy">The policy map in AT Protocol JSON form.</param>
    /// <param name="policyState">The policy-defined state entries.</param>
    /// <param name="writers">The space's writers.</param>
    /// <exception cref="ArgumentNullException">A required argument or collection entry is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="space"/> is a record URI or <paramref name="policy"/> is not a map.</exception>
    public SpaceMetaArchive(
        SpaceAtUri space,
        JsonElement policy,
        IEnumerable<SpacePolicyStateEntry> policyState,
        IEnumerable<SpaceMetaWriter> writers)
    {
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(policyState);
        ArgumentNullException.ThrowIfNull(writers);
        if (space.IsRecord)
        {
            throw new ArgumentException("A space reference, not a record URI, is required.", nameof(space));
        }

        if (policy.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("The policy must be a map.", nameof(policy));
        }

        SpacePolicyStateEntry[] stateEntries = [.. policyState];
        SpaceMetaWriter[] writerEntries = [.. writers];
        foreach (SpacePolicyStateEntry entry in stateEntries)
        {
            ArgumentNullException.ThrowIfNull(entry);
        }

        foreach (SpaceMetaWriter writer in writerEntries)
        {
            ArgumentNullException.ThrowIfNull(writer);
        }

        Space = space;
        Policy = policy.Clone();
        PolicyState = Array.AsReadOnly(stateEntries);
        Writers = Array.AsReadOnly(writerEntries);
    }

    /// <summary>Gets the space reference.</summary>
    public SpaceAtUri Space { get; }

    /// <summary>Gets the space policy in AT Protocol JSON form.</summary>
    public JsonElement Policy { get; }

    /// <summary>Gets the policy-defined state entries.</summary>
    public IReadOnlyList<SpacePolicyStateEntry> PolicyState { get; }

    /// <summary>Gets the space's writers.</summary>
    public IReadOnlyList<SpaceMetaWriter> Writers { get; }

    /// <summary>Reads a complete space metadata STAR archive.</summary>
    /// <param name="stream">The stream containing the archive.</param>
    /// <param name="cancellationToken">A token that can cancel reading.</param>
    /// <returns>The decoded space metadata.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="StarParseException">The STAR framing or common metadata is invalid.</exception>
    /// <exception cref="SpaceMetaArchiveException">The space metadata, section ordering or values are invalid.</exception>
    /// <remarks><para>The input stream is disposed on success or failure. The archive is not authenticated, and all entries
    /// are collected in memory.</para></remarks>
    public static async Task<SpaceMetaArchive> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            JsonElement metadata = await StarArchive.ReadMetadataAsync(stream, MaximumMetadataLength, cancellationToken).ConfigureAwait(false);
            if (metadata.GetProperty("$type").GetString() != "atproto-space-meta" ||
                !metadata.TryGetProperty("ver", out JsonElement version) ||
                version.ValueKind != JsonValueKind.Number || !version.TryGetInt32(out int number) || number != 1 ||
                !metadata.TryGetProperty("space", out JsonElement spaceValue) || spaceValue.ValueKind != JsonValueKind.String ||
                !SpaceAtUri.TryParse(spaceValue.GetString(), out SpaceAtUri? space) || space.IsRecord)
            {
                throw new SpaceMetaArchiveException("The STAR metadata does not match the space metadata profile.");
            }

            JsonElement? policy = null;
            List<SpacePolicyStateEntry> state = [];
            List<SpaceMetaWriter> writers = [];
            int previousSection = -1;
            byte[]? previousKey = null;
            while (true)
            {
                (byte[] Key, byte[] Value)? pair = await StarArchive.ReadPairAsync(
                    stream: stream,
                    maximumKeyLength: MaximumKeyLength,
                    maximumValueLength: MaximumValueLength,
                    cancellationToken: cancellationToken).ConfigureAwait(false);
                if (pair is null)
                {
                    break;
                }

                (byte[] keyBytes, byte[] valueBytes) = pair.Value;
                string key;
                try
                {
                    key = s_utf8.GetString(keyBytes);
                }
                catch (DecoderFallbackException exception)
                {
                    throw new SpaceMetaArchiveException("A metadata archive key is not valid UTF-8.", exception);
                }

                int section = key switch
                {
                    PolicyKey => 0,
                    _ when key.StartsWith(WriterPrefix, StringComparison.Ordinal) => 2,
                    _ => 1
                };
                if (section != previousSection)
                {
                    if (section < previousSection)
                    {
                        throw new SpaceMetaArchiveException("The metadata archive sections are out of order.");
                    }

                    previousSection = section;
                    previousKey = null;
                }

                if (previousKey is not null && keyBytes.AsSpan().SequenceCompareTo(previousKey) <= 0)
                {
                    throw new SpaceMetaArchiveException("A metadata archive section has duplicate or out-of-order keys.");
                }

                previousKey = keyBytes;
                JsonElement value = DecodeMap(valueBytes);
                switch (section)
                {
                    case 0:
                        policy = value;
                        break;
                    case 1:
                        state.Add(new SpacePolicyStateEntry(key, value));
                        break;
                    default:
                        writers.Add(DecodeWriter(key, valueBytes));
                        break;
                }
            }

            if (policy is null)
            {
                throw new SpaceMetaArchiveException("The metadata archive has no policy.");
            }

            return new SpaceMetaArchive(space: space, policy: policy.Value, policyState: state, writers: writers);
        }
        finally
        {
            await stream.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Writes the space metadata as a STAR archive.</summary>
    /// <param name="destination">The stream to write to.</param>
    /// <param name="cancellationToken">A token that can cancel writing.</param>
    /// <returns>A task representing the write.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="destination"/> is <see langword="null"/>.</exception>
    /// <exception cref="SpaceMetaArchiveException">A value is invalid or a section contains duplicate keys.</exception>
    /// <remarks><para>The destination remains open. On failure it may contain a partial archive. Entries are sorted within
    /// each section. The archive is not authenticated.</para></remarks>
    public async Task WriteAsync(Stream destination, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        byte[] metadata = EncodeMetadata();
        byte[] policy = EncodeMap(Policy);
        List<(byte[] Key, byte[] Value)> state = [];
        List<(byte[] Key, byte[] Value)> writers = [];
        foreach (SpacePolicyStateEntry entry in PolicyState)
        {
            state.Add((EncodeKey(entry.Key), EncodeMap(entry.Value)));
        }

        foreach (SpaceMetaWriter writer in Writers)
        {
            writers.Add((EncodeKey(WriterPrefix + writer.Did.Value), EncodeWriter(writer)));
        }

        SortAndCheck(state);
        SortAndCheck(writers);
        await StarArchive.WriteHeaderAsync(destination, metadata, cancellationToken).ConfigureAwait(false);
        await StarArchive.WritePairAsync(
            stream: destination,
            key: s_utf8.GetBytes(PolicyKey),
            value: policy,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        foreach ((byte[] key, byte[] value) in state.Concat(writers))
        {
            await StarArchive.WritePairAsync(
                stream: destination,
                key: key,
                value: value,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        await StarArchive.WriteEndAsync(destination, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Decodes a DAG-CBOR map while retaining the profile-specific failure type.</summary>
    private static JsonElement DecodeMap(byte[] bytes)
    {
        JsonElement value;
        try
        {
            value = DagCbor.ToJsonElement(bytes);
        }
        catch (InvalidDataException exception)
        {
            throw new SpaceMetaArchiveException("A metadata archive value contains invalid DAG-CBOR.", exception);
        }

        if (bytes.Length == 0 || (bytes[0] & 0xe0) != 0xa0 || value.ValueKind != JsonValueKind.Object)
        {
            throw new SpaceMetaArchiveException("A metadata archive value must be a DAG-CBOR map.");
        }

        return value;
    }

    /// <summary>Decodes a writer using CBOR types so a byte string cannot be confused with a JSON-shaped map.</summary>
    private static SpaceMetaWriter DecodeWriter(string key, byte[] bytes)
    {
        if (!Did.TryParse(key[WriterPrefix.Length..], out Did? did))
        {
            throw new SpaceMetaArchiveException("A metadata archive writer key does not contain a valid DID.");
        }

        CborReader reader = new(bytes, CborConformanceMode.Canonical);
        int length = reader.ReadStartMap()!.Value;
        string? repoRev = null;
        string? spaceRev = null;
        byte[]? data = null;
        for (int index = 0; index < length; index++)
        {
            string field = reader.ReadTextString();
            switch (field)
            {
                case "repoRev" when reader.PeekState() == CborReaderState.TextString:
                    repoRev = reader.ReadTextString();
                    break;
                case "spaceRev" when reader.PeekState() == CborReaderState.TextString:
                    spaceRev = reader.ReadTextString();
                    break;
                case "data" when reader.PeekState() == CborReaderState.ByteString:
                    data = reader.ReadByteString();
                    break;
                default:
                    reader.SkipValue();
                    break;
            }
        }

        reader.ReadEndMap();
        if (!TimestampIdentifier.TryParse(repoRev, out TimestampIdentifier? repositoryRevision) ||
            !TimestampIdentifier.TryParse(spaceRev, out TimestampIdentifier? spaceRevision) || data is null)
        {
            throw new SpaceMetaArchiveException("A metadata archive writer has invalid revisions or data.");
        }

        return new SpaceMetaWriter(
            did: did,
            repoRev: repositoryRevision,
            data: new Bytes(data),
            spaceRev: spaceRevision);
    }

    /// <summary>Encodes the space metadata profile header.</summary>
    private byte[] EncodeMetadata()
    {
        CborWriter writer = new(CborConformanceMode.Canonical);
        writer.WriteStartMap(3);
        writer.WriteTextString("$type");
        writer.WriteTextString("atproto-space-meta");
        writer.WriteTextString("ver");
        writer.WriteInt32(1);
        writer.WriteTextString("space");
        writer.WriteTextString(Space.ToString());
        writer.WriteEndMap();
        return writer.Encode();
    }

    /// <summary>Encodes a JSON map as DAG-CBOR.</summary>
    private static byte[] EncodeMap(JsonElement value)
    {
        byte[] bytes;
        try
        {
            bytes = DagCbor.FromJsonElement(value);
        }
        catch (InvalidDataException exception)
        {
            throw new SpaceMetaArchiveException("A metadata archive value is outside the AT Protocol data model.", exception);
        }

        if ((bytes[0] & 0xe0) != 0xa0)
        {
            throw new SpaceMetaArchiveException("A metadata archive value must be a DAG-CBOR map.");
        }

        return bytes;
    }

    /// <summary>Encodes a writer's revisions and data as a DAG-CBOR map.</summary>
    private static byte[] EncodeWriter(SpaceMetaWriter value)
    {
        CborWriter writer = new(CborConformanceMode.Canonical);
        writer.WriteStartMap(3);
        writer.WriteTextString("repoRev");
        writer.WriteTextString(value.RepoRev.Value);
        writer.WriteTextString("data");
        writer.WriteByteString(value.Data.ToBytes());
        writer.WriteTextString("spaceRev");
        writer.WriteTextString(value.SpaceRev.Value);
        writer.WriteEndMap();
        return writer.Encode();
    }

    /// <summary>Encodes a key without replacing invalid Unicode characters.</summary>
    private static byte[] EncodeKey(string key)
    {
        try
        {
            return s_utf8.GetBytes(key);
        }
        catch (EncoderFallbackException exception)
        {
            throw new SpaceMetaArchiveException("A metadata archive key is not valid Unicode.", exception);
        }
    }

    /// <summary>Sorts one section by key bytes and rejects duplicates.</summary>
    private static void SortAndCheck(List<(byte[] Key, byte[] Value)> pairs)
    {
        pairs.Sort(static (left, right) => left.Key.AsSpan().SequenceCompareTo(right.Key));
        for (int index = 1; index < pairs.Count; index++)
        {
            if (pairs[index - 1].Key.AsSpan().SequenceEqual(pairs[index].Key))
            {
                throw new SpaceMetaArchiveException("A metadata archive section contains duplicate keys.");
            }
        }
    }
}
