// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.Metrics;
using System.Security.Claims;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.AtProto.Events;
using idunno.Bluesky.AspNet.Authentication.Events;

using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;

namespace idunno.Bluesky.AspNet.Authentication.Test;

/// <summary>
/// The behaviour every <see cref="IIdentityStore"/> implementation in the package is expected to share.
/// </summary>
public abstract class IdentityStoreTests
{
    protected abstract IIdentityStore CreateStore();

    protected abstract IIdentityStore CreateStore(IMeterFactory meterFactory);

    [Fact]
    public async Task StoredOAuthCredentialsPreserveTheOriginalClientRequestedScopeAndSigningKey()
    {
        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();
        DateTimeOffset expiry = new(2030, 1, 1, 0, 0, 0, TimeSpan.Zero);
        DPoPAccessCredentials credentials = new(
            new Uri("https://service.test/"),
            TestData.Jwt(did),
            "refreshToken",
            "proofKey",
            "nonce",
            did,
            expiry)
        {
            OAuthClientId = "http://localhost?scope=atproto",
            RequestedScope = "atproto",
            GrantedScope = "atproto repo:app.bsky.feed.post",
            ClientSigningKeyId = "signing-key",
            DPoPNonces = new Dictionary<string, string>
            {
                ["https://service.test"] = "pds-nonce",
                ["https://auth.test"] = "auth-nonce"
            }
        };

        Guid recordKey = await store.Add(IIdentityStore.BuildClaimsIdentity(credentials), TestContext.Current.CancellationToken);
        ClaimsIdentity? identity = await store.GetIdentity(recordKey, TestContext.Current.CancellationToken);

        Assert.NotNull(identity);
        Assert.True(AtProtoCredential.TryCreate(identity, out DPoPAccessCredentials? restored));
        Assert.NotNull(restored);
        Assert.Equal(credentials.OAuthClientId, restored.OAuthClientId);
        Assert.Equal(credentials.RequestedScope, restored.RequestedScope);
        Assert.Equal(credentials.GrantedScope, restored.GrantedScope);
        Assert.Equal(expiry, restored.ExpiresOn);
        Assert.Equal(credentials.ClientSigningKeyId, restored.ClientSigningKeyId);
        Assert.Equal(credentials.DPoPNonces, restored.DPoPNonces);
    }

    [Fact]
    public async Task IdentityStoreOperationsAreTimedAndTaggedWithTheOperationTheyMeasure()
    {
        // Every authenticated request reads the store, so its latency is added to the application's. A single
        // untagged duration would hide a slow write behind a fast read.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        ServiceCollection serviceCollection = new();
        serviceCollection.AddMetrics();
        using ServiceProvider services = serviceCollection.BuildServiceProvider();

        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        var collector = new MetricCollector<double>(
            meterFactory,
            BlueskyAuthenticationMetrics.MeterName,
            "idunno.bluesky.aspnet.authentication.identitystore.operations.duration");

        IIdentityStore store = CreateStore(meterFactory);
        Did did = TestData.NewDid();

        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);
        await store.GetIdentity(recordKey, cancellationToken);
        ClaimsIdentity replacement = IdentityStoreClaims.ForNewRecord(TestData.ClaimsIdentity(did, accessToken: "updated"), recordKey);
        await store.TryUpdate(recordKey, 0, replacement, cancellationToken);
        await store.Remove(recordKey, cancellationToken);

        IReadOnlyList<CollectedMeasurement<double>> measurements = collector.GetMeasurementSnapshot();

        // An update is a store in terms of what it does, so it would be easy to record it as an add and leave the two
        // indistinguishable.
        Assert.Equal(
            [
                BlueskyAuthenticationMetrics.IdentityStoreOperationAdd,
                BlueskyAuthenticationMetrics.IdentityStoreOperationGet,
                BlueskyAuthenticationMetrics.IdentityStoreOperationUpdate,
                BlueskyAuthenticationMetrics.IdentityStoreOperationRemove,
            ],
            measurements.Select(measurement => measurement.Tags[BlueskyAuthenticationMetrics.IdentityStoreOperationTagName]));

        Assert.All(measurements, measurement => Assert.InRange(measurement.Value, 0, 60));
    }

    [Fact]
    public async Task AGetWhichFindsNothingIsStillTimed()
    {
        // A store which has started failing answers misses, so timing only the hits would hide it going slow.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        ServiceCollection serviceCollection = new();
        serviceCollection.AddMetrics();
        using ServiceProvider services = serviceCollection.BuildServiceProvider();

        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        var collector = new MetricCollector<double>(
            meterFactory,
            BlueskyAuthenticationMetrics.MeterName,
            "idunno.bluesky.aspnet.authentication.identitystore.operations.duration");

        IIdentityStore store = CreateStore(meterFactory);

        Assert.Null(await store.GetIdentity(Guid.NewGuid(), cancellationToken));

        CollectedMeasurement<double> measurement = Assert.Single(collector.GetMeasurementSnapshot());

        Assert.Equal(
            BlueskyAuthenticationMetrics.IdentityStoreOperationGet,
            measurement.Tags[BlueskyAuthenticationMetrics.IdentityStoreOperationTagName]);
    }

    [Fact]
    public async Task GetIdentityTagsAnUnprotectableEntryAsAnIdentityStoreFailure()
    {
        // Correlation cookie failures land on the same counter, so without the tag an operator cannot tell a rolled
        // data protection key in the identity store from one in the sign-in path.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        ServiceCollection serviceCollection = new();
        serviceCollection.AddMetrics();
        using ServiceProvider services = serviceCollection.BuildServiceProvider();

        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        var collector = new MetricCollector<long>(
            meterFactory,
            BlueskyAuthenticationMetrics.MeterName,
            "idunno.bluesky.aspnet.authentication.dataprotection.failures.total");

        IIdentityStore store = CreateStore(meterFactory);
        Did did = TestData.NewDid();

        store.Events = new DataProtectingIdentityStoreEvents(new EphemeralDataProtectionProvider());
        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);

        store.Events = new DataProtectingIdentityStoreEvents(new EphemeralDataProtectionProvider());
        Assert.Null(await store.GetIdentity(recordKey, cancellationToken));

        CollectedMeasurement<long> measurement = Assert.Single(collector.GetMeasurementSnapshot());

        Assert.Equal(1, measurement.Value);
        Assert.True(measurement.ContainsTags(BlueskyAuthenticationMetrics.DataProtectionSourceTagName));
        Assert.Equal(
            BlueskyAuthenticationMetrics.DataProtectionSourceIdentityStore,
            measurement.Tags[BlueskyAuthenticationMetrics.DataProtectionSourceTagName]);
    }

    [Fact]
    public async Task AddThenGetIdentityRoundTripsTheClaims()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did, accessToken: "the-access-token"), cancellationToken);

        ClaimsIdentity? retrieved = await store.GetIdentity(recordKey, cancellationToken);

        Assert.NotNull(retrieved);
        Assert.Equal("Bluesky", retrieved.AuthenticationType);
        Assert.Equal(did.ToString(), retrieved.FindFirst(AtProtoClaims.Did)?.Value);
        Assert.Equal("the-access-token", retrieved.FindFirst(AtProtoClaims.AccessToken)?.Value);
        Assert.Equal("refresh-token", retrieved.FindFirst(AtProtoClaims.RefreshToken)?.Value);
        Assert.Equal("https://bsky.social", retrieved.FindFirst(AtProtoClaims.Did)?.Issuer);
    }

    [Fact]
    public async Task GetIdentityReturnsNullForARecordKeyWhichWasNeverStored()
    {
        IIdentityStore store = CreateStore();

        Assert.Null(await store.GetIdentity(Guid.NewGuid(), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AddThrowsWhenTheIdentityIsNull()
    {
        IIdentityStore store = CreateStore();

        await Assert.ThrowsAsync<ArgumentNullException>(
            () => store.Add(null!, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-did")]
    [InlineData("did:")]
    [InlineData("urn:atproto:did")]
    public async Task AddThrowsWhenTheDidClaimIsMissingOrInvalid(string? didClaimValue)
    {
        IIdentityStore store = CreateStore();

        List<Claim> claims = [new Claim(AtProtoClaims.AccessToken, "access-token")];

        if (didClaimValue is not null)
        {
            claims.Add(new Claim(AtProtoClaims.Did, didClaimValue));
        }

        await Assert.ThrowsAsync<ArgumentException>(
            () => store.Add(new ClaimsIdentity(claims, "Bluesky"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RemoveRemovesTheStoredIdentity()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);
        Assert.NotNull(await store.GetIdentity(recordKey, cancellationToken));

        await store.Remove(recordKey, cancellationToken);

        Assert.Null(await store.GetIdentity(recordKey, cancellationToken));
    }

    [Fact]
    public async Task TryUpdateReplacesTheStoredIdentityWhenItsRevisionMatches()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did, accessToken: "first-token"), cancellationToken);
        ClaimsIdentity replacement = IdentityStoreClaims.ForNewRecord(TestData.ClaimsIdentity(did, accessToken: "second-token"), recordKey);
        Assert.True(await store.TryUpdate(recordKey, 0, replacement, cancellationToken));

        ClaimsIdentity? retrieved = await store.GetIdentity(recordKey, cancellationToken);

        Assert.NotNull(retrieved);
        Assert.Equal("second-token", retrieved.FindFirst(AtProtoClaims.AccessToken)?.Value);
    }

    [Fact]
    public async Task GetIdentityRethrowsWhenTheCancellationTokenIsCancelled()
    {
        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), TestContext.Current.CancellationToken);

        using CancellationTokenSource cancellationTokenSource = new();
        await cancellationTokenSource.CancelAsync();

        // A cancelled request must not look like a user whose identity has gone from the store.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => store.GetIdentity(recordKey, cancellationTokenSource.Token));
    }

    [Fact]
    public async Task GetIdentityReturnsNullWhenTheStoredIdentityIsCorrupt()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        store.Events = new IdentityStoreEvents
        {
            OnStoring = context =>
            {
                context.ReplaceIdentity([0x01, 0x02, 0x03]);
                return Task.CompletedTask;
            }
        };

        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);

        Assert.Null(await store.GetIdentity(recordKey, cancellationToken));
    }

    [Fact]
    public async Task StoringEventSeesTheIdentityBeforeItIsProtectedAndRetrievalSeesItAfterItIsUnprotected()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        byte[]? seenWhenStoring = null;
        byte[]? seenWhenRetrieved = null;

        store.Events = new DataProtectingIdentityStoreEvents(new EphemeralDataProtectionProvider())
        {
            OnStoring = context =>
            {
                seenWhenStoring = context.Identity.ToArray();
                return Task.CompletedTask;
            },
            OnRetrieved = context =>
            {
                seenWhenRetrieved = context.Identity.ToArray();
                return Task.CompletedTask;
            }
        };

        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);
        ClaimsIdentity? retrieved = await store.GetIdentity(recordKey, cancellationToken);

        Assert.NotNull(retrieved);
        Assert.NotNull(seenWhenStoring);
        Assert.NotNull(seenWhenRetrieved);

        // Protection is the outermost layer, so a user's delegates see the same plaintext on both legs.
        Assert.Equal(seenWhenStoring, seenWhenRetrieved);
    }

    [Fact]
    public async Task GetIdentityRemovesTheEntryWhenItCannotBeUnprotected()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        IdentityStoreEvents readable = new DataProtectingIdentityStoreEvents(new EphemeralDataProtectionProvider());

        store.Events = readable;
        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);
        Assert.NotNull(await store.GetIdentity(recordKey, cancellationToken));

        // A different provider means a different key ring, which is what a rolled or lost key looks like to the store.
        store.Events = new DataProtectingIdentityStoreEvents(new EphemeralDataProtectionProvider());
        Assert.Null(await store.GetIdentity(recordKey, cancellationToken));

        // The unreadable entry should have been dropped rather than left for every subsequent request to fail on,
        // so even the events which could read it a moment ago no longer find anything.
        store.Events = readable;
        Assert.Null(await store.GetIdentity(recordKey, cancellationToken));
    }

    [Fact]
    public async Task StartRefreshReturnsATokenWhenNoRefreshIsInProgress()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);
        Assert.False(await store.IsRefreshing(recordKey, cancellationToken));

        string? refreshLockToken = await store.StartRefresh(recordKey, cancellationToken);

        Assert.NotNull(refreshLockToken);
        Assert.NotEmpty(refreshLockToken);
        Assert.True(await store.IsRefreshing(recordKey, cancellationToken));
    }

    [Fact]
    public async Task StartRefreshIsDeniedWhileARefreshIsAlreadyInProgress()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        // AT Proto refresh tokens are single use, so a second caller allowed in would spend a token the first
        // caller has already consumed.
        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);
        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));
        Assert.Null(await store.StartRefresh(recordKey, cancellationToken));
    }

    [Fact]
    public async Task EndRefreshReleasesTheLockWhenTheTokenMatches()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);
        string? refreshLockToken = await store.StartRefresh(recordKey, cancellationToken);
        await store.EndRefresh(recordKey, refreshLockToken, cancellationToken);

        Assert.False(await store.IsRefreshing(recordKey, cancellationToken));
        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("a-token-belonging-to-somebody-else")]
    public async Task EndRefreshDoesNotReleaseALockItDoesNotOwn(string? refreshLockToken)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        Guid recordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);
        Assert.NotNull(await store.StartRefresh(recordKey, cancellationToken));

        await store.EndRefresh(recordKey, refreshLockToken, cancellationToken);

        Assert.True(await store.IsRefreshing(recordKey, cancellationToken));
    }

    [Fact]
    public async Task RefreshLocksAreHeldPerSignInRecord()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();

        Guid firstRecordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);
        Guid secondRecordKey = await store.Add(TestData.ClaimsIdentity(did), cancellationToken);

        Assert.NotNull(await store.StartRefresh(firstRecordKey, cancellationToken));
        Assert.NotNull(await store.StartRefresh(secondRecordKey, cancellationToken));
        Assert.True(await store.IsRefreshing(firstRecordKey, cancellationToken));
    }

    [Fact]
    public async Task TryUpdateCredentialsDoesNotOverwriteAnIdentityAnotherRequestHasAlreadyRefreshed()
    {
        // A request which only picks up a nonce can carry credentials another request has already superseded.
        // Writing those back would restore a refresh token the service has spent.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();
        Uri service = new("https://bsky.social");

        DPoPAccessCredentials refreshed = new(
            service: service,
            accessToken: TestData.Jwt(did, TimeSpan.FromHours(2)),
            refreshToken: "refresh-token-from-the-refresh",
            dPoPProofKey: "proof-key",
            dPoPNonce: "nonce-from-the-refresh",
            did: did,
            expiresOn: new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));

        DPoPAccessCredentials superseded = new(
            service: service,
            accessToken: TestData.Jwt(did, TimeSpan.FromHours(1)),
            refreshToken: "refresh-token-the-service-has-spent",
            dPoPProofKey: "proof-key",
            dPoPNonce: "nonce-rotated-on-the-in-flight-request",
            did: did,
            expiresOn: new DateTimeOffset(2029, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Guid recordKey = await store.Add(IIdentityStore.BuildClaimsIdentity(superseded), cancellationToken);
        Assert.True(await store.TryUpdateCredentials(recordKey, 0, refreshed, cancellationToken: cancellationToken));
        Assert.False(await store.TryUpdateCredentials(recordKey, 0, superseded, cancellationToken: cancellationToken));

        ClaimsIdentity? stored = await store.GetIdentity(recordKey, cancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(refreshed.RefreshToken, stored.FindFirst(AtProtoClaims.RefreshToken)?.Value);
        Assert.Equal(refreshed.AccessToken, stored.FindFirst(AtProtoClaims.AccessToken)?.Value);
    }

    [Fact]
    public async Task TryUpdateCredentialsStoresCredentialsWhenTheRevisionMatches()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();
        Uri service = new("https://bsky.social");

        DPoPAccessCredentials stale = new(
            service: service,
            accessToken: TestData.Jwt(did, TimeSpan.FromHours(1)),
            refreshToken: "refresh-token-about-to-be-spent",
            dPoPProofKey: "proof-key",
            dPoPNonce: "nonce",
            did: did,
            expiresOn: new DateTimeOffset(2029, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Guid recordKey = await store.Add(IIdentityStore.BuildClaimsIdentity(stale), cancellationToken);

        DPoPAccessCredentials refreshed = new(
            service: service,
            accessToken: TestData.Jwt(did, TimeSpan.FromHours(2)),
            refreshToken: "refresh-token-from-the-refresh",
            dPoPProofKey: "proof-key",
            dPoPNonce: "nonce-from-the-refresh",
            did: did,
            expiresOn: new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));

        Assert.True(await store.TryUpdateCredentials(recordKey, 0, refreshed, cancellationToken: cancellationToken));

        ClaimsIdentity? stored = await store.GetIdentity(recordKey, cancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(refreshed.RefreshToken, stored.FindFirst(AtProtoClaims.RefreshToken)?.Value);
        Assert.Equal(refreshed.AccessToken, stored.FindFirst(AtProtoClaims.AccessToken)?.Value);
        Assert.Equal(refreshed.DPoPNonce, stored.FindFirst(AtProtoClaims.DPoPNonce)?.Value);
    }

    private static DPoPAccessCredentials CredentialsFor(Did did, string accessToken, string refreshToken, string nonce) => new(
        service: new Uri("https://bsky.social"),
        accessToken: accessToken,
        refreshToken: refreshToken,
        dPoPProofKey: "proof-key",
        dPoPNonce: nonce,
        did: did,
        expiresOn: new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task ARefreshIsStoredWhenANonceOnlyUpdateCommitsFirst()
    {
        // The nonce update advances the revision without replacing the token pair the refresh rotated. Discarding the
        // refresh would leave its now spent refresh token in the store.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();
        string accessToken = TestData.Jwt(did, TimeSpan.FromHours(1));
        DPoPAccessCredentials original = CredentialsFor(did, accessToken, "refresh-token-being-rotated", "nonce");

        Guid recordKey = await store.Add(IIdentityStore.BuildClaimsIdentity(original), cancellationToken);
        ClaimsIdentity? beforeRefresh = await store.GetIdentity(recordKey, cancellationToken);
        Assert.NotNull(beforeRefresh);

        Assert.True(await store.TryUpdateCredentials(
            recordKey,
            0,
            CredentialsFor(did, accessToken, "refresh-token-being-rotated", "nonce-from-another-agent"),
            cancellationToken: cancellationToken));

        DPoPAccessCredentials rotated = CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(2)), "rotated-refresh-token", "nonce-from-the-refresh");
        long? revision = await IdentityStoreCredentialUpdateHandler.TryApply(
            store,
            recordKey,
            expectedRevision: 0,
            bases: [CredentialLineage.FromIdentity(beforeRefresh)],
            credentials: rotated,
            missingExpiryFallback: DateTimeOffset.UnixEpoch,
            cancellationToken: cancellationToken);

        ClaimsIdentity? stored = await store.GetIdentity(recordKey, cancellationToken);

        Assert.Equal(2, revision);
        Assert.NotNull(stored);
        Assert.Equal(rotated.RefreshToken, stored.FindFirst(AtProtoClaims.RefreshToken)?.Value);
        Assert.Equal(rotated.AccessToken, stored.FindFirst(AtProtoClaims.AccessToken)?.Value);
    }

    [Fact]
    public async Task ARefreshIsDiscardedWhenAnotherRefreshReplacedTheTokensFirst()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();
        DPoPAccessCredentials original = CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(1)), "refresh-token-being-rotated", "nonce");

        Guid recordKey = await store.Add(IIdentityStore.BuildClaimsIdentity(original), cancellationToken);
        ClaimsIdentity? beforeRefresh = await store.GetIdentity(recordKey, cancellationToken);
        Assert.NotNull(beforeRefresh);

        DPoPAccessCredentials winner = CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(3)), "refresh-token-from-the-winner", "winner-nonce");
        Assert.True(await store.TryUpdateCredentials(recordKey, 0, winner, cancellationToken: cancellationToken));

        long? revision = await IdentityStoreCredentialUpdateHandler.TryApply(
            store,
            recordKey,
            expectedRevision: 0,
            bases: [CredentialLineage.FromIdentity(beforeRefresh)],
            credentials: CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(2)), "refresh-token-from-the-loser", "loser-nonce"),
            missingExpiryFallback: DateTimeOffset.UnixEpoch,
            cancellationToken: cancellationToken);

        ClaimsIdentity? stored = await store.GetIdentity(recordKey, cancellationToken);

        Assert.Null(revision);
        Assert.NotNull(stored);
        Assert.Equal(winner.RefreshToken, stored.FindFirst(AtProtoClaims.RefreshToken)?.Value);
    }

    [Fact]
    public async Task CredentialCallbacksCreatedFromTheSameSnapshotDoNotDiscardEachOthersRotations()
    {
        // The agent factory creates every agent in a request from the same principal, so a later agent's snapshot is
        // stale once an earlier agent has persisted a nonce.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore store = CreateStore();
        Did did = TestData.NewDid();
        Uri service = new("https://bsky.social");
        string accessToken = TestData.Jwt(did, TimeSpan.FromHours(1));
        DPoPAccessCredentials original = CredentialsFor(did, accessToken, "refresh-token-being-rotated", "nonce");

        Guid recordKey = await store.Add(IIdentityStore.BuildClaimsIdentity(original), cancellationToken);
        ClaimsIdentity? snapshot = await store.GetIdentity(recordKey, cancellationToken);
        Assert.NotNull(snapshot);

        Func<CredentialsUpdatedEventArgs, CancellationToken, Task> firstAgent =
            IdentityStoreCredentialUpdateHandler.Create(store, snapshot, TimeProvider.System);
        Func<CredentialsUpdatedEventArgs, CancellationToken, Task> secondAgent =
            IdentityStoreCredentialUpdateHandler.Create(store, snapshot, TimeProvider.System);

        await firstAgent(
            new CredentialsUpdatedEventArgs(did, service, CredentialsFor(did, accessToken, "refresh-token-being-rotated", "first-agent-nonce")),
            cancellationToken);

        DPoPAccessCredentials rotated = CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(2)), "rotated-refresh-token", "second-agent-nonce");
        await secondAgent(new CredentialsUpdatedEventArgs(did, service, rotated), cancellationToken);

        // The first agent still holds the spent token pair, so its next nonce update must not restore it.
        await firstAgent(
            new CredentialsUpdatedEventArgs(did, service, CredentialsFor(did, accessToken, "refresh-token-being-rotated", "stale-nonce")),
            cancellationToken);

        ClaimsIdentity? stored = await store.GetIdentity(recordKey, cancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(rotated.RefreshToken, stored.FindFirst(AtProtoClaims.RefreshToken)?.Value);
        Assert.Equal(rotated.AccessToken, stored.FindFirst(AtProtoClaims.AccessToken)?.Value);
        Assert.Equal(rotated.DPoPNonce, stored.FindFirst(AtProtoClaims.DPoPNonce)?.Value);
    }

    [Fact]
    public async Task ARefreshIsStoredWhenMoreNonceOnlyUpdatesCommitFirstThanAFixedRetryLimitWouldAllow()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore inner = CreateStore();
        Did did = TestData.NewDid();
        string accessToken = TestData.Jwt(did, TimeSpan.FromHours(1));
        DPoPAccessCredentials original = CredentialsFor(did, accessToken, "refresh-token-being-rotated", "nonce");

        Guid recordKey = await inner.Add(IIdentityStore.BuildClaimsIdentity(original), cancellationToken);
        ClaimsIdentity? beforeRefresh = await inner.GetIdentity(recordKey, cancellationToken);
        Assert.NotNull(beforeRefresh);

        const int competingNonceWrites = 10;
        int nonceWrites = 0;
        InterceptingIdentityStore store = new(inner)
        {
            BeforeUpdate = async (key, cancel) =>
            {
                if (nonceWrites < competingNonceWrites)
                {
                    nonceWrites++;
                    ClaimsIdentity? current = await inner.GetIdentity(key, cancel);
                    Assert.True(await inner.TryUpdateCredentials(
                        key,
                        IdentityStoreClaims.GetRevision(current!),
                        CredentialsFor(did, accessToken, "refresh-token-being-rotated", $"competing-nonce-{nonceWrites}"),
                        cancellationToken: cancel));
                }
            }
        };

        DPoPAccessCredentials rotated = CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(2)), "rotated-refresh-token", "nonce-from-the-refresh");
        long? revision = await IdentityStoreCredentialUpdateHandler.TryApply(
            store,
            recordKey,
            expectedRevision: 0,
            bases: [CredentialLineage.FromIdentity(beforeRefresh)],
            credentials: rotated,
            missingExpiryFallback: DateTimeOffset.UnixEpoch,
            cancellationToken: cancellationToken);

        ClaimsIdentity? stored = await inner.GetIdentity(recordKey, cancellationToken);

        Assert.Equal(competingNonceWrites + 1, revision);
        Assert.NotNull(stored);
        Assert.Equal(rotated.RefreshToken, stored.FindFirst(AtProtoClaims.RefreshToken)?.Value);
    }

    [Fact]
    public async Task ACallbackWhoseWriteCommittedBeforeFailingStoresItsNextRotation()
    {
        // A store can apply a write and then throw, for example when a network call times out after the server applied it.
        // The next rotation descends from the credentials which were stored, not from the ones the callback last confirmed.
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore inner = CreateStore();
        Did did = TestData.NewDid();
        Uri service = new("https://bsky.social");
        DPoPAccessCredentials original = CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(1)), "first-refresh-token", "nonce");

        Guid recordKey = await inner.Add(IIdentityStore.BuildClaimsIdentity(original), cancellationToken);
        ClaimsIdentity? snapshot = await inner.GetIdentity(recordKey, cancellationToken);
        Assert.NotNull(snapshot);

        InterceptingIdentityStore store = new(inner) { ThrowAfterNextCommit = true };
        Func<CredentialsUpdatedEventArgs, CancellationToken, Task> callback =
            IdentityStoreCredentialUpdateHandler.Create(store, snapshot, TimeProvider.System);

        DPoPAccessCredentials committed = CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(2)), "second-refresh-token", "nonce-2");
        await Assert.ThrowsAsync<TimeoutException>(() => callback(new CredentialsUpdatedEventArgs(did, service, committed), cancellationToken));

        DPoPAccessCredentials next = CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(3)), "third-refresh-token", "nonce-3");
        await callback(new CredentialsUpdatedEventArgs(did, service, next), cancellationToken);

        ClaimsIdentity? stored = await inner.GetIdentity(recordKey, cancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(next.RefreshToken, stored.FindFirst(AtProtoClaims.RefreshToken)?.Value);
        Assert.Equal(next.AccessToken, stored.FindFirst(AtProtoClaims.AccessToken)?.Value);
    }

    [Fact]
    public async Task ACallbackWhoseWriteFailedDoesNotOverwriteAnUnrelatedRotation()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        IIdentityStore inner = CreateStore();
        Did did = TestData.NewDid();
        Uri service = new("https://bsky.social");
        DPoPAccessCredentials original = CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(1)), "first-refresh-token", "nonce");

        Guid recordKey = await inner.Add(IIdentityStore.BuildClaimsIdentity(original), cancellationToken);
        ClaimsIdentity? snapshot = await inner.GetIdentity(recordKey, cancellationToken);
        Assert.NotNull(snapshot);

        InterceptingIdentityStore store = new(inner) { ThrowAfterNextCommit = true };
        Func<CredentialsUpdatedEventArgs, CancellationToken, Task> callback =
            IdentityStoreCredentialUpdateHandler.Create(store, snapshot, TimeProvider.System);

        await Assert.ThrowsAsync<TimeoutException>(() => callback(
            new CredentialsUpdatedEventArgs(did, service, CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(2)), "second-refresh-token", "nonce-2")),
            cancellationToken));

        DPoPAccessCredentials winner = CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(4)), "refresh-token-from-another-caller", "winner-nonce");
        Assert.True(await inner.TryUpdateCredentials(recordKey, 1, winner, cancellationToken: cancellationToken));

        await callback(
            new CredentialsUpdatedEventArgs(did, service, CredentialsFor(did, TestData.Jwt(did, TimeSpan.FromHours(3)), "third-refresh-token", "nonce-3")),
            cancellationToken);

        ClaimsIdentity? stored = await inner.GetIdentity(recordKey, cancellationToken);

        Assert.NotNull(stored);
        Assert.Equal(winner.RefreshToken, stored.FindFirst(AtProtoClaims.RefreshToken)?.Value);
    }

    /// <summary>
    /// Wraps a store so tests can inject competing writes before an update, or fail an update after it has been applied.
    /// </summary>
    private sealed class InterceptingIdentityStore(IIdentityStore inner) : IIdentityStore
    {
        internal Func<Guid, CancellationToken, Task>? BeforeUpdate { get; init; }

        internal bool ThrowAfterNextCommit { get; set; }

        public IdentityStoreEvents Events
        {
            get => inner.Events;
            set => inner.Events = value;
        }

        public Task<Guid> Add(ClaimsIdentity claimsIdentity, CancellationToken cancellationToken = default) => inner.Add(claimsIdentity, cancellationToken);

        public Task<ClaimsIdentity?> GetIdentity(Guid recordKey, CancellationToken cancellationToken = default) => inner.GetIdentity(recordKey, cancellationToken);

        public Task Remove(Guid recordKey, CancellationToken cancellationToken = default) => inner.Remove(recordKey, cancellationToken);

        public async Task<bool> TryUpdate(Guid recordKey, long expectedRevision, ClaimsIdentity identity, CancellationToken cancellationToken = default)
        {
            if (BeforeUpdate is not null)
            {
                await BeforeUpdate(recordKey, cancellationToken);
            }

            bool updated = await inner.TryUpdate(recordKey, expectedRevision, identity, cancellationToken);
            if (updated && ThrowAfterNextCommit)
            {
                ThrowAfterNextCommit = false;
                throw new TimeoutException("The store applied the write but did not confirm it.");
            }

            return updated;
        }

        public Task<string?> StartRefresh(Guid recordKey, CancellationToken cancellationToken = default) => inner.StartRefresh(recordKey, cancellationToken);

        public Task<bool> EndRefresh(Guid recordKey, string? refreshLockToken, CancellationToken cancellationToken = default) =>
            inner.EndRefresh(recordKey, refreshLockToken, cancellationToken);

        public Task<bool> IsRefreshing(Guid recordKey, CancellationToken cancellationToken = default) => inner.IsRefreshing(recordKey, cancellationToken);
    }
}