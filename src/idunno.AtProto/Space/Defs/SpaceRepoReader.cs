// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

using Microsoft.Extensions.Logging;

#pragma warning disable IDE0130 // Namespace does not match folder structure.
namespace idunno.AtProto.Space;
#pragma warning restore IDE0130 // Namespace does not match folder structure.

/// <summary>Contains one record read from a space repository archive.</summary>
public sealed class SpaceRepoRecord
{
    /// <summary>Initializes a new instance of the <see cref="SpaceRepoRecord"/> class.</summary>
    /// <param name="collection">The record collection.</param>
    /// <param name="rkey">The record key.</param>
    /// <param name="cid">The content identifier of the encoded record.</param>
    /// <param name="value">The decoded record value.</param>
    internal SpaceRepoRecord(Nsid collection, RecordKey rkey, Cid cid, JsonElement value)
    {
        Collection = collection;
        Rkey = rkey;
        Cid = cid;
        Value = value;
    }

    /// <summary>Gets the record collection.</summary>
    public Nsid Collection { get; }

    /// <summary>Gets the record key.</summary>
    public RecordKey Rkey { get; }

    /// <summary>Gets the content identifier of the encoded record.</summary>
    public Cid Cid { get; }

    /// <summary>Gets the decoded record value.</summary>
    public JsonElement Value { get; }
}

/// <summary>Reads and checks the contents of a streamed space repository STAR archive.</summary>
/// <remarks>
/// <para>Each yielded record is structurally validated and its CID is calculated from its encoded bytes. The archive
/// does not provide a separate CID for comparison. The complete snapshot is checked against its commit only after the
/// record stream has been fully consumed and <see cref="IsIntegrityVerified"/> becomes <see langword="true"/>.
/// This check is meaningful only if the commit is trusted or independently authenticated. Consumers should stage updates
/// until verification succeeds. This reader owns its stream and must be disposed if record enumeration does not finish.</para>
/// </remarks>
public sealed class SpaceRepoReader : IAsyncDisposable
{
    private const int MaximumMetadataLength = 64 * 1024;
    private const int MaximumPathLength = 4 * 1024;
    private const int MaximumRecordLength = 1024 * 1024;
    private static readonly UTF8Encoding s_utf8 = new(false, true);

    private readonly Stream _stream;
    private ILogger? _logger;
    private int _enumerationStarted;
    private int _disposed;
    private int _integrityVerified;
    private byte[] _previousPath = [];

    private SpaceRepoReader(Stream stream, SpaceCommit commit)
    {
        _stream = stream;
        Commit = commit;
    }

    /// <summary>Gets the repository commit included in the archive.</summary>
    public SpaceCommit Commit { get; }

    /// <summary>Gets a value that indicates whether the archive's commit was authenticated by the reader.</summary>
    /// <value><see langword="true"/> if the commit MAC was verified; otherwise, <see langword="false"/>.</value>
    public bool IsCommitAuthenticated { get; private set; }

    /// <summary>Gets a value that indicates whether the complete archive matched its commit.</summary>
    /// <value><see langword="true"/> after full record enumeration and successful LtHash comparison; otherwise, <see langword="false"/>.</value>
    /// <remarks><para>This does not authenticate the commit. Check <see cref="IsCommitAuthenticated"/> or authenticate it separately.</para></remarks>
    public bool IsIntegrityVerified => Volatile.Read(ref _integrityVerified) != 0;

    /// <summary>
    /// Sets the logger used for verification failures while reading an agent-provided snapshot.
    /// </summary>
    /// <param name="logger">The logger that receives verification warnings.</param>
    internal void SetLogger(ILogger? logger)
    {
        _logger = logger;
    }

    /// <summary>Reads the archive's records in their canonical path order.</summary>
    /// <param name="cancellationToken">A token that can cancel reading.</param>
    /// <returns>The records in the archive.</returns>
    /// <exception cref="InvalidOperationException">The records have already been enumerated.</exception>
    /// <exception cref="StarParseException">The archive framing is invalid.</exception>
    /// <exception cref="SpaceRepoVerificationException">A record path, value or repository digest is invalid.</exception>
    /// <exception cref="SpaceException">A Spaces response fails verification.</exception>
    public async IAsyncEnumerable<SpaceRepoRecord> ReadRecordsAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.Exchange(ref _enumerationStarted, 1) != 0)
        {
            throw new InvalidOperationException("The space repository archive can only be enumerated once.");
        }

        SpaceRepoCommit state = new();

        try
        {
            while (true)
            {
                SpaceRepoRecord? record;
                try
                {
                    record = await ReadNextRecordAsync(state, cancellationToken).ConfigureAwait(false);
                }
                catch (SpaceException ex) when (SpaceMetrics.Default.RecordVerificationFailure(SpaceOperation.ReadRepo, ex, _logger))
                {
                    throw;
                }
                catch (StarParseException ex) when (SpaceMetrics.Default.RecordVerificationFailure(SpaceOperation.ReadRepo, ex, _logger))
                {
                    throw;
                }

                if (record is null)
                {
                    yield break;
                }

                yield return record;
            }
        }
        finally
        {
            state.SetHash.Clear();
            await DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reads and validates the next archive record, adding it to the running repository digest.
    /// </summary>
    /// <param name="state">The running digest of the records read so far.</param>
    /// <param name="cancellationToken">A token that can cancel reading.</param>
    /// <returns>The next record, or <see langword="null"/> once the archive ends and its digest has matched the commit.</returns>
    /// <remarks><para>Paths must be strictly increasing, so the previous path is kept in <see cref="_previousPath"/>;
    /// the reader can only be enumerated once.</para></remarks>
    private async Task<SpaceRepoRecord?> ReadNextRecordAsync(SpaceRepoCommit state, CancellationToken cancellationToken)
    {
        (byte[] Key, byte[] Value)? pair = await StarArchive.ReadPairAsync(
            stream: _stream,
            maximumKeyLength: MaximumPathLength,
            maximumValueLength: MaximumRecordLength,
            cancellationToken: cancellationToken).ConfigureAwait(false);
        if (pair is null)
        {
            if (!state.Matches(Commit))
            {
                throw new SpaceRepoVerificationException("The STAR records do not match the commit.");
            }

            Volatile.Write(ref _integrityVerified, 1);
            return null;
        }

        (byte[] pathBytes, byte[] valueBytes) = pair.Value;
        if (pathBytes.Length == 0 || valueBytes.Length == 0)
        {
            throw new SpaceRepoVerificationException("A STAR record path or value is empty.");
        }

        if (_previousPath.Length != 0 && pathBytes.AsSpan().SequenceCompareTo(_previousPath) <= 0)
        {
            throw new SpaceRepoVerificationException("The STAR record paths are not in strictly increasing byte order.");
        }

        _previousPath = pathBytes;
        string path;
        try
        {
            path = s_utf8.GetString(pathBytes);
        }
        catch (DecoderFallbackException exception)
        {
            throw new SpaceRepoVerificationException("A STAR record path is not valid UTF-8.", exception);
        }

        (Nsid collection, RecordKey rkey) = SpaceRecordPath.Parse(path);
        JsonElement value;
        try
        {
            value = DagCbor.ToJsonElement(valueBytes);
        }
        catch (InvalidDataException exception)
        {
            throw new SpaceRepoVerificationException("A STAR record contains invalid DAG-CBOR.", exception);
        }

        if (value.ValueKind != JsonValueKind.Object || (valueBytes[0] >> 5) != 5)
        {
            throw new SpaceRepoVerificationException("A STAR record value must be a DAG-CBOR map.");
        }

        Cid cid = Cid.FromDagCbor(valueBytes);
        state.Add(collection, rkey, cid);

        return new SpaceRepoRecord(collection, rkey, cid, value);
    }

    /// <summary>Reads all records and returns them only after the complete archive matches its commit.</summary>
    /// <param name="cancellationToken">A token that can cancel reading.</param>
    /// <returns>The records in canonical path order.</returns>
    /// <exception cref="InvalidOperationException">The records have already been enumerated.</exception>
    /// <exception cref="StarParseException">The archive framing is invalid.</exception>
    /// <exception cref="SpaceRepoVerificationException">A record path, value or repository digest is invalid.</exception>
    /// <remarks><para>The commit must also be authenticated or trusted before the returned records can be trusted.</para></remarks>
    public async Task<IReadOnlyList<SpaceRepoRecord>> ReadAllAsync(CancellationToken cancellationToken = default)
    {
        List<SpaceRepoRecord> records = [];
        await foreach (SpaceRepoRecord record in ReadRecordsAsync(cancellationToken).ConfigureAwait(false))
        {
            records.Add(record);
        }

        return records.AsReadOnly();
    }

    /// <summary>Opens a repository STAR archive without authenticating its commit.</summary>
    /// <param name="stream">The stream containing the archive.</param>
    /// <param name="cancellationToken">A token that can cancel reading.</param>
    /// <returns>A reader that owns the supplied stream.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
    /// <exception cref="StarParseException">The archive framing or common metadata is invalid.</exception>
    /// <exception cref="SpaceRepoVerificationException">The repository metadata or commit is invalid.</exception>
    /// <remarks>
    /// <para>The stream is disposed if opening fails or record enumeration ends. The commit is not authenticated;
    /// a successful final digest comparison alone cannot establish that the archive came from its claimed author.</para>
    /// </remarks>
    public static async Task<SpaceRepoReader> OpenAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        SpaceRepoReader? result = null;
        try
        {
            JsonElement metadata = await StarArchive.ReadMetadataAsync(stream, MaximumMetadataLength, cancellationToken).ConfigureAwait(false);
            if (metadata.GetProperty("$type").GetString() != "atproto-space-repo")
            {
                throw new SpaceRepoVerificationException("The STAR metadata does not match the space repository profile.");
            }

            SpaceCommit commit;
            try
            {
                commit = JsonSerializer.Deserialize(metadata, SpaceSourceGenerationContext.Default.SpaceCommit) ??
                    throw new SpaceRepoVerificationException("The STAR metadata contains no repository commit.");
            }
            catch (JsonException exception)
            {
                throw new SpaceRepoVerificationException("The STAR metadata contains an invalid repository commit.", exception);
            }

            if (commit.Ver != 1 || commit.Repo is null || commit.Space is null || commit.Space.IsRecord ||
                commit.Rev is null || commit.Data is null)
            {
                throw new SpaceRepoVerificationException("The STAR metadata contains an invalid repository commit.");
            }

            result = new SpaceRepoReader(stream, commit);
            return result;
        }
        finally
        {
            if (result is null)
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Opens a repository STAR archive and authenticates its commit with the response MAC.</summary>
    /// <param name="stream">The stream containing the archive.</param>
    /// <param name="headers">The response authentication headers.</param>
    /// <param name="keyShare">The ephemeral public key sent with the MAC request.</param>
    /// <param name="secret">The request-specific HPKE shared secret.</param>
    /// <param name="space">The requested space reference.</param>
    /// <param name="repo">The requested repository DID.</param>
    /// <param name="cancellationToken">A token that can cancel reading.</param>
    /// <returns>A reader that owns the supplied stream and has authenticated its commit.</returns>
    /// <exception cref="ArgumentNullException">A required argument is <see langword="null"/>.</exception>
    /// <exception cref="StarParseException">The archive framing or common metadata is invalid.</exception>
    /// <exception cref="SpaceRepoVerificationException">The repository metadata, version or identity is invalid.</exception>
    /// <exception cref="SpaceMacException">The commit MAC cannot be verified.</exception>
    /// <remarks><para>The caller owns the secret and must protect and erase it. A MAC authenticates this response for the
    /// requester, but does not encrypt the archive or provide transferable proof of authorship.</para></remarks>
    public static async Task<SpaceRepoReader> VerifyAsync(
        Stream stream,
        HttpResponseHeaders headers,
        Did keyShare,
        ReadOnlyMemory<byte> secret,
        SpaceAtUri space,
        Did repo,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stream);
        ArgumentNullException.ThrowIfNull(headers);
        ArgumentNullException.ThrowIfNull(keyShare);
        ArgumentNullException.ThrowIfNull(space);
        ArgumentNullException.ThrowIfNull(repo);
        SpaceRepoReader reader = await OpenAsync(stream, cancellationToken).ConfigureAwait(false);
        bool authenticated = false;
        try
        {
            SpaceCommitVerifier.Verify(
                commit: reader.Commit,
                space: space,
                repo: repo,
                keyShare: keyShare,
                secret: secret.Span,
                headers: headers);
            reader.IsCommitAuthenticated = true;
            authenticated = true;
            return reader;
        }
        finally
        {
            if (!authenticated)
            {
                await reader.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>Releases the owned response stream.</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            await _stream.DisposeAsync().ConfigureAwait(false);
        }
    }
}
