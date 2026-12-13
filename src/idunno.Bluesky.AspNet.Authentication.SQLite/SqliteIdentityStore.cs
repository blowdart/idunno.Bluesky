// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Security.Claims;
using System.Security.Cryptography;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication.Events;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace idunno.Bluesky.AspNet.Authentication.SQLite;

/// <summary>
/// Implements an <see cref="IIdentityStore"/> using SQLite.
/// </summary>
public class SqliteIdentityStore : IIdentityStore
{
    private const string IdentitiesTable = "idunno_bluesky_sign_in_records";
    private const string RefreshLocksTable = "idunno_bluesky_record_refresh_locks";
    private const string LegacyIdentitiesTable = "idunno_bluesky_identities";
    private const string LegacyRefreshLocksTable = "idunno_bluesky_refresh_locks";

    private static readonly TimeSpan s_defaultEntryTimeToLive = TimeSpan.FromDays(7);
    private static readonly TimeSpan s_defaultRefreshLockLength = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan s_defaultExpiredEntrySweepInterval = TimeSpan.FromMinutes(5);

    private readonly string _connectionString;
    private readonly TimeSpan _entryTimeToLive;
    private readonly TimeSpan _refreshLockLength;
    private readonly ExpiredEntrySweepThrottle _sweepThrottle;
    private readonly BlueskyAuthenticationMetrics _metrics;
    private readonly ILogger _logger;
    private readonly StoreSchemaInitializer _schema = SqliteSchema.Create();
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Creates a new instance of <see cref="SqliteIdentityStore"/>.
    /// </summary>
    /// <param name="connectionString">The connection string for the SQLite database.</param>
    /// <param name="entryTimeToLive">The sliding time to live for stored identities.</param>
    /// <param name="refreshLockLength">The time to live for refresh locks.</param>
    /// <param name="meterFactory">An optional meter factory used to record identity store metrics.</param>
    /// <param name="loggerFactory">An optional logger factory used to report refresh lock contention.</param>
    /// <param name="expiredEntrySweepInterval">
    /// How often expired identities and abandoned refresh locks are deleted, or <see cref="TimeSpan.Zero"/> to never
    /// delete them. Defaults to five minutes.
    /// </param>
    /// <exception cref="ArgumentException">Thrown when <paramref name="connectionString"/> is empty or invalid.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="entryTimeToLive"/> or <paramref name="refreshLockLength"/> is not positive, or when
    /// <paramref name="expiredEntrySweepInterval"/> is negative.
    /// </exception>
    /// <remarks>
    /// <para>
    ///   An expired identity or refresh lock is already unreadable, as every read filters on expiry, so sweeping only
    ///   reclaims the storage it occupies and changes no behaviour. Disable it when an operator reclaims the rows themselves.
    /// </para>
    /// </remarks>
    public SqliteIdentityStore(
        string connectionString,
        TimeSpan? entryTimeToLive = null,
        TimeSpan? refreshLockLength = null,
        IMeterFactory? meterFactory = null,
        ILoggerFactory? loggerFactory = null,
        TimeSpan? expiredEntrySweepInterval = null)
        : this(connectionString, TimeProvider.System, entryTimeToLive, refreshLockLength, meterFactory, loggerFactory, expiredEntrySweepInterval)
    {
    }

    /// <summary>
    /// Creates a new instance of <see cref="SqliteIdentityStore"/> using the specified time provider.
    /// </summary>
    /// <param name="connectionString">The connection string for the SQLite database.</param>
    /// <param name="timeProvider">The provider used to determine the current time and schedule entry sweeps.</param>
    /// <param name="entryTimeToLive">The sliding time to live for stored identities.</param>
    /// <param name="refreshLockLength">The time to live for refresh locks.</param>
    /// <param name="meterFactory">An optional meter factory used to record identity store metrics.</param>
    /// <param name="loggerFactory">An optional logger factory used to report refresh lock contention.</param>
    /// <param name="expiredEntrySweepInterval">
    /// How often expired identities and abandoned refresh locks are deleted, or <see cref="TimeSpan.Zero"/> to never
    /// delete them. Defaults to five minutes.
    /// </param>
    /// <returns>A new store using <paramref name="timeProvider"/>.</returns>
    /// <exception cref="ArgumentException"><paramref name="connectionString"/> is empty or invalid.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="timeProvider"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <paramref name="entryTimeToLive"/> or <paramref name="refreshLockLength"/> is not positive, or
    /// <paramref name="expiredEntrySweepInterval"/> is negative.
    /// </exception>
    /// <remarks>
    /// <para>
    ///   An expired identity or refresh lock is already unreadable, as every read filters on expiry, so sweeping only
    ///   reclaims the storage it occupies and changes no behaviour. Disable it when an operator reclaims the rows themselves.
    /// </para>
    /// </remarks>
    public static SqliteIdentityStore CreateWithTimeProvider(
        string connectionString,
        TimeProvider timeProvider,
        TimeSpan? entryTimeToLive = null,
        TimeSpan? refreshLockLength = null,
        IMeterFactory? meterFactory = null,
        ILoggerFactory? loggerFactory = null,
        TimeSpan? expiredEntrySweepInterval = null) =>
        new(connectionString, timeProvider, entryTimeToLive, refreshLockLength, meterFactory, loggerFactory, expiredEntrySweepInterval);

    internal SqliteIdentityStore(
        string connectionString,
        TimeProvider timeProvider,
        TimeSpan? entryTimeToLive,
        TimeSpan? refreshLockLength,
        IMeterFactory? meterFactory,
        ILoggerFactory? loggerFactory,
        TimeSpan? expiredEntrySweepInterval)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        ArgumentNullException.ThrowIfNull(timeProvider);

        _connectionString = new SqliteConnectionStringBuilder(connectionString).ConnectionString;
        _timeProvider = timeProvider;
        _entryTimeToLive = ValidateTimeToLive(entryTimeToLive ?? s_defaultEntryTimeToLive, nameof(entryTimeToLive));
        _refreshLockLength = ValidateTimeToLive(refreshLockLength ?? s_defaultRefreshLockLength, nameof(refreshLockLength));
        _sweepThrottle = new ExpiredEntrySweepThrottle(
            expiredEntrySweepInterval ?? s_defaultExpiredEntrySweepInterval,
            nameof(expiredEntrySweepInterval),
            _timeProvider);
        _metrics = new BlueskyAuthenticationMetrics(meterFactory);
        _logger = loggerFactory?.CreateLogger<SqliteIdentityStore>() ?? NullLogger<SqliteIdentityStore>.Instance;
    }

    /// <summary>
    /// Gets or sets the events raised as identities are stored and retrieved.
    /// </summary>
    public IdentityStoreEvents Events { get; set; } = new IdentityStoreEvents();

    /// <summary>
    /// Adds an identity to the store.
    /// </summary>
    /// <param name="claimsIdentity">The identity to add.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The key assigned to the new sign-in record.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="claimsIdentity"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="claimsIdentity"/> has no valid DID claim.</exception>
    public async Task<Guid> Add(ClaimsIdentity claimsIdentity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(claimsIdentity);

        long startTimestamp = Stopwatch.GetTimestamp();
        Guid recordKey = Guid.NewGuid();
        ClaimsIdentity recordIdentity = IdentityStoreClaims.ForNewRecord(claimsIdentity, recordKey);
        await StoreIdentity(recordKey, recordIdentity, 0, nameof(claimsIdentity), cancellationToken).ConfigureAwait(false);
        _metrics.RecordIdentityStoreOperation(BlueskyAuthenticationMetrics.IdentityStoreOperationAdd, startTimestamp);
        return recordKey;
    }

    /// <summary>
    /// Gets the identity stored for <paramref name="recordKey"/>.
    /// </summary>
    /// <param name="recordKey">The key of the sign-in record to retrieve.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>The stored identity, or <see langword="null"/> when no unexpired readable identity exists.</returns>
    public async Task<ClaimsIdentity?> GetIdentity(Guid recordKey, CancellationToken cancellationToken = default)
    {
        long startTimestamp = Stopwatch.GetTimestamp();
        try
        {
            return await GetIdentityCore(recordKey, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _metrics.RecordIdentityStoreOperation(BlueskyAuthenticationMetrics.IdentityStoreOperationGet, startTimestamp);
        }
    }

    /// <summary>
    /// Removes the identity stored for <paramref name="recordKey"/>.
    /// </summary>
    /// <param name="recordKey">The key of the sign-in record to remove.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    public async Task Remove(Guid recordKey, CancellationToken cancellationToken = default)
    {
        long startTimestamp = Stopwatch.GetTimestamp();

        using SqliteConnection connection = await OpenConnection(cancellationToken).ConfigureAwait(false);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM "idunno_bluesky_sign_in_records"
            WHERE "RecordKey" = @recordKey;
            """;
        command.Parameters.Add("@recordKey", SqliteType.Text).Value = recordKey.ToString("N");
        using SqliteCommand lockCommand = connection.CreateCommand();
        lockCommand.CommandText = """
            DELETE FROM "idunno_bluesky_record_refresh_locks"
            WHERE "RecordKey" = @recordKey;
            """;
        lockCommand.Parameters.Add("@recordKey", SqliteType.Text).Value = recordKey.ToString("N");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        _metrics.RecordIdentityStoreOperation(BlueskyAuthenticationMetrics.IdentityStoreOperationRemove, startTimestamp);
    }

    /// <summary>
    /// Replaces a stored identity only if its revision still matches.
    /// </summary>
    /// <param name="recordKey">The key of the sign-in record to update.</param>
    /// <param name="expectedRevision">The revision the stored record must have.</param>
    /// <param name="identity">The replacement identity.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="true"/> if the record was updated; otherwise, <see langword="false"/>.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="identity"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The identity belongs to a different sign-in record.</exception>
    public async Task<bool> TryUpdate(Guid recordKey, long expectedRevision, ClaimsIdentity identity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(identity);

        long startTimestamp = Stopwatch.GetTimestamp();
        if (IdentityStoreClaims.GetRecordKey(identity) != recordKey)
        {
            throw new ArgumentException("The identity belongs to a different sign-in record.", nameof(identity));
        }

        long newRevision = checked(expectedRevision + 1);
        ClaimsIdentity revisedIdentity = IdentityStoreClaims.WithRevision(identity, newRevision);
        byte[] serializedIdentity = await SerializeIdentity(revisedIdentity, cancellationToken).ConfigureAwait(false);
        using SqliteConnection connection = await OpenConnection(cancellationToken).ConfigureAwait(false);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            UPDATE "idunno_bluesky_sign_in_records"
            SET "Identity" = @identity,
                "Revision" = @newRevision,
                "ExpiresAtUtcTicks" = @expiresAtUtcTicks
            WHERE "RecordKey" = @recordKey
                AND "Revision" = @expectedRevision
                AND "ExpiresAtUtcTicks" > @now;
            """;
        command.Parameters.Add("@identity", SqliteType.Blob).Value = serializedIdentity;
        command.Parameters.Add("@newRevision", SqliteType.Integer).Value = newRevision;
        command.Parameters.Add("@expiresAtUtcTicks", SqliteType.Integer).Value = _timeProvider.GetUtcNow().UtcDateTime.Add(_entryTimeToLive).Ticks;
        command.Parameters.Add("@recordKey", SqliteType.Text).Value = recordKey.ToString("N");
        command.Parameters.Add("@expectedRevision", SqliteType.Integer).Value = expectedRevision;
        command.Parameters.Add("@now", SqliteType.Integer).Value = _timeProvider.GetUtcNow().UtcDateTime.Ticks;
        bool updated = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false) == 1;

        _metrics.RecordIdentityStoreOperation(BlueskyAuthenticationMetrics.IdentityStoreOperationUpdate, startTimestamp);
        return updated;
    }

    /// <summary>
    /// Attempts to atomically acquire the refresh lock for <paramref name="recordKey"/>.
    /// </summary>
    /// <param name="recordKey">The key of the sign-in record whose credentials will be refreshed.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>An ownership token when the lock was acquired; otherwise, <see langword="null"/>.</returns>
    public async Task<string?> StartRefresh(Guid recordKey, CancellationToken cancellationToken = default)
    {
        ClaimsIdentity? identity = await GetIdentityCore(recordKey, cancellationToken).ConfigureAwait(false);
        string? didValue = identity?.FindFirst(AtProtoClaims.Did)?.Value;
        if (identity is null || didValue is null || !Did.TryParse(didValue, out Did? did))
        {
            return null;
        }

        string refreshLockToken = Guid.NewGuid().ToString("N");
        long now = _timeProvider.GetUtcNow().UtcDateTime.Ticks;

        using SqliteConnection connection = await OpenConnection(cancellationToken).ConfigureAwait(false);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "idunno_bluesky_record_refresh_locks" ("RecordKey", "LockToken", "ExpiresAtUtcTicks")
            SELECT @recordKey, @lockToken, @expiresAtUtcTicks
            WHERE EXISTS (
                SELECT 1
                FROM "idunno_bluesky_sign_in_records"
                WHERE "RecordKey" = @recordKey
                    AND "ExpiresAtUtcTicks" > @now
            )
            ON CONFLICT("RecordKey") DO UPDATE SET
                "LockToken" = excluded."LockToken",
                "ExpiresAtUtcTicks" = excluded."ExpiresAtUtcTicks"
            WHERE "idunno_bluesky_record_refresh_locks"."ExpiresAtUtcTicks" <= @now;
            """;
        command.Parameters.Add("@recordKey", SqliteType.Text).Value = recordKey.ToString("N");
        command.Parameters.Add("@lockToken", SqliteType.Text).Value = refreshLockToken;
        command.Parameters.Add("@expiresAtUtcTicks", SqliteType.Integer).Value = _timeProvider.GetUtcNow().UtcDateTime.Add(_refreshLockLength).Ticks;
        command.Parameters.Add("@now", SqliteType.Integer).Value = now;

        int rowsAffected = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        if (rowsAffected != 1)
        {
            _logger.StartRefreshDenied(did);
            return null;
        }

        _logger.StartRefreshEntered(did);

        return refreshLockToken;
    }

    /// <summary>
    /// Releases a refresh lock when the supplied ownership token matches it.
    /// </summary>
    /// <param name="recordKey">The key of the sign-in record whose refresh lock should be released.</param>
    /// <param name="refreshLockToken">The ownership token returned by <see cref="StartRefresh(Guid, CancellationToken)"/>.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="true"/> when the caller still owned the lock and it was released; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// <para>
    ///   The token comparison is part of the <c>DELETE</c> rather than a separate read, so the check and the release cannot be
    ///   interleaved with another caller acquiring the lock. <c>LockToken</c> is declared <c>COLLATE BINARY</c>, so the comparison
    ///   is byte exact.
    /// </para>
    /// </remarks>
    public async Task<bool> EndRefresh(Guid recordKey, string? refreshLockToken, CancellationToken cancellationToken = default)
    {
        ClaimsIdentity? identity = await GetIdentityCore(recordKey, cancellationToken).ConfigureAwait(false);
        string? didValue = identity?.FindFirst(AtProtoClaims.Did)?.Value;
        if (identity is null || didValue is null || !Did.TryParse(didValue, out Did? did))
        {
            return false;
        }

        if (string.IsNullOrEmpty(refreshLockToken))
        {
            _logger.EndRefreshLockNotOwned(did);
            return false;
        }

        using SqliteConnection connection = await OpenConnection(cancellationToken).ConfigureAwait(false);

        using SqliteCommand deleteCommand = connection.CreateCommand();
        deleteCommand.CommandText = """
            DELETE FROM "idunno_bluesky_record_refresh_locks"
            WHERE "RecordKey" = @recordKey
                AND "LockToken" = @refreshLockToken;
            """;
        deleteCommand.Parameters.Add("@recordKey", SqliteType.Text).Value = recordKey.ToString("N");
        deleteCommand.Parameters.Add("@refreshLockToken", SqliteType.Text).Value = refreshLockToken;

        int rowsAffected = await deleteCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        if (rowsAffected == 0)
        {
            // The lock expired, and may since have been acquired by another caller, so it is not ours to release.
            _logger.EndRefreshLockNotOwned(did);
            return false;
        }

        _logger.EndRefreshFinished(did);

        return true;
    }

    /// <summary>
    /// Determines whether <paramref name="recordKey"/> has an unexpired refresh lock.
    /// </summary>
    /// <param name="recordKey">The key of the sign-in record to check.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="true"/> when a refresh is in progress; otherwise, <see langword="false"/>.</returns>
    public async Task<bool> IsRefreshing(Guid recordKey, CancellationToken cancellationToken = default)
    {
        using SqliteConnection connection = await OpenConnection(cancellationToken).ConfigureAwait(false);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            SELECT EXISTS(
                SELECT 1
                FROM "idunno_bluesky_record_refresh_locks"
                WHERE "RecordKey" = @recordKey
                    AND "ExpiresAtUtcTicks" > @now
            );
            """;
        command.Parameters.Add("@recordKey", SqliteType.Text).Value = recordKey.ToString("N");
        command.Parameters.Add("@now", SqliteType.Integer).Value = _timeProvider.GetUtcNow().UtcDateTime.Ticks;

        object? result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToBoolean(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static TimeSpan ValidateTimeToLive(TimeSpan value, string paramName)
    {
        if (value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(paramName, value, "The time to live must be positive.");
        }

        return value;
    }

    private async Task StoreIdentity(Guid recordKey, ClaimsIdentity claimsIdentity, long revision, string paramName, CancellationToken cancellationToken)
    {
        if (IdentityStoreClaims.GetRecordKey(claimsIdentity) != recordKey ||
            IdentityStoreClaims.GetRevision(claimsIdentity) != revision)
        {
            throw new ArgumentException("The identity does not match the sign-in record metadata.", paramName);
        }

        string? did = claimsIdentity.FindFirst(AtProtoClaims.Did)?.Value;
        if (did is null || !Did.TryParse(did, out _))
        {
            throw new ArgumentException("DID claim was not a valid DID.", paramName);
        }

        byte[] serializedIdentity = await SerializeIdentity(claimsIdentity, cancellationToken).ConfigureAwait(false);

        using SqliteConnection connection = await OpenConnection(cancellationToken).ConfigureAwait(false);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO "idunno_bluesky_sign_in_records" ("RecordKey", "Identity", "Revision", "ExpiresAtUtcTicks")
            VALUES (@recordKey, @identity, @revision, @expiresAtUtcTicks);
            """;
        command.Parameters.Add("@recordKey", SqliteType.Text).Value = recordKey.ToString("N");
        command.Parameters.Add("@identity", SqliteType.Blob).Value = serializedIdentity;
        command.Parameters.Add("@revision", SqliteType.Integer).Value = revision;
        command.Parameters.Add("@expiresAtUtcTicks", SqliteType.Integer).Value = _timeProvider.GetUtcNow().UtcDateTime.Add(_entryTimeToLive).Ticks;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);

        await SweepExpiredEntries(cancellationToken).ConfigureAwait(false);
    }

    private async Task<byte[]> SerializeIdentity(ClaimsIdentity claimsIdentity, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        byte[] serializedIdentity;
        using (MemoryStream memoryStream = new())
        {
            using BinaryWriter writer = new(memoryStream);
            claimsIdentity.WriteTo(writer);
            writer.Flush();
            serializedIdentity = memoryStream.ToArray();
        }

        IdentityStoreSettingContext context = new(serializedIdentity);
        await Events.PreStoring(context).ConfigureAwait(false);
        return context.Identity.ToArray();
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A corrupt stored identity must be treated as a cache miss.")]
    private async Task<ClaimsIdentity?> GetIdentityCore(Guid recordKey, CancellationToken cancellationToken)
    {
        byte[]? serializedIdentity;

        using (SqliteConnection connection = await OpenConnection(cancellationToken).ConfigureAwait(false))
        {
            using SqliteCommand command = connection.CreateCommand();
            command.CommandText = """
                SELECT "Identity"
                FROM "idunno_bluesky_sign_in_records"
                WHERE "RecordKey" = @recordKey
                    AND "ExpiresAtUtcTicks" > @now;
                """;
            command.Parameters.Add("@recordKey", SqliteType.Text).Value = recordKey.ToString("N");
            command.Parameters.Add("@now", SqliteType.Integer).Value = _timeProvider.GetUtcNow().UtcDateTime.Ticks;
            serializedIdentity = (byte[]?)await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        }

        if (serializedIdentity is null)
        {
            return null;
        }

        ClaimsIdentity result;
        try
        {
            IdentityStoreRetrievedContext context = new(serializedIdentity);
            await Events.PostRetrieval(context).ConfigureAwait(false);

            using MemoryStream memoryStream = new(context.Identity.ToArray(), writable: false);
            using BinaryReader reader = new(memoryStream);
            result = new ClaimsIdentity(reader);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (CryptographicException)
        {
            await RemoveWithoutMetrics(recordKey, cancellationToken).ConfigureAwait(false);
            _metrics.DataProtectionFailures.Add(
                1,
                new KeyValuePair<string, object?>(
                    BlueskyAuthenticationMetrics.DataProtectionSourceTagName,
                    BlueskyAuthenticationMetrics.DataProtectionSourceIdentityStore));
            return null;
        }
        catch (Exception)
        {
            return null;
        }

        await RefreshIdentityExpiration(recordKey, cancellationToken).ConfigureAwait(false);
        return result;
    }

    private async Task<SqliteConnection> OpenConnection(CancellationToken cancellationToken)
    {
        SqliteConnection connection = new(_connectionString);

        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await _schema.EnsureCreated(connection, _logger, cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Deletes expired identities and abandoned refresh locks, at most once per configured sweep interval.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns>A task representing the asynchronous operation.</returns>
    /// <remarks>
    /// <para>
    ///   Sweeping is housekeeping for the write which triggered it, and that write has already committed by the time this
    ///   runs, so a failure here is logged and swallowed rather than surfaced. Failing a sign in because a table could not
    ///   be tidied would trade a storage problem for an availability one.
    /// </para>
    /// <para>
    ///   A refresh lock is normally released by the caller which took it, so the locks collected here are the ones
    ///   abandoned by an application server which stopped mid refresh. They already grant nobody the lock, as taking one
    ///   overwrites an expired row.
    /// </para>
    /// <para>
    ///   A cancelled sweep is abandoned rather than retried. The sweep interval has already been claimed, so the rows it
    ///   would have removed are simply collected by the next sweep.
    /// </para>
    /// </remarks>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Sweeping is best effort housekeeping, failures are logged and the triggering operation continues.")]
    private async Task SweepExpiredEntries(CancellationToken cancellationToken)
    {
        if (!_sweepThrottle.TryClaimSweep())
        {
            return;
        }

        string table = IdentitiesTable;

        try
        {
            using SqliteConnection connection = await OpenConnection(cancellationToken).ConfigureAwait(false);

            long now = _timeProvider.GetUtcNow().UtcDateTime.Ticks;

            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = $"DELETE FROM \"{IdentitiesTable}\" WHERE \"ExpiresAtUtcTicks\" <= @now;";
                command.Parameters.Add("@now", SqliteType.Integer).Value = now;

                int rowsDeleted = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                _logger.ExpiredEntriesSwept(rowsDeleted, IdentitiesTable);
            }

            table = RefreshLocksTable;

            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = $"DELETE FROM \"{RefreshLocksTable}\" WHERE \"ExpiresAtUtcTicks\" <= @now;";
                command.Parameters.Add("@now", SqliteType.Integer).Value = now;

                int rowsDeleted = await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                _logger.ExpiredEntriesSwept(rowsDeleted, RefreshLocksTable);
            }

            table = LegacyIdentitiesTable;

            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = $"DELETE FROM \"{LegacyIdentitiesTable}\" WHERE \"ExpiresAtUtcTicks\" <= @now;";
                command.Parameters.Add("@now", SqliteType.Integer).Value = now;
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            table = LegacyRefreshLocksTable;

            using (SqliteCommand command = connection.CreateCommand())
            {
                command.CommandText = $"DELETE FROM \"{LegacyRefreshLocksTable}\" WHERE \"ExpiresAtUtcTicks\" <= @now;";
                command.Parameters.Add("@now", SqliteType.Integer).Value = now;
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The caller walked away. The sweep is housekeeping, so there is nothing to report and nothing to undo.
        }
        catch (Exception ex)
        {
            _logger.ExpiredEntrySweepFailed(table, ex);
        }
    }

    private async Task RefreshIdentityExpiration(Guid recordKey, CancellationToken cancellationToken)
    {
        using SqliteConnection connection = await OpenConnection(cancellationToken).ConfigureAwait(false);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            UPDATE "idunno_bluesky_sign_in_records"
            SET "ExpiresAtUtcTicks" = @expiresAtUtcTicks
            WHERE "RecordKey" = @recordKey
                AND "ExpiresAtUtcTicks" > @now;
            """;
        command.Parameters.Add("@expiresAtUtcTicks", SqliteType.Integer).Value = _timeProvider.GetUtcNow().UtcDateTime.Add(_entryTimeToLive).Ticks;
        command.Parameters.Add("@recordKey", SqliteType.Text).Value = recordKey.ToString("N");
        command.Parameters.Add("@now", SqliteType.Integer).Value = _timeProvider.GetUtcNow().UtcDateTime.Ticks;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task RemoveWithoutMetrics(Guid recordKey, CancellationToken cancellationToken)
    {
        using SqliteConnection connection = await OpenConnection(cancellationToken).ConfigureAwait(false);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = """
            DELETE FROM "idunno_bluesky_sign_in_records"
            WHERE "RecordKey" = @recordKey;
            """;
        command.Parameters.Add("@recordKey", SqliteType.Text).Value = recordKey.ToString("N");
        using SqliteCommand lockCommand = connection.CreateCommand();
        lockCommand.CommandText = """
            DELETE FROM "idunno_bluesky_record_refresh_locks"
            WHERE "RecordKey" = @recordKey;
            """;
        lockCommand.Parameters.Add("@recordKey", SqliteType.Text).Value = recordKey.ToString("N");
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await lockCommand.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
