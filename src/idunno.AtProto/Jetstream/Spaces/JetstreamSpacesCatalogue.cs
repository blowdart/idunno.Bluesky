// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

using Microsoft.IdentityModel.Tokens;

namespace idunno.AtProto.Jetstream.Spaces;

/// <summary>
/// Serves an application's catalogue of spaces to the sidecar a page at a time.
/// </summary>
/// <remarks>
/// <para>The backend returns the whole catalogue. It is sorted ordinally and deduplicated, then identified by a revision
/// derived from its contents, so the revision only changes when membership does. A catalogue is held for
/// <see cref="s_cacheDuration"/>, so every page of a listing comes from the same catalogue; a cursor from another revision
/// is refused, and the sidecar restarts its listing. A catalogue which fails to load, or is invalid, is never held.</para>
/// </remarks>
/// <param name="backend">The application backend.</param>
/// <param name="timeProvider">The clock which decides when a held catalogue expires.</param>
internal sealed class JetstreamSpacesCatalogue(IJetstreamSpacesAppBackend backend, TimeProvider timeProvider) : IDisposable
{
    /// <summary>How long a catalogue is held.</summary>
    internal static readonly TimeSpan s_cacheDuration = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private Snapshot? _snapshot;

    /// <summary>
    /// A catalogue, sorted and without duplicates, and its revision.
    /// </summary>
    /// <param name="Revision">The revision, derived from the contents.</param>
    /// <param name="Spaces">The spaces, as their wire strings.</param>
    /// <param name="LoadedAt">When the catalogue was loaded.</param>
    internal sealed record Snapshot(string Revision, IReadOnlyList<string> Spaces, DateTimeOffset LoadedAt);

    /// <summary>
    /// The outcome of asking for a page.
    /// </summary>
    internal enum PageStatus
    {
        /// <summary>The page was found.</summary>
        Ok,

        /// <summary>The cursor is invalid, or is from another revision.</summary>
        InvalidCursor,

        /// <summary>The backend's catalogue is missing an entry, or has a record or a space without a DID authority.</summary>
        InvalidCatalogue
    }

    /// <summary>
    /// A page of the catalogue.
    /// </summary>
    /// <param name="Spaces">The spaces on the page.</param>
    /// <param name="Revision">The catalogue's revision.</param>
    /// <param name="Cursor">The cursor for the next page, or <see langword="null"/> on the last page.</param>
    internal sealed record Page(IReadOnlyList<string> Spaces, string Revision, string? Cursor);

    /// <summary>
    /// Gets a page of the catalogue.
    /// </summary>
    /// <param name="limit">The most spaces to return.</param>
    /// <param name="cursor">The cursor from the previous page, or <see langword="null"/> for the first page.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The outcome, and the page if it was found.</returns>
    /// <remarks>
    /// <para>Exceptions thrown by the backend are not caught.</para>
    /// </remarks>
    internal async Task<(PageStatus Status, Page? Page)> GetPageAsync(int limit, string? cursor, CancellationToken cancellationToken)
    {
        (string Revision, int Offset)? position = null;
        if (cursor is not null)
        {
            position = DecodeCursor(cursor);
            if (position is null)
            {
                return (PageStatus.InvalidCursor, null);
            }
        }

        Snapshot? snapshot = await GetSnapshotAsync(cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            return (PageStatus.InvalidCatalogue, null);
        }

        int offset = 0;
        if (position is not null)
        {
            if (!string.Equals(position.Value.Revision, snapshot.Revision, StringComparison.Ordinal) ||
                position.Value.Offset >= snapshot.Spaces.Count)
            {
                return (PageStatus.InvalidCursor, null);
            }

            offset = position.Value.Offset;
        }

        int count = Math.Min(limit, snapshot.Spaces.Count - offset);
        int next = offset + count;
        return (PageStatus.Ok, new Page(
            [.. snapshot.Spaces.Skip(offset).Take(count)],
            snapshot.Revision,
            next < snapshot.Spaces.Count ? EncodeCursor(snapshot.Revision, next) : null));
    }

    /// <inheritdoc/>
    public void Dispose() => _refreshLock.Dispose();

    /// <summary>
    /// Gets the held catalogue, loading it from the backend if there is none or it has expired.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The catalogue, or <see langword="null"/> if the backend's catalogue is invalid.</returns>
    private async Task<Snapshot?> GetSnapshotAsync(CancellationToken cancellationToken)
    {
        if (TryGetFresh(out Snapshot? held))
        {
            return held;
        }

        await _refreshLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Another request may have loaded the catalogue whilst this one waited.
            if (TryGetFresh(out held))
            {
                return held;
            }

            IReadOnlyCollection<SpaceAtUri>? spaces = await backend.ListManagedSpaces(cancellationToken).ConfigureAwait(false);
            if (spaces is null)
            {
                return null;
            }

            Snapshot? loaded = CreateSnapshot(spaces, timeProvider.GetUtcNow());
            if (loaded is not null)
            {
                Volatile.Write(ref _snapshot, loaded);
            }

            return loaded;
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    /// <summary>
    /// Gets the held catalogue if it has not expired.
    /// </summary>
    /// <param name="snapshot">The catalogue.</param>
    /// <returns><see langword="true"/> if a catalogue is held and has not expired.</returns>
    private bool TryGetFresh([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Snapshot? snapshot)
    {
        snapshot = Volatile.Read(ref _snapshot);
        return snapshot is not null && timeProvider.GetUtcNow() - snapshot.LoadedAt < s_cacheDuration;
    }

    /// <summary>
    /// Sorts, deduplicates and validates a catalogue, and derives its revision.
    /// </summary>
    /// <param name="spaces">The catalogue from the backend.</param>
    /// <param name="loadedAt">When it was loaded.</param>
    /// <returns>The catalogue, or <see langword="null"/> if an entry is missing, a record, or has an authority which is not a DID.</returns>
    internal static Snapshot? CreateSnapshot(IReadOnlyCollection<SpaceAtUri> spaces, DateTimeOffset loadedAt)
    {
        SortedSet<string> sorted = [with(StringComparer.Ordinal)];
        foreach (SpaceAtUri? space in spaces)
        {
            if (!JetstreamSpacesProtocol.IsManageableSpace(space))
            {
                return null;
            }

            sorted.Add(space.ToString());
        }

        string[] ordered = [.. sorted];
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', ordered)));
        return new Snapshot(Base64UrlEncoder.Encode(hash), ordered, loadedAt);
    }

    /// <summary>
    /// Encodes a position in a catalogue as an opaque cursor.
    /// </summary>
    /// <param name="revision">The catalogue's revision.</param>
    /// <param name="offset">The index of the next space.</param>
    /// <returns>The cursor.</returns>
    internal static string EncodeCursor(string revision, int offset) =>
        Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes($"{revision}:{offset.ToString(CultureInfo.InvariantCulture)}"));

    /// <summary>
    /// Decodes a cursor made by <see cref="EncodeCursor(string, int)"/>.
    /// </summary>
    /// <param name="cursor">The cursor.</param>
    /// <returns>The revision and offset, or <see langword="null"/> if the cursor was not made by this client.</returns>
    internal static (string Revision, int Offset)? DecodeCursor(string cursor)
    {
        byte[] decoded;
        try
        {
            decoded = Base64UrlEncoder.DecodeBytes(cursor);
        }
        catch (Exception exception) when (exception is FormatException or ArgumentException)
        {
            return null;
        }

        string value;
        try
        {
            value = new UTF8Encoding(false, true).GetString(decoded);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }

        int separator = value.LastIndexOf(':');
        if (separator <= 0 ||
            !int.TryParse(value.AsSpan(separator + 1), NumberStyles.None, CultureInfo.InvariantCulture, out int offset) ||
            offset <= 0 ||
            !string.Equals(EncodeCursor(value[..separator], offset), cursor, StringComparison.Ordinal))
        {
            return null;
        }

        return (value[..separator], offset);
    }
}

