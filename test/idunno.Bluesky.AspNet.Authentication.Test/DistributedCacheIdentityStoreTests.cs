// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.Metrics;
using System.Security.Claims;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication.Events;

using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace idunno.Bluesky.AspNet.Authentication.Test;

public class DistributedCacheIdentityStoreTests : IdentityStoreTests
{
    protected override IIdentityStore CreateStore() =>
        new DistributedCacheIdentityStore(TestData.DistributedCache(), NullLoggerFactory.Instance);

    protected override IIdentityStore CreateStore(IMeterFactory meterFactory) =>
        new DistributedCacheIdentityStore(TestData.DistributedCache(), NullLoggerFactory.Instance, meterFactory: meterFactory);

    [Fact]
    public async Task RemoveWaitsForAnUpdateWhichHasAlreadyCheckedTheRevisionSoTheRecordStaysRemoved()
    {
        // An update which has read the record must not write it back after sign out removed it, or the old cookie
        // would authenticate again.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        DistributedCacheIdentityStore store = new(TestData.DistributedCache(), NullLoggerFactory.Instance);
        Guid recordKey = await store.Add(TestData.ClaimsIdentity(TestData.NewDid()), cancellationToken);
        ClaimsIdentity? current = await store.GetIdentity(recordKey, cancellationToken);
        Assert.NotNull(current);

        TaskCompletionSource storing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        store.Events = new IdentityStoreEvents
        {
            OnStoring = async _ =>
            {
                storing.TrySetResult();
                await release.Task;
            }
        };

        Task<bool> update = store.TryUpdate(recordKey, 0, current, cancellationToken);
        Task remove;
        try
        {
            await storing.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            remove = store.Remove(recordKey, cancellationToken);

            Assert.False(remove.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.True(await update.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        await remove.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Assert.Null(await store.GetIdentity(recordKey, cancellationToken));
    }

    [Fact]
    public async Task AnUpdateWithAnInvalidDidDoesNotBlockLaterUpdates()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        DistributedCacheIdentityStore store = new(TestData.DistributedCache(), NullLoggerFactory.Instance);
        Guid recordKey = await store.Add(TestData.ClaimsIdentity(TestData.NewDid()), cancellationToken);
        ClaimsIdentity? current = await store.GetIdentity(recordKey, cancellationToken);
        Assert.NotNull(current);

        ClaimsIdentity withoutDid = new(current);
        withoutDid.RemoveClaim(withoutDid.FindFirst(AtProtoClaims.Did));

        await Assert.ThrowsAsync<ArgumentException>(() => store.TryUpdate(recordKey, 0, withoutDid, cancellationToken));

        // A leaked record gate would hang every later update and removal of this record.
        Assert.True(await store.TryUpdate(recordKey, 0, current, cancellationToken).WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
    }

    [Fact]
    public async Task AnUpdateInProgressForOneRecordDoesNotBlockUpdatesOrRemovalsOfAnother()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        IDistributedCache cache = TestData.DistributedCache();

        DistributedCacheIdentityStore pausedStore = new(cache, NullLoggerFactory.Instance);
        DistributedCacheIdentityStore otherStore = new(cache, NullLoggerFactory.Instance);
        Guid pausedKey = await pausedStore.Add(TestData.ClaimsIdentity(TestData.NewDid()), cancellationToken);
        Guid otherKey = await otherStore.Add(TestData.ClaimsIdentity(TestData.NewDid()), cancellationToken);
        Guid removedKey = await otherStore.Add(TestData.ClaimsIdentity(TestData.NewDid()), cancellationToken);
        ClaimsIdentity? paused = await pausedStore.GetIdentity(pausedKey, cancellationToken);
        ClaimsIdentity? other = await otherStore.GetIdentity(otherKey, cancellationToken);
        Assert.NotNull(paused);
        Assert.NotNull(other);

        TaskCompletionSource storing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        pausedStore.Events = new IdentityStoreEvents
        {
            OnStoring = async _ =>
            {
                storing.TrySetResult();
                await release.Task;
            }
        };

        Task<bool> pausedUpdate = pausedStore.TryUpdate(pausedKey, 0, paused, cancellationToken);
        try
        {
            await storing.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

            Assert.True(await otherStore.TryUpdate(otherKey, 0, other, cancellationToken).WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
            await otherStore.Remove(removedKey, cancellationToken).WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            Assert.False(pausedUpdate.IsCompleted);
        }
        finally
        {
            release.TrySetResult();
        }

        Assert.True(await pausedUpdate.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Null(await otherStore.GetIdentity(removedKey, cancellationToken));
    }

    [Fact]
    public void ASubclassCanRecordAgainstTheProtectedMetricsProperty()
    {
        // The Metrics property is protected so a custom store can record against the package's instruments. This
        // demonstrates that usage; BlueskyAuthenticationMetricsTests.InstrumentsArePubliclyReadable is what pins the
        // accessibility, as this assembly has InternalsVisibleTo access and so would compile either way.
        ServiceCollection serviceCollection = new();
        serviceCollection.AddMetrics();
        using ServiceProvider services = serviceCollection.BuildServiceProvider();

        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        var collector = new MetricCollector<long>(
            meterFactory,
            BlueskyAuthenticationMetrics.MeterName,
            "idunno.bluesky.aspnet.authentication.dataprotection.failures.total");

        MetricsRecordingIdentityStore store = new(TestData.DistributedCache(), NullLoggerFactory.Instance, meterFactory);

        store.RecordDataProtectionFailure();

        CollectedMeasurement<long> measurement = Assert.Single(collector.GetMeasurementSnapshot());

        Assert.Equal(1, measurement.Value);
    }

    private sealed class MetricsRecordingIdentityStore(
        IDistributedCache cache,
        ILoggerFactory loggerFactory,
        IMeterFactory meterFactory) : DistributedCacheIdentityStore(cache, loggerFactory, meterFactory: meterFactory)
    {
        public void RecordDataProtectionFailure() =>
            Metrics.DataProtectionFailures.Add(
                1,
                new KeyValuePair<string, object?>(
                    BlueskyAuthenticationMetrics.DataProtectionSourceTagName,
                    BlueskyAuthenticationMetrics.DataProtectionSourceIdentityStore));
    }

    [Fact]
    public void ConstructorThrowsWhenTheCacheIsNull()
    {
        Assert.Throws<ArgumentNullException>(
            () => new DistributedCacheIdentityStore(null!, NullLoggerFactory.Instance));
    }

    [Fact]
    public async Task EachStoreUsesItsOwnCacheSoSchemesDoNotShareIdentities()
    {
        // The cache is an instance member precisely so an application can register a different one per scheme.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        DistributedCacheIdentityStore first = new(TestData.DistributedCache(), NullLoggerFactory.Instance);
        DistributedCacheIdentityStore second = new(TestData.DistributedCache(), NullLoggerFactory.Instance);

        Did did = TestData.NewDid();
        Guid firstRecordKey = await first.Add(TestData.ClaimsIdentity(did), cancellationToken);
        Guid secondRecordKey = await second.Add(TestData.ClaimsIdentity(did), cancellationToken);

        Assert.NotNull(await first.GetIdentity(firstRecordKey, cancellationToken));
        Assert.Null(await second.GetIdentity(firstRecordKey, cancellationToken));
        Assert.NotNull(await second.GetIdentity(secondRecordKey, cancellationToken));
    }

    [Fact]
    public async Task OptionsSupplyTheEntryAndRefreshLockLifetimes()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        FakeTimeProvider timeProvider = new();

        DistributedCacheIdentityStore store = new(
            new TimeProviderDistributedCache(timeProvider),
            NullLoggerFactory.Instance,
            Options.Create(new BlueskyAuthenticationOptions
            {
                IdentityStoreEntryTimeToLive = TimeSpan.FromMilliseconds(50),
                RefreshLockLength = TimeSpan.FromMilliseconds(50)
            }));

        Did did = TestData.NewDid();

        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);
        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));

        timeProvider.Advance(TimeSpan.FromMilliseconds(50));

        Assert.Null(await store.GetIdentity(recordKey, cancellationToken));
        Assert.False(await store.IsRefreshing(recordKey, cancellationToken));
    }

    [Fact]
    public async Task EndRefreshDoesNotRemoveALockAcquiredWhileItWasFindingItsOwnHadExpired()
    {
        // IDistributedCache has no atomic compare and delete, so EndRefresh reads the lock and then removes it. When this
        // caller's own lock has already expired the read finds nothing, and another node can acquire the lock in the gap
        // before the removal. Removing the key then releases a refresh which is genuinely in progress, and both callers
        // go on to spend the same single use refresh token.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        LockStealingCache cache = new(TestData.DistributedCache());
        DistributedCacheIdentityStore store = new(cache, NullLoggerFactory.Instance);

        Did did = TestData.NewDid();
        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);

        await store.EndRefresh(recordKey, "a-token-whose-lock-has-already-expired", cancellationToken);

        Assert.True(cache.Stole, "the cache did not steal the lock, so the race this test covers was never run");
        Assert.True(await store.IsRefreshing(recordKey, cancellationToken));
    }

    /// <summary>
    /// An <see cref="IDistributedCache"/> which, the first time a refresh lock is read and found to be absent, writes a lock
    /// for another caller before returning. That stands in for a second node acquiring the lock in the window between the
    /// read and the removal which follows it.
    /// </summary>
    private sealed class LockStealingCache(IDistributedCache inner) : IDistributedCache
    {
        private const string RefreshStorePrefix = "_tokenRefreshLock:";

        internal bool Stole { get; private set; }

        private void StealIfAbsent(string key)
        {
            if (Stole || !key.StartsWith(RefreshStorePrefix, StringComparison.Ordinal) || inner.Get(key) is not null)
            {
                return;
            }

            Stole = true;
            inner.Set(key, System.Text.Encoding.UTF8.GetBytes("a-token-belonging-to-another-node"), new DistributedCacheEntryOptions());
        }

        public byte[]? Get(string key)
        {
            byte[]? value = inner.Get(key);
            StealIfAbsent(key);
            return value;
        }

        public async Task<byte[]?> GetAsync(string key, CancellationToken token = default)
        {
            byte[]? value = await inner.GetAsync(key, token);
            StealIfAbsent(key);
            return value;
        }

        public void Refresh(string key) => inner.Refresh(key);

        public Task RefreshAsync(string key, CancellationToken token = default) => inner.RefreshAsync(key, token);

        public void Remove(string key) => inner.Remove(key);

        public Task RemoveAsync(string key, CancellationToken token = default) => inner.RemoveAsync(key, token);

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) => inner.Set(key, value, options);

        public Task SetAsync(string key, byte[] value, DistributedCacheEntryOptions options, CancellationToken token = default) =>
            inner.SetAsync(key, value, options, token);
    }
}
