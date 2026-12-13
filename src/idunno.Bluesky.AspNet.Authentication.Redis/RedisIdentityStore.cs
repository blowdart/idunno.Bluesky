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

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

using StackExchange.Redis;

namespace idunno.Bluesky.AspNet.Authentication.Redis;

/// <summary>
/// Implements an <see cref="IIdentityStore"/> using Redis.
/// </summary>
public class RedisIdentityStore : IIdentityStore
{
    private const string DefaultInstanceName = "idunno:bluesky:authentication:";

    private static readonly TimeSpan s_defaultEntryTimeToLive = TimeSpan.FromDays(7);
    private static readonly TimeSpan s_defaultRefreshLockLength = TimeSpan.FromSeconds(90);

    private readonly IDatabase _database;
    private readonly string _instanceName;
    private readonly TimeSpan _entryTimeToLive;
    private readonly TimeSpan _refreshLockLength;
    private readonly BlueskyAuthenticationMetrics _metrics;
    private readonly ILogger _logger;

    /// <summary>
    /// Creates a new instance of <see cref="RedisIdentityStore"/>.
    /// </summary>
    /// <param name="connectionMultiplexer">The shared Redis connection multiplexer.</param>
    /// <param name="database">The Redis database number, or <c>-1</c> to use the configured default.</param>
    /// <param name="instanceName">An optional prefix used to isolate this application's keys.</param>
    /// <param name="entryTimeToLive">The sliding time to live for stored identities.</param>
    /// <param name="refreshLockLength">The time to live for refresh locks.</param>
    /// <param name="meterFactory">An optional meter factory used to record identity store metrics.</param>
    /// <param name="loggerFactory">An optional logger factory used to report refresh lock contention.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="connectionMultiplexer"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="entryTimeToLive"/> or <paramref name="refreshLockLength"/> is not positive.
    /// </exception>
    public RedisIdentityStore(
        IConnectionMultiplexer connectionMultiplexer,
        int database = -1,
        string? instanceName = null,
        TimeSpan? entryTimeToLive = null,
        TimeSpan? refreshLockLength = null,
        IMeterFactory? meterFactory = null,
        ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(connectionMultiplexer);

        _database = connectionMultiplexer.GetDatabase(database);
        _instanceName = instanceName ?? DefaultInstanceName;
        _entryTimeToLive = ValidateTimeToLive(entryTimeToLive ?? s_defaultEntryTimeToLive, nameof(entryTimeToLive));
        _refreshLockLength = ValidateTimeToLive(refreshLockLength ?? s_defaultRefreshLockLength, nameof(refreshLockLength));
        _metrics = new BlueskyAuthenticationMetrics(meterFactory);
        _logger = loggerFactory?.CreateLogger<RedisIdentityStore>() ?? NullLogger<RedisIdentityStore>.Instance;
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
    /// <returns>The stored identity, or <see langword="null"/> when no readable identity exists.</returns>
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
        cancellationToken.ThrowIfCancellationRequested();

        long startTimestamp = Stopwatch.GetTimestamp();
        await _database.KeyDeleteAsync(IdentityKey(recordKey)).ConfigureAwait(false);
        await _database.KeyDeleteAsync(RefreshLockKey(recordKey)).ConfigureAwait(false);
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

        RedisResult updateResult = await _database.ScriptEvaluateAsync(
            """
            if redis.call('HGET', KEYS[1], 'revision') == ARGV[1] then
                redis.call('HSET', KEYS[1], 'revision', ARGV[2], 'identity', ARGV[3])
                redis.call('PEXPIRE', KEYS[1], ARGV[4])
                return 1
            end
            return 0
            """,
            [IdentityKey(recordKey)],
            [expectedRevision.ToString(System.Globalization.CultureInfo.InvariantCulture), newRevision.ToString(System.Globalization.CultureInfo.InvariantCulture), serializedIdentity, (long)_entryTimeToLive.TotalMilliseconds]).ConfigureAwait(false);
        bool updated = (long)updateResult == 1;
        _metrics.RecordIdentityStoreOperation(BlueskyAuthenticationMetrics.IdentityStoreOperationUpdate, startTimestamp);
        string? identityDid = identity.FindFirst(AtProtoClaims.Did)?.Value;
        if (updated && identityDid is not null && Did.TryParse(identityDid, out Did? did))
        {
            _logger.CachedIdentityUpdated(did);
        }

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
        cancellationToken.ThrowIfCancellationRequested();

        ClaimsIdentity? identity = await GetIdentityCore(recordKey, cancellationToken).ConfigureAwait(false);
        string? didValue = identity?.FindFirst(AtProtoClaims.Did)?.Value;
        if (identity is null || didValue is null || !Did.TryParse(didValue, out Did? did))
        {
            return null;
        }

        string refreshLockToken = Guid.NewGuid().ToString("N");
        RedisResult acquireResult = await _database.ScriptEvaluateAsync(
            """
            if redis.call('EXISTS', KEYS[1]) == 1 then
                local result = redis.call('SET', KEYS[2], ARGV[1], 'PX', ARGV[2], 'NX')
                if result then
                    return 1
                end
            end
            return 0
            """,
            [IdentityKey(recordKey), RefreshLockKey(recordKey)],
            [refreshLockToken, (long)_refreshLockLength.TotalMilliseconds]).ConfigureAwait(false);
        bool acquired = (long)acquireResult == 1;

        if (!acquired)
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
    ///   The script compares the caller's own token, so the comparison and the release are a single atomic operation and the
    ///   result reflects whether this caller still held the lock. Reading the value back first and comparing it in the client
    ///   would leave a window in which the lock expired and was reacquired between the read and the delete.
    /// </para>
    /// </remarks>
    public async Task<bool> EndRefresh(Guid recordKey, string? refreshLockToken, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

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

        RedisResult result = await _database.ScriptEvaluateAsync(
            """
            if redis.call('GET', KEYS[1]) == ARGV[1] then
                return redis.call('DEL', KEYS[1])
            end
            return 0
            """,
            [RefreshLockKey(recordKey)],
            [refreshLockToken]).ConfigureAwait(false);

        if ((long)result == 0)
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
        cancellationToken.ThrowIfCancellationRequested();

        return await _database.KeyExistsAsync(RefreshLockKey(recordKey)).ConfigureAwait(false);
    }

    private static TimeSpan ValidateTimeToLive(TimeSpan value, string paramName)
    {
        if (value <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(paramName, value, "The time to live must be positive.");
        }

        return value;
    }

    private async Task StoreIdentity(
        Guid recordKey,
        ClaimsIdentity claimsIdentity,
        long revision,
        string paramName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (IdentityStoreClaims.GetRecordKey(claimsIdentity) != recordKey ||
            IdentityStoreClaims.GetRevision(claimsIdentity) != revision)
        {
            throw new ArgumentException("The identity does not match the sign-in record metadata.", paramName);
        }

        byte[] serializedIdentity = await SerializeIdentity(claimsIdentity, cancellationToken).ConfigureAwait(false);
        if (claimsIdentity.FindFirst(AtProtoClaims.Did)?.Value is not string did)
        {
            throw new ArgumentException("No DID claim found.", paramName);
        }

        if (!Did.TryParse(did, out _))
        {
            throw new ArgumentException("DID claim was not a valid DID.", paramName);
        }

        await _database.ScriptEvaluateAsync(
            """
            redis.call('HSET', KEYS[1], 'identity', ARGV[1], 'revision', ARGV[2])
            redis.call('PEXPIRE', KEYS[1], ARGV[3])
            return 1
            """,
            [IdentityKey(recordKey)],
            [
                serializedIdentity,
                revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                (long)_entryTimeToLive.TotalMilliseconds
            ]).ConfigureAwait(false);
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
        cancellationToken.ThrowIfCancellationRequested();

        return context.Identity.ToArray();
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A corrupt stored identity must be treated as a cache miss.")]
    private async Task<ClaimsIdentity?> GetIdentityCore(Guid recordKey, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        RedisKey key = IdentityKey(recordKey);
        RedisValue storedIdentity = await _database.HashGetAsync(key, "identity").ConfigureAwait(false);
        if (storedIdentity.IsNull)
        {
            return null;
        }

        ClaimsIdentity result;
        try
        {
            byte[]? serializedIdentity = storedIdentity;
            if (serializedIdentity is null)
            {
                return null;
            }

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
            await _database.KeyDeleteAsync(key).ConfigureAwait(false);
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

        cancellationToken.ThrowIfCancellationRequested();
        await _database.KeyExpireAsync(key, _entryTimeToLive).ConfigureAwait(false);

        return result;
    }

    // The record key is wrapped in a Redis Cluster hash tag so a record's identity and refresh lock keys hash to the same
    // slot. The refresh lock script touches both keys, and Redis Cluster rejects scripts whose keys span slots.
    private RedisKey IdentityKey(Guid recordKey) => $"{_instanceName}identity:{{{recordKey:N}}}";

    private RedisKey RefreshLockKey(Guid recordKey) => $"{_instanceName}refresh:{{{recordKey:N}}}";
}
