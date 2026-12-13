// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.Bluesky.AspNet.Authentication;

/// <summary>
/// Provides an asynchronous mutual exclusion lock per key, so callers working on different keys never wait on each other.
/// </summary>
/// <typeparam name="TKey">The type of key the lock is taken for.</typeparam>
/// <remarks>
/// <para>
///   Each key's semaphore exists only while a caller holds or is waiting for it, and is removed when the last of them releases,
///   so the number of semaphores is bounded by concurrent callers rather than by the number of keys ever seen.
/// </para>
/// </remarks>
internal sealed class KeyedAsyncLock<TKey> where TKey : notnull
{
    private readonly Dictionary<TKey, Entry> _entries = [];

#if NET9_0_OR_GREATER
    private readonly Lock _entriesLock = new();
#else
    private readonly object _entriesLock = new();
#endif

    /// <summary>
    /// Waits for exclusive ownership of <paramref name="key"/>.
    /// </summary>
    /// <param name="key">The key to lock.</param>
    /// <param name="cancellationToken">A cancellation token that abandons the wait.</param>
    /// <returns>A releaser which gives up ownership when disposed.</returns>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled before ownership is acquired.</exception>
    internal async Task<Releaser> Acquire(TKey key, CancellationToken cancellationToken)
    {
        Entry entry;
        lock (_entriesLock)
        {
            if (!_entries.TryGetValue(key, out Entry? existing))
            {
                existing = new Entry();
                _entries.Add(key, existing);
            }

            existing.References++;
            entry = existing;
        }

        try
        {
            await entry.Semaphore.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            Release(key, entry, held: false);
            throw;
        }

        return new Releaser(this, key, entry);
    }

    /// <summary>
    /// Gives up a reference to a key's entry, releasing the semaphore when the caller held it, and removes the entry once nobody
    /// holds or waits for it.
    /// </summary>
    private void Release(TKey key, Entry entry, bool held)
    {
        lock (_entriesLock)
        {
            if (held)
            {
                entry.Semaphore.Release();
            }

            if (--entry.References == 0)
            {
                _entries.Remove(key);
                entry.Semaphore.Dispose();
            }
        }
    }

    /// <summary>
    /// Gets the number of keys currently held or waited for.
    /// </summary>
    internal int ActiveKeyCount
    {
        get
        {
            lock (_entriesLock)
            {
                return _entries.Count;
            }
        }
    }

    /// <summary>
    /// The semaphore for one key, and the number of callers holding or waiting for it.
    /// </summary>
    internal sealed class Entry
    {
        internal SemaphoreSlim Semaphore { get; } = new(1, 1);

        internal int References { get; set; }
    }

    /// <summary>
    /// Releases ownership of a key when disposed.
    /// </summary>
    internal sealed class Releaser : IDisposable
    {
        private readonly KeyedAsyncLock<TKey> _owner;
        private readonly TKey _key;
        private Entry? _entry;

        internal Releaser(KeyedAsyncLock<TKey> owner, TKey key, Entry entry)
        {
            _owner = owner;
            _key = key;
            _entry = entry;
        }

        /// <summary>
        /// Releases ownership of the key. Further calls do nothing.
        /// </summary>
        public void Dispose()
        {
            Entry? entry = Interlocked.Exchange(ref _entry, null);
            if (entry is not null)
            {
                _owner.Release(_key, entry, held: true);
            }
        }
    }
}
