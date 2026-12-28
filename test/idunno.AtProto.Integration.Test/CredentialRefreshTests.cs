// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Reflection;
using System.Text.Json;

using idunno.AtProto.Authentication;
using idunno.AtProto.Authentication.Models;
using idunno.AtProto.Events;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;

namespace idunno.AtProto.Integration.Test;

[ExcludeFromCodeCoverage]
public class CredentialRefreshTests
{
    private const string DomainName = "test.invalid";
    private const string ExpectedDid = "did:plc:ec72yg6n2sydzjvtovvdlxrk";
    private const string OtherDid = "did:plc:someoneelse";

    private readonly JsonSerializerOptions _jsonSerializerOptions;

    public CredentialRefreshTests()
    {
        _jsonSerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        _jsonSerializerOptions.TypeInfoResolverChain.Insert(0, SourceGenerationContext.Default);
        _jsonSerializerOptions.TypeInfoResolverChain.Insert(0, AtProto.SourceGenerationContext.Default);
    }

    [Fact]
    public async Task TheRefreshTimerIsReusedAcrossCredentialRefreshes()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            ITimer initialTimer = Assert.IsType<ITimer>(GetRefreshTimer(agent), exactMatch: false);

            for (int i = 0; i < 4; i++)
            {
                Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);

                Assert.Same(initialTimer, GetRefreshTimer(agent));
            }
        }
    }

    [Fact]
    public async Task AQueuedRefreshTimerCallbackDoesNotDisableANewerSchedule()
    {
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        RefreshTestServer refreshTestServer = new(this, timeProvider);

        using AtProtoAgent agent = CreateAgent(refreshTestServer, timeProvider);
        await Login(agent);

        Assert.True(IsRefreshTimerEnabled(agent));
        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(IsRefreshTimerEnabled(agent));

        int refreshCount = refreshTestServer.RefreshCount;

        typeof(AtProtoAgent)
            .GetMethod("RefreshTimerElapsed", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(agent, [null]);

        Assert.True(IsRefreshTimerEnabled(agent));
        Assert.Equal(refreshCount, refreshTestServer.RefreshCount);
    }

    [Fact]
    public async Task ASuccessfulRefreshLeavesTheRefreshTimerRunning()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);

            Assert.True(IsRefreshTimerEnabled(agent));
        }
    }

    [Fact]
    public async Task ARejectedBackgroundRefreshDoesNotRetryTheSentRequest()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            refreshTestServer.FailRefresh = true;

            await InvokeBackgroundRefresh(agent);

            ITimer? timer = GetRefreshTimer(agent);

            Assert.NotNull(timer);
            Assert.False(IsRefreshTimerEnabled(agent));
            Assert.Equal(1, refreshTestServer.RefreshAttemptCount);
        }
    }

    [Fact]
    public async Task ABackgroundRefreshQueuedBehindASentFailureDoesNotReuseTheToken()
    {
        RefreshTestServer server = new(this) { GateRefresh = true, FailRefresh = true };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        Task<CredentialRefreshResult> manualRefresh = agent.RefreshCredentials(TestContext.Current.CancellationToken);
        await server.RefreshEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        TaskCompletionSource backgroundQueued = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.CredentialRefreshQueueing = () =>
        {
            backgroundQueued.TrySetResult();
            return Task.CompletedTask;
        };
        Task backgroundRefresh = InvokeBackgroundRefresh(agent);
        await backgroundQueued.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        server.ReleaseRefresh.TrySetResult();
        Assert.Equal(CredentialRefreshStatus.Rejected, (await manualRefresh).Status);
        await backgroundRefresh.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(1, server.RefreshAttemptCount);
        Assert.False(IsRefreshTimerEnabled(agent));
    }

    [Fact]
    public async Task PasswordRefreshUsesTheFallbackIntervalRatherThanTokenExpiry()
    {
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        RefreshTestServer refreshTestServer = new(this, timeProvider)
        {
            AccessJwtLifetime = TimeSpan.FromSeconds(30)
        };

        using (AtProtoAgent agent = CreateAgent(refreshTestServer, timeProvider))
        {
            await Login(agent);
            Assert.True(IsRefreshTimerEnabled(agent));
            Assert.Equal(TimeSpan.FromHours(1).TotalMilliseconds, GetRefreshTimerInterval(agent));
            Assert.Equal(0, refreshTestServer.RefreshAttemptCount);
        }
    }

    [Fact]
    public async Task ALongFallbackIntervalDoesNotRefreshBeforeItsDeadline()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        RefreshTestServer server = new(this, clock) { GateRefresh = true };
        using AtProtoAgent agent = CreateAgent(server, clock);
        agent.Options!.CredentialRefreshFallbackInterval = TimeSpan.FromDays(60);
        TaskCompletionSource refreshQueued = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource credentialsUpdated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.CredentialRefreshQueueing = () =>
        {
            refreshQueued.TrySetResult();
            return Task.CompletedTask;
        };
        agent.CredentialsUpdatedAsync = (_, _) =>
        {
            credentialsUpdated.TrySetResult();
            return Task.CompletedTask;
        };
        await Login(agent);

        try
        {
            clock.Advance(TimeSpan.FromDays(30));
            Assert.False(refreshQueued.Task.IsCompleted);
            clock.Advance(TimeSpan.FromDays(30) - TimeSpan.FromSeconds(1));
            Assert.False(refreshQueued.Task.IsCompleted);
            clock.Advance(TimeSpan.FromSeconds(1));
            await server.RefreshEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }
        finally
        {
            server.ReleaseRefresh.TrySetResult();
        }

        await credentialsUpdated.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(1, server.RefreshAttemptCount);
    }

    [Fact]
    public async Task ARefreshTokenSpentSeveralRefreshesAgoIsStillNotPresentedAgain()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            AccessCredentials originalCredentials = agent.Credentials!;

            Assert.True((await agent.RefreshCredentials(originalCredentials, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
            Assert.Equal(1, refreshTestServer.RefreshCount);

            for (int i = 0; i < 2; i++)
            {
                Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
            }

            Assert.Equal(3, refreshTestServer.RefreshCount);

            // Remembering only the most recently spent token would let this stale credential present a spent token.
            Assert.True((await agent.RefreshCredentials(originalCredentials, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
            Assert.Equal(3, refreshTestServer.RefreshCount);
        }
    }

    [Fact]
    public async Task LoggingOutForgetsEveryRememberedRefreshToken()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
            Assert.NotEmpty(GetExchangedRefreshTokens(agent));

            await agent.Logout(TestContext.Current.CancellationToken);

            // A spent refresh token must not outlive the session it belonged to.
            Assert.Empty(GetExchangedRefreshTokens(agent));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplacingCredentialsDoesNotApplyAnotherServicesRefreshHistory(bool replaceDuringRefresh)
    {
        RefreshTestServer server = new(this) { GateRefresh = replaceDuringRefresh };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);
        AccessCredentials originalCredentials = agent.Credentials!;
        Task<CredentialRefreshResult> originalRefresh = agent.RefreshCredentials(TestContext.Current.CancellationToken);

        try
        {
            if (replaceDuringRefresh)
            {
                await server.RefreshEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            }
            else
            {
                Assert.True((await originalRefresh).Succeeded);
            }

            agent.Credentials = new AccessCredentials(
                service: new Uri("https://other.invalid"),
                authenticationType: AuthenticationType.UsernamePassword,
                accessToken: "replacement-access-token",
                refreshToken: originalCredentials.RefreshToken,
                did: new Did(ExpectedDid));
        }
        finally
        {
            server.ReleaseRefresh.TrySetResult();
        }

        if (replaceDuringRefresh)
        {
            Assert.Equal(CredentialRefreshStatus.Superseded, (await originalRefresh).Status);
        }

        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(2, server.RefreshAttemptCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReassigningEquivalentCredentialsKeepsSpentRefreshTokensProtected(bool replaceDuringRefresh)
    {
        RefreshTestServer server = new(this) { GateRefresh = replaceDuringRefresh };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);
        AccessCredentials originalCredentials = agent.Credentials!;
        Task<CredentialRefreshResult> originalRefresh = agent.RefreshCredentials(TestContext.Current.CancellationToken);

        try
        {
            if (replaceDuringRefresh)
            {
                await server.RefreshEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            }
            else
            {
                Assert.True((await originalRefresh).Succeeded);
            }

            AccessCredentials current = agent.Credentials!;
            agent.Credentials = new AccessCredentials(
                service: current.Service,
                authenticationType: current.AuthenticationType,
                accessToken: current.AccessToken,
                refreshToken: current.RefreshToken,
                did: current.Did,
                expiresOn: current.ExpiresOn);
        }
        finally
        {
            server.ReleaseRefresh.TrySetResult();
        }

        if (replaceDuringRefresh)
        {
            Assert.Equal(CredentialRefreshStatus.Superseded, (await originalRefresh).Status);
        }

        await agent.RefreshCredentials(originalCredentials, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, server.RefreshAttemptCount);
    }

    [Fact]
    public async Task SuppliedRefreshCredentialsAreNotConfusedWithAnotherServicesSpentToken()
    {
        RefreshTestServer server = new(this);
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);
        string originalRefreshToken = agent.Credentials!.RefreshToken;
        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);

        RefreshCredential otherService = new(
            service: new Uri("https://other.invalid"),
            authenticationType: AuthenticationType.UsernamePassword,
            value: originalRefreshToken);
        CredentialRefreshResult result = await agent.RefreshCredentials(otherService, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(2, server.RefreshAttemptCount);
        Assert.Equal(otherService.Service, agent.Credentials!.Service);
    }

    [Fact]
    public async Task MutatingASuppliedRefreshCredentialDoesNotChangeTheExchangeInFlight()
    {
        RefreshTestServer server = new(this) { GateRefresh = true };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);
        AccessCredentials original = agent.Credentials!;
        RefreshCredential supplied = new(original);
        Task<CredentialRefreshResult> refresh = agent.RefreshCredentials(supplied, cancellationToken: TestContext.Current.CancellationToken);

        try
        {
            await server.RefreshEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            supplied.RefreshToken = "different-refresh-token";
        }
        finally
        {
            server.ReleaseRefresh.TrySetResult();
        }

        Assert.True((await refresh).Succeeded);
        Assert.True((await agent.RefreshCredentials(original, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(1, server.RefreshAttemptCount);
    }

    [Fact]
    public async Task ARefreshTokenWhichHasAlreadyBeenExchangedIsNotPresentedAgain()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            AccessCredentials originalCredentials = agent.Credentials!;

            Assert.True((await agent.RefreshCredentials(originalCredentials, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
            Assert.Equal(1, refreshTestServer.RefreshCount);

            // Refresh tokens are single use, so a caller which lost the race to refresh must not present the spent token.
            Assert.True((await agent.RefreshCredentials(originalCredentials, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
            Assert.Equal(1, refreshTestServer.RefreshCount);
        }
    }

    [Fact]
    public async Task ConcurrentRefreshesOnlyExchangeTheRefreshTokenOnce()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            AccessCredentials originalCredentials = agent.Credentials!;

            Task<CredentialRefreshResult>[] refreshes =
            [
                .. Enumerable.Range(0, 8).Select(_ => Task.Run(
                    () => agent.RefreshCredentials(originalCredentials, cancellationToken: TestContext.Current.CancellationToken),
                    TestContext.Current.CancellationToken))
            ];

            CredentialRefreshResult[] results = await Task.WhenAll(refreshes);

            Assert.All(results, result => Assert.True(result.Succeeded));
            Assert.Equal(1, refreshTestServer.RefreshCount);
        }
    }

    [Fact]
    public async Task CredentialsReplacedWhilstARefreshIsInFlightAreNotOverwrittenByThatRefresh()
    {
        RefreshTestServer refreshTestServer = new(this) { GateRefresh = true };

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            AccessCredentials originalCredentials = agent.Credentials!;

            Task<CredentialRefreshResult> refresh = Task.Run(
                () => agent.RefreshCredentials(originalCredentials, cancellationToken: TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken);

            await refreshTestServer.RefreshEntered.Task.WaitAsync(TestContext.Current.CancellationToken);

            AccessCredentials replacementCredentials = new(
                new Uri($"https://{DomainName}"),
                AuthenticationType.UsernamePassword,
                JwtBuilder.CreateJwt(new Did(ExpectedDid), $"did:web:{DomainName}"),
                "replacementRefreshToken",
                new Did(ExpectedDid));

            agent.Credentials = replacementCredentials;

            refreshTestServer.ReleaseRefresh.TrySetResult();

            // The refresh started against credentials which have since been replaced, so what it was issued is discarded
            // rather than published over whatever replaced them.
            Assert.Equal(CredentialRefreshStatus.Superseded, (await refresh).Status);
            Assert.Same(replacementCredentials, agent.Credentials);
        }
    }

    [Fact]
    public async Task ALogoutDoesNotRunWhilstARefreshIsInFlight()
    {
        RefreshTestServer refreshTestServer = new(this) { GateRefresh = true };

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            Task<CredentialRefreshResult> refresh = Task.Run(
                () => agent.RefreshCredentials(agent.Credentials!, cancellationToken: TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken);

            await refreshTestServer.RefreshEntered.Task.WaitAsync(TestContext.Current.CancellationToken);

            TaskCompletionSource<Task> logoutWaiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            agent.LogoutCredentialRefreshWaiting = wait => logoutWaiting.TrySetResult(wait);
            Task logout = agent.Logout(TestContext.Current.CancellationToken);

            try
            {
                Task semaphoreWait = await logoutWaiting.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
                Assert.False(semaphoreWait.IsCompleted);
                Assert.False(logout.IsCompleted);
            }
            finally
            {
                refreshTestServer.ReleaseRefresh.TrySetResult();
                await Task.WhenAll(refresh, logout).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            }

            // Logout may clear the published refresh history before the refresh caller observes its notification,
            // in which case the already-issued refresh is reported as superseded.
            CredentialRefreshResult refreshResult = await refresh;
            Assert.True(refreshResult.Status is CredentialRefreshStatus.Succeeded or CredentialRefreshStatus.Superseded);
            Assert.Equal(1, refreshTestServer.RefreshCount);

            await logout;

            Assert.False(agent.HasCredentials);
            Assert.Null(agent.Credentials);
        }
    }

    [Fact]
    public async Task ARejectedManualRefreshDoesNotScheduleARepeatExchange()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            refreshTestServer.FailRefresh = true;

            Assert.Equal(CredentialRefreshStatus.Rejected, (await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Status);

            ITimer? timer = GetRefreshTimer(agent);

            Assert.NotNull(timer);
            Assert.False(IsRefreshTimerEnabled(agent));
        }
    }

    [Fact]
    public async Task ARefreshAcceptsAnOpaqueAccessToken()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            refreshTestServer.IssueOpaqueAccessTokenOnRefresh = true;

            Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);

            Assert.Equal("opaque-access-token", agent.Credentials!.AccessToken);
            Assert.True(IsRefreshTimerEnabled(agent));
        }
    }

    [Theory]
    [InlineData("", "new-refresh-token")]
    [InlineData("  ", "new-refresh-token")]
    [InlineData("new-access-token", "")]
    [InlineData("new-access-token", "  ")]
    public async Task ARefreshWithInvalidTokenValuesDoesNotPublishCredentials(string accessToken, string refreshToken)
    {
        RefreshTestServer server = new(this)
        {
            RefreshAccessToken = accessToken,
            RefreshToken = refreshToken
        };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);
        AccessCredentials originalCredentials = agent.Credentials!;

        CredentialRefreshResult result = await agent.RefreshCredentials(TestContext.Current.CancellationToken);

        Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
        Assert.Same(originalCredentials, agent.Credentials);
        Assert.False(IsRefreshTimerEnabled(agent));
        Assert.False((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(1, server.RefreshAttemptCount);
    }

    [Fact]
    public async Task ARefreshTokenTheServerHasSpentIsRememberedWhenTheResponseHasADifferentDid()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            string spentRefreshToken = agent.Credentials!.RefreshToken;

            refreshTestServer.IssuedDid = new Did(OtherDid);

            CredentialRefreshResult result = await agent.RefreshCredentials(TestContext.Current.CancellationToken);
            Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
            Assert.IsType<SecurityTokenValidationException>(result.Exception);

            // The server exchanged the token before the response failed validation. Forgetting that leaves the retry
            // presenting a spent token, which on a server which revokes on reuse ends the session.
            Assert.Contains(spentRefreshToken, GetExchangedRefreshTokens(agent));
        }
    }

    [Fact]
    public async Task ARefreshWhichTheServerRejectsDoesNotRememberTheRefreshToken()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            string refreshToken = agent.Credentials!.RefreshToken;

            refreshTestServer.FailRefresh = true;

            Assert.Equal(CredentialRefreshStatus.Rejected, (await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Status);

            // The server never exchanged this token, so it must remain usable.
            Assert.DoesNotContain(refreshToken, GetExchangedRefreshTokens(agent));
        }
    }

    [Fact]
    public async Task ARefreshTokenSpentByAnExchangeWhichNeverCompletedIsNotReportedAsASuccessfulRefresh()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            refreshTestServer.IssuedDid = new Did(OtherDid);

            Assert.Equal(CredentialRefreshStatus.InvalidResponse, (await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Status);

            refreshTestServer.IssuedDid = new Did(ExpectedDid);

            // The token is remembered before the exchange completes, so that a failure part way through cannot let a retry
            // re-present it. Treating that as a completed refresh tells the caller the agent holds fresh credentials when
            // it is still holding the ones which could not be refreshed.
            Assert.False((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
        }
    }

    [Fact]
    public async Task ABackgroundRefreshDoesNotRetryATokenSpentByAnInvalidResponse()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            refreshTestServer.IssuedDid = new Did(OtherDid);

            Assert.Equal(CredentialRefreshStatus.InvalidResponse, (await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Status);

            StopRefreshTimer(agent);
            Assert.False(IsRefreshTimerEnabled(agent));

            await InvokeBackgroundRefresh(agent);

            Assert.False(IsRefreshTimerEnabled(agent));
            Assert.Equal(1, refreshTestServer.RefreshAttemptCount);
        }
    }

    [Fact]
    public async Task ARefreshWhoseResponseHasADifferentDidRaisesTokenRefreshFailed()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            TokenRefreshFailedEventArgs? failure = null;
            agent.TokenRefreshFailed += (sender, e) => failure = e;

            refreshTestServer.IssuedDid = new Did(OtherDid);

            Assert.Equal(CredentialRefreshStatus.InvalidResponse, (await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Status);

            // Without this the application has no signal that the session is over, and no chance to authenticate again.
            Assert.NotNull(failure);
            Assert.Equal(ExpectedDid, failure.Did.ToString());
            Assert.Null(failure.StatusCode);
        }
    }

    [Fact]
    public async Task ATokenRefreshFailedHandlerWhichRefreshesTheAgentDoesNotDeadlockTheRefresh()
    {
        RefreshTestServer refreshTestServer = new(this);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            refreshTestServer.FailRefresh = true;

            bool reentered = false;

            agent.TokenRefreshFailed += (sender, e) =>
            {
                if (!reentered)
                {
                    reentered = true;

                    // The handler runs on the thread which raised the event. Raising whilst the refresh semaphore is held
                    // leaves this waiting on a semaphore only the thread it has blocked can release.
                    agent.RefreshCredentials(cancellationToken).GetAwaiter().GetResult();
                }
            };

            Task<CredentialRefreshResult> refresh = agent.RefreshCredentials(cancellationToken);

            Assert.Same(refresh, await Task.WhenAny(refresh, Task.Delay(TimeSpan.FromSeconds(30), cancellationToken)));
            Assert.False((await refresh).Succeeded);
            Assert.True(reentered);
        }
    }

    [Fact]
    public void FallbackRefreshIntervalRejectsValuesBelowFifteenMinutes()
    {
        AtProtoAgentOptions options = new();
        TimeSpan belowMinimum = TimeSpan.FromMinutes(15) - TimeSpan.FromTicks(1);

        Assert.Throws<ArgumentOutOfRangeException>("value", () => options.CredentialRefreshFallbackInterval = belowMinimum);
    }

    [Fact]
    public async Task AnOpaquePasswordTokenUsesTheFallbackTimer()
    {
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        RefreshTestServer refreshTestServer = new(this, timeProvider);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer, timeProvider))
        {
            Assert.True(await agent.Login(new AccessCredentials(
                service: new Uri($"https://{DomainName}"),
                authenticationType: AuthenticationType.UsernamePassword,
                accessToken: "opaque-access-token",
                refreshToken: "opaque-refresh-token",
                did: new Did(ExpectedDid)), TestContext.Current.CancellationToken));

            ITimer? timer = GetRefreshTimer(agent);

            Assert.NotNull(timer);
            Assert.True(IsRefreshTimerEnabled(agent));
            Assert.Equal(TimeSpan.FromHours(1).TotalMilliseconds, GetRefreshTimerInterval(agent));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HasCredentialsReflectsLocalPresenceEvenWithoutAnAccountOrAfterExpiry(bool hasDid)
    {
        FakeTimeProvider timeProvider = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        RefreshTestServer refreshTestServer = new(this, timeProvider);
        using AtProtoAgent agent = CreateAgent(refreshTestServer, timeProvider, enableBackgroundTokenRefresh: false);

        agent.Credentials = new AccessCredentials(
            service: new Uri($"https://{DomainName}"),
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: "opaque access token",
            refreshToken: "opaque refresh token",
            did: hasDid ? new Did(ExpectedDid) : null,
            expiresOn: timeProvider.GetUtcNow().AddMinutes(5));

        Assert.True(agent.HasCredentials);
        timeProvider.Advance(TimeSpan.FromMinutes(5));
        Assert.True(agent.HasCredentials);

        agent.Credentials = null;
        Assert.False(agent.HasCredentials);
    }

    [Fact]
    public async Task SettingCredentialsOnADisposedAgentThrows()
    {
        RefreshTestServer refreshTestServer = new(this);

        AtProtoAgent agent = CreateAgent(refreshTestServer);
        AccessCredentials credentials;

        using (agent)
        {
            await Login(agent);

            credentials = agent.Credentials!;
        }

        // Silently discarding the credential leaves the caller believing the agent has been given one.
        Assert.Throws<ObjectDisposedException>(() => agent.Credentials = credentials);
    }

    private static void StopRefreshTimer(AtProtoAgent agent)
    {
        typeof(AtProtoAgent)
            .GetMethod("StopTokenRefreshTimer", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(agent, [false]);
    }

    private static ITimer? GetRefreshTimer(AtProtoAgent agent)
    {
        return (ITimer?)typeof(AtProtoAgent)
            .GetField("_credentialRefreshTimer", BindingFlags.Instance | BindingFlags.NonPublic)
            ?.GetValue(agent);
    }

    private static bool IsRefreshTimerEnabled(AtProtoAgent agent) =>
        (bool)typeof(AtProtoAgent)
            .GetProperty(nameof(AtProtoAgent.CredentialRefreshTimerEnabled), BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(agent)!;

    private static double GetRefreshTimerInterval(AtProtoAgent agent) =>
        (double)typeof(AtProtoAgent)
            .GetProperty(nameof(AtProtoAgent.CredentialRefreshTimerInterval), BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(agent)!;

    private static IEnumerable<string> GetExchangedRefreshTokens(AtProtoAgent agent)
    {
        System.Collections.IEnumerable exchanges = (System.Collections.IEnumerable)typeof(AtProtoAgent)
            .GetField("_exchangedRefreshTokens", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(agent)!;

        return exchanges.Cast<object>()
            .Select(exchange => (string)exchange.GetType().GetProperty("Token")!.GetValue(exchange)!);
    }

    private static async Task InvokeBackgroundRefresh(AtProtoAgent agent)
    {
        MethodInfo backgroundRefresh = typeof(AtProtoAgent).GetMethod(
            "BackgroundRefreshCredentials",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        await (Task)backgroundRefresh.Invoke(agent, null)!;
    }

    [Fact]
    public async Task ARefreshWhichIssuesASessionForADifferentActorIsRejected()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            AccessCredentials credentialsBeforeRefresh = agent.Credentials!;

            refreshTestServer.IssuedDid = new Did(OtherDid);

            CredentialRefreshResult result = await agent.RefreshCredentials(TestContext.Current.CancellationToken);
            Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
            Assert.IsType<SecurityTokenValidationException>(result.Exception);

            // A server which answers with a session for another account must not re-point the agent, and everything
            // built on it, at that account.
            Assert.Same(credentialsBeforeRefresh, agent.Credentials);
        }
    }

    [Fact]
    public async Task ARefreshOfAStoredCredentialWhichIssuesASessionForADifferentActorDoesNotStartASession()
    {
        RefreshTestServer refreshTestServer = new(this);

        AccessCredentials storedCredentials;

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            storedCredentials = agent.Credentials!;
        }

        using (AtProtoAgent restoringAgent = CreateAgent(refreshTestServer))
        {
            refreshTestServer.IssuedDid = new Did(OtherDid);

            CredentialRefreshResult result = await restoringAgent.RefreshCredentials(storedCredentials, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
            Assert.IsType<SecurityTokenValidationException>(result.Exception);

            // An agent which holds no credentials has no current actor to compare the result against, so restoring a
            // stored credential is the one path where nothing downstream can catch a session issued for the wrong one.
            Assert.False(restoringAgent.HasCredentials);
        }
    }

    [Fact]
    public async Task ARefreshOfAStoredRefreshCredentialWithTheExpectedDidRestoresTheSession()
    {
        RefreshTestServer refreshTestServer = new(this);

        RefreshCredential storedCredential;

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            storedCredential = new RefreshCredential(agent.Credentials!);
        }

        using (AtProtoAgent restoringAgent = CreateAgent(refreshTestServer))
        {
            List<AccessCredentials> persisted = [];
            restoringAgent.CredentialsUpdatedAsync = (e, _) =>
            {
                persisted.Add(e.AccessCredentials);
                return Task.CompletedTask;
            };

            CredentialRefreshResult result = await restoringAgent.RefreshCredentials(
                storedCredential,
                new Did(ExpectedDid),
                TestContext.Current.CancellationToken);

            Assert.True(result.Succeeded);
            Assert.Equal(new Did(ExpectedDid), restoringAgent.Did);
            AccessCredentials persistedCredentials = Assert.Single(persisted);
            Assert.Same(restoringAgent.Credentials, persistedCredentials);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefreshOfAStoredRefreshCredentialWhichIssuesASessionForADifferentDidThanExpectedIsRejected(bool agentHoldsCredentials)
    {
        RefreshTestServer refreshTestServer = new(this);

        RefreshCredential storedCredential;

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            storedCredential = new RefreshCredential(agent.Credentials!);
        }

        using (AtProtoAgent restoringAgent = CreateAgent(refreshTestServer))
        {
            if (agentHoldsCredentials)
            {
                await Login(restoringAgent);
            }

            AccessCredentials? credentialsBeforeRefresh = restoringAgent.Credentials;

            int persistedCount = 0;
            restoringAgent.CredentialsUpdatedAsync = (_, _) =>
            {
                Interlocked.Increment(ref persistedCount);
                return Task.CompletedTask;
            };

            refreshTestServer.IssuedDid = new Did(OtherDid);

            CredentialRefreshResult result = await restoringAgent.RefreshCredentials(
                storedCredential,
                new Did(ExpectedDid),
                TestContext.Current.CancellationToken);

            Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
            Assert.IsType<SecurityTokenValidationException>(result.Exception);
            Assert.Same(credentialsBeforeRefresh, restoringAgent.Credentials);
            Assert.Equal(0, persistedCount);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefreshOfAStoredRefreshCredentialWhoseResponseDoesNotIdentifyTheAccountIsRejected(bool agentHoldsCredentials)
    {
        RefreshTestServer refreshTestServer = new(this);

        RefreshCredential storedCredential;

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            storedCredential = new RefreshCredential(agent.Credentials!);
        }

        using (AtProtoAgent restoringAgent = CreateAgent(refreshTestServer))
        {
            if (agentHoldsCredentials)
            {
                await Login(restoringAgent);
            }

            AccessCredentials? credentialsBeforeRefresh = restoringAgent.Credentials;

            int persistedCount = 0;
            restoringAgent.CredentialsUpdatedAsync = (_, _) =>
            {
                Interlocked.Increment(ref persistedCount);
                return Task.CompletedTask;
            };

            refreshTestServer.OmitIssuedDid = true;

            CredentialRefreshResult result = await restoringAgent.RefreshCredentials(
                storedCredential,
                new Did(ExpectedDid),
                TestContext.Current.CancellationToken);

            Assert.Equal(1, refreshTestServer.RefreshAttemptCount);
            Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
            Assert.Same(credentialsBeforeRefresh, restoringAgent.Credentials);
            Assert.Equal(0, persistedCount);
        }
    }

    [Fact]
    public async Task ARefreshOfAStoredRefreshCredentialWithoutAnExpectedDidAcceptsTheAccountTheServerIdentifies()
    {
        RefreshTestServer refreshTestServer = new(this);

        RefreshCredential storedCredential;

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            storedCredential = new RefreshCredential(agent.Credentials!);
        }

        using (AtProtoAgent restoringAgent = CreateAgent(refreshTestServer))
        {
            refreshTestServer.IssuedDid = new Did(OtherDid);

            CredentialRefreshResult result = await restoringAgent.RefreshCredentials(
                storedCredential,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.Succeeded);
            Assert.Equal(new Did(OtherDid), restoringAgent.Did);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARefreshOfStoredAccessCredentialsWithoutADidIsCheckedAgainstTheExpectedDid(bool serverIssuesTheExpectedDid)
    {
        RefreshTestServer refreshTestServer = new(this);

        AccessCredentials storedCredentials;

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            storedCredentials = new AccessCredentials(
                service: agent.Credentials!.Service,
                authenticationType: agent.Credentials.AuthenticationType,
                accessToken: agent.Credentials.AccessToken,
                refreshToken: agent.Credentials.RefreshToken);
        }

        using (AtProtoAgent restoringAgent = CreateAgent(refreshTestServer))
        {
            int persistedCount = 0;
            restoringAgent.CredentialsUpdatedAsync = (_, _) =>
            {
                Interlocked.Increment(ref persistedCount);
                return Task.CompletedTask;
            };

            if (!serverIssuesTheExpectedDid)
            {
                refreshTestServer.IssuedDid = new Did(OtherDid);
            }

            CredentialRefreshResult result = await restoringAgent.RefreshCredentials(
                storedCredentials,
                new Did(ExpectedDid),
                TestContext.Current.CancellationToken);

            if (serverIssuesTheExpectedDid)
            {
                Assert.True(result.Succeeded);
                Assert.Equal(new Did(ExpectedDid), restoringAgent.Did);
                Assert.Equal(1, persistedCount);
            }
            else
            {
                Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
                Assert.False(restoringAgent.HasCredentials);
                Assert.Equal(0, persistedCount);
            }
        }
    }

    [Fact]
    public async Task ARefreshWithAnExpectedDidRejectsAContradictingCredentialBeforeSendingIt()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            AccessCredentials credentials = agent.Credentials!;

            await Assert.ThrowsAsync<ArgumentException>(
                () => agent.RefreshCredentials(credentials, new Did(OtherDid), TestContext.Current.CancellationToken));

            Assert.Equal(0, refreshTestServer.RefreshAttemptCount);
            Assert.Same(credentials, agent.Credentials);
        }
    }

    [Fact]
    public async Task ARefreshQueuedBehindAChangeOfActorDoesNotSpendTheRefreshTokenItWasGiven()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            AccessCredentials credentials = agent.Credentials!;

            AccessCredentials otherActorCredentials = new(
                new Uri($"https://{DomainName}"),
                AuthenticationType.UsernamePassword,
                JwtBuilder.CreateJwt(new Did(OtherDid), $"did:web:{DomainName}", expiresIn: TimeSpan.FromMinutes(15)),
                "otherActorRefreshToken",
                new Did(OtherDid));

            // Models a login which commits whilst this refresh is queued for the refresh semaphore, after the check
            // made before queueing said the agent was still the actor being refreshed.
            agent.CredentialRefreshQueueing = () =>
            {
                agent.CredentialRefreshQueueing = null;
                agent.Credentials = otherActorCredentials;

                return Task.CompletedTask;
            };

            Assert.Equal(CredentialRefreshStatus.Superseded, (await agent.RefreshCredentials(credentials, cancellationToken: TestContext.Current.CancellationToken)).Status);

            // Exchanging on the stale check would spend the caller's single use refresh token and then discard what it
            // was exchanged for, destroying the stored session the call was asked to refresh.
            Assert.Equal(0, refreshTestServer.RefreshAttemptCount);
            Assert.Same(otherActorCredentials, agent.Credentials);
        }
    }

    [Fact]
    public async Task ALogoutDoesNotDeadlockWithACredentialsUpdatedHandlerWaitingForACredentialRefresh()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            AccessCredentials credentials = agent.Credentials!;

            TaskCompletionSource handlerEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            TaskCompletionSource logoutHoldingSemaphore = new(TaskCreationOptions.RunContinuationsAsynchronously);
            int notificationCount = 0;

            agent.CredentialsUpdatedAsync = async (e, cancellationToken) =>
            {
                if (Interlocked.Increment(ref notificationCount) != 1)
                {
                    return;
                }

                handlerEntered.TrySetResult();

                await logoutHoldingSemaphore.Task.ConfigureAwait(false);

                // Needs the refresh semaphore, which the logout is holding whilst this handler owns the notification
                // queue the logout has to wait for to raise Unauthenticated.
                await agent.RefreshSessionIssuedCredentials(
                    new RefreshCredential(credentials),
                    cancellationToken: cancellationToken).ConfigureAwait(false);
            };

            Task refresh = agent.RefreshCredentials(TestContext.Current.CancellationToken);

            await handlerEntered.Task.WaitAsync(TestContext.Current.CancellationToken);

            UnauthenticatedEventArgs? unauthenticated = null;

            agent.Unauthenticated += (_, e) => unauthenticated = e;

            agent.LogoutHoldingCredentialRefreshSemaphore = () =>
            {
                logoutHoldingSemaphore.TrySetResult();

                return Task.CompletedTask;
            };

            await agent.Logout(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            await refresh;

            // Waiting for a notification turn whilst holding the refresh semaphore deadlocks the agent for good: the
            // logout never returns and the session it ended is never reported.
            Assert.NotNull(unauthenticated);
        }
    }

    [Fact]
    public async Task ALoginRaisesAuthenticatedEvenWhenTheHandlerForTheSessionItReplacedThrows()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            AuthenticatedEventArgs? authenticated = null;

            agent.Unauthenticated += (_, _) => throw new InvalidOperationException("The subscriber for the replaced session threw.");
            agent.Authenticated += (_, e) => authenticated = e;

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => agent.Login(
                    did: ExpectedDid,
                    password: "password",
                    authFactorToken: null,
                    service: new Uri($"https://{DomainName}"),
                    cancellationToken: TestContext.Current.CancellationToken));

            // The new credentials are already live, so a subscriber which is never told this session started would go
            // on holding the ones for the session it replaced.
            Assert.NotNull(authenticated);
        }
    }

    [Fact]
    public async Task ARefreshFromInsideASessionEventNotifiesTheCredentialsItIssued()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            List<AccessCredentials> notified = [];

            agent.CredentialsUpdatedAsync = (e, _) =>
            {
                notified.Add(e.AccessCredentials);

                return Task.CompletedTask;
            };

            int authenticatedCount = 0;

            agent.Authenticated += (_, _) =>
            {
                if (Interlocked.Increment(ref authenticatedCount) != 1)
                {
                    return;
                }

                agent.RefreshCredentials(CancellationToken.None).GetAwaiter().GetResult();
            };

            await Login(agent).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            // The refresh the subscriber triggered published its credentials before the session event returned, so its
            // notification was deferred into that event's scope. Dropping it would leave a subscriber storing a refresh
            // token which has already been spent.
            Assert.NotEmpty(notified);
            Assert.Same(agent.Credentials, notified[^1]);
        }
    }

    [Fact]
    public async Task ALoginFromInsideTheHandlerForTheSessionItReplacedDoesNotAnnounceTheReplacedSessionLast()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            List<AuthenticatedEventArgs> authenticated = [];
            int unauthenticatedCount = 0;

            agent.Authenticated += (_, e) => authenticated.Add(e);

            agent.Unauthenticated += (_, _) =>
            {
                if (Interlocked.Increment(ref unauthenticatedCount) != 1)
                {
                    return;
                }

                Login(agent).GetAwaiter().GetResult();
            };

            await Login(agent).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            // The nested login moved the agent on and announced itself. Announcing the session it interrupted after
            // that would put credentials the agent no longer holds last, and a subscriber would store them.
            Assert.NotEmpty(authenticated);
            Assert.Same(agent.Credentials, authenticated[^1].AccessCredentials);
        }
    }

    [Fact]
    public async Task AReentrantSessionStartAnnouncesAuthenticatedBeforeCredentialsUpdated()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            List<string> order = [];
            bool reentered = false;

            MethodInfo raiseSessionStartAndCredentialsUpdated = typeof(AtProtoAgent).GetMethod(
                "RaiseSessionStartAndCredentialsUpdatedAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

            agent.Authenticated += (_, _) =>
            {
                order.Add("Authenticated");

                if (!reentered)
                {
                    reentered = true;

                    // Reentrant: exactly what a refresh which starts a session calls, from inside this handler, so its
                    // own Authenticated and CredentialsUpdated raises are both deferred into this scope with the same
                    // turn number, and only the order the two were actually deferred in decides which is drained
                    // first.
                    ((Task) raiseSessionStartAndCredentialsUpdated.Invoke(
                        agent,
                        [agent.Credentials!, true, TestContext.Current.CancellationToken, null])!)
                        .GetAwaiter().GetResult();
                }
            };

            agent.CredentialsUpdatedAsync = (_, _) =>
            {
                order.Add("CredentialsUpdated");

                return Task.CompletedTask;
            };

            await Login(agent).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            // RaiseSessionStartAndCredentialsUpdatedAsync raises Authenticated before CredentialsUpdated when a
            // refresh starts a session. A drain which always takes a credential notification ahead of a session
            // event would reverse that ordering once both end up deferred into the same scope by the reentrant call
            // above.
            int authenticatedIndex = order.LastIndexOf("Authenticated");
            int credentialsUpdatedIndex = order.LastIndexOf("CredentialsUpdated");

            Assert.True(authenticatedIndex >= 0);
            Assert.True(credentialsUpdatedIndex >= 0);
            Assert.True(authenticatedIndex < credentialsUpdatedIndex);
        }
    }

    [Fact]
    public async Task ALoginFromInsideADeferredUnauthenticatedHandlerDoesNotDeadlock()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            int credentialsUpdatedCount = 0;
            bool loggedBackIn = false;

            agent.CredentialsUpdatedAsync = async (_, _) =>
            {
                if (Interlocked.Increment(ref credentialsUpdatedCount) != 1)
                {
                    return;
                }

                // Raised from inside the notification it is ordered behind, so Unauthenticated is deferred rather than
                // raised inline, and the scope this notification opened is still active when it is eventually raised.
                await agent.Logout(TestContext.Current.CancellationToken).ConfigureAwait(false);
            };

            agent.Unauthenticated += (_, _) =>
            {
                // Reached only by draining what the logout above deferred. If the scope it flowed from had already
                // closed before this ran, this synchronous login would wait for a turn of its own instead of
                // deferring, and deadlock against the notification which is still holding the queue.
                Login(agent).GetAwaiter().GetResult();
                loggedBackIn = true;
            };

            Task refresh = Task.Run(
                () => agent.RaiseCredentialsUpdatedAsync(
                    agent.Credentials!,
                    credentialsCommitted: false,
                    TestContext.Current.CancellationToken),
                TestContext.Current.CancellationToken);

            await refresh.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.True(loggedBackIn);
            Assert.True(agent.HasCredentials);
        }
    }

    [Fact]
    public async Task AReentrantLoginDoesNotLeapfrogATurnAlreadyReservedAndWaiting()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            MethodInfo takeTurn = typeof(AtProtoAgent).GetMethod("TakeNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo enterTurn = typeof(AtProtoAgent).GetMethod("EnterNotificationTurnAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo finishTurn = typeof(AtProtoAgent).GetMethod("FinishNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;

            AtProtoAgent.NotificationTurn? reservedTurn = null;
            Task? reservedTurnGranted = null;
            bool authenticatedForReentrantLogin = false;

            agent.SessionEventQueueing = () =>
            {
                // Fired once, before the logout below takes or waits for its own turn. Reserves a place in the queue
                // behind it, exactly as a genuinely concurrent login committing between this point and the reentrant
                // one below would, so the reentrant login has a turn already reserved and waiting to leapfrog.
                if (reservedTurn is null)
                {
                    reservedTurn = (AtProtoAgent.NotificationTurn) takeTurn.Invoke(agent, null)!;
                    reservedTurnGranted = (Task) enterTurn.Invoke(agent, [reservedTurn, TestContext.Current.CancellationToken])!;
                }

                return Task.CompletedTask;
            };

            agent.Authenticated += (_, _) => authenticatedForReentrantLogin = true;

            agent.Unauthenticated += (_, _) =>
            {
                // Reentrant: commits and takes a place in the queue behind the one reserved above, then defers its own
                // notifications rather than raising them, exactly as the turn ahead of it, still waiting, requires.
                Login(agent).GetAwaiter().GetResult();
            };

            await agent.Logout(TestContext.Current.CancellationToken);

            // The reentrant login's own notifications are deferred behind the turn reserved above, which has not yet
            // run. Raising them here would let the reentrant login leapfrog it.
            Assert.False(authenticatedForReentrantLogin);

            // What a genuinely concurrent notification ahead of the reentrant login's own turn does once it finishes:
            // gives its own turn up, granting the one reserved above.
            finishTurn.Invoke(agent, [reservedTurn]);

            await reservedTurnGranted!.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            // The turn reserved above has now been granted and entered, exactly as a genuinely concurrent login would
            // have been. Raising its own notification is what drains, and raises, everything the reentrant login above
            // deferred, now that nothing reserved ahead of it is left waiting.
            await agent.RaiseCredentialsUpdatedAsync(
                agent.Credentials!,
                credentialsCommitted: false,
                TestContext.Current.CancellationToken,
                reservedTurn);

            finishTurn.Invoke(agent, [reservedTurn]);

            Assert.True(authenticatedForReentrantLogin);
        }
    }

    [Fact]
    public async Task AReentrantLoginDoesNotLeapfrogATurnReservedButNotYetWaiting()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            await Login(agent);

            MethodInfo takeTurn = typeof(AtProtoAgent).GetMethod("TakeNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo enterTurn = typeof(AtProtoAgent).GetMethod("EnterNotificationTurnAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo finishTurn = typeof(AtProtoAgent).GetMethod("FinishNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;

            AtProtoAgent.NotificationTurn? reservedTurn = null;
            bool authenticatedForReentrantLogin = false;

            agent.SessionEventQueueing = () =>
            {
                // Fired once, before the logout below takes or waits for its own turn. Only reserves a place in the
                // queue, exactly as a genuinely concurrent login which has committed but not yet reached
                // EnterNotificationTurnAsync would have: reserved, but with no entry of any kind in
                // _notificationTurnWaiters yet. This is the gap EarliestGenuinelyWaitingNotificationTurn has to see
                // through without it, rather than a turn already registered as waiting.
                reservedTurn ??= (AtProtoAgent.NotificationTurn) takeTurn.Invoke(agent, null)!;

                return Task.CompletedTask;
            };

            agent.Authenticated += (_, _) => authenticatedForReentrantLogin = true;

            agent.Unauthenticated += (_, _) =>
            {
                // Reentrant: commits and takes a place in the queue behind the one reserved above, then defers its own
                // notifications rather than raising them, exactly as the turn ahead of it, not yet entered but still
                // genuinely pending, requires.
                Login(agent).GetAwaiter().GetResult();
            };

            await agent.Logout(TestContext.Current.CancellationToken);

            // The reentrant login's own notifications are deferred behind the turn reserved above, which has not yet
            // entered the queue at all. Raising them here would let the reentrant login leapfrog it.
            Assert.False(authenticatedForReentrantLogin);

            // What the caller which reserved the turn above does once it gets around to it: waits for its own place,
            // exactly as InternalLogin does after committing.
            await (Task) enterTurn.Invoke(agent, [reservedTurn, TestContext.Current.CancellationToken])!;

            await agent.RaiseCredentialsUpdatedAsync(
                agent.Credentials!,
                credentialsCommitted: false,
                TestContext.Current.CancellationToken,
                reservedTurn);

            finishTurn.Invoke(agent, [reservedTurn]);

            Assert.True(authenticatedForReentrantLogin);
        }
    }

    [Fact]
    public async Task DeferredSessionEventsDrainInAscendingTurnOrderRatherThanInsertionOrder()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            MethodInfo takeTurn = typeof(AtProtoAgent).GetMethod("TakeNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo finishTurn = typeof(AtProtoAgent).GetMethod("FinishNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo raiseSessionEvent = typeof(AtProtoAgent).GetMethod("RaiseSessionEventAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

            List<string> order = [];
            bool reentered = false;

            agent.Authenticated += (_, _) =>
            {
                if (reentered)
                {
                    return;
                }

                reentered = true;

                // Two turns taken in ascending order, exactly as two reentrant commits racing under the refresh
                // semaphore would. The turn taken first is finished first below, but its event is deferred second,
                // reproducing the reverse-of-turn-order append that scheduling can produce once the semaphore is
                // released.
                AtProtoAgent.NotificationTurn earlierTurn = (AtProtoAgent.NotificationTurn) takeTurn.Invoke(agent, null)!;
                AtProtoAgent.NotificationTurn laterTurn = (AtProtoAgent.NotificationTurn) takeTurn.Invoke(agent, null)!;

                Action raiseForLaterTurn = () => order.Add("later");
                Action raiseForEarlierTurn = () => order.Add("earlier");

                ((Task) raiseSessionEvent.Invoke(agent, [raiseForLaterTurn, laterTurn])!).GetAwaiter().GetResult();
                ((Task) raiseSessionEvent.Invoke(agent, [raiseForEarlierTurn, earlierTurn])!).GetAwaiter().GetResult();

                finishTurn.Invoke(agent, [earlierTurn]);
                finishTurn.Invoke(agent, [laterTurn]);
            };

            await Login(agent).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            // Draining by insertion order would raise "later" ahead of "earlier", even though earlierTurn's caller
            // committed first. TakeNextDeferredNotification must pick the lowest safe turn number instead.
            Assert.Equal(["earlier", "later"], order);
        }
    }

    [Fact]
    public async Task DeferredNotificationsAcrossDifferentTurnsOrderByTurnNumberNotSequence()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            MethodInfo takeTurn = typeof(AtProtoAgent).GetMethod("TakeNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo finishTurn = typeof(AtProtoAgent).GetMethod("FinishNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo raiseSessionEvent = typeof(AtProtoAgent).GetMethod("RaiseSessionEventAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;

            List<string> order = [];
            bool reentered = false;

            agent.Authenticated += (_, _) =>
            {
                if (reentered)
                {
                    return;
                }

                reentered = true;

                // turnA takes the lower turn number and so committed first; turnB takes the higher one. Deferring
                // turnB's credential notification before turnA's session event gives turnB the lower sequence number
                // even though turnA committed first, reproducing a later commit reaching its own defer point sooner
                // than an earlier one delayed ahead of it.
                AtProtoAgent.NotificationTurn turnA = (AtProtoAgent.NotificationTurn) takeTurn.Invoke(agent, null)!;
                AtProtoAgent.NotificationTurn turnB = (AtProtoAgent.NotificationTurn) takeTurn.Invoke(agent, null)!;

                agent.RaiseCredentialsUpdatedAsync(
                    agent.Credentials!,
                    credentialsCommitted: true,
                    TestContext.Current.CancellationToken,
                    turnB).GetAwaiter().GetResult();

                Action raiseForTurnA = () => order.Add("sessionEventForTurnA");

                ((Task) raiseSessionEvent.Invoke(agent, [raiseForTurnA, turnA])!).GetAwaiter().GetResult();

                finishTurn.Invoke(agent, [turnA]);
                finishTurn.Invoke(agent, [turnB]);
            };

            agent.CredentialsUpdatedAsync = (_, _) =>
            {
                order.Add("credentialsUpdatedForTurnB");

                return Task.CompletedTask;
            };

            await Login(agent).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            // turnA committed first, so its session event must be delivered before turnB's credential notification,
            // even though turnB's notification was deferred first and so carries the lower sequence number. Ordering
            // by sequence alone, rather than turn number first, would reverse this.
            Assert.Equal(["sessionEventForTurnA", "credentialsUpdatedForTurnB"], order);
        }
    }

    [Fact]
    public async Task DrainingStopsRatherThanSpinningOnAnUncommittedLeftoverNotification()
    {
        RefreshTestServer refreshTestServer = new(this);

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            MethodInfo takeTurn = typeof(AtProtoAgent).GetMethod("TakeNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;
            MethodInfo finishTurn = typeof(AtProtoAgent).GetMethod("FinishNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;

            bool reentered = false;

            agent.Authenticated += (_, _) =>
            {
                if (reentered)
                {
                    return;
                }

                reentered = true;

                // An uncommitted notification, exactly as a DPoP nonce rotation defers: reentrant, for the agent's
                // own current credentials, and never committed. Its own turn is finished immediately, so it becomes
                // the only thing deferred and safe to take. TakeNextDeferredNotification never takes an uncommitted
                // notification, so the drain has to recognise nothing safe is actually takeable and stop, rather
                // than spin asking HasNotificationSafeToRaise forever.
                AtProtoAgent.NotificationTurn turn = (AtProtoAgent.NotificationTurn) takeTurn.Invoke(agent, null)!;

                agent.RaiseCredentialsUpdatedAsync(
                    agent.Credentials!,
                    credentialsCommitted: false,
                    TestContext.Current.CancellationToken,
                    turn).GetAwaiter().GetResult();

                finishTurn.Invoke(agent, [turn]);
            };

            // If the drain cannot tell the leftover is unsafe to take, it spins forever whilst still holding the
            // notification turn, and this call never returns.
            await Login(agent).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

            Assert.True(agent.HasCredentials);
        }
    }

    [Fact]
    public async Task AFailedLoginDoesNotDiscardASessionACommittedConcurrentLoginJustEstablished()
    {
        RefreshTestServer refreshTestServer = new(this) { FailNextCreateSession = true };

        using (AtProtoAgent agent = CreateAgent(refreshTestServer))
        {
            Task<AtProtoHttpResult<bool>>? concurrentGoodLogin = null;
            bool concurrentLoginWasBlocked = false;

            TaskCompletionSource<Task> concurrentLoginWaiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
            agent.LoginCredentialRefreshWaiting = wait => concurrentLoginWaiting.TrySetResult(wait);

            // Fired once the failed login's clear has taken its notification turn and still holds the refresh
            // semaphore. Starting the concurrent login here, rather than after the failed login returns, is what puts
            // it in the race the fix has to survive: it can only commit once the semaphore this clear is holding is
            // released.
            agent.FailedLoginClearingCredentialsQueueing = async () =>
            {
                agent.FailedLoginClearingCredentialsQueueing = null;

                concurrentGoodLogin = agent.Login(
                    did: ExpectedDid,
                    password: "password",
                    authFactorToken: null,
                    service: new Uri($"https://{DomainName}"),
                    cancellationToken: TestContext.Current.CancellationToken);

                Task semaphoreWait = await concurrentLoginWaiting.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
                concurrentLoginWasBlocked = !semaphoreWait.IsCompleted && !concurrentGoodLogin.IsCompleted;
            };

            AtProtoHttpResult<bool> failedLogin = await agent.Login(
                did: ExpectedDid,
                password: "wrong password",
                authFactorToken: null,
                service: new Uri($"https://{DomainName}"),
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.False(failedLogin.Succeeded);
            Assert.NotNull(concurrentGoodLogin);

            AtProtoHttpResult<bool> goodLogin = await concurrentGoodLogin.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            Assert.True(goodLogin.Succeeded);
            Assert.True(concurrentLoginWasBlocked);

            // Without holding the refresh semaphore across taking the turn and clearing, the failed login could read
            // and discard the session the concurrent login had, by then, already committed, leaving the agent
            // unauthenticated even though the concurrent login reported success.
            Assert.True(agent.HasCredentials);
        }
    }

    [Fact]
    public async Task ACancelledNotificationTheQueueHasAlreadySteppedOverIsNotLeftInTheWaiterList()
    {
        RefreshTestServer refreshTestServer = new(this);

        using AtProtoAgent agent = CreateAgent(refreshTestServer);

        MethodInfo takeTurn = typeof(AtProtoAgent).GetMethod("TakeNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;
        MethodInfo enterTurn = typeof(AtProtoAgent).GetMethod("EnterNotificationTurnAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
        MethodInfo finishTurn = typeof(AtProtoAgent).GetMethod("FinishNotificationTurn", BindingFlags.Instance | BindingFlags.NonPublic)!;
        FieldInfo waiters = typeof(AtProtoAgent).GetField("_notificationTurnWaiters", BindingFlags.Instance | BindingFlags.NonPublic)!;

        object runningTurn = takeTurn.Invoke(agent, null)!;
        object cancelledTurn = takeTurn.Invoke(agent, null)!;

        await (Task)enterTurn.Invoke(agent, [runningTurn, CancellationToken.None])!;

        using CancellationTokenSource cancellationTokenSource = new();

        Task waitingForTurn = (Task)enterTurn.Invoke(agent, [cancelledTurn, cancellationTokenSource.Token])!;

        await cancellationTokenSource.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waitingForTurn);

        // The turn ahead is given up before the cancelled call gives up its own, so the queue steps over the cancelled
        // turn first. Giving it up afterwards must not then re-record it: the queue is already past that number and
        // would never look at the entry again, so repeated cancelled notifications would grow the list without bound.
        finishTurn.Invoke(agent, [runningTurn]);
        finishTurn.Invoke(agent, [cancelledTurn]);

        Assert.Empty((IEnumerable<KeyValuePair<long, TaskCompletionSource?>>)waiters.GetValue(agent)!);
    }

    [Theory]
    [InlineData("ExpiredToken", true, null)]
    [InlineData("InvalidToken", false, null)]
    [InlineData("InvalidToken", false, "DPoP error=\"invalid_token\"")]
    [InlineData("AuthenticationRequired", false, null)]
    public async Task OnlyAnExpiredTokenResponseTriggersARefresh(string error, bool refreshExpected, string? challenge)
    {
        RefreshTestServer server = new(this);
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        AccessCredentials originalCredentials = agent.Credentials!;
        server.GetSessionError = error;
        server.GetSessionChallenge = challenge;

        AtProtoHttpResult<Session> result = await agent.GetSession(TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
        Assert.Equal(error, result.AtErrorDetail?.Error);
        Assert.Equal("Original request failed.", result.AtErrorDetail?.Message);
        Assert.Equal(1, server.GetSessionAttemptCount);
        Assert.Equal(refreshExpected ? 1 : 0, server.RefreshAttemptCount);
        if (refreshExpected)
        {
            Assert.Equal(CredentialRefreshStatus.Succeeded, result.CredentialRefresh?.Status);
            Assert.NotSame(originalCredentials, agent.Credentials);
        }
        else
        {
            Assert.Null(result.CredentialRefresh);
            Assert.Same(originalCredentials, agent.Credentials);
        }
    }

    [Theory]
    [InlineData(400, CredentialRefreshStatus.Rejected)]
    [InlineData(503, CredentialRefreshStatus.OutcomeUnknown)]
    public async Task AnExpiredTokenResponsePreservesRefreshFailureDetails(
        int refreshStatus,
        CredentialRefreshStatus expectedRefreshStatus)
    {
        RefreshTestServer server = new(this);
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        AccessCredentials originalCredentials = agent.Credentials!;
        server.GetSessionError = "ExpiredToken";
        server.RefreshFailureStatus = refreshStatus;

        AtProtoHttpResult<Session> result = await agent.GetSession(TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
        Assert.Equal("ExpiredToken", result.AtErrorDetail?.Error);
        Assert.Equal("Original request failed.", result.AtErrorDetail?.Message);
        Assert.Equal(expectedRefreshStatus, result.CredentialRefresh?.Status);
        Assert.Equal((HttpStatusCode)refreshStatus, result.CredentialRefresh?.StatusCode);
        Assert.Equal(1, server.GetSessionAttemptCount);
        Assert.Equal(1, server.RefreshAttemptCount);
        Assert.Same(originalCredentials, agent.Credentials);
    }

    [Fact]
    public async Task AnExpiredResponseFromAReplacedSessionDoesNotRefreshTheNewSession()
    {
        RefreshTestServer server = new(this);
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        AccessCredentials originalCredentials = agent.Credentials!;
        server.GetSessionError = "ExpiredToken";
        server.GateGetSession = true;

        Task<AtProtoHttpResult<Session>> request = agent.GetSession(TestContext.Current.CancellationToken);
        await server.GetSessionEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        AccessCredentials replacementCredentials = new(
            service: originalCredentials.Service,
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: originalCredentials.AccessToken,
            refreshToken: "replacement-refresh-token",
            did: new Did(OtherDid));
        agent.Credentials = replacementCredentials;
        server.ReleaseGetSession.TrySetResult();

        AtProtoHttpResult<Session> result = await request.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(CredentialRefreshStatus.Superseded, result.CredentialRefresh?.Status);
        Assert.Equal(0, server.RefreshAttemptCount);
        Assert.Same(replacementCredentials, agent.Credentials);
    }

    [Theory]
    [InlineData(false, CredentialRefreshStatus.Succeeded)]
    [InlineData(true, CredentialRefreshStatus.Superseded)]
    public async Task ADelayedExpiredResponseRecognizesOnlyARefreshOfItsOwnSession(
        bool replaceSession,
        CredentialRefreshStatus expectedStatus)
    {
        RefreshTestServer server = new(this) { GetSessionError = "ExpiredToken", GateGetSession = true };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        Task<AtProtoHttpResult<Session>> request = agent.GetSession(TestContext.Current.CancellationToken);
        await server.GetSessionEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);

        AccessCredentials refreshed = agent.Credentials!;
        if (replaceSession)
        {
            agent.Credentials = new AccessCredentials(
                service: refreshed.Service,
                authenticationType: refreshed.AuthenticationType,
                accessToken: refreshed.AccessToken,
                refreshToken: refreshed.RefreshToken,
                did: refreshed.Did,
                expiresOn: refreshed.ExpiresOn);
        }

        server.ReleaseGetSession.TrySetResult();
        AtProtoHttpResult<Session> result = await request.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal("ExpiredToken", result.AtErrorDetail?.Error);
        Assert.Equal(expectedStatus, result.CredentialRefresh?.Status);
        Assert.Equal(1, server.RefreshAttemptCount);
        Assert.Equal(1, server.GetSessionAttemptCount);
    }

    [Fact]
    public async Task ConcurrentExpiredResponsesExchangeTheRefreshTokenOnceWithoutReplayingRequests()
    {
        RefreshTestServer server = new(this);
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        server.GetSessionError = "ExpiredToken";
        server.GateGetSession = true;
        server.GetSessionRequestsBeforeRelease = 2;

        Task<AtProtoHttpResult<Session>> first = agent.GetSession(TestContext.Current.CancellationToken);
        Task<AtProtoHttpResult<Session>> second = agent.GetSession(TestContext.Current.CancellationToken);
        await server.GetSessionEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        server.ReleaseGetSession.TrySetResult();

        AtProtoHttpResult<Session>[] results = await Task.WhenAll(first, second)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.All(results, result =>
        {
            Assert.False(result.Succeeded);
            Assert.Equal("ExpiredToken", result.AtErrorDetail?.Error);
            Assert.NotNull(result.CredentialRefresh);
        });
        Assert.Contains(results, result => result.CredentialRefresh!.Succeeded);
        Assert.Equal(2, server.GetSessionAttemptCount);
        Assert.Equal(1, server.RefreshAttemptCount);
    }

    [Fact]
    public async Task PersistenceFailurePropagatesAfterRotatedCredentialsArePublished()
    {
        RefreshTestServer server = new(this);
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        AccessCredentials originalCredentials = agent.Credentials!;
        agent.CredentialsUpdatedAsync = (_, _) => Task.FromException(new InvalidOperationException("Persistence failed."));

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => agent.RefreshCredentials(TestContext.Current.CancellationToken));

        Assert.Equal("Persistence failed.", exception.Message);
        Assert.NotSame(originalCredentials, agent.Credentials);
        Assert.NotEqual(originalCredentials.RefreshToken, agent.Credentials!.RefreshToken);
        Assert.Equal(1, server.RefreshAttemptCount);
        Assert.True(IsRefreshTimerEnabled(agent));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AConcurrentRefreshWaitsForPersistenceAndObservesItsFailure(bool rejectedRequest, bool persistenceFails)
    {
        RefreshTestServer server = new(this);
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        AccessCredentials originalCredentials = agent.Credentials!;
        TaskCompletionSource persistenceEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releasePersistence = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.CredentialsUpdatedAsync = async (_, _) =>
        {
            persistenceEntered.TrySetResult();
            await releasePersistence.Task;

            if (persistenceFails)
            {
                throw new InvalidOperationException("Persistence failed.");
            }
        };

        Task<CredentialRefreshResult> first = agent.RefreshCredentials(TestContext.Current.CancellationToken);
        Task<CredentialRefreshResult> concurrent;
        bool completedBeforePersistence;
        try
        {
            await persistenceEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

            concurrent = rejectedRequest
                ? agent.RefreshRejectedCredentials(originalCredentials, originalCredentials.AccessToken, TestContext.Current.CancellationToken)
                : agent.RefreshCredentials(originalCredentials, cancellationToken: TestContext.Current.CancellationToken);
            completedBeforePersistence = concurrent.IsCompleted;
        }
        finally
        {
            releasePersistence.TrySetResult();
        }

        if (persistenceFails)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => first);
            await Assert.ThrowsAsync<InvalidOperationException>(() => concurrent);
        }
        else
        {
            Assert.True((await first).Succeeded);
            Assert.True((await concurrent).Succeeded);
        }

        Assert.False(completedBeforePersistence);
        Assert.Equal(1, server.RefreshAttemptCount);
        Assert.NotSame(originalCredentials, agent.Credentials);
    }

    [Fact]
    public async Task ReplacingTheSessionReleasesAConcurrentRefreshWaitingForPersistence()
    {
        RefreshTestServer server = new(this);
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        AccessCredentials originalCredentials = agent.Credentials!;
        TaskCompletionSource persistenceEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releasePersistence = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.CredentialsUpdatedAsync = async (_, _) =>
        {
            persistenceEntered.TrySetResult();
            await releasePersistence.Task;
        };

        Task<CredentialRefreshResult> first = agent.RefreshCredentials(TestContext.Current.CancellationToken);
        try
        {
            await persistenceEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Task<CredentialRefreshResult> concurrent = agent.RefreshRejectedCredentials(
                originalCredentials,
                originalCredentials.AccessToken,
                TestContext.Current.CancellationToken);
            Assert.False(concurrent.IsCompleted);

            agent.Credentials = new AccessCredentials(
                service: originalCredentials.Service,
                authenticationType: originalCredentials.AuthenticationType,
                accessToken: "replacement-access-token",
                refreshToken: "replacement-refresh-token",
                did: originalCredentials.Did);

            Assert.Equal(
                CredentialRefreshStatus.Superseded,
                (await concurrent.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).Status);
        }
        finally
        {
            releasePersistence.TrySetResult();
        }

        Assert.True((await first).Succeeded);
        Assert.Equal(1, server.RefreshAttemptCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefreshRequestedByItsOwnPersistenceCallbackDoesNotDeadlock(bool rejectedRequest)
    {
        RefreshTestServer server = new(this);
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        AccessCredentials originalCredentials = agent.Credentials!;
        CredentialRefreshResult? nestedResult = null;
        agent.CredentialsUpdatedAsync = async (_, cancellationToken) =>
        {
            Task<CredentialRefreshResult> nested = rejectedRequest
                ? agent.RefreshRejectedCredentials(originalCredentials, originalCredentials.AccessToken, cancellationToken)
                : agent.RefreshCredentials(originalCredentials, cancellationToken: cancellationToken);
            nestedResult = await nested.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        };

        CredentialRefreshResult result = await agent.RefreshCredentials(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(nestedResult?.Succeeded);
        Assert.Equal(1, server.RefreshAttemptCount);
    }

    private static AtProtoAgent CreateAgent(
        RefreshTestServer refreshTestServer,
        TimeProvider? timeProvider = null,
        bool enableBackgroundTokenRefresh = true)
    {
        return new AtProtoAgent(
            new Uri($"https://{DomainName}"),
            new TestHttpClientFactory(refreshTestServer.TestServer),
            new AtProtoAgentOptions()
            {
                PlcDirectoryServer = new Uri($"https://{DomainName}"),
                TimeProvider = timeProvider ?? TimeProvider.System,
                EnableBackgroundTokenRefresh = enableBackgroundTokenRefresh
            });
    }

    private static async Task Login(AtProtoAgent agent)
    {
        AtProtoHttpResult<bool> loginResult = await agent.Login(
            did: ExpectedDid,
            password: "password",
            authFactorToken: null,
            service: new Uri($"https://{DomainName}"),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(loginResult.Succeeded);
        Assert.True(agent.HasCredentials);
    }

    /// <summary>
    /// A test server which supports session creation and refresh, counting how often a session is refreshed.
    /// </summary>
    private sealed class RefreshTestServer
    {
        private int _refreshCount;
        private int _refreshAttemptCount;
        private int _getSessionAttemptCount;
        private int _tokenSerialNumber;

        internal RefreshTestServer(CredentialRefreshTests test, TimeProvider? timeProvider = null)
        {
            TimeProvider = timeProvider ?? TimeProvider.System;
            TestServer = TestServerBuilder.CreateServer(DomainName, context => Handle(test, context));
        }

        internal TestServer TestServer { get; }

        internal TimeProvider TimeProvider { get; }

        internal bool FailRefresh { get; set; }

        internal int? RefreshFailureStatus { get; set; }

        internal string? GetSessionError { get; set; }

        internal string? GetSessionChallenge { get; set; }

        internal bool GateGetSession { get; set; }

        internal int GetSessionRequestsBeforeRelease { get; set; } = 1;

        internal TaskCompletionSource GetSessionEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource ReleaseGetSession { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// When <see langword="true"/>, the next <c>createSession</c> call fails with a 400 and the flag resets itself,
        /// so a test can fail exactly one login attempt without affecting any which follow it.
        /// </summary>
        internal bool FailNextCreateSession { get; set; }

        internal bool IssueOpaqueAccessTokenOnRefresh { get; set; }

        internal string? RefreshAccessToken { get; set; }

        internal string? RefreshToken { get; set; }

        /// <summary>
        /// The DID the server issues a refreshed session for. Set to something other than the account being refreshed
        /// to model a server which answers with a session for the wrong actor.
        /// </summary>
        internal Did IssuedDid { get; set; } = new Did(ExpectedDid);

        /// <summary>
        /// When set, a refreshed session response does not identify the account it was issued for.
        /// </summary>
        internal bool OmitIssuedDid { get; set; }

        internal bool GateRefresh { get; set; }

        /// <summary>
        /// Completed once a refresh has reached the server and is waiting on <see cref="ReleaseRefresh"/>.
        /// </summary>
        internal TaskCompletionSource RefreshEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Completing this lets a gated refresh finish, so a test can do work whilst the refresh is in flight.
        /// </summary>
        internal TaskCompletionSource ReleaseRefresh { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TimeSpan AccessJwtLifetime { get; set; } = TimeSpan.FromMinutes(15);

        internal int RefreshCount => Volatile.Read(ref _refreshCount);

        internal int RefreshAttemptCount => Volatile.Read(ref _refreshAttemptCount);

        internal int GetSessionAttemptCount => Volatile.Read(ref _getSessionAttemptCount);

        private async Task Handle(CredentialRefreshTests test, HttpContext context)
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            if (request.Path == $"/{ExpectedDid}")
            {
                response.StatusCode = 200;
                DidDocument didDocument = new(
                    id: $"did:web:{DomainName}",
                    context: ["https://www.w3.org/ns/did/v1"],
                    alsoKnownAs: null,
                    verificationMethods: null,
                    services: [new(id: "#atproto_pds", type: "atprotopds", serviceEndpoint: new Uri($"https://{DomainName}"))]);
                await response.WriteAsJsonAsync(didDocument, test._jsonSerializerOptions);
            }
            else if (request.Path == "/xrpc/com.atproto.server.createSession" && request.Method == HttpMethod.Post.Method)
            {
                if (FailNextCreateSession)
                {
                    FailNextCreateSession = false;
                    response.StatusCode = 400;
                    return;
                }

                response.StatusCode = 200;

                await response.WriteAsJsonAsync(
                    new CreateSessionResponse(
                        accessJwt: CreateAccessJwt(),
                        refreshJwt: NextRefreshToken(),
                        handle: DomainName,
                        did: ExpectedDid),
                    test._jsonSerializerOptions);
            }
            else if (request.Path == "/xrpc/com.atproto.server.refreshSession" && request.Method == HttpMethod.Post.Method)
            {
                if (GateRefresh)
                {
                    RefreshEntered.TrySetResult();
                    await ReleaseRefresh.Task.ConfigureAwait(false);
                }

                if (FailRefresh || RefreshFailureStatus is not null)
                {
                    Interlocked.Increment(ref _refreshAttemptCount);
                    response.StatusCode = RefreshFailureStatus ?? 400;
                    response.ContentType = "application/json";
                    await response.WriteAsync("""{"error":"InvalidToken","message":"Refresh failed."}""");
                    return;
                }

                Interlocked.Increment(ref _refreshAttemptCount);
                Interlocked.Increment(ref _refreshCount);

                response.StatusCode = 200;

                if (OmitIssuedDid)
                {
                    response.ContentType = "application/json";
                    await response.WriteAsync($$"""{"accessJwt":"{{CreateAccessJwt()}}","refreshJwt":"{{NextRefreshToken()}}","handle":"{{DomainName}}","active":true}""");
                    return;
                }

                await response.WriteAsJsonAsync(
                    new RefreshSessionResponse(
                        accessJwt: RefreshAccessToken ?? (IssueOpaqueAccessTokenOnRefresh ? "opaque-access-token" : CreateAccessJwt()),
                        refreshJwt: RefreshToken ?? NextRefreshToken(),
                        handle: new Handle(DomainName),
                        did: IssuedDid,
                        didDoc: null,
                        active: true,
                        status: null),
                    test._jsonSerializerOptions);
            }
            else if (request.Path == "/xrpc/com.atproto.server.deleteSession" && request.Method == HttpMethod.Post.Method)
            {
                response.StatusCode = 200;
                await response.WriteAsJsonAsync(new EmptyResponse(), test._jsonSerializerOptions);
            }
            else if (request.Path == "/xrpc/com.atproto.server.getSession")
            {
                int attempt = Interlocked.Increment(ref _getSessionAttemptCount);
                if (GateGetSession)
                {
                    if (attempt == GetSessionRequestsBeforeRelease)
                    {
                        GetSessionEntered.TrySetResult();
                    }

                    await ReleaseGetSession.Task.WaitAsync(context.RequestAborted);
                }

                if (GetSessionError is string error)
                {
                    response.StatusCode = StatusCodes.Status401Unauthorized;
                    if (GetSessionChallenge is string challenge)
                    {
                        response.Headers.WWWAuthenticate = challenge;
                    }

                    response.ContentType = "application/json";
                    await response.WriteAsync($$"""{"error":"{{error}}","message":"Original request failed."}""");
                    return;
                }

                response.StatusCode = 200;

                await response.WriteAsJsonAsync(
                    new GetSessionResponse(
                        handle: new Handle(DomainName),
                        did: IssuedDid,
                        email: null,
                        emailConfirmed: null,
                        emailAuthFactor: null,
                        didDoc: null,
                        active: true,
                        status: null),
                    test._jsonSerializerOptions);
            }
            else
            {
                response.StatusCode = 404;
            }
        }

        private string CreateAccessJwt() => JwtBuilder.CreateJwt(
            IssuedDid,
            $"did:web:{DomainName}",
            expiresIn: AccessJwtLifetime,
            timeProvider: TimeProvider);

        private string NextRefreshToken() => $"refreshToken{Interlocked.Increment(ref _tokenSerialNumber)}";
    }
}
