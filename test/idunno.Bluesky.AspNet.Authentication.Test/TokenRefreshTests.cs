// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.Channels;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.AspNet.Authentication.Events;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;

namespace idunno.Bluesky.AspNet.Authentication.Test;

/// <summary>
/// Covers what <see cref="BlueskyAuthenticationHandler"/> does when the credentials it reads out of the identity store
/// have expired and a refresh is needed.
/// </summary>
/// <remarks>
/// <para>
///   A real refresh talks to the authorization server, so these tests drive the handler with a store which reports a
///   refresh is already under way. That is the path a second concurrent request takes, and it runs entirely against
///   the store without any network access.
/// </para>
/// </remarks>
public class TokenRefreshTests
{
    /// <summary>
    /// Creates clients for the loopback server used by refresh tests.
    /// </summary>
    private sealed class LoopbackHttpClientFactory(Uri endpoint) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new LoopbackHandler(endpoint));
    }

    /// <summary>
    /// Routes protected-resource discovery to the local HTTP server.
    /// </summary>
    private sealed class LoopbackHandler(Uri endpoint) : DelegatingHandler(new HttpClientHandler())
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.RequestUri = new Uri(endpoint, request.RequestUri!.PathAndQuery);

            return base.SendAsync(request, cancellationToken);
        }
    }

    private sealed class RefreshClock : TimeProvider
    {
        private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        private readonly Channel<bool> _waits = Channel.CreateUnbounded<bool>();

        public override DateTimeOffset GetUtcNow() => _clock.GetUtcNow();

        public override long GetTimestamp() => _clock.GetTimestamp();

        public override long TimestampFrequency => _clock.TimestampFrequency;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = _clock.CreateTimer(callback, state, dueTime, period);
            if (dueTime == TimeSpan.FromSeconds(1))
            {
                _waits.Writer.TryWrite(true);
            }

            return timer;
        }

        internal async Task AdvanceNextWait()
        {
            await WaitForNextWait();
            Advance();
        }

        internal Task<bool> WaitForNextWait() =>
            _waits.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        internal void Advance() => _clock.Advance(TimeSpan.FromSeconds(1));
    }

    /// <summary>
    /// An identity store which reports that a refresh is permanently in progress, so a request which needs a refresh
    /// takes the wait path rather than performing one.
    /// </summary>
    private sealed class RefreshingIdentityStore : IIdentityStore
    {
        private readonly ConcurrentDictionary<Guid, ClaimsIdentity> _identities = new();

        internal RefreshClock Clock { get; } = new();
        internal Guid LastRecordKey { get; private set; }

        /// <summary>
        /// Whether <see cref="IsRefreshing"/> reports a refresh is under way. When <see langword="false"/> the handler
        /// will try to take the refresh lock, which <see cref="StartRefresh"/> then denies.
        /// </summary>
        internal bool ReportRefreshInProgress { get; set; } = true;

        internal int StartRefreshCallCount => _startRefreshCallCount;

        private int _startRefreshCallCount;

        public IdentityStoreEvents Events { get; set; } = new();

        public Task<Guid> Add(ClaimsIdentity claimsIdentity, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(claimsIdentity);
            Guid recordKey = LastRecordKey = Guid.NewGuid();
            _identities[recordKey] = IdentityStoreClaims.ForNewRecord(claimsIdentity, recordKey);
            return Task.FromResult(recordKey);
        }

        public Task<ClaimsIdentity?> GetIdentity(Guid recordKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(_identities.TryGetValue(recordKey, out ClaimsIdentity? identity) ? identity : null);

        public Task Remove(Guid recordKey, CancellationToken cancellationToken = default)
        {
            _identities.TryRemove(recordKey, out _);
            return Task.CompletedTask;
        }

        public Task<bool> TryUpdate(Guid recordKey, long expectedRevision, ClaimsIdentity identity, CancellationToken cancellationToken = default)
        {
            if (!_identities.TryGetValue(recordKey, out ClaimsIdentity? current) ||
                IdentityStoreClaims.GetRevision(current) != expectedRevision ||
                IdentityStoreClaims.GetRecordKey(identity) != recordKey)
            {
                return Task.FromResult(false);
            }

            _identities[recordKey] = IdentityStoreClaims.WithRevision(identity, expectedRevision + 1);
            return Task.FromResult(true);
        }

        // The lock is never granted, so every request which needs a refresh ends up waiting for one it believes is
        // already running.
        public Task<string?> StartRefresh(Guid recordKey, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _startRefreshCallCount);
            ReportRefreshInProgress = true;
            return Task.FromResult<string?>(null);
        }

        public Task<bool> EndRefresh(Guid recordKey, string? refreshLockToken, CancellationToken cancellationToken = default) => Task.FromResult(true);

        public Task<bool> IsRefreshing(Guid recordKey, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(ReportRefreshInProgress);
        }

        internal async Task<HttpResponseMessage> ExhaustRefreshWaits(Task<HttpResponseMessage> request)
        {
            await Clock.AdvanceNextWait();
            await Clock.AdvanceNextWait();

            return await request.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }
    }

    private static ClaimsIdentity IdentityWithExpiredCredentials(Did did, TimeProvider timeProvider)
    {
        // The handler reads expiry from persisted response metadata, not from the opaque access token.
        List<Claim> claims =
        [
            new Claim(AtProtoClaims.Did, did, ClaimValueTypes.String, "https://bsky.social"),
            new Claim(AtProtoClaims.AccessToken, TestData.Jwt(did, TimeSpan.FromMinutes(-30), timeProvider), ClaimValueTypes.String, "https://bsky.social"),
            new Claim(AtProtoClaims.RefreshToken, TestData.Jwt(did, timeProvider: timeProvider), ClaimValueTypes.String, "https://bsky.social"),
            new Claim(AtProtoClaims.DPoPProof, "proof-key", ClaimValueTypes.String, "https://bsky.social"),
            new Claim(AtProtoClaims.DPoPNonce, "nonce", ClaimValueTypes.String, "https://bsky.social"),
            new Claim(AtProtoClaims.AccessTokenExpiresOn, timeProvider.GetUtcNow().AddMinutes(-30).ToString("O", CultureInfo.InvariantCulture), ClaimValueTypes.String, "https://bsky.social"),
        ];

        return new ClaimsIdentity(claims, AuthenticationTestHost.Scheme);
    }

    private static async Task<(AuthenticationTestHost Host, string Cookie, RefreshingIdentityStore Store)> HostNeedingARefresh(
        bool reportRefreshInProgress)
    {
        RefreshingIdentityStore store = new() { ReportRefreshInProgress = reportRefreshInProgress };

        AuthenticationTestHost host = await AuthenticationTestHost.Create(store, options =>
        {
            options.TimeProvider = store.Clock;
            options.MaxRefreshChecks = 2;
            options.RefreshCheckWait = TimeSpan.FromSeconds(1);
        });

        Did did = TestData.NewDid();

        // Sign in with unexpired credentials so the cookie is written, then swap the stored identity for one whose
        // credentials have expired. That is what the store looks like once a token ages out mid-session.
        string cookie = await host.SignInAndCaptureCookie(TestData.AuthenticatedClaimsIdentity(did, timeProvider: store.Clock));

        ClaimsIdentity expiredIdentity = IdentityStoreClaims.ForNewRecord(IdentityWithExpiredCredentials(did, store.Clock), store.LastRecordKey);
        Assert.True(await store.TryUpdate(store.LastRecordKey, 0, expiredIdentity, TestContext.Current.CancellationToken));

        return (host, cookie, store);
    }

    [Fact]
    public async Task ARequestWhichQueuesBehindARefreshAlreadyUnderWayIsCountedAsOrdinaryQueueing()
    {
        (AuthenticationTestHost host, string cookie, RefreshingIdentityStore store) = await HostNeedingARefresh(reportRefreshInProgress: true);

        await using (host)
        {
            var waits = new MetricCollector<long>(
                host.MeterFactory,
                BlueskyAuthenticationMetrics.MeterName,
                "idunno.bluesky.aspnet.authentication.tokenrefreshwaits.total");

            using HttpResponseMessage response = await store.ExhaustRefreshWaits(host.GetWithCookie("/test/authenticate", cookie));

            Assert.Equal(
                BlueskyAuthenticationMetrics.TokenRefreshWaitReasonRefreshInProgress,
                Assert.Single(waits.GetMeasurementSnapshot()).Tags[BlueskyAuthenticationMetrics.TokenRefreshWaitReasonTagName]);

            // A request which can see a refresh running does not try to take the lock.
            Assert.Equal(0, store.StartRefreshCallCount);
        }
    }

    [Fact]
    public async Task ARequestWhichLosesTheRaceForTheRefreshLockIsCountedAsContention()
    {
        // Ordinary queueing and genuine contention both end up waiting, but only the second says requests are arriving
        // closely enough together to collide, which is what a shared refresh lock is there to handle.
        (AuthenticationTestHost host, string cookie, RefreshingIdentityStore store) = await HostNeedingARefresh(reportRefreshInProgress: false);

        await using (host)
        {
            var waits = new MetricCollector<long>(
                host.MeterFactory,
                BlueskyAuthenticationMetrics.MeterName,
                "idunno.bluesky.aspnet.authentication.tokenrefreshwaits.total");

            using HttpResponseMessage response = await store.ExhaustRefreshWaits(host.GetWithCookie("/test/authenticate", cookie));

            Assert.Equal(
                BlueskyAuthenticationMetrics.TokenRefreshWaitReasonLockDenied,
                Assert.Single(waits.GetMeasurementSnapshot()).Tags[BlueskyAuthenticationMetrics.TokenRefreshWaitReasonTagName]);

            Assert.Equal(1, store.StartRefreshCallCount);
        }
    }

    [Fact]
    public async Task AWaitForARefreshWhichNeverFinishesKeepsTheSignInAndMarksTheRequest()
    {
        (AuthenticationTestHost host, string cookie, RefreshingIdentityStore store) = await HostNeedingARefresh(reportRefreshInProgress: true);

        await using (host)
        {
            var outcomes = new MetricCollector<long>(
                host.MeterFactory,
                BlueskyAuthenticationMetrics.MeterName,
                "idunno.bluesky.aspnet.authentication.authentications.total");

            using HttpResponseMessage response = await store.ExhaustRefreshWaits(host.GetWithCookie("/test/authenticate", cookie));

            string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("succeeded=True", body, StringComparison.Ordinal);
            Assert.Contains("refreshFailed=True", body, StringComparison.Ordinal);

            Assert.Equal(
                "success",
                Assert.Single(outcomes.GetMeasurementSnapshot()).Tags[BlueskyAuthenticationMetrics.AuthenticationResultTagName]);
            Assert.NotNull(await store.GetIdentity(store.LastRecordKey, TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task ARefreshWhichFinishesWithoutNewCredentialsMarksTheWaitingRequest()
    {
        (AuthenticationTestHost host, string cookie, RefreshingIdentityStore store) = await HostNeedingARefresh(reportRefreshInProgress: true);

        await using (host)
        {
            Task<HttpResponseMessage> authenticate = host.GetWithCookie("/test/authenticate", cookie);

            // The other request's refresh finishes, having failed to store new credentials.
            await store.Clock.WaitForNextWait();
            store.ReportRefreshInProgress = false;
            store.Clock.Advance();

            using HttpResponseMessage response = await authenticate.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            Assert.Contains("succeeded=True", body, StringComparison.Ordinal);
            Assert.Contains("refreshFailed=True", body, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task TheTimeARequestSpendsWaitingForARefreshIsRecorded()
    {
        (AuthenticationTestHost host, string cookie, RefreshingIdentityStore store) = await HostNeedingARefresh(reportRefreshInProgress: true);

        await using (host)
        {
            var duration = new MetricCollector<double>(
                host.MeterFactory,
                BlueskyAuthenticationMetrics.MeterName,
                "idunno.bluesky.aspnet.authentication.tokenrefreshwaits.duration");

            using HttpResponseMessage response = await store.ExhaustRefreshWaits(host.GetWithCookie("/test/authenticate", cookie));

            // The histogram uses elapsed execution time, independently of the clock scheduling the checks.
            Assert.True(Assert.Single(duration.GetMeasurementSnapshot()).Value > 0);
        }
    }

    [Fact]
    public async Task ARefreshWhichCompletesWhileTheRequestIsWaitingIsPickedUpFromTheStore()
    {
        // The refresh finishing between the handler deciding to wait and its next check must not fail the request,
        // because the credentials it needs are sitting in the store.
        RefreshingIdentityStore store = new() { ReportRefreshInProgress = true };

        await using AuthenticationTestHost host = await AuthenticationTestHost.Create(store, options =>
        {
            options.TimeProvider = store.Clock;
            options.MaxRefreshChecks = 2;
            options.RefreshCheckWait = TimeSpan.FromSeconds(1);
        });

        Did did = TestData.NewDid();
        string cookie = await host.SignInAndCaptureCookie(TestData.AuthenticatedClaimsIdentity(did, timeProvider: store.Clock));
        Guid recordKey = store.LastRecordKey;

        ClaimsIdentity expiredIdentity = IdentityStoreClaims.ForNewRecord(IdentityWithExpiredCredentials(did, store.Clock), recordKey);
        Assert.True(await store.TryUpdate(recordKey, 0, expiredIdentity, TestContext.Current.CancellationToken));

        // Let the request reach the point where it decides to wait, then complete the refresh underneath it.
        Task<HttpResponseMessage> authenticate = host.GetWithCookie("/test/authenticate", cookie);

        await store.Clock.WaitForNextWait();
        ClaimsIdentity refreshedIdentity = IdentityStoreClaims.ForNewRecord(
            TestData.AuthenticatedClaimsIdentity(did, timeProvider: store.Clock),
            recordKey);
        Assert.True(await store.TryUpdate(recordKey, 1, refreshedIdentity, TestContext.Current.CancellationToken));
        store.ReportRefreshInProgress = false;
        store.Clock.Advance();

        using HttpResponseMessage response = await authenticate.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("succeeded=True", body, StringComparison.Ordinal);
        Assert.Contains("refreshFailed=False", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnIdentityWhichDisappearsWhileARefreshIsWaitedOnIsCountedAsAStoreMiss()
    {
        RefreshingIdentityStore store = new() { ReportRefreshInProgress = true };

        await using AuthenticationTestHost host = await AuthenticationTestHost.Create(store, options =>
        {
            options.TimeProvider = store.Clock;
            options.MaxRefreshChecks = 2;
            options.RefreshCheckWait = TimeSpan.FromSeconds(1);
        });

        Did did = TestData.NewDid();
        string cookie = await host.SignInAndCaptureCookie(TestData.AuthenticatedClaimsIdentity(did, timeProvider: store.Clock));
        Guid recordKey = store.LastRecordKey;

        ClaimsIdentity expiredIdentity = IdentityStoreClaims.ForNewRecord(IdentityWithExpiredCredentials(did, store.Clock), recordKey);
        Assert.True(await store.TryUpdate(recordKey, 0, expiredIdentity, TestContext.Current.CancellationToken));

        var misses = new MetricCollector<long>(
            host.MeterFactory,
            BlueskyAuthenticationMetrics.MeterName,
            "idunno.bluesky.aspnet.authentication.identitystore.misses.total");

        Task<HttpResponseMessage> authenticate = host.GetWithCookie("/test/authenticate", cookie);

        await store.Clock.WaitForNextWait();
        // The refresh finishes, but the identity it should have stored is gone.
        await store.Remove(recordKey, TestContext.Current.CancellationToken);
        store.ReportRefreshInProgress = false;
        store.Clock.Advance();

        using HttpResponseMessage response = await authenticate.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(
            BlueskyAuthenticationMetrics.IdentityStoreMissPhaseTokenRefresh,
            Assert.Single(misses.GetMeasurementSnapshot()).Tags[BlueskyAuthenticationMetrics.IdentityStoreMissPhaseTagName]);
    }

    /// <summary>
    /// Runs an authorization server whose token endpoint always fails, and a host signed in with expired credentials
    /// issued by it, so the next authenticated request performs a refresh which fails.
    /// </summary>
    private sealed class FailingRefreshServer : IAsyncDisposable
    {
        private int _tokenRequests;

        private FailingRefreshServer(WebApplication app, AuthenticationTestHost host, string cookie, Guid recordKey, string refreshToken)
        {
            App = app;
            Host = host;
            Cookie = cookie;
            RecordKey = recordKey;
            RefreshToken = refreshToken;
        }

        private WebApplication App { get; }

        internal AuthenticationTestHost Host { get; }

        internal string Cookie { get; }

        internal Guid RecordKey { get; }

        internal string RefreshToken { get; }

        internal int TokenRequests => Volatile.Read(ref _tokenRequests);

        internal static async Task<FailingRefreshServer> Create(int statusCode, string error, IIdentityStore? identityStore = null)
        {
            using RSA rsa = RSA.Create(2048);
            JsonWebKey proofKey = JsonWebKeyConverter.ConvertFromSecurityKey(new RsaSecurityKey(rsa));
            proofKey.Alg = "PS256";
            string proofKeyJson = JsonSerializer.Serialize(proofKey);
            RSAParameters publicKey = rsa.ExportParameters(false);
            string signingKey = $$"""{"kty":"RSA","use":"sig","alg":"RS256","kid":"test","n":"{{Base64UrlEncoder.Encode(publicKey.Modulus!)}}","e":"{{Base64UrlEncoder.Encode(publicKey.Exponent!)}}"}""";

            WebApplicationBuilder builder = WebApplication.CreateBuilder();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Logging.ClearProviders();
            WebApplication app = builder.Build();
            FailingRefreshServer? server = null;
            app.MapGet("/.well-known/oauth-protected-resource", (HttpContext context) =>
                Results.Content($$"""{"authorization_servers":["{{context.Request.Scheme}}://{{context.Request.Host}}"]}""", "application/json"));
            app.MapGet("/.well-known/oauth-authorization-server", (HttpContext context) =>
            {
                string authority = $"{context.Request.Scheme}://{context.Request.Host}";
                return Results.Content($$"""
                    {
                      "issuer": "{{authority}}",
                      "authorization_endpoint": "{{authority}}/authorize",
                      "token_endpoint": "{{authority}}/token",
                      "jwks_uri": "{{authority}}/jwks",
                      "response_types_supported": ["code"],
                      "grant_types_supported": ["authorization_code", "refresh_token"]
                    }
                    """, "application/json");
            });
            app.MapGet("/jwks", () => Results.Content($$"""{"keys":[{{signingKey}}]}""", "application/json"));
            app.MapPost("/token", () =>
            {
                Interlocked.Increment(ref server!._tokenRequests);
                return Results.Json(new { error }, statusCode: statusCode);
            });
            await app.StartAsync(TestContext.Current.CancellationToken);

            FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            Uri service = new(app.Urls.Single());
            OAuthOptions oAuthOptions = new("http://localhost", new Uri("http://localhost/callback"))
            {
                AllowInsecureProtocols = true,
                AllowLoopback = true
            };
            AuthenticationTestHost host = await AuthenticationTestHost.Create(
                identityStore: identityStore,
                configureOptions: options => options.TimeProvider = time,
                httpClientFactory: new LoopbackHttpClientFactory(service),
                oAuthOptions: oAuthOptions);

            Did did = TestData.NewDid();
            DPoPAccessCredentials current = new(
                service: service,
                accessToken: "opaque-access-token",
                refreshToken: "opaque-refresh-token",
                dPoPProofKey: proofKeyJson,
                dPoPNonce: "nonce",
                did: did,
                expiresOn: time.GetUtcNow().AddHours(1))
            {
                GrantedScope = "atproto"
            };
            string cookie = await host.SignInAndCaptureCookie(IIdentityStore.BuildClaimsIdentity(current, AuthenticationTestHost.Scheme));
            Guid recordKey = host.RecordKeyFromCookie(cookie);

            DPoPAccessCredentials expired = new(
                service: service,
                accessToken: current.AccessToken,
                refreshToken: current.RefreshToken,
                dPoPProofKey: proofKeyJson,
                dPoPNonce: "nonce",
                did: did,
                expiresOn: time.GetUtcNow().AddMinutes(-30))
            {
                GrantedScope = "atproto"
            };
            ClaimsIdentity expiredIdentity = IdentityStoreClaims.ForNewRecord(
                IIdentityStore.BuildClaimsIdentity(expired, AuthenticationTestHost.Scheme),
                recordKey);
            Assert.True(await host.IdentityStore.TryUpdate(recordKey, 0, expiredIdentity, TestContext.Current.CancellationToken));

            server = new FailingRefreshServer(app, host, cookie, recordKey, expired.RefreshToken!);
            return server;
        }

        internal async Task<string> Authenticate()
        {
            using HttpResponseMessage response = await Host.GetWithCookie("/test/authenticate", Cookie);

            return await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            await Host.DisposeAsync();
            await App.DisposeAsync();
        }
    }

    /// <summary>
    /// An identity store which throws when a stored identity is read while a refresh lock is held, simulating a store which
    /// fails part way through a refresh.
    /// </summary>
    private sealed class FailingDuringRefreshIdentityStore : IIdentityStore
    {
        private readonly ConcurrentDictionary<Guid, ClaimsIdentity> _identities = new();
        private readonly ConcurrentDictionary<Guid, string> _locks = new();

        internal bool Fail { get; set; }

        public IdentityStoreEvents Events { get; set; } = new();

        public Task<Guid> Add(ClaimsIdentity claimsIdentity, CancellationToken cancellationToken = default)
        {
            Guid recordKey = Guid.NewGuid();
            _identities[recordKey] = IdentityStoreClaims.ForNewRecord(claimsIdentity, recordKey);
            return Task.FromResult(recordKey);
        }

        public Task<ClaimsIdentity?> GetIdentity(Guid recordKey, CancellationToken cancellationToken = default)
        {
            if (Fail && _locks.ContainsKey(recordKey))
            {
                throw new InvalidOperationException("The identity store is unavailable.");
            }

            return Task.FromResult(_identities.TryGetValue(recordKey, out ClaimsIdentity? identity) ? identity : null);
        }

        public Task Remove(Guid recordKey, CancellationToken cancellationToken = default)
        {
            _identities.TryRemove(recordKey, out _);
            return Task.CompletedTask;
        }

        public Task<bool> TryUpdate(Guid recordKey, long expectedRevision, ClaimsIdentity identity, CancellationToken cancellationToken = default)
        {
            if (!_identities.TryGetValue(recordKey, out ClaimsIdentity? current) ||
                IdentityStoreClaims.GetRevision(current) != expectedRevision)
            {
                return Task.FromResult(false);
            }

            _identities[recordKey] = IdentityStoreClaims.WithRevision(identity, expectedRevision + 1);
            return Task.FromResult(true);
        }

        public Task<string?> StartRefresh(Guid recordKey, CancellationToken cancellationToken = default)
        {
            string token = Guid.NewGuid().ToString("N");
            return Task.FromResult(_locks.TryAdd(recordKey, token) ? token : null);
        }

        public Task<bool> EndRefresh(Guid recordKey, string? refreshLockToken, CancellationToken cancellationToken = default) =>
            Task.FromResult(refreshLockToken is not null && _locks.TryRemove(new KeyValuePair<Guid, string>(recordKey, refreshLockToken)));

        public Task<bool> IsRefreshing(Guid recordKey, CancellationToken cancellationToken = default) =>
            Task.FromResult(_locks.ContainsKey(recordKey));
    }

    [Theory]
    [InlineData(StatusCodes.Status400BadRequest, "invalid_client")]
    [InlineData(StatusCodes.Status429TooManyRequests, "temporarily_unavailable")]
    [InlineData(StatusCodes.Status500InternalServerError, "server_error")]
    [InlineData(StatusCodes.Status503ServiceUnavailable, "invalid_grant")]
    public async Task ATransientRefreshFailureKeepsTheSignInAndMarksTheRequest(int statusCode, string error)
    {
        await using FailingRefreshServer server = await FailingRefreshServer.Create(statusCode, error);

        var outcomes = new MetricCollector<long>(
            server.Host.MeterFactory,
            BlueskyAuthenticationMetrics.MeterName,
            "idunno.bluesky.aspnet.authentication.authentications.total");
        var failures = new MetricCollector<long>(
            server.Host.MeterFactory,
            BlueskyAuthenticationMetrics.MeterName,
            "idunno.bluesky.aspnet.authentication.tokenrefreshfailures.total");

        string body = await server.Authenticate();

        Assert.Contains("succeeded=True", body, StringComparison.Ordinal);
        Assert.Contains("refreshFailed=True", body, StringComparison.Ordinal);
        Assert.Equal(1, server.TokenRequests);
        Assert.Equal("success", Assert.Single(outcomes.GetMeasurementSnapshot()).Tags[BlueskyAuthenticationMetrics.AuthenticationResultTagName]);
        Assert.Single(failures.GetMeasurementSnapshot());

        // The stored credentials are unchanged, and the per-request marker is not persisted.
        ClaimsIdentity? stored = await server.Host.IdentityStore.GetIdentity(server.RecordKey, TestContext.Current.CancellationToken);
        Assert.NotNull(stored);
        Assert.Equal(server.RefreshToken, stored.FindFirst(AtProtoClaims.RefreshToken)?.Value);
        Assert.Null(stored.FindFirst(IdentityStoreClaims.CredentialRefreshFailed));

        // The next request stays signed in and tries the refresh again.
        string secondBody = await server.Authenticate();

        Assert.Contains("succeeded=True", secondBody, StringComparison.Ordinal);
        Assert.Contains("refreshFailed=True", secondBody, StringComparison.Ordinal);
        Assert.Equal(2, server.TokenRequests);
    }

    [Fact]
    public async Task AnInvalidGrantRejectionFailsAuthenticationAndRemovesTheSignInRecord()
    {
        await using FailingRefreshServer server = await FailingRefreshServer.Create(StatusCodes.Status400BadRequest, "invalid_grant");

        string body = await server.Authenticate();

        Assert.Contains("succeeded=False", body, StringComparison.Ordinal);
        Assert.Contains("failure=Token refresh failed.", body, StringComparison.Ordinal);
        Assert.Equal(1, server.TokenRequests);
        Assert.Null(await server.Host.IdentityStore.GetIdentity(server.RecordKey, TestContext.Current.CancellationToken));

        // The removed record is not restored by a later request carrying the same cookie.
        Assert.Contains("succeeded=False", await server.Authenticate(), StringComparison.Ordinal);
        Assert.Equal(1, server.TokenRequests);
    }

    [Fact]
    public async Task AnExceptionDuringARefreshFailsAuthenticationButKeepsTheSignInRecord()
    {
        FailingDuringRefreshIdentityStore store = new();
        await using FailingRefreshServer server = await FailingRefreshServer.Create(
            StatusCodes.Status503ServiceUnavailable,
            "temporarily_unavailable",
            store);
        store.Fail = true;

        string body = await server.Authenticate();

        Assert.Contains("succeeded=False", body, StringComparison.Ordinal);
        Assert.Contains("failure=Token refresh failed.", body, StringComparison.Ordinal);
        Assert.Contains(
            server.Host.Logs.GetSnapshot(),
            record => record.Id.Id == 263 && record.Exception is InvalidOperationException);

        store.Fail = false;
        ClaimsIdentity? stored = await store.GetIdentity(server.RecordKey, TestContext.Current.CancellationToken);
        Assert.NotNull(stored);
        Assert.Equal(server.RefreshToken, stored.FindFirst(AtProtoClaims.RefreshToken)?.Value);
    }

    [Fact]
    public async Task CredentialsWhichCannotBeRefreshedFailAuthenticationAndRemoveTheSignInRecord()
    {
        FailingDuringRefreshIdentityStore store = new();
        FakeTimeProvider time = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        Did did = TestData.NewDid();

        // OAuth credentials which are not DPoP bound cannot be refreshed, so the refresh throws a CredentialException.
        await using AuthenticationTestHost host = await AuthenticationTestHost.Create(store, options =>
        {
            options.TimeProvider = time;
            options.RefreshAgentFactory = (_, httpClientFactory, agentOptions) => new BlueskyAgent(httpClientFactory, agentOptions)
            {
                Credentials = new AccessCredentials(
                    service: new Uri("https://pds.invalid"),
                    authenticationType: AuthenticationType.OAuth,
                    accessToken: "opaque-access-token",
                    refreshToken: "opaque-refresh-token",
                    did: did,
                    expiresOn: time.GetUtcNow().AddMinutes(-30))
            };
        });

        string cookie = await host.SignInAndCaptureCookie(TestData.AuthenticatedClaimsIdentity(did, timeProvider: time));
        Guid recordKey = host.RecordKeyFromCookie(cookie);

        using HttpResponseMessage response = await host.GetWithCookie("/test/authenticate", cookie);
        string body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Contains("succeeded=False", body, StringComparison.Ordinal);
        Assert.Contains("failure=Stored identity carries no usable credentials", body, StringComparison.Ordinal);
        Assert.Contains(host.Logs.GetSnapshot(), record => record.Id.Id == 276);
        Assert.Null(await store.GetIdentity(recordKey, TestContext.Current.CancellationToken));
    }
}
