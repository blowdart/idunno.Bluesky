// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.Bluesky.AspNet.Authentication.Test;

public class KeyedAsyncLockTests
{
    [Fact]
    public async Task ASecondCallerForTheSameKeyWaitsUntilTheFirstReleases()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        KeyedAsyncLock<Guid> gates = new();
        Guid key = Guid.NewGuid();

        KeyedAsyncLock<Guid>.Releaser first = await gates.Acquire(key, cancellationToken);
        Task<KeyedAsyncLock<Guid>.Releaser> second = gates.Acquire(key, cancellationToken);
        Assert.False(second.IsCompleted);

        first.Dispose();
        using KeyedAsyncLock<Guid>.Releaser acquired = await second.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
    }

    [Fact]
    public async Task EntriesAreRemovedOnceNobodyHoldsOrWaitsForTheKey()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        KeyedAsyncLock<Guid> gates = new();
        Guid key = Guid.NewGuid();

        KeyedAsyncLock<Guid>.Releaser held = await gates.Acquire(key, cancellationToken);
        using CancellationTokenSource abandon = new();
        Task<KeyedAsyncLock<Guid>.Releaser> abandoned = gates.Acquire(key, abandon.Token);
        using (await gates.Acquire(Guid.NewGuid(), cancellationToken))
        {
            Assert.Equal(2, gates.ActiveKeyCount);
        }

        await abandon.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => abandoned);
        Assert.Equal(1, gates.ActiveKeyCount);

        held.Dispose();
        held.Dispose();
        Assert.Equal(0, gates.ActiveKeyCount);
    }
}
