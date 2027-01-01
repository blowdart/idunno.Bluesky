// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using Duende.IdentityModel.OidcClient;

using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication.Events;

using StackExchange.Redis;

namespace idunno.Bluesky.AspNet.Authentication.Redis.Test;

/// <summary>
/// Runs <see cref="RedisCorrelationStateCache"/> against real standalone and clustered Redis servers.
/// </summary>
public abstract class RedisCorrelationStateCacheTests
{
    protected abstract Task<ConnectionMultiplexer> Connect();

    private async Task<RedisCorrelationStateCache> CreateCache(string? instanceName = null) =>
        new(await Connect(), instanceName: instanceName ?? RedisTestServer.UniqueInstanceName());

    private static OAuthLoginState LoginState(Guid correlationId) => new(
        state: new AuthorizeState
        {
            StartUrl = "https://bsky.social/oauth/authorize?client_id=test",
            State = "oauth-state",
            CodeVerifier = "code-verifier",
            RedirectUri = "https://localhost/signin-bluesky",
            Error = string.Empty,
            ErrorDescription = string.Empty,
        },
        expectedAuthority: "https://bsky.social",
        expectedService: "https://bsky.social",
        proofKey: "proof-key",
        correlationId: correlationId);

    [Fact]
    public async Task PeekingLeavesTheStateInPlace()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisCorrelationStateCache cache = await CreateCache();
        Guid correlationId = Guid.NewGuid();
        OAuthLoginState state = LoginState(correlationId);

        await cache.AddOAuthLoginState(correlationId, state, cancellationToken);

        Assert.Equal(state, await cache.PeekOAuthLoginState(correlationId, cancellationToken));
        Assert.Equal(state, await cache.PeekOAuthLoginState(correlationId, cancellationToken));
    }

    [Fact]
    public async Task TakingTheStateConsumesIt()
    {
        // A callback must only be accepted once, so the state is read and removed in one step.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisCorrelationStateCache cache = await CreateCache();
        Guid correlationId = Guid.NewGuid();
        OAuthLoginState state = LoginState(correlationId);

        await cache.AddOAuthLoginState(correlationId, state, cancellationToken);

        Assert.Equal(state, await cache.TakeOAuthLoginState(correlationId, cancellationToken));
        Assert.Null(await cache.TakeOAuthLoginState(correlationId, cancellationToken));
        Assert.Null(await cache.PeekOAuthLoginState(correlationId, cancellationToken));
    }

    [Fact]
    public async Task RemovedStateIsNotFound()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisCorrelationStateCache cache = await CreateCache();
        Guid correlationId = Guid.NewGuid();

        await cache.AddOAuthLoginState(correlationId, LoginState(correlationId), cancellationToken);
        await cache.RemoveCorrelationState(correlationId, cancellationToken);

        Assert.Null(await cache.PeekOAuthLoginState(correlationId, cancellationToken));
    }

    [Fact]
    public async Task CachesWithDifferentInstanceNamesDoNotShareState()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        RedisCorrelationStateCache first = await CreateCache();
        RedisCorrelationStateCache second = await CreateCache();
        Guid correlationId = Guid.NewGuid();

        await first.AddOAuthLoginState(correlationId, LoginState(correlationId), cancellationToken);

        Assert.Null(await second.TakeOAuthLoginState(correlationId, cancellationToken));
        Assert.NotNull(await first.PeekOAuthLoginState(correlationId, cancellationToken));
    }

    [Fact]
    public async Task StoringAndRetrievalEventsTransformTheStoredState()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        string instanceName = RedisTestServer.UniqueInstanceName();
        RedisCorrelationStateCache cache = await CreateCache(instanceName);
        cache.Events = new CorrelationStateCacheEvents
        {
            OnStoring = context =>
            {
                context.ReplaceState(Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(context.State)));
                return Task.CompletedTask;
            },
            OnRetrieved = context =>
            {
                context.ReplaceState(System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(context.State)));
                return Task.CompletedTask;
            }
        };
        Guid correlationId = Guid.NewGuid();
        OAuthLoginState state = LoginState(correlationId);

        await cache.AddOAuthLoginState(correlationId, state, cancellationToken);

        RedisCorrelationStateCache withoutEvents = await CreateCache(instanceName);

        Assert.Null(await withoutEvents.PeekOAuthLoginState(correlationId, cancellationToken));
        Assert.Equal(state, await cache.TakeOAuthLoginState(correlationId, cancellationToken));
    }

    [Fact]
    public async Task ANonPositiveTimeToLiveIsRejected()
    {
        ConnectionMultiplexer connection = await Connect();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new RedisCorrelationStateCache(connection, entryTimeToLive: TimeSpan.Zero));
    }
}

public sealed class RedisCorrelationStateCacheStandaloneTests : RedisCorrelationStateCacheTests
{
    protected override Task<ConnectionMultiplexer> Connect() => RedisTestServer.Standalone;
}

public sealed class RedisCorrelationStateCacheClusterTests : RedisCorrelationStateCacheTests
{
    protected override Task<ConnectionMultiplexer> Connect() => RedisTestServer.Cluster;
}