// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Claims;

using idunno.AtProto;
using idunno.AtProto.Authentication;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace idunno.Bluesky.AspNet.Authentication.SQLite.Test;

public class SqliteIdentityStoreRefreshLockTests
{
    private static readonly Did s_did = new("did:plc:ec72yg6n2sydzjvtovvdlxrk");
    private static readonly TimeSpan s_shortLockLength = TimeSpan.FromMilliseconds(250);

    [Fact]
    public async Task StartRefreshReturnsALockTokenWhenNoLockIsHeld()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        SqliteIdentityStore store = new(database.ConnectionString);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));
    }

    [Fact]
    public async Task StartRefreshIsDeniedWhileAnotherCallerHoldsTheLock()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        SqliteIdentityStore store = new(database.ConnectionString);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));
        Assert.Null(await store.StartRefresh(recordKey, cancellationToken));
    }

    [Fact]
    public async Task StartRefreshSucceedsOnceTheHeldLockHasExpired()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        FakeTimeProvider timeProvider = new();
        SqliteIdentityStore store = SqliteIdentityStore.CreateWithTimeProvider(
            database.ConnectionString,
            timeProvider,
            entryTimeToLive: null,
            refreshLockLength: s_shortLockLength,
            meterFactory: null,
            loggerFactory: null,
            expiredEntrySweepInterval: null);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));

        timeProvider.Advance(s_shortLockLength);

        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));
    }

    [Fact]
    public async Task EndRefreshReleasesTheLockAndReportsSuccessForItsOwner()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        SqliteIdentityStore store = new(database.ConnectionString);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        string? refreshLockToken = await store.StartRefresh(recordKey, cancellationToken);
        Assert.NotNull(refreshLockToken);

        Assert.True(await store.EndRefresh(recordKey, refreshLockToken, cancellationToken));
        Assert.False(await store.IsRefreshing(recordKey, cancellationToken));
    }

    [Fact]
    public async Task EndRefreshReportsFailureAndLeavesTheLockInPlaceForANonOwner()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        SqliteIdentityStore store = new(database.ConnectionString);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));

        Assert.False(await store.EndRefresh(recordKey, Guid.NewGuid().ToString("N"), cancellationToken));
        Assert.True(await store.IsRefreshing(recordKey, cancellationToken));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task EndRefreshReportsFailureForAMissingLockToken(string? refreshLockToken)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        SqliteIdentityStore store = new(database.ConnectionString);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));

        Assert.False(await store.EndRefresh(recordKey, refreshLockToken, cancellationToken));
        Assert.True(await store.IsRefreshing(recordKey, cancellationToken));
    }

    [Fact]
    public async Task EndRefreshReportsFailureWhenNoLockIsHeld()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        SqliteIdentityStore store = new(database.ConnectionString);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        Assert.False(await store.EndRefresh(recordKey, Guid.NewGuid().ToString("N"), cancellationToken));
    }

    [Fact]
    public async Task EndRefreshDoesNotReleaseALockWhichExpiredAndWasReacquiredByAnotherCaller()
    {
        // The case the lock token exists for. A caller whose lock expires mid refresh must not release the lock the
        // caller which took over now holds, or a third caller could start refreshing the same DID alongside it.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        FakeTimeProvider timeProvider = new();

        // Only the lock which is meant to expire is taken with a short lock length. The lock which takes over is taken
        // through a store using the default length, so the assertions which follow cannot race its expiry on a loaded
        // machine and see the takeover lock disappear rather than the behaviour under test.
        SqliteIdentityStore expiringStore = SqliteIdentityStore.CreateWithTimeProvider(
            database.ConnectionString,
            timeProvider,
            entryTimeToLive: null,
            refreshLockLength: s_shortLockLength,
            meterFactory: null,
            loggerFactory: null,
            expiredEntrySweepInterval: null);
        SqliteIdentityStore store = SqliteIdentityStore.CreateWithTimeProvider(
            database.ConnectionString,
            timeProvider,
            entryTimeToLive: null,
            refreshLockLength: null,
            meterFactory: null,
            loggerFactory: null,
            expiredEntrySweepInterval: null);
        Guid recordKey = await AddIdentity(expiringStore, s_did, cancellationToken);

        string? expiredLockToken = await expiringStore.StartRefresh(recordKey, cancellationToken);
        Assert.NotNull(expiredLockToken);

        timeProvider.Advance(s_shortLockLength);

        string? reacquiredLockToken = await store.StartRefresh(recordKey, cancellationToken);
        Assert.NotNull(reacquiredLockToken);
        Assert.NotEqual(expiredLockToken, reacquiredLockToken);

        Assert.False(await store.EndRefresh(recordKey, expiredLockToken, cancellationToken));
        Assert.True(await store.IsRefreshing(recordKey, cancellationToken));

        Assert.True(await store.EndRefresh(recordKey, reacquiredLockToken, cancellationToken));
    }

    [Fact]
    public async Task EndRefreshLogsAWarningWhenTheLockIsNotOwned()
    {
        // Losing the lock is invisible to an operator unless the store says so, and it is the signal that two requests
        // refreshed the same DID at once.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        using FakeLoggerProvider loggerProvider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(
            builder =>
            {
                builder.SetMinimumLevel(LogLevel.Trace);
                builder.AddProvider(loggerProvider);
            });

        SqliteIdentityStore store = new(database.ConnectionString, loggerFactory: loggerFactory);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));
        Assert.False(await store.EndRefresh(recordKey, Guid.NewGuid().ToString("N"), cancellationToken));

        FakeLogRecord record = Assert.Single(
            loggerProvider.Collector.GetSnapshot(),
            candidate => candidate.Level == LogLevel.Warning);

        Assert.Equal(264, record.Id.Id);
    }

    [Fact]
    public async Task EndRefreshDoesNotLogAWarningForItsOwner()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        using FakeLoggerProvider loggerProvider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(
            builder =>
            {
                builder.SetMinimumLevel(LogLevel.Trace);
                builder.AddProvider(loggerProvider);
            });

        SqliteIdentityStore store = new(database.ConnectionString, loggerFactory: loggerFactory);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        string? refreshLockToken = await store.StartRefresh(recordKey, cancellationToken);
        Assert.NotNull(refreshLockToken);
        Assert.True(await store.EndRefresh(recordKey, refreshLockToken, cancellationToken));

        Assert.DoesNotContain(loggerProvider.Collector.GetSnapshot(), record => record.Level == LogLevel.Warning);
    }

    [Fact]
    public async Task IsRefreshingReportsWhetherALockIsHeld()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        SqliteIdentityStore store = new(database.ConnectionString);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        Assert.False(await store.IsRefreshing(recordKey, cancellationToken));

        string? refreshLockToken = await store.StartRefresh(recordKey, cancellationToken);
        Assert.NotNull(refreshLockToken);
        Assert.True(await store.IsRefreshing(recordKey, cancellationToken));

        Assert.True(await store.EndRefresh(recordKey, refreshLockToken, cancellationToken));
        Assert.False(await store.IsRefreshing(recordKey, cancellationToken));
    }

    [Fact]
    public async Task IsRefreshingReportsAnExpiredLockAsNotRefreshing()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        FakeTimeProvider timeProvider = new();
        SqliteIdentityStore store = SqliteIdentityStore.CreateWithTimeProvider(
            database.ConnectionString,
            timeProvider,
            entryTimeToLive: null,
            refreshLockLength: s_shortLockLength,
            meterFactory: null,
            loggerFactory: null,
            expiredEntrySweepInterval: null);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));

        timeProvider.Advance(s_shortLockLength);

        Assert.False(await store.IsRefreshing(recordKey, cancellationToken));
    }

    [Fact]
    public async Task LocksAreHeldIndependentlyForEachSignInRecord()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        SqliteIdentityStore store = new(database.ConnectionString);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);
        Guid otherRecordKey = await AddIdentity(store, s_did, cancellationToken);

        string? refreshLockToken = await store.StartRefresh(recordKey, cancellationToken);
        Assert.NotNull(refreshLockToken);

        Assert.NotNull(await store.StartRefresh(otherRecordKey, cancellationToken));

        Assert.True(await store.EndRefresh(recordKey, refreshLockToken, cancellationToken));
        Assert.True(await store.IsRefreshing(otherRecordKey, cancellationToken));
    }

    [Fact]
    public async Task OnlyOneOfManyConcurrentCallersAcquiresTheLock()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using TemporarySqliteDatabase database = new();
        SqliteIdentityStore store = new(database.ConnectionString);
        Guid recordKey = await AddIdentity(store, s_did, cancellationToken);

        IEnumerable<Task<string?>> attempts = Enumerable
            .Range(0, 16)
            .Select(_ => Task.Run(async () => await store.StartRefresh(recordKey, cancellationToken), cancellationToken));

        string?[] results = await Task.WhenAll(attempts);

        Assert.Single(results, result => result is not null);
    }

    private static Task<Guid> AddIdentity(SqliteIdentityStore store, Did did, CancellationToken cancellationToken)
    {
        ClaimsIdentity identity = new(
        [
            new Claim(AtProtoClaims.Did, did),
            new Claim(AtProtoClaims.AccessToken, "access-token"),
            new Claim(AtProtoClaims.RefreshToken, "refresh-token")
        ],
        "Bluesky");

        return store.Add(identity, cancellationToken);
    }
}
