// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

using idunno.AtProto.Jetstream.Archive;

using ZstdSharp;

namespace idunno.AtProto.Jetstream;

public partial class AtProtoJetstream
{
    internal static string ArchiveServerTag(Uri service) =>
        new UriBuilder(service.Scheme, service.IdnHost, service.Port).Uri.GetLeftPart(UriPartial.Authority);

    // The archive metric tag for _uri, which never changes, so it is only built once.
    private string ArchiveTag { get => field ??= ArchiveServerTag(_uri); }

    /// <summary>
    /// Reads a bounded, decoded snapshot of the sealed Jetstream archive.
    /// </summary>
    /// <param name="request">The event and sequence filters.</param>
    /// <param name="checkpoint">An optional previously persisted position, including its original pinned sealed tip.</param>
    /// <param name="onCheckpoint">A synchronous callback invoked after the preceding events have been consumed by the enumerator.</param>
    /// <param name="cancellationToken">A cancellation token for planning, downloads, retries and decoding.</param>
    /// <param name="onArchiveError">An optional callback that chooses whether an invalid matching record or block stops or is skipped.</param>
    /// <returns>An at-least-once stream of typed Jetstream events.</returns>
    /// <exception cref="ArgumentNullException">The request is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The request or checkpoint has invalid bounds or filters.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The archive error callback returns an action that is not valid for the failure.</exception>
    /// <exception cref="InvalidOperationException">No API key is configured or a v1 service is selected.</exception>
    /// <exception cref="InvalidDataException">An archive response or checkpoint is inconsistent.</exception>
    /// <exception cref="HttpRequestException">The archive request fails or is rate limited without retry instructions.</exception>
    /// <remarks><para>Without <paramref name="onArchiveError"/>, or when it returns <see cref="JetstreamArchiveErrorAction.Stop"/>,
    /// an invalid matching record or block stops enumeration. The callback receives the record sequence for record failures,
    /// or <see langword="null"/> for a block failure, and the original decoding
    /// or row-validation exception, which can be an <see cref="InvalidDataException"/>, <see cref="JsonException"/>,
    /// <see cref="ArgumentException"/>, <see cref="NsidFormatException"/>, <see cref="RecordKeyFormatException"/>,
    /// <see cref="OverflowException"/>, <see cref="DecoderFallbackException"/>, or <see cref="ZstdException"/>.
    /// Returning <see cref="JetstreamArchiveErrorAction.SkipRecord"/> omits only the failing record and continues the block.
    /// Returning <see cref="JetstreamArchiveErrorAction.SkipBlock"/> omits the failing record and the rest of its block,
    /// or the entire block when the error occurred during block decoding. Checkpoints advance only after the selected
    /// recovery action has completed and the block has been consumed. When resuming,
    /// persist checkpoints only after applying the preceding events. A changed segment
    /// checksum detected in a new plan restarts that segment; its events can be delivered again. Collection filters do not suppress account,
    /// identity or sync markers. Filter lists are copied when this method is called; later changes to the caller's
    /// lists do not affect the snapshot or its checkpoints.</para>
    /// <para>A segment generation can change between planning and downloading, including during a resumed download.
    /// A download ETag mismatch throws <see cref="InvalidDataException"/> and stops enumeration; it does not automatically
    /// replan and is not passed to <paramref name="onArchiveError"/>. To recover at runtime, start a new enumeration with
    /// the original request, with its sequence bounds and filters unchanged, and latest durably persisted checkpoint;
    /// the same client can be reused. Pass the entire checkpoint unchanged, including its request fingerprint, pinned tip,
    /// plan cursor, segment name and checksum, next block index and byte offset.
    /// A fresh plan detects changed checksums and restarts the affected segment,
    /// so event processing must be idempotent. Use bounded retries with a delay and surface persistent failures.
    /// Other invalid archive data also throws <see cref="InvalidDataException"/> and must not be retried indiscriminately.</para></remarks>
    [SuppressMessage("Design", "CA1068:Method should take CancellationToken as the last parameter",
        Justification = "Appending the optional callback preserves the existing positional cancellationToken argument.")]
    public IAsyncEnumerable<JetstreamEvent> SnapshotAsync(
        SnapshotRequest request,
        SnapshotCheckpoint? checkpoint = null,
        Action<SnapshotCheckpoint>? onCheckpoint = null,
        CancellationToken cancellationToken = default,
        Func<long?, Exception, JetstreamArchiveErrorAction>? onArchiveError = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Options.ProtocolVersion != JetstreamProtocolVersion.V2)
        {
            throw new InvalidOperationException("The archive API requires a Jetstream v2 service.");
        }

        if (!Options.UseSpaces && Options.ApiKey is null)
        {
            throw new InvalidOperationException(
                "Jetstream archive access requires an API key. Configure JetstreamOptions.ApiKey or AtProtoJetstreamBuilder.WithApiKey().");
        }

        SnapshotRequest capturedRequest = request.SnapshotFilters();
        ValidateSnapshotRequest(capturedRequest, checkpoint, _uri, Options.UseSpaces);
        return SnapshotCoreAsync(capturedRequest, checkpoint, onCheckpoint, ArchiveAccess,
            capturedRequest.Fingerprint(_uri, Options.UseSpaces), onArchiveError, cancellationToken);
    }

    private async IAsyncEnumerable<JetstreamEvent> SnapshotCoreAsync(
        SnapshotRequest request,
        SnapshotCheckpoint? checkpoint,
        Action<SnapshotCheckpoint>? onCheckpoint,
        ArchiveAccess key,
        string fingerprint,
        Func<long?, Exception, JetstreamArchiveErrorAction>? onArchiveError,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        long after = checkpoint?.PlanAfterSeq ?? request.AfterSeq ?? 0;
        long? pinned = checkpoint?.SealedTipSeq;
        SnapshotCheckpoint? position = checkpoint;
        bool seeking = checkpoint?.SegmentName is not null;
        HashSet<string>? dids = request.Dids is { Count: > 0 }
            ? request.Dids.Select(did => did.Value).ToHashSet(StringComparer.Ordinal) : null;
        HashSet<string>? collections = request.Collections is { Count: > 0 }
            ? request.Collections.Where(collection => !collection.IsWildcard)
                .Select(collection => collection.ToString()).ToHashSet(StringComparer.Ordinal) : null;
        string[] wildcardPrefixes = request.Collections is { Count: > 0 }
            ? [.. request.Collections.Where(collection => collection.IsWildcard).Select(collection => collection.ToString()[..^1])] : [];
        HashSet<string>? spaceTypes = request.SpaceTypes is { Count: > 0 }
            ? request.SpaceTypes.Select(spaceType => spaceType.ToString()).ToHashSet(StringComparer.Ordinal) : null;

        if (pinned is long sealedTip && after >= sealedTip && !seeking)
        {
            onCheckpoint?.Invoke(position!);
            yield break;
        }

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            AtProtoHttpResult<SnapshotPlan> result;
            while (true)
            {
                result = await AtProtoServer.PlanSnapshotCore(
                    request with { AfterSeq = after, BeforeSeq = pinned ?? request.BeforeSeq },
                    _uri, key, _httpClient, httpClientOptions: null, cancellationToken).ConfigureAwait(false);
                if (result.StatusCode != HttpStatusCode.TooManyRequests)
                {
                    break;
                }

                _metrics.ArchiveRateLimits.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
                TimeSpan? retry = ArchiveDownload.GetRetryAfter(result.HttpResponseHeaders, Options.TimeProvider);
                TimeSpan delay = retry ?? throw new HttpRequestException(
                    "The Jetstream archive planner was rate limited without a Retry-After header.",
                    null, result.StatusCode);

                await Task.Delay(delay > TimeSpan.Zero ? delay : TimeSpan.Zero, Options.TimeProvider,
                    cancellationToken).ConfigureAwait(false);
            }
            ThrowOnArchiveError(result);
            SnapshotPlan plan = result.Result ?? throw new InvalidDataException("The archive planner returned no plan.");
            pinned ??= plan.SealedTipSeq;
            if (plan.SealedTipSeq < 0 || plan.PlannedThroughSeq < 0 ||
                plan.SealedTipSeq != pinned ||
                (request.BeforeSeq is long before && plan.SealedTipSeq > before) ||
                (after >= pinned
                    ? plan.Segments.Count != 0 || plan.PlannedThroughSeq < pinned || plan.PlannedThroughSeq > after
                    : plan.PlannedThroughSeq <= after || plan.PlannedThroughSeq > pinned))
            {
                throw new InvalidDataException("The archive planner returned a non-progressing or unpinned page.");
            }

            _metrics.ArchivePlans.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
            if (position is null)
            {
                position = new SnapshotCheckpoint { SealedTipSeq = pinned.Value, PlanAfterSeq = after, RequestFingerprint = fingerprint };
                onCheckpoint?.Invoke(position);
            }

            bool foundResumeSegment = !seeking;
            foreach (PlannedSegment segment in plan.Segments)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (seeking && segment.Name != checkpoint!.SegmentName)
                {
                    continue;
                }

                foundResumeSegment = true;
                seeking = false;
                if (segment.FormatVersion is not (1 or 2))
                {
                    throw new InvalidDataException($"The archive segment format version {segment.FormatVersion} is not supported.");
                }

                bool sameGeneration = segment.Name == checkpoint?.SegmentName &&
                    string.Equals(segment.Checksum, checkpoint.SegmentChecksum, StringComparison.Ordinal);
                int startBlock = sameGeneration ? checkpoint!.NextBlockIndex : 0;
                long startOffset = sameGeneration ? checkpoint!.NextByteOffset : 0;
                if (segment.Mode == "blocks")
                {
                    if (segment.Blocks is not { Count: > 0 })
                    {
                        throw new InvalidDataException("A blocks plan has no block ranges.");
                    }

                    if (sameGeneration && startBlock > segment.Blocks.Max(range => range.Last) + (long)1)
                    {
                        throw new InvalidDataException("The checkpoint block index exceeds the planned segment.");
                    }

                    foreach (BlockRange range in segment.Blocks)
                    {
                        if (range.First < 0 || range.Last < range.First)
                        {
                            throw new InvalidDataException("An archive block range is invalid.");
                        }

                        for (int block = Math.Max(range.First, startBlock); block <= range.Last; block++)
                        {
                            byte[] frame = await DownloadFrame(segment.Name, block, segment.Checksum, key, cancellationToken).ConfigureAwait(false);
                            if (TryDecodeArchiveBlock(frame, segment.FormatVersion, onArchiveError, out IReadOnlyList<JssRow>? rows))
                            {
                                foreach (JssRow row in rows)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                    if (MatchesSnapshot(row, request, after, plan.PlannedThroughSeq, pinned.Value, dids, collections, wildcardPrefixes, spaceTypes))
                                    {
                                        if (!TryDecodeArchiveRow(row, onArchiveError, out JetstreamEvent? decodedEvent, out bool skipBlock))
                                        {
                                            if (skipBlock)
                                            {
                                                break;
                                            }

                                            continue;
                                        }

                                        InvalidateHandle(decodedEvent);
                                        _metrics.ArchiveEvents.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
                                        yield return decodedEvent;
                                    }
                                    else
                                    {
                                        _metrics.ArchiveFilteredEvents.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
                                    }
                                }
                            }

                            _metrics.ArchiveBlocks.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
                            position = new SnapshotCheckpoint
                            {
                                SealedTipSeq = pinned.Value,
                                PlanAfterSeq = after,
                                RequestFingerprint = fingerprint,
                                SegmentName = segment.Name,
                                SegmentChecksum = segment.Checksum,
                                NextBlockIndex = checked(block + 1)
                            };
                            onCheckpoint?.Invoke(position);
                        }
                    }
                }
                else if (segment.Mode == "segment")
                {
                    long offset = startOffset > 0 ? startOffset : 0;
                    ArchiveDownload download = new(
                        segment.Name, null, segment.Checksum, key, _uri, _httpClient, offset, _metrics,
                        Options.ArchiveReadTimeout, allowCrossOriginRedirect: _serviceProvider is not null,
                        timeProvider: Options.TimeProvider);
                    await using ConfiguredAsyncDisposable disposal = download.ConfigureAwait(false);
                    if (offset == 0)
                    {
                        byte[] header = new byte[256];
                        await download.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
                        int blockCount = ReadSegmentBlockCount(header, segment.FormatVersion);
                        if (sameGeneration && startBlock > blockCount)
                        {
                            throw new InvalidDataException("The checkpoint block index exceeds the segment header.");
                        }

                        for (int block = 0; block < blockCount; block++)
                        {
                            byte[] frame = await ReadSegmentBlock(download, cancellationToken).ConfigureAwait(false);
                            if (TryDecodeArchiveBlock(frame, segment.FormatVersion, onArchiveError, out IReadOnlyList<JssRow>? rows))
                            {
                                foreach (JssRow row in rows)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                    if (MatchesSnapshot(row, request, after, plan.PlannedThroughSeq, pinned.Value, dids, collections, wildcardPrefixes, spaceTypes))
                                    {
                                        if (!TryDecodeArchiveRow(row, onArchiveError, out JetstreamEvent? decodedEvent, out bool skipBlock))
                                        {
                                            if (skipBlock)
                                            {
                                                break;
                                            }

                                            continue;
                                        }

                                        InvalidateHandle(decodedEvent);
                                        _metrics.ArchiveEvents.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
                                        yield return decodedEvent;
                                    }
                                    else
                                    {
                                        _metrics.ArchiveFilteredEvents.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
                                    }
                                }
                            }

                            _metrics.ArchiveBlocks.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
                            position = new SnapshotCheckpoint
                            {
                                SealedTipSeq = pinned.Value,
                                PlanAfterSeq = after,
                                RequestFingerprint = fingerprint,
                                SegmentName = segment.Name,
                                SegmentChecksum = segment.Checksum,
                                NextBlockIndex = block + 1,
                                NextByteOffset = download.Position
                            };
                            onCheckpoint?.Invoke(position);
                        }
                    }
                    else
                    {
                        // Resume by reading the block count from the header in a separate ranged request.
                        int blockCount = await GetSegmentBlockCount(
                            segment.Name, segment.Checksum, segment.FormatVersion, key, cancellationToken).ConfigureAwait(false);
                        if (startBlock > blockCount)
                        {
                            throw new InvalidDataException("The checkpoint block index exceeds the segment header.");
                        }

                        for (int block = startBlock; block < blockCount; block++)
                        {
                            byte[] frame = await ReadSegmentBlock(download, cancellationToken).ConfigureAwait(false);
                            if (TryDecodeArchiveBlock(frame, segment.FormatVersion, onArchiveError, out IReadOnlyList<JssRow>? rows))
                            {
                                foreach (JssRow row in rows)
                                {
                                    cancellationToken.ThrowIfCancellationRequested();
                                    if (MatchesSnapshot(row, request, after, plan.PlannedThroughSeq, pinned.Value, dids, collections, wildcardPrefixes, spaceTypes))
                                    {
                                        if (!TryDecodeArchiveRow(row, onArchiveError, out JetstreamEvent? decodedEvent, out bool skipBlock))
                                        {
                                            if (skipBlock)
                                            {
                                                break;
                                            }

                                            continue;
                                        }

                                        InvalidateHandle(decodedEvent);
                                        _metrics.ArchiveEvents.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
                                        yield return decodedEvent;
                                    }
                                    else
                                    {
                                        _metrics.ArchiveFilteredEvents.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
                                    }
                                }
                            }

                            _metrics.ArchiveBlocks.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
                            position = new SnapshotCheckpoint
                            {
                                SealedTipSeq = pinned.Value,
                                PlanAfterSeq = after,
                                RequestFingerprint = fingerprint,
                                SegmentName = segment.Name,
                                SegmentChecksum = segment.Checksum,
                                NextBlockIndex = block + 1,
                                NextByteOffset = download.Position
                            };
                            onCheckpoint?.Invoke(position);
                        }
                    }
                }
                else
                {
                    throw new InvalidDataException($"Unknown archive download mode '{segment.Mode}'.");
                }

                _metrics.ArchiveSegments.Add(1, new KeyValuePair<string, object?>("server", ArchiveTag));
                checkpoint = null;
            }

            if (!foundResumeSegment)
            {
                throw new InvalidDataException("The checkpoint segment is missing from its plan page.");
            }

            if (plan.PlannedThroughSeq >= pinned)
            {
                break;
            }

            after = plan.PlannedThroughSeq;
            position = new SnapshotCheckpoint { SealedTipSeq = pinned.Value, PlanAfterSeq = after, RequestFingerprint = fingerprint };
            onCheckpoint?.Invoke(position);
        }
    }

    private static bool TryDecodeArchiveBlock(
        byte[] frame,
        int formatVersion,
        Func<long?, Exception, JetstreamArchiveErrorAction>? onArchiveError,
        [NotNullWhen(true)] out IReadOnlyList<JssRow>? rows)
    {
        try
        {
            rows = JssBlockReader.Decode(frame, formatVersion);
            return true;
        }
        catch (Exception exception) when (onArchiveError is not null &&
            exception is InvalidDataException or DecoderFallbackException or ZstdException)
        {
            switch (onArchiveError(null, exception))
            {
                case JetstreamArchiveErrorAction.Stop:
                    throw;
                case JetstreamArchiveErrorAction.SkipBlock:
                    rows = null;
                    return false;
                default:
                    throw new ArgumentOutOfRangeException(nameof(onArchiveError),
                        "The archive error callback returned an action that is not valid for a block error.");
            }
        }
    }

    private static bool TryDecodeArchiveRow(
        JssRow row,
        Func<long?, Exception, JetstreamArchiveErrorAction>? onArchiveError,
        [NotNullWhen(true)] out JetstreamEvent? decodedEvent,
        out bool skipBlock)
    {
        skipBlock = false;
        try
        {
            decodedEvent = row.ToEvent();
            return true;
        }
        catch (Exception exception) when (onArchiveError is not null &&
            exception is InvalidDataException or JsonException or ArgumentException or
                NsidFormatException or RecordKeyFormatException or OverflowException)
        {
            switch (onArchiveError(row.Seq, exception))
            {
                case JetstreamArchiveErrorAction.Stop:
                    throw;
                case JetstreamArchiveErrorAction.SkipRecord:
                    decodedEvent = null;
                    return false;
                case JetstreamArchiveErrorAction.SkipBlock:
                    decodedEvent = null;
                    skipBlock = true;
                    return false;
                default:
                    throw new ArgumentOutOfRangeException(nameof(onArchiveError),
                        "The archive error callback returned an action that is not valid for a record error.");
            }
        }
    }

    private static async Task<byte[]> ReadSegmentBlock(
        ArchiveDownload download, CancellationToken cancellationToken)
    {
        byte[] lengthBytes = new byte[8];
        await download.ReadExactlyAsync(lengthBytes, cancellationToken).ConfigureAwait(false);
        ulong length = BinaryPrimitives.ReadUInt64LittleEndian(lengthBytes);
        if (length is 0 or > JssBlockReader.MaximumFrameSize)
        {
            throw new InvalidDataException("The archive block length is invalid.");
        }

        byte[] frame = new byte[checked((int)length)];
        await download.ReadExactlyAsync(frame, cancellationToken).ConfigureAwait(false);
        return frame;
    }

    private async Task<byte[]> DownloadFrame(
        string name, int index, string checksum, ArchiveAccess key, CancellationToken cancellationToken)
    {
        ArchiveDownload download = new(name, index, checksum, key, _uri, _httpClient, 0, _metrics,
            Options.ArchiveReadTimeout, allowCrossOriginRedirect: _serviceProvider is not null,
            timeProvider: Options.TimeProvider);
        await using ConfiguredAsyncDisposable disposal = download.ConfigureAwait(false);
        return await download.ReadFrameAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> GetSegmentBlockCount(
        string name, string checksum, int formatVersion, ArchiveAccess key, CancellationToken cancellationToken)
    {
        ArchiveDownload download = new(name, null, checksum, key, _uri, _httpClient, 0, _metrics,
            Options.ArchiveReadTimeout, allowCrossOriginRedirect: _serviceProvider is not null,
            timeProvider: Options.TimeProvider);
        await using ConfiguredAsyncDisposable disposal = download.ConfigureAwait(false);
        byte[] header = new byte[256];
        await download.ReadExactlyAsync(header, cancellationToken).ConfigureAwait(false);
        return ReadSegmentBlockCount(header, formatVersion);
    }

    private static int ReadSegmentBlockCount(ReadOnlySpan<byte> header, int formatVersion)
    {
        // The header layout is the same in both format versions; a header version of zero means version 1.
        ushort headerVersion = BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(12, 2));
        if (!header[..4].SequenceEqual("jss0"u8) || (headerVersion == 0 ? 1 : headerVersion) != formatVersion)
        {
            throw new InvalidDataException("The archive segment header is invalid.");
        }

        uint blockCount = BinaryPrimitives.ReadUInt32LittleEndian(header.Slice(14, 4));
        if (blockCount is 0 or > int.MaxValue)
        {
            throw new InvalidDataException("The archive segment block count is invalid.");
        }

        return (int)blockCount;
    }

    private static bool MatchesSnapshot(JssRow row, SnapshotRequest request, long after, long through, long tip,
        HashSet<string>? dids, HashSet<string>? collections, string[] wildcardPrefixes, HashSet<string>? spaceTypes)
    {
        // A space deletion has no author, so a DID filter cannot exclude it.
        if (row.Seq <= after || row.Seq > through || row.Seq > tip ||
            (request.BeforeSeq is long before && row.Seq > before) ||
            (dids is not null && (row.EventKind != JetStreamEventKind.Scope || row.Did.Length != 0) && !dids.Contains(row.Did)) ||
            (request.Kinds is { Count: > 0 } && !request.Kinds.Contains(row.EventKind)) ||
            !MatchesSpaceTypes(row, spaceTypes))
        {
            return false;
        }

        return row.EventKind != JetStreamEventKind.Commit ||
            request.Collections is not { Count: > 0 } ||
            (collections is not null && collections.Contains(row.Collection) ||
             wildcardPrefixes.Any(prefix => row.Collection.StartsWith(prefix, StringComparison.Ordinal)));
    }

    /// <summary>
    /// Checks a row matches a space type filter, as a Spaces sidecar's own filter would.
    /// </summary>
    /// <param name="row">The archive row.</param>
    /// <param name="spaceTypes">The space types to match, or <see langword="null"/> to match every row.</param>
    /// <returns><see langword="true"/> when the row matches.</returns>
    /// <remarks><para>Account and identity rows which are not scoped to a space always match, and a malformed space never does.</para></remarks>
    private static bool MatchesSpaceTypes(JssRow row, HashSet<string>? spaceTypes)
    {
        if (spaceTypes is null)
        {
            return true;
        }

        if (row.Space.Length == 0)
        {
            return row.EventKind is JetStreamEventKind.Account or JetStreamEventKind.Identity;
        }

        return SpaceAtUri.TryParse(row.Space, out SpaceAtUri? space) && !space.IsRecord &&
            spaceTypes.Contains(space.SpaceType.ToString());
    }

    private static void ValidateSnapshotRequest(SnapshotRequest request, SnapshotCheckpoint? checkpoint, Uri service, bool spaces)
    {
        if (request.SpaceTypes is { Count: > 0 } && !spaces)
        {
            throw new ArgumentException("A snapshot request can only filter on space types in Spaces mode.", nameof(request));
        }

        if (request.SpaceTypes is not null)
        {
            ValidateSpaceTypes(request.SpaceTypes, nameof(request));
        }

        if (!spaces && request.Kinds is not null && request.Kinds.Contains(JetStreamEventKind.Scope))
        {
            throw new ArgumentException("A snapshot request can only include scope events in Spaces mode.", nameof(request));
        }

        if (request.AfterSeq < 0 || request.BeforeSeq < 0 ||
            (request.AfterSeq is long after && request.BeforeSeq is long before && after > before) ||
            request.Dids?.Count > MaximumV2Dids ||
            request.Collections?.Count > MaximumV2Collections || request.Kinds?.Count > 5 ||
            (request.Collections is { Count: > 0 } && request.Kinds is { Count: > 0 } &&
             !request.Kinds.Contains(JetStreamEventKind.Commit)) ||
            (request.Kinds?.Any(kind => kind is JetStreamEventKind.Unknown || !Enum.IsDefined(kind)) ?? false))
        {
            throw new ArgumentException("The snapshot request has invalid bounds or filters.", nameof(request));
        }

        if (checkpoint is not null && (checkpoint.RequestFingerprint != request.Fingerprint(service, spaces) ||
            checkpoint.ReplayAfterSeq is not null || checkpoint.PlanAfterSeq < (request.AfterSeq ?? 0) ||
            checkpoint.SealedTipSeq < 0 || checkpoint.PlanAfterSeq < 0 ||
            (checkpoint.PlanAfterSeq > checkpoint.SealedTipSeq &&
             (checkpoint.PlanAfterSeq != (request.AfterSeq ?? 0) ||
              checkpoint.SegmentName is not null || checkpoint.NextBlockIndex != 0 || checkpoint.NextByteOffset != 0)) ||
            checkpoint.NextByteOffset < 0 ||
            checkpoint.NextBlockIndex < 0 || checkpoint.LiveAfterSeq is not null || (request.BeforeSeq is not null &&
            request.BeforeSeq < checkpoint.SealedTipSeq)))
        {
            throw new ArgumentException("The snapshot checkpoint has invalid bounds.", nameof(checkpoint));
        }
    }

    private static void ThrowOnArchiveError<T>(AtProtoHttpResult<T> result)
    {
        if (result.Succeeded)
        {
            return;
        }

        if (result.StatusCode == HttpStatusCode.Unauthorized)
        {
            throw new InvalidOperationException("The configured Jetstream archive API key was rejected.");
        }

        if (result.StatusCode == HttpStatusCode.NotFound)
        {
            throw new InvalidOperationException("The configured Jetstream host does not serve the v2 archive API.");
        }

        throw new HttpRequestException(
            $"Jetstream archive request failed: {(int)result.StatusCode} {result.AtErrorDetail?.Error} {result.AtErrorDetail?.Message}",
            null, result.StatusCode);
    }
}
