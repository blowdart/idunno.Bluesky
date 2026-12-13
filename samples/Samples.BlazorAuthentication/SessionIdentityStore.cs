// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Security.Claims;

using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication;
using idunno.Bluesky.AspNet.Authentication.Events;

namespace Samples.BlazorAuthentication;

/// <summary>
/// Coordinates identity mutations in this single-process sample so stale credential updates cannot restore ended sessions.
/// </summary>
/// <param name="inner">The underlying identity store.</param>
/// <remarks>
/// <para>Multi-process deployments require equivalent atomic session checks in their durable store, not this process-local gate.</para>
/// </remarks>
public sealed class SessionIdentityStore(IIdentityStore inner) : IIdentityStore, IDisposable
{
    private readonly SemaphoreSlim _mutations = new(1, 1);

    /// <inheritdoc/>
    public IdentityStoreEvents Events
    {
        get => inner.Events;
        set => inner.Events = value;
    }

    /// <inheritdoc/>
    public async Task<Guid> Add(ClaimsIdentity claimsIdentity, CancellationToken cancellationToken = default)
    {
        await _mutations.WaitAsync(cancellationToken);
        try
        {
            return await inner.Add(claimsIdentity, cancellationToken);
        }
        finally
        {
            _mutations.Release();
        }
    }

    /// <inheritdoc/>
    public Task<ClaimsIdentity?> GetIdentity(Guid recordKey, CancellationToken cancellationToken = default) =>
        inner.GetIdentity(recordKey, cancellationToken);

    /// <inheritdoc/>
    public async Task Remove(Guid recordKey, CancellationToken cancellationToken = default)
    {
        await _mutations.WaitAsync(cancellationToken);
        try
        {
            await inner.Remove(recordKey, cancellationToken);
        }
        finally
        {
            _mutations.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<bool> TryUpdate(Guid recordKey, long expectedRevision, ClaimsIdentity identity, CancellationToken cancellationToken = default)
    {
        await _mutations.WaitAsync(cancellationToken);
        try
        {
            return await inner.TryUpdate(recordKey, expectedRevision, identity, cancellationToken);
        }
        finally
        {
            _mutations.Release();
        }
    }

    /// <inheritdoc/>
    public async Task<bool> TryUpdateCredentials(
        Guid recordKey,
        long expectedRevision,
        AccessCredentials credentials,
        DateTimeOffset? missingExpiryFallback = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(credentials);
        await _mutations.WaitAsync(cancellationToken);
        try
        {
            return await inner.TryUpdateCredentials(
                recordKey,
                expectedRevision,
                credentials,
                missingExpiryFallback,
                cancellationToken);
        }
        finally
        {
            _mutations.Release();
        }
    }

    /// <inheritdoc/>
    public Task<string?> StartRefresh(Guid recordKey, CancellationToken cancellationToken = default) =>
        inner.StartRefresh(recordKey, cancellationToken);

    /// <inheritdoc/>
    public Task<bool> EndRefresh(Guid recordKey, string? refreshLockToken, CancellationToken cancellationToken = default) =>
        inner.EndRefresh(recordKey, refreshLockToken, cancellationToken);

    /// <inheritdoc/>
    public Task<bool> IsRefreshing(Guid recordKey, CancellationToken cancellationToken = default) =>
        inner.IsRefreshing(recordKey, cancellationToken);

    /// <summary>
    /// Releases the sample's mutation gate.
    /// </summary>
    public void Dispose() => _mutations.Dispose();
}
