// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

using idunno.AtProto.Authentication;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace idunno.AtProto.Integration.Test;

[ExcludeFromCodeCoverage]
public class OAuthCredentialRefreshTests
{
    private sealed class TrackingFactoryContent(Action onDispose) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            byte[] content = Encoding.UTF8.GetBytes("token=token&token_type_hint=refresh_token");

            return stream.WriteAsync(content).AsTask();
        }

        protected override bool TryComputeLength(out long length)
        {
            length = "token=token&token_type_hint=refresh_token".Length;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                onDispose();
            }

            base.Dispose(disposing);
        }

        internal TrackingFactoryContent SetFormContentType()
        {
            Headers.ContentType = new("application/x-www-form-urlencoded");
            return this;
        }
    }

    private const string DomainName = "oauth.test.internal";
    private const string ServerDid = $"did:web:{DomainName}";
    private const string Authority = $"https://{DomainName}/";
    private const string AccountDid = "did:plc:oauthaccount";
    private const string OtherDid = "did:plc:someoneelse";

    /// <summary>
    /// A public signing key for the test authorization server's discovery document. Duende will not load a discovery
    /// document which does not offer a key set.
    /// </summary>
    private static readonly string s_signingKeyJson = CreatePublicSigningKeyJson();

    private static string CreatePublicSigningKeyJson()
    {
        using RSA rsa = RSA.Create(2048);

        RSAParameters parameters = rsa.ExportParameters(false);

        string modulus = Base64UrlEncoder.Encode(parameters.Modulus!);
        string exponent = Base64UrlEncoder.Encode(parameters.Exponent!);

        return $$"""{"kty":"RSA","use":"sig","alg":"RS256","kid":"test","n":"{{modulus}}","e":"{{exponent}}"}""";
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData("atproto", 0)]
    public async Task ExplicitRestoreRefreshesOnlyWhenGrantedScopeIsMissing(string? grantedScope, int expectedRefreshes)
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);
        DPoPAccessCredentials saved = new(
            service: new Uri($"https://{DomainName}"),
            accessToken: "opaque-access-token",
            refreshToken: "initialRefreshToken",
            dPoPProofKey: JwtBuilder.CreateProofKey(),
            dPoPNonce: "nonce",
            did: new Did(AccountDid))
        {
            GrantedScope = grantedScope
        };

        Assert.True(await agent.Login(saved, TestContext.Current.CancellationToken));

        Assert.Equal(expectedRefreshes, server.RefreshCount);
        Assert.Equal("atproto", Assert.IsType<DPoPAccessCredentials>(agent.Credentials).GrantedScope);
    }

    [Theory]
    [InlineData(true, null, 9)]
    [InlineData(false, null, 60)]
    [InlineData(false, 15, 15)]
    public async Task RestoredOAuthCredentialsRefreshAtTheSavedExpiryOrFallback(
        bool includeExpiry,
        int? fallbackMinutes,
        int minutesUntilRefresh)
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OAuthTestServer server = new()
        {
            IncludeTokenExpiry = includeExpiry,
            IssuedAccessToken = "opaque-access-token"
        };
        DPoPAccessCredentials issued;
        using (AtProtoAgent issuingAgent = CreateAgent(server, timeProvider: clock))
        {
            await Login(issuingAgent);
            Assert.True((await issuingAgent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
            issued = Assert.IsType<DPoPAccessCredentials>(issuingAgent.Credentials);
            Assert.Equal(includeExpiry ? clock.GetUtcNow().AddMinutes(15) : DateTimeOffset.MaxValue, issued.ExpiresOn);
        }

        TimeSpan offlineDuration = TimeSpan.FromMinutes(5);
        clock.Advance(offlineDuration);
        using AtProtoAgent agent = CreateAgent(server, timeProvider: clock);
        if (fallbackMinutes is int minutes)
        {
            agent.Options!.CredentialRefreshFallbackInterval = TimeSpan.FromMinutes(minutes);
        }

        DPoPAccessCredentials restored = new(
            service: issued.Service,
            accessToken: issued.AccessToken,
            refreshToken: issued.RefreshToken,
            dPoPProofKey: issued.DPoPProofKey,
            dPoPNonce: issued.DPoPNonce,
            did: issued.Did,
            expiresOn: issued.ExpiresOn)
        {
            GrantedScope = issued.GrantedScope
        };
        Assert.True(await agent.Login(restored, TestContext.Current.CancellationToken));
        Assert.Equal(1, server.RefreshCount);

        TimeSpan dueIn = TimeSpan.FromMinutes(minutesUntilRefresh);
        Assert.True(agent.CredentialRefreshTimerEnabled);
        Assert.Equal(dueIn.TotalMilliseconds, agent.CredentialRefreshTimerInterval);

        TaskCompletionSource<AccessCredentials> updated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.CredentialsUpdatedAsync = (args, _) =>
        {
            updated.TrySetResult(args.AccessCredentials);
            return Task.CompletedTask;
        };

        clock.Advance(dueIn - TimeSpan.FromSeconds(1));
        Assert.Equal(1, server.RefreshCount);
        clock.Advance(TimeSpan.FromSeconds(1));
        AccessCredentials refreshed = await updated.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(2, server.RefreshCount);
        Assert.Equal(issued.RefreshToken, server.RefreshRequestedToken);
        Assert.NotEqual(issued.RefreshToken, refreshed.RefreshToken);
    }

    [Fact]
    public async Task ARefreshWhichIssuesATokenForTheSameAccountSucceeds()
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);

        await Login(agent);

        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);

        Assert.NotNull(agent.Credentials);
        Assert.Equal(new Did(AccountDid), agent.Credentials.Did);
        Assert.Equal(server.LastIssuedRefreshToken, agent.Credentials.RefreshToken);
    }

    [Theory]
    [InlineData("DPoP", true)]
    [InlineData("dpop", true)]
    [InlineData("Bearer", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public async Task OAuthRefreshRequiresADPoPTokenType(string? tokenType, bool valid)
    {
        OAuthTestServer server = new() { IssuedTokenType = tokenType, IssuedAccessToken = "opaque-access-token" };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);
        AccessCredentials originalCredentials = agent.Credentials!;

        CredentialRefreshResult result = await agent.RefreshCredentials(TestContext.Current.CancellationToken);

        Assert.Equal(valid ? CredentialRefreshStatus.Succeeded : CredentialRefreshStatus.InvalidResponse, result.Status);
        Assert.Equal(1, server.RefreshCount);
        if (valid)
        {
            Assert.Equal("opaque-access-token", agent.Credentials!.AccessToken);
        }
        else
        {
            Assert.Same(originalCredentials, agent.Credentials);
            Assert.IsType<OAuthException>(result.Exception);
        }
    }

    [Theory]
    [InlineData("", "new-refresh-token")]
    [InlineData("  ", "new-refresh-token")]
    [InlineData("new-access-token", "")]
    [InlineData("new-access-token", "  ")]
    public async Task OAuthRefreshWithInvalidTokenValuesDoesNotPublishCredentials(string accessToken, string refreshToken)
    {
        OAuthTestServer server = new() { IssuedAccessToken = accessToken, IssuedRefreshToken = refreshToken };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);
        AccessCredentials originalCredentials = agent.Credentials!;

        CredentialRefreshResult result = await agent.RefreshCredentials(TestContext.Current.CancellationToken);

        Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
        Assert.Same(originalCredentials, agent.Credentials);
        Assert.False((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(1, server.RefreshCount);
    }

    [Fact]
    public async Task OAuthRefreshTokensWithDifferentProofKeysAreNotConfused()
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);
        DPoPAccessCredentials original = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);

        DPoPRefreshCredential otherSession = new(
            service: original.Service,
            refreshToken: original.RefreshToken,
            dPoPProofKey: JwtBuilder.CreateProofKey(),
            dPoPNonce: "nonce");
        CredentialRefreshResult result = await agent.RefreshCredentials(otherSession, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(2, server.RefreshCount);
        Assert.Equal(otherSession.DPoPProofKey, Assert.IsType<DPoPAccessCredentials>(agent.Credentials).DPoPProofKey);
    }

    [Fact]
    public async Task MutatingASuppliedOAuthRefreshCredentialDoesNotChangeTheExchangeInFlight()
    {
        OAuthTestServer server = new() { GateRefresh = true };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);
        DPoPAccessCredentials original = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        DPoPRefreshCredential supplied = new(original);
        Task<CredentialRefreshResult> refresh = agent.RefreshCredentials(supplied, cancellationToken: TestContext.Current.CancellationToken);

        try
        {
            await server.RefreshEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            supplied.RefreshToken = "different-refresh-token";
            supplied.DPoPProofKey = JwtBuilder.CreateProofKey();
        }
        finally
        {
            server.ReleaseRefresh.TrySetResult();
        }

        Assert.True((await refresh).Succeeded);
        Assert.Equal(original.DPoPProofKey, Assert.IsType<DPoPAccessCredentials>(agent.Credentials).DPoPProofKey);
        Assert.True((await agent.RefreshCredentials(original, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(1, server.RefreshCount);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task AConcurrentOAuthRefreshWaitsForPersistenceAndObservesItsFailure(bool rejectedRequest, bool persistenceFails)
    {
        OAuthTestServer server = new() { IssuedAccessToken = "opaque-access-token" };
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
        Assert.Equal(1, server.RefreshCount);
        Assert.Equal("opaque-access-token", agent.Credentials!.AccessToken);
    }

    [Fact]
    public async Task CancellingAConcurrentOAuthRefreshDoesNotCancelThePublishedCredentialNotification()
    {
        OAuthTestServer server = new();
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
            using CancellationTokenSource cancellation = new();
            Task<CredentialRefreshResult> concurrent = agent.RefreshRejectedCredentials(
                originalCredentials,
                originalCredentials.AccessToken,
                cancellation.Token);

            Assert.False(concurrent.IsCompleted);
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => concurrent);
            Assert.False(first.IsCompleted);
        }
        finally
        {
            releasePersistence.TrySetResult();
        }

        Assert.True((await first).Succeeded);
        Assert.Equal(1, server.RefreshCount);
    }

    [Fact]
    public async Task AConcurrentOAuthRefreshWaitsForTheLatestSuccessivePersistence()
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);
        AccessCredentials originalCredentials = agent.Credentials!;
        TaskCompletionSource firstEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondQueued = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseFirst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseSecond = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int notifications = 0;
        agent.CredentialsUpdatedAsync = async (_, _) =>
        {
            if (Interlocked.Increment(ref notifications) == 1)
            {
                firstEntered.TrySetResult();
                await releaseFirst.Task;
            }
            else
            {
                secondEntered.TrySetResult();
                await releaseSecond.Task;
            }
        };

        Task<CredentialRefreshResult> first = agent.RefreshCredentials(TestContext.Current.CancellationToken);
        Task<CredentialRefreshResult> second;
        Task<CredentialRefreshResult> concurrent;
        try
        {
            await firstEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            agent.CredentialNotificationQueueing = _ => secondQueued.TrySetResult();
            second = agent.RefreshCredentials(TestContext.Current.CancellationToken);
            await secondQueued.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            concurrent = agent.RefreshRejectedCredentials(
                originalCredentials,
                originalCredentials.AccessToken,
                TestContext.Current.CancellationToken);

            releaseFirst.TrySetResult();
            await secondEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.False(concurrent.IsCompleted);
        }
        finally
        {
            releaseFirst.TrySetResult();
            releaseSecond.TrySetResult();
        }

        Assert.True((await first).Succeeded);
        Assert.True((await second).Succeeded);
        Assert.True((await concurrent).Succeeded);
        Assert.Equal(2, server.RefreshCount);
        Assert.Equal(2, notifications);
    }

    [Theory]
    [InlineData("invalid_grant", false, 1)]
    [InlineData("use_dpop_nonce", false, 2)]
    [InlineData("use_dpop_nonce", true, 2)]
    public async Task RefreshRetriesOnlyAnExplicitNonceChallenge(string error, bool challengeInHeader, int expectedRequests)
    {
        OAuthTestServer server = new() { TokenError = error, TokenErrorInHeader = challengeInHeader };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        CredentialRefreshResult result = await agent.RefreshCredentials(TestContext.Current.CancellationToken);

        Assert.Equal(CredentialRefreshStatus.Rejected, result.Status);
        Assert.Equal(expectedRequests, server.RefreshCount);
    }

    [Theory]
    [InlineData("ExpiredToken", null)]
    [InlineData("invalid_token", "DPoP error=\"invalid_token\", error_description=\"\\\"exp\\\" claim timestamp check failed\"")]
    [InlineData("invalid_token", "DPoP algs=\"ES256\", error=\"invalid_token\"")]
    [InlineData("InvalidToken", "dpop error=invalid_token")]
    public async Task AnExpiredOAuthRequestRefreshesWithoutReplayingTheOriginalRequest(string error, string? challenge)
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        AccessCredentials originalCredentials = agent.Credentials!;
        server.GetSessionError = error;
        server.GetSessionChallenge = challenge;

        AtProtoHttpResult<Session> result = await agent.GetSession(TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
        Assert.Equal(error, result.AtErrorDetail?.Error);
        Assert.Equal(CredentialRefreshStatus.Succeeded, result.CredentialRefresh?.Status);
        Assert.Equal(2, server.GetSessionNonces.Count);
        Assert.Equal(1, server.RefreshCount);
        Assert.NotSame(originalCredentials, agent.Credentials);
    }

    [Theory]
    [InlineData("invalid_token", null, 401)]
    [InlineData("invalid_token", "Bearer error=\"invalid_token\"", 401)]
    [InlineData("insufficient_scope", "DPoP error=\"insufficient_scope\"", 401)]
    [InlineData("invalid_token", "DPoP error_description=\"invalid_token\"", 401)]
    [InlineData("invalid_token", "DPoP error=\"invalid_token\"", 403)]
    public async Task AnOAuthRejectionWithoutAnInvalidTokenChallengeDoesNotRefresh(string error, string? challenge, int statusCode)
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        AccessCredentials originalCredentials = agent.Credentials!;
        server.GetSessionError = error;
        server.GetSessionChallenge = challenge;
        server.GetSessionErrorStatus = statusCode;

        AtProtoHttpResult<Session> result = await agent.GetSession(TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal((HttpStatusCode)statusCode, result.StatusCode);
        Assert.Equal(error, result.AtErrorDetail?.Error);
        Assert.Null(result.CredentialRefresh);
        Assert.Equal(0, server.RefreshCount);
        Assert.Same(originalCredentials, agent.Credentials);
    }

    [Theory]
    [InlineData("ExpiredToken", null)]
    [InlineData("invalid_token", "DPoP error=\"invalid_token\"")]
    public async Task ADelayedExpiredOAuthResponseRecognizesTheCompletedRefresh(string error, string? challenge)
    {
        OAuthTestServer server = new() { GetSessionError = error, GetSessionChallenge = challenge, GateGetSession = true };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        Task<AtProtoHttpResult<Session>> request = agent.GetSession(TestContext.Current.CancellationToken);
        await server.GetSessionEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
        server.ReleaseGetSession.TrySetResult();

        AtProtoHttpResult<Session> result = await request.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(error, result.AtErrorDetail?.Error);
        Assert.Equal(CredentialRefreshStatus.Succeeded, result.CredentialRefresh?.Status);
        Assert.Equal(1, server.RefreshCount);
        Assert.Equal(2, server.GetSessionNonces.Count);
    }

    [Theory]
    [InlineData("protectedResourceUnavailable")]
    [InlineData("authorizationServerUnavailable")]
    [InlineData("missingAuthorizeEndpoint")]
    public async Task APreSendManualFailureLeavesTheOriginalTimerDeadlineUnchanged(string discoveryFailure)
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server, timeProvider: clock);
        await Login(agent);

        clock.Advance(TimeSpan.FromMinutes(20));
        server.FailProtectedResourceDiscovery = discoveryFailure == "protectedResourceUnavailable";
        server.FailAuthorizationDiscovery = discoveryFailure == "authorizationServerUnavailable";
        server.OmitAuthorizeEndpoint = discoveryFailure == "missingAuthorizeEndpoint";
        CredentialRefreshResult result = await agent.RefreshCredentials(TestContext.Current.CancellationToken);

        Assert.Equal(CredentialRefreshStatus.NotSent, result.Status);
        Assert.True(agent.CredentialRefreshTimerEnabled);
        Assert.Equal(0, server.RefreshCount);
        if (!server.FailProtectedResourceDiscovery)
        {
            Assert.IsType<OAuthException>(result.Exception);
        }

        server.FailProtectedResourceDiscovery = false;
        server.FailAuthorizationDiscovery = false;
        server.OmitAuthorizeEndpoint = false;
        TaskCompletionSource credentialsUpdated = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.CredentialsUpdatedAsync = (_, _) =>
        {
            credentialsUpdated.TrySetResult();
            return Task.CompletedTask;
        };

        clock.Advance(TimeSpan.FromMinutes(40) - TimeSpan.FromSeconds(1));
        Assert.Equal(0, server.RefreshCount);
        clock.Advance(TimeSpan.FromSeconds(1));
        await credentialsUpdated.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(1, server.RefreshCount);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(null, false)]
    [InlineData(9, false)]
    [InlineData(null, true)]
    public async Task PreSendBackgroundFailuresBackOffAndReturnToTheConfiguredFallback(
        int? configuredAttempts,
        bool failAuthorizationDiscovery)
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server, timeProvider: clock);
        if (configuredAttempts is int attempts)
        {
            agent.Options!.CredentialRefreshMaximumAttempts = attempts;
        }

        agent.Options!.CredentialRefreshFallbackInterval = TimeSpan.FromMinutes(30);
        await Login(agent);

        server.FailProtectedResourceDiscovery = !failAuthorizationDiscovery;
        server.FailAuthorizationDiscovery = failAuthorizationDiscovery;
        int maximumAttempts = configuredAttempts ?? 3;
        for (int attempt = 1; attempt <= maximumAttempts; attempt++)
        {
            await InvokeBackgroundRefresh(agent);

            int expectedMinutes = attempt == maximumAttempts
                ? 30
                : Math.Min(1 << Math.Min(attempt - 1, 6), 60);
            Assert.True(agent.CredentialRefreshTimerEnabled);
            Assert.Equal(TimeSpan.FromMinutes(expectedMinutes).TotalMilliseconds, agent.CredentialRefreshTimerInterval);
        }

        Assert.Equal(maximumAttempts, server.ProtectedResourceDiscoveryCount);
        Assert.Equal(0, server.RefreshCount);
    }

    [Theory]
    [InlineData(400, CredentialRefreshStatus.Rejected)]
    [InlineData(503, CredentialRefreshStatus.OutcomeUnknown)]
    public async Task OAuthTokenEndpointFailuresAreClassifiedAfterSending(
        int statusCode,
        CredentialRefreshStatus expectedStatus)
    {
        OAuthTestServer server = new() { TokenError = "invalid_grant", TokenErrorStatus = statusCode };
        using AtProtoAgent agent = CreateAgent(server);
        await Login(agent);

        CredentialRefreshResult result = await agent.RefreshCredentials(TestContext.Current.CancellationToken);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal((HttpStatusCode)statusCode, result.StatusCode);
        Assert.Equal(1, server.RefreshCount);
        Assert.False(agent.CredentialRefreshTimerEnabled);
    }

    [Fact]
    public async Task AnOAuthTransportFailureAfterEnteringTheTokenHandlerIsOutcomeUnknown()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OAuthTestServer server = new() { FailTokenTransport = true };
        using AtProtoAgent agent = CreateAgent(server, timeProvider: clock);
        await Login(agent);

        CredentialRefreshResult result = await agent.RefreshCredentials(TestContext.Current.CancellationToken);

        Assert.Equal(CredentialRefreshStatus.OutcomeUnknown, result.Status);
        Assert.Equal(1, server.FailedTokenTransportAttempts);
        Assert.False(agent.CredentialRefreshTimerEnabled);
        clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, server.FailedTokenTransportAttempts);
    }

    [Fact]
    public async Task AnExpiredOAuthRequestRecoversAfterAnAmbiguousBackgroundRefreshWithoutReplay()
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OAuthTestServer server = new() { FailTokenTransport = true };
        using AtProtoAgent agent = CreateAgent(server, timeProvider: clock);
        await Login(agent);

        AccessCredentials originalCredentials = agent.Credentials!;
        await InvokeBackgroundRefresh(agent);

        Assert.Equal(1, server.FailedTokenTransportAttempts);
        Assert.False(agent.CredentialRefreshTimerEnabled);

        clock.Advance(TimeSpan.FromHours(2));
        Assert.Equal(1, server.FailedTokenTransportAttempts);

        server.FailTokenTransport = false;
        server.GetSessionError = "ExpiredToken";

        AtProtoHttpResult<Session> result = await agent.GetSession(TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(HttpStatusCode.Unauthorized, result.StatusCode);
        Assert.Equal("ExpiredToken", result.AtErrorDetail?.Error);
        Assert.Equal(CredentialRefreshStatus.Succeeded, result.CredentialRefresh?.Status);
        Assert.Equal(1, server.FailedTokenTransportAttempts);
        Assert.Equal(1, server.RefreshCount);
        Assert.Equal(2, server.GetSessionNonces.Count);
        Assert.NotSame(originalCredentials, agent.Credentials);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheNextScheduledOAuthRefreshPersistsNewerCredentialsAfterACallbackFailure(bool background)
    {
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server, timeProvider: clock);
        await Login(agent);

        DPoPAccessCredentials original = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        InvalidOperationException persistenceError = new("Credential persistence failed.");
        TaskCompletionSource<AccessCredentials> persisted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int persistenceAttempts = 0;
        agent.CredentialsUpdatedAsync = (args, _) =>
        {
            if (Interlocked.Increment(ref persistenceAttempts) == 1)
            {
                return Task.FromException(persistenceError);
            }

            persisted.TrySetResult(args.AccessCredentials);
            return Task.CompletedTask;
        };

        if (background)
        {
            await InvokeBackgroundRefresh(agent);
        }
        else
        {
            InvalidOperationException actual = await Assert.ThrowsAsync<InvalidOperationException>(
                () => agent.RefreshCredentials(TestContext.Current.CancellationToken));
            Assert.Same(persistenceError, actual);
        }

        DPoPAccessCredentials unsaved = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        Assert.NotEqual(original.RefreshToken, unsaved.RefreshToken);
        Assert.Equal(1, persistenceAttempts);
        Assert.Equal(1, server.RefreshCount);
        Assert.True(agent.CredentialRefreshTimerEnabled);
        TimeSpan dueIn = TimeSpan.FromMinutes(14);
        Assert.Equal(dueIn.TotalMilliseconds, agent.CredentialRefreshTimerInterval);

        clock.Advance(dueIn - TimeSpan.FromSeconds(1));
        Assert.False(persisted.Task.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(1));
        AccessCredentials saved = await persisted.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(2, persistenceAttempts);
        Assert.Equal(2, server.RefreshCount);
        Assert.Equal(unsaved.RefreshToken, server.RefreshRequestedToken);
        Assert.NotEqual(unsaved.RefreshToken, saved.RefreshToken);
        Assert.Same(saved, agent.Credentials);
    }

    [Theory]
    [InlineData("http://localhost?scope=atproto%20include%3Acom.example.authBasic")]
    [InlineData("https://original.test/clientMetadata.json")]
    public async Task AgentRefreshPreservesTheOriginalOAuthRequestContext(string clientId)
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);
        const string requestedScope = "atproto include:com.example.authBasic";
        DPoPAccessCredentials credentials = new(
            new Uri($"https://{DomainName}"),
            CreateAccessJwt(new Did(AccountDid)),
            "initialRefreshToken",
            JwtBuilder.CreateProofKey(),
            "nonce",
            new Did(AccountDid))
        {
            OAuthClientId = clientId,
            RequestedScope = requestedScope,
            GrantedScope = "atproto"
        };

        Assert.True(await agent.Login(credentials, TestContext.Current.CancellationToken));
        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(clientId, server.RefreshRequestedClientId);
        Assert.Equal(requestedScope, server.RefreshRequestedScope);
        DPoPAccessCredentials refreshed = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        Assert.Equal(clientId, refreshed.OAuthClientId);
        Assert.Equal(requestedScope, refreshed.RequestedScope);

        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
        Assert.Equal(clientId, server.RefreshRequestedClientId);
        Assert.Equal(requestedScope, server.RefreshRequestedScope);
    }

    [Theory]
    [InlineData("previous", "previous")]
    [InlineData("active", "active")]
    [InlineData(null, "active")]
    public async Task RefreshAndLogoutSignWithTheKeyTheSessionStartedWith(string? sessionKeyId, string expectedKeyId)
    {
        OAuthTestServer server = new();
        OAuthOptions oAuthOptions = new("https://client.test/clientMetadata.json")
        {
            ClientSigningKey = CreateClientSigningKey("active")
        };
        oAuthOptions.AdditionalClientSigningKeys.Add(CreateClientSigningKey("previous"));
        using AtProtoAgent agent = CreateAgent(server, oAuthOptions);

        DPoPAccessCredentials credentials = new(
            new Uri($"https://{DomainName}"),
            CreateAccessJwt(new Did(AccountDid)),
            "initialRefreshToken",
            JwtBuilder.CreateProofKey(),
            "nonce",
            new Did(AccountDid))
        {
            ClientSigningKeyId = sessionKeyId,
            GrantedScope = "atproto"
        };

        Assert.True(await agent.Login(credentials, TestContext.Current.CancellationToken));
        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);

        Assert.Equal(expectedKeyId, GetAssertionKeyId(server.RefreshClientAssertion));
        DPoPAccessCredentials refreshed = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        Assert.Equal(expectedKeyId, refreshed.ClientSigningKeyId);

        await agent.Logout(TestContext.Current.CancellationToken);

        Assert.Equal(2, server.RevocationClientAssertions.Count);
        Assert.All(server.RevocationClientAssertions, assertion => Assert.Equal(expectedKeyId, GetAssertionKeyId(assertion)));
    }

    private static OAuthClientSigningKey CreateClientSigningKey(string keyId)
    {
        using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);

        return OAuthClientSigningKey.FromPem(ecdsa.ExportPkcs8PrivateKeyPem(), keyId);
    }

    private static string? GetAssertionKeyId(string? assertion)
    {
        Assert.False(string.IsNullOrEmpty(assertion));

        using System.Text.Json.JsonDocument header = System.Text.Json.JsonDocument.Parse(Base64UrlEncoder.Decode(assertion.Split('.')[0]));

        return header.RootElement.GetProperty("kid").GetString();
    }

    private static string GetAssertionJti(string? assertion)
    {
        Assert.False(string.IsNullOrEmpty(assertion));

        using System.Text.Json.JsonDocument payload = System.Text.Json.JsonDocument.Parse(Base64UrlEncoder.Decode(assertion.Split('.')[1]));

        return payload.RootElement.GetProperty("jti").GetString()!;
    }

    [Fact]
    public async Task RevocationNonceRetriesCreateFreshClientAssertions()
    {
        OAuthTestServer server = new() { ChallengeRevocationNonce = true };
        OAuthOptions oAuthOptions = new("https://client.test/clientMetadata.json")
        {
            ClientSigningKey = CreateClientSigningKey("active")
        };
        using AtProtoAgent agent = CreateAgent(server, oAuthOptions);

        await Login(agent);
        await agent.Logout(TestContext.Current.CancellationToken);

        Assert.Equal(4, server.RevocationClientAssertions.Count);
        Assert.Equal(4, server.RevocationClientAssertionJtis.Count);
        Assert.Equal(4, server.RevocationClientAssertionJtis.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(["refresh_token", "refresh_token", "access_token", "access_token"], server.RevocationTokenTypeHints);
    }

    [Fact]
    public async Task FactoryCreatedRequestContentIsDisposedAfterEachNonceAttempt()
    {
        OAuthTestServer server = new() { ChallengeRevocationNonce = true };
        using HttpClient httpClient = server.TestServer.CreateClient();
        AtProtoHttpClient<string> client = new();
        int factoryCalls = 0;
        int disposeCalls = 0;

        AtProtoHttpResult<string> result = await client.Post(
            service: new Uri(Authority),
            endpoint: "/revoke",
            contentFactory: () =>
            {
                Interlocked.Increment(ref factoryCalls);
                return new TrackingFactoryContent(() => Interlocked.Increment(ref disposeCalls)).SetFormContentType();
            },
            requestHeaders: null,
            credentials: CreateCredentials(),
            httpClient: httpClient,
            jsonSerializerOptions: AtProtoServer.AtProtoJsonSerializerOptions,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(2, factoryCalls);
        Assert.Equal(2, disposeCalls);
    }

    [Fact]
    public async Task ANonceUpdateDuringRefreshDoesNotDiscardTheRefreshedCredentials()
    {
        OAuthTestServer server = new() { GateRefresh = true };
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        Task<CredentialRefreshResult> refresh = agent.RefreshCredentials(TestContext.Current.CancellationToken);

        await server.RefreshEntered.Task.WaitAsync(TestContext.Current.CancellationToken);

        originalCredentials.DPoPNonce = "rotatedNonce";
        await agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken);

        server.ReleaseRefresh.TrySetResult();

        Assert.True((await refresh).Succeeded);
        DPoPAccessCredentials refreshedCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        Assert.NotSame(originalCredentials, refreshedCredentials);
        Assert.Equal("rotatedNonce", refreshedCredentials.DPoPNonce);
    }

    [Fact]
    public async Task AStaleNonceUpdateAfterRefreshDoesNotReplaceTheRefreshedCredentials()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);

        DPoPAccessCredentials refreshedCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        int credentialsUpdatedCount = 0;
        agent.CredentialsUpdated += (_, _) => credentialsUpdatedCount++;

        originalCredentials.DPoPNonce = "staleNonce";
        await agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken);

        Assert.Same(refreshedCredentials, agent.Credentials);
        Assert.Equal(0, credentialsUpdatedCount);
    }

    [Fact]
    public async Task ASuspendedNonceNotificationCannotPersistCredentialsSupersededByARefresh()
    {
        OAuthTestServer server = new() { GateRefresh = true };
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        TaskCompletionSource releaseFirstNotification = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource firstNotificationEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AccessCredentials? lastPersistedCredentials = null;
        int notificationCount = 0;

        agent.CredentialsUpdatedAsync = async (e, _) =>
        {
            if (Interlocked.Increment(ref notificationCount) == 1)
            {
                firstNotificationEntered.TrySetResult();
                await releaseFirstNotification.Task;
            }

            lastPersistedCredentials = e.AccessCredentials;
        };

        originalCredentials.DPoPNonce = "rotatedNonce";
        Task notification = agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken);

        await firstNotificationEntered.Task.WaitAsync(TestContext.Current.CancellationToken);

        TaskCompletionSource refreshNotificationQueued = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.CredentialNotificationQueueing = queued =>
        {
            if (!ReferenceEquals(queued, originalCredentials))
            {
                refreshNotificationQueued.TrySetResult();
            }
        };

        Task<CredentialRefreshResult> refresh = agent.RefreshCredentials(TestContext.Current.CancellationToken);

        await server.RefreshEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        server.ReleaseRefresh.TrySetResult();

        // Wait until the refresh has published its credentials and queued their notification behind the suspended one,
        // so that the notification for the superseded credentials is the one which would otherwise complete last.
        await refreshNotificationQueued.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.NotSame(originalCredentials, agent.Credentials);

        releaseFirstNotification.TrySetResult();

        await notification;
        Assert.True((await refresh).Succeeded);

        // The refreshed credentials must be the last ones a handler was given, otherwise a handler which persists
        // them would leave a spent refresh token in durable storage.
        Assert.Equal(2, notificationCount);
        Assert.Same(agent.Credentials, lastPersistedCredentials);
    }

    [Fact]
    public async Task ACancelledRefreshStillNotifiesCredentialsItHasAlreadyCommitted()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        TaskCompletionSource releaseFirstNotification = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource firstNotificationEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        AccessCredentials? lastPersistedCredentials = null;
        int notificationCount = 0;

        agent.CredentialsUpdatedAsync = async (e, _) =>
        {
            if (Interlocked.Increment(ref notificationCount) == 1)
            {
                firstNotificationEntered.TrySetResult();
                await releaseFirstNotification.Task;
            }

            lastPersistedCredentials = e.AccessCredentials;
        };

        originalCredentials.DPoPNonce = "rotatedNonce";
        Task notification = agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken);

        await firstNotificationEntered.Task.WaitAsync(TestContext.Current.CancellationToken);

        TaskCompletionSource refreshCommitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.CredentialNotificationQueueing = credentials =>
        {
            if (!ReferenceEquals(credentials, originalCredentials))
            {
                refreshCommitted.TrySetResult();
            }
        };
        using CancellationTokenSource refreshCancellation = new();
        Task<CredentialRefreshResult> refresh = agent.RefreshCredentials(refreshCancellation.Token);

        // Wait until the refresh has committed its credentials, then cancel the caller. The notification for
        // credentials the agent is already using must still be raised, otherwise the suspended handler would be the
        // last to write and would persist the refresh token the server has spent.
        try
        {
            await refreshCommitted.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.NotSame(originalCredentials, agent.Credentials);
            await refreshCancellation.CancelAsync();
        }
        finally
        {
            releaseFirstNotification.TrySetResult();
        }

        await notification;
        Assert.True((await refresh).Succeeded);

        Assert.Equal(2, notificationCount);
        Assert.Same(agent.Credentials, lastPersistedCredentials);
    }

    [Fact]
    public async Task AHandlerWhichRefreshesBeforePersistingIsGivenTheRefreshedCredentialsLast()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        List<AccessCredentials> persisted = [];
        bool refreshed = false;

        agent.CredentialsUpdatedAsync = async (e, cancellationToken) =>
        {
            // A handler which calls back into the agent before it persists what it was given. The refresh replaces the
            // credentials this handler is holding, so its notification has to be the last one raised.
            if (!refreshed)
            {
                refreshed = true;
                Assert.True((await agent.RefreshCredentials(cancellationToken)).Succeeded);
            }

            persisted.Add(e.AccessCredentials);
        };

        originalCredentials.DPoPNonce = "rotatedNonce";
        await agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken);

        Assert.Equal(2, persisted.Count);
        Assert.Same(originalCredentials, persisted[0]);
        Assert.Same(agent.Credentials, persisted[1]);
    }

    [Fact]
    public async Task AHandlerWhichRefreshesAndThenThrowsStillHasTheRefreshedCredentialsNotified()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        List<AccessCredentials> persisted = [];
        bool refreshed = false;

        agent.CredentialsUpdatedAsync = async (e, cancellationToken) =>
        {
            // A handler which spends the refresh token by calling back into the agent, and then fails. The credentials
            // the refresh issued must still reach a handler, otherwise nothing can persist them.
            if (!refreshed)
            {
                refreshed = true;
                Assert.True((await agent.RefreshCredentials(cancellationToken)).Succeeded);

                throw new InvalidOperationException("Persistence failed.");
            }

            persisted.Add(e.AccessCredentials);
        };

        originalCredentials.DPoPNonce = "rotatedNonce";

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken));

        AccessCredentials refreshedCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        Assert.Same(refreshedCredentials, Assert.Single(persisted));
    }

    [Fact]
    public async Task ARefreshAHandlerStartedWithoutAwaitingItStillNotifiesTheCredentialsItCommits()
    {
        OAuthTestServer server = new() { GateRefresh = true };
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        List<AccessCredentials> persisted = [];
        Task<CredentialRefreshResult>? refresh = null;

        agent.CredentialsUpdatedAsync = (e, _) =>
        {
            // A handler which starts a refresh and returns without awaiting it. The refresh runs on, and completes,
            // after the notification it was started from has finished, so the credentials it commits have to be
            // notified rather than handed to a notification which is no longer running.
            refresh ??= agent.RefreshCredentials(CancellationToken.None);

            persisted.Add(e.AccessCredentials);

            return Task.CompletedTask;
        };

        originalCredentials.DPoPNonce = "rotatedNonce";
        await agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken);

        Assert.NotNull(refresh);

        await server.RefreshEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
        server.ReleaseRefresh.TrySetResult();

        Assert.True((await refresh).Succeeded);

        Assert.Equal(2, persisted.Count);
        Assert.Same(originalCredentials, persisted[0]);
        Assert.Same(agent.Credentials, persisted[1]);
    }

    [Fact]
    public async Task ALogoutDoesNotRaiseUnauthenticatedUntilASuspendedCredentialsHandlerHasFinished()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        TaskCompletionSource handlerEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseHandler = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> order = [];

        agent.CredentialsUpdatedAsync = async (_, _) =>
        {
            handlerEntered.TrySetResult();
            await releaseHandler.Task;

            lock (order)
            {
                order.Add("persisted");
            }
        };

        agent.Unauthenticated += (_, _) =>
        {
            lock (order)
            {
                order.Add("unauthenticated");
            }
        };

        originalCredentials.DPoPNonce = "rotatedNonce";
        Task notification = agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken);

        await handlerEntered.Task.WaitAsync(TestContext.Current.CancellationToken);

        // The handler is held until the logout has actually cleared the credentials, which is the point an unordered
        // Unauthenticated would be raised from, so the two are not merely racing.
        TaskCompletionSource sessionEnded = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.SessionEventQueueing = () =>
        {
            sessionEnded.TrySetResult();
            return Task.CompletedTask;
        };

        Task logout = agent.Logout(TestContext.Current.CancellationToken);

        try
        {
            await sessionEnded.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.Null(agent.Credentials);
        }
        finally
        {
            releaseHandler.TrySetResult();
        }

        await notification;
        await logout;

        // A subscriber which discards its stored credentials when the session ends can only discard the write the
        // suspended handler made if the session ending reaches it afterwards.
        Assert.Equal(["persisted", "unauthenticated"], order);
        Assert.Null(agent.Credentials);
    }

    [Fact]
    public async Task AHandlerWhichLogsOutDoesNotDeadlockTheAgent()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        bool unauthenticated = false;

        agent.Unauthenticated += (_, _) => unauthenticated = true;

        agent.CredentialsUpdatedAsync = async (_, cancellationToken) =>
        {
            // Logout raised from inside the notification it would otherwise be ordered behind. There is nothing left
            // to wait on, so the session event is deferred into this notification's scope and drained once the handler
            // returns rather than waiting on a queue the caller is holding.
            await agent.Logout(cancellationToken);
        };

        originalCredentials.DPoPNonce = "rotatedNonce";

        await agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(unauthenticated);
        Assert.Null(agent.Credentials);
    }

    [Fact]
    public async Task AHandlerWhichAwaitsALogoutPersistsBeforeUnauthenticatedIsRaised()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        List<string> order = [];

        agent.Unauthenticated += (_, _) => order.Add("unauthenticated");

        agent.CredentialsUpdatedAsync = async (_, cancellationToken) =>
        {
            // A handler which ends the session and then persists what it was given. The session ending has to reach a
            // subscriber after that write, otherwise nothing tells it to discard the ended session.
            await agent.Logout(cancellationToken);

            order.Add("persisted");
        };

        originalCredentials.DPoPNonce = "rotatedNonce";

        await agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.Equal(["persisted", "unauthenticated"], order);
        Assert.Null(agent.Credentials);
    }

    [Fact]
    public async Task ANotificationForSupersededCredentialsDoesNotDisplaceADeferredOneForCurrentCredentials()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        List<AccessCredentials> persisted = [];
        bool refreshed = false;

        agent.CredentialsUpdatedAsync = async (e, cancellationToken) =>
        {
            if (!refreshed)
            {
                refreshed = true;

                // The refresh publishes and defers its credentials, which the drain has to raise. The notification
                // raised afterwards carries the credentials that refresh replaced, so it must not displace them.
                Assert.True((await agent.RefreshCredentials(cancellationToken)).Succeeded);

                await agent.RaiseCredentialsUpdated(originalCredentials, credentialsCommitted: true, cancellationToken);
            }

            persisted.Add(e.AccessCredentials);
        };

        originalCredentials.DPoPNonce = "rotatedNonce";
        await agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken);

        // The credentials the refresh issued have to be the last ones a handler was given, otherwise durable storage
        // keeps a spent refresh token.
        Assert.Equal(2, persisted.Count);
        Assert.Same(originalCredentials, persisted[0]);
        Assert.Same(agent.Credentials, persisted[1]);
    }

    [Fact]
    public async Task ARefreshWhichIssuesATokenForADifferentAccountIsRejected()
    {
        OAuthTestServer server = new() { IssuedDid = new Did(OtherDid) };
        using AtProtoAgent agent = CreateAgent(server);

        await Login(agent);

        AccessCredentials credentialsBeforeRefresh = agent.Credentials!;

        CredentialRefreshResult result = await agent.RefreshCredentials(TestContext.Current.CancellationToken);
        Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
        Assert.IsType<SecurityTokenValidationException>(result.Exception);

        // The credentials the agent presents must still be the ones it was authenticated with, rather than the ones
        // issued for another actor.
        Assert.Same(credentialsBeforeRefresh, agent.Credentials);
        Assert.Equal(new Did(AccountDid), agent.Credentials!.Did);

        bool unauthenticatedEventRaised = false;
        agent.Unauthenticated += (_, _) => unauthenticatedEventRaised = true;

        Assert.False((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);
        Assert.Null(agent.Credentials);
        Assert.True(unauthenticatedEventRaised);
    }

    [Fact]
    public async Task ARefreshOfASuppliedCredentialWhichIssuesATokenForADifferentAccountIsRejected()
    {
        OAuthTestServer server = new() { IssuedDid = new Did(OtherDid) };
        using AtProtoAgent agent = CreateAgent(server);

        DPoPAccessCredentials credentials = CreateCredentials();

        CredentialRefreshResult result = await agent.RefreshCredentials(credentials, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
        Assert.IsType<SecurityTokenValidationException>(result.Exception);

        Assert.Null(agent.Credentials);
    }

    [Fact]
    public async Task ARefreshOfAStoredDPoPRefreshCredentialWithTheExpectedDidRestoresTheSession()
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);

        List<AccessCredentials> persisted = [];
        agent.CredentialsUpdatedAsync = (e, _) =>
        {
            persisted.Add(e.AccessCredentials);
            return Task.CompletedTask;
        };

        CredentialRefreshResult result = await agent.RefreshCredentials(
            new DPoPRefreshCredential(CreateCredentials()),
            new Did(AccountDid),
            TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(new Did(AccountDid), agent.Did);
        AccessCredentials persistedCredentials = Assert.Single(persisted);
        Assert.Same(agent.Credentials, persistedCredentials);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefreshOfAStoredDPoPRefreshCredentialWhichIssuesATokenForADifferentDidThanExpectedIsRejected(bool agentHoldsCredentials)
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);

        if (agentHoldsCredentials)
        {
            await Login(agent);
        }

        AccessCredentials? credentialsBeforeRefresh = agent.Credentials;

        int persistedCount = 0;
        agent.CredentialsUpdatedAsync = (_, _) =>
        {
            Interlocked.Increment(ref persistedCount);
            return Task.CompletedTask;
        };

        server.IssuedDid = new Did(OtherDid);

        CredentialRefreshResult result = await agent.RefreshCredentials(
            new DPoPRefreshCredential(CreateCredentials()),
            new Did(AccountDid),
            TestContext.Current.CancellationToken);

        Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
        Assert.IsType<SecurityTokenValidationException>(result.Exception);
        Assert.Same(credentialsBeforeRefresh, agent.Credentials);
        Assert.Equal(0, persistedCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ARefreshOfAStoredDPoPRefreshCredentialWhoseResponseDoesNotIdentifyTheAccountIsRejected(bool agentHoldsCredentials)
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);

        if (agentHoldsCredentials)
        {
            await Login(agent);
        }

        AccessCredentials? credentialsBeforeRefresh = agent.Credentials;

        int persistedCount = 0;
        agent.CredentialsUpdatedAsync = (_, _) =>
        {
            Interlocked.Increment(ref persistedCount);
            return Task.CompletedTask;
        };

        server.OmitIssuedDid = true;

        CredentialRefreshResult result = await agent.RefreshCredentials(
            new DPoPRefreshCredential(CreateCredentials()),
            new Did(AccountDid),
            TestContext.Current.CancellationToken);

        Assert.Equal(1, server.RefreshCount);
        Assert.Equal(CredentialRefreshStatus.InvalidResponse, result.Status);
        Assert.Same(credentialsBeforeRefresh, agent.Credentials);
        Assert.Equal(0, persistedCount);
    }

    [Fact]
    public async Task ARefreshOfAStoredDPoPRefreshCredentialWithoutAnExpectedDidAcceptsTheAccountTheServerIdentifies()
    {
        OAuthTestServer server = new() { IssuedDid = new Did(OtherDid) };
        using AtProtoAgent agent = CreateAgent(server);

        CredentialRefreshResult result = await agent.RefreshCredentials(
            new DPoPRefreshCredential(CreateCredentials()),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(new Did(OtherDid), agent.Did);
    }

    [Fact]
    public async Task ARefreshOfADPoPCredentialWithAnExpectedDidRejectsAContradictingCredentialBeforeSendingIt()
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);

        DPoPAccessCredentials credentials = CreateCredentials();

        await Assert.ThrowsAsync<ArgumentException>(
            () => agent.RefreshCredentials(credentials, new Did(OtherDid), TestContext.Current.CancellationToken));

        Assert.Equal(0, server.RefreshCount);
        Assert.Null(agent.Credentials);
    }

    [Fact]
    public async Task ALoginWhichReplacesASessionRaisesUnauthenticatedForItBeforeAuthenticatedForTheNewOne()
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);

        await Login(agent);

        List<string> events = [];

        agent.Unauthenticated += (_, _) => events.Add("unauthenticated");
        agent.Authenticated += (_, _) => events.Add("authenticated");

        await Login(agent);

        Assert.Equal(["unauthenticated", "authenticated"], events);
    }

    [Fact]
    public async Task ALoginDoesNotRaiseAuthenticatedUntilASuspendedCredentialsHandlerHasFinished()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        DPoPAccessCredentials originalCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        TaskCompletionSource notificationEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseNotification = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string> events = [];

        agent.CredentialsUpdatedAsync = async (_, _) =>
        {
            notificationEntered.TrySetResult();

            // Held until the login has published its credentials, which is the instant an unordered Authenticated
            // would be raised, so that the event has every opportunity to overtake this handler.
            await releaseNotification.Task;

            lock (events)
            {
                events.Add("persisted");
            }
        };

        agent.Authenticated += (_, _) =>
        {
            lock (events)
            {
                events.Add("authenticated");
            }
        };

        originalCredentials.DPoPNonce = "rotatedNonce";
        Task notification = agent.NotifyCredentialsUpdated(originalCredentials, TestContext.Current.CancellationToken);

        await notificationEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        // Cleared directly, so that the login has no session to end and the ordering of Authenticated is the only
        // thing keeping it behind the handler which is still running.
        agent.Credentials = null;

        TaskCompletionSource loginCommitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.SessionEventQueueing = () =>
        {
            loginCommitted.TrySetResult();
            return Task.CompletedTask;
        };
        Task<bool> login = agent.Login(CreateCredentials(), TestContext.Current.CancellationToken);

        try
        {
            await loginCommitted.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.NotNull(agent.Credentials);
        }
        finally
        {
            releaseNotification.TrySetResult();
        }

        Assert.True(await login.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        await notification.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        lock (events)
        {
            Assert.Equal(["persisted", "authenticated"], events);
        }
    }

    [Fact]
    public async Task AFailedLogoutStillRaisesUnauthenticated()
    {
        OAuthTestServer server = new() { RevocationSucceeds = false };
        using AtProtoAgent agent = CreateAgent(server);

        await Login(agent);

        bool unauthenticatedEventRaised = false;
        agent.Unauthenticated += (_, _) => unauthenticatedEventRaised = true;

        await Assert.ThrowsAsync<LogoutException>(() => agent.Logout(TestContext.Current.CancellationToken));

        // The credentials are discarded whether or not the revocation succeeded, so a subscriber holding them in
        // durable storage has to be told, otherwise the next start restores a session the server has rejected.
        Assert.Null(agent.Credentials);
        Assert.True(unauthenticatedEventRaised);
    }

    [Fact]
    public async Task ARefreshOfACredentialForADifferentAccountDoesNotRePointTheAgent()
    {
        OAuthTestServer server = new() { IssuedDid = new Did(OtherDid) };
        using AtProtoAgent agent = CreateAgent(server);

        await Login(agent);

        AccessCredentials credentialsBeforeRefresh = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        int refreshesBefore = server.RefreshCount;

        Assert.Equal(
            CredentialRefreshStatus.Superseded,
            (await agent.RefreshCredentials(CreateCredentials(new Did(OtherDid)), cancellationToken: TestContext.Current.CancellationToken)).Status);

        Assert.Same(credentialsBeforeRefresh, agent.Credentials);
        Assert.Equal(new Did(AccountDid), agent.Credentials!.Did);

        // Declined before the token endpoint was called, so the supplied credential has not been spent and remains
        // usable. Exchanging it and then discarding the result would destroy the caller's stored session.
        Assert.Equal(refreshesBefore, server.RefreshCount);
    }

    [Fact]
    public async Task ALoginAfterASessionEndsDoesNotTreatItsRefreshTokenAsAlreadySpent()
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);

        await Login(agent);

        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);

        // The session ends by a route which does not go through logout, leaving the tokens it exchanged remembered.
        agent.Credentials = null;

        Assert.True(await agent.Login(CreateCredentials(), TestContext.Current.CancellationToken));

        int refreshesBefore = server.RefreshCount;

        Assert.True((await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Succeeded);

        // The new session's refresh token has the same value as the ended session's, so if the exchanges the old
        // session made are still remembered this refresh is wrongly short circuited as already spent.
        Assert.Equal(refreshesBefore + 1, server.RefreshCount);
    }

    [Fact]
    public async Task ASessionWhichEndedBeforeAnotherBeganIsReportedBeforeIt()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        // Spend the refresh token on an exchange which cannot complete, so the next refresh finds it already spent,
        // ends the session, and raises the session ending after it has released the refresh semaphore. That is the
        // window a login can commit in.
        server.IssuedDid = new Did(OtherDid);

        Assert.Equal(CredentialRefreshStatus.InvalidResponse, (await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Status);

        server.IssuedDid = new Did(AccountDid);

        List<string> order = [];

        agent.Unauthenticated += (_, _) =>
        {
            lock (order)
            {
                order.Add("unauthenticated");
            }
        };

        agent.Authenticated += (_, _) =>
        {
            lock (order)
            {
                order.Add("authenticated");
            }
        };

        TaskCompletionSource sessionEndQueued = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseSessionEnd = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Holds the session ending between the refresh committing it and the event being raised, which is the window a
        // login can commit in and, without commit ordered delivery, announce itself first.
        agent.SessionEventQueueing = async () =>
        {
            if (sessionEndQueued.TrySetResult())
            {
                await releaseSessionEnd.Task;
            }
        };

        Task<CredentialRefreshResult> refresh = agent.RefreshCredentials(TestContext.Current.CancellationToken);

        await sessionEndQueued.Task.WaitAsync(TestContext.Current.CancellationToken);

        TaskCompletionSource loginCommitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.SessionEventQueueing = () =>
        {
            loginCommitted.TrySetResult();
            return Task.CompletedTask;
        };
        Task<bool> login = agent.Login(CreateCredentials(), TestContext.Current.CancellationToken);

        try
        {
            await loginCommitted.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.NotNull(agent.Credentials);
        }
        finally
        {
            releaseSessionEnd.TrySetResult();
        }

        Assert.False((await refresh).Succeeded);
        Assert.True(await login);

        // The session ended before the new one began, so it has to be reported first. A subscriber which discards its
        // stored credentials when a session ends would otherwise discard the session which is actually current.
        Assert.Equal(["unauthenticated", "authenticated"], order);
        Assert.NotNull(agent.Credentials);
    }

    [Fact]
    public async Task ARefreshWhichRestoresASessionNotifiesItsCredentialsEvenWhenAuthenticatedThrows()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        List<AccessCredentials> persisted = [];
        TaskCompletionSource notificationCompleted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        agent.CredentialsUpdatedAsync = (e, _) =>
        {
            persisted.Add(e.AccessCredentials);
            notificationCompleted.TrySetResult();
            return Task.CompletedTask;
        };

        agent.Authenticated += (_, _) => throw new InvalidOperationException("Session start handling failed.");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => agent.RefreshCredentials(CreateCredentials(), cancellationToken: TestContext.Current.CancellationToken));

        // The credentials are already live in the agent and the token they replaced has been spent, so they have to be
        // notified even though the session start handler failed, otherwise storage keeps a token the server has burnt.
        // The notification can be queued behind one which is still running, so it is waited for rather than sampled.
        await notificationCompleted.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        AccessCredentials refreshedCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);

        Assert.Same(refreshedCredentials, Assert.Single(persisted));
    }

    [Fact]
    public async Task ASessionEndedByWorkAHandlerStartedIsReportedBeforeALoginWhichCommittedAfterIt()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        // Spend the refresh token on an exchange which cannot complete, so the refresh started from inside the handler
        // below finds it already spent and ends the session.
        server.IssuedDid = new Did(OtherDid);

        Assert.Equal(CredentialRefreshStatus.InvalidResponse, (await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Status);

        server.IssuedDid = new Did(AccountDid);

        List<string> order = [];

        agent.Unauthenticated += (_, _) =>
        {
            lock (order)
            {
                order.Add("unauthenticated");
            }
        };

        agent.Authenticated += (_, _) =>
        {
            lock (order)
            {
                order.Add("authenticated");
            }
        };

        TaskCompletionSource sessionEndCommitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseSessionEnd = new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Holds the session ending between the refresh committing it and it being raised, so the handler which started
        // that refresh can return, closing the notification scope the refresh saw when it committed.
        agent.SessionEventQueueing = async () =>
        {
            if (sessionEndCommitted.TrySetResult())
            {
                await releaseSessionEnd.Task;
            }
        };

        Task<CredentialRefreshResult>? endingRefresh = null;

        agent.CredentialsUpdatedAsync = async (_, _) =>
        {
            // Started but not awaited, so it outlives the handler it came from whilst still carrying its scope.
            endingRefresh ??= agent.RefreshCredentials(CancellationToken.None);

            await sessionEndCommitted.Task;
        };

        AccessCredentials credentials = agent.Credentials!;

        await agent.NotifyCredentialsUpdated(credentials, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        agent.CredentialsUpdatedAsync = null;

        TaskCompletionSource loginCommitted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        agent.SessionEventQueueing = () =>
        {
            loginCommitted.TrySetResult();
            return Task.CompletedTask;
        };
        Task<bool> login = agent.Login(CreateCredentials(), TestContext.Current.CancellationToken);

        try
        {
            await loginCommitted.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.NotNull(agent.Credentials);
        }
        finally
        {
            releaseSessionEnd.TrySetResult();
        }

        Assert.False((await endingRefresh!.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(await login.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

        // The session ended before the login committed, so it is reported first even though the work which ended it was
        // started inside a handler and only reached the queue afterwards.
        lock (order)
        {
            Assert.Equal(["unauthenticated", "authenticated"], order);
        }

        Assert.NotNull(agent.Credentials);
    }

    [Fact]
    public async Task ATokenRefreshFailedHandlerWhichLogsInDoesNotDeadlockTheNotificationQueue()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        await Login(agent);

        // Spend the refresh token on an exchange which cannot complete, so the refresh below finds it already spent,
        // ends the session, and raises both the session ending and the failure in the turn it took to end it.
        server.IssuedDid = new Did(OtherDid);

        Assert.Equal(CredentialRefreshStatus.InvalidResponse, (await agent.RefreshCredentials(TestContext.Current.CancellationToken)).Status);

        server.IssuedDid = new Did(AccountDid);

        bool reauthenticated = false;

        agent.TokenRefreshFailed += (_, _) =>
        {
            if (!reauthenticated)
            {
                reauthenticated = true;

                // The supported reentrancy pattern: the handler runs on the thread which raised the event, so a login
                // which cannot take the notification queue blocks the thread which is holding it.
                agent.Login(CreateCredentials(), CancellationToken.None).GetAwaiter().GetResult();
            }
        };

        // Run on a worker, because the deadlock this guards against blocks the thread which starts the refresh: the
        // continuation after the notification queue runs inline on the thread the blocked handler is holding.
        Task<CredentialRefreshResult> refresh = Task.Run(() => agent.RefreshCredentials(TestContext.Current.CancellationToken));

        Assert.False((await refresh.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken)).Succeeded);
        Assert.True(reauthenticated);
        Assert.NotNull(agent.Credentials);
    }

    [Fact]
    public async Task ARefreshWhichRestoresASessionRaisesAuthenticated()
    {
        OAuthTestServer server = new();
        using AtProtoAgent agent = CreateAgent(server);

        Did? authenticatedAs = null;
        agent.Authenticated += (_, e) => authenticatedAs = e.Did;

        Assert.True((await agent.RefreshCredentials(CreateCredentials(), cancellationToken: TestContext.Current.CancellationToken)).Succeeded);

        Assert.True(agent.HasCredentials);
        Assert.Equal(new Did(AccountDid), authenticatedAs);
    }

    [Fact]
    public async Task AStaleNonceUpdateForACredentialTypeOfYourOwnDoesNotReplaceNewerCredentials()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);

        CustomDPoPCredentials staleCredentials = CreateCustomCredentials("staleRefreshToken");
        agent.Credentials = staleCredentials;

        CustomDPoPCredentials currentCredentials = CreateCustomCredentials("currentRefreshToken");
        agent.Credentials = currentCredentials;

        int credentialsUpdatedCount = 0;
        agent.CredentialsUpdated += (_, _) => credentialsUpdatedCount++;

        staleCredentials.DPoPNonce = "staleNonce";
        await agent.NotifyCredentialsUpdated(staleCredentials, TestContext.Current.CancellationToken);

        // A credential type of your own is DPoP bound without deriving from DPoPAccessCredentials, so it used to take
        // an unguarded path which published the caller's snapshot, restoring the refresh token it was holding.
        Assert.Same(currentCredentials, agent.Credentials);
        Assert.Equal(0, credentialsUpdatedCount);
    }

    [Fact]
    public async Task GetSessionSnapshotUpdatesOnlyTheNonceForItsRequestOrigin()
    {
        OAuthTestServer server = new();
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);
        Uri service = new($"https://{DomainName}");
        string proofKey = JwtBuilder.CreateProofKey();
        DPoPAccessCredentials currentCredentials = new(
            service,
            CreateAccessJwt(new Did(AccountDid)),
            "initialRefreshToken",
            proofKey,
            "initialPdsNonce",
            new Did(AccountDid))
        {
            GrantedScope = "atproto",
            DPoPNonces = new Dictionary<string, string>
            {
                ["https://oauth.test.internal"] = "initialPdsNonce",
                ["https://authorization.test.internal"] = "latestAuthorizationNonce"
            }
        };
        Assert.True(await agent.Login(currentCredentials, TestContext.Current.CancellationToken));

        DPoPAccessCredentials credentialsSnapshot = new(
            service,
            currentCredentials.AccessToken,
            currentCredentials.RefreshToken,
            proofKey,
            currentCredentials.DPoPNonce,
            currentCredentials.Did)
        {
            GrantedScope = "atproto",
            DPoPNonces = new Dictionary<string, string>
            {
                ["https://oauth.test.internal"] = "initialPdsNonce",
                ["https://authorization.test.internal"] = "staleAuthorizationNonce"
            }
        };

        AtProtoHttpResult<Session> result = await agent.GetSession(credentialsSnapshot, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(["initialPdsNonce", "rotatedPdsNonce"], server.GetSessionNonces);
        Assert.Equal("latestAuthorizationNonce", currentCredentials.DPoPNonces["https://authorization.test.internal"]);
        Assert.Equal("rotatedPdsNonce", currentCredentials.DPoPNonces["https://oauth.test.internal"]);
        Assert.Equal(currentCredentials.DPoPNonces, credentialsSnapshot.DPoPNonces);
    }

    [Theory]
    [InlineData(false, "refreshResponseNonce")]
    [InlineData(true, "resourceResponseNonce")]
    public async Task RefreshSnapshotSharesNonceStoreWithMatchingActiveCredentials(bool rotateNonceDuringRefresh, string expectedNonce)
    {
        OAuthTestServer server = new()
        {
            TokenResponseNonce = "refreshResponseNonce",
            ResourceResponseNonce = "resourceResponseNonce"
        };
        using AtProtoAgent agent = CreateAgent(server);
        Uri service = new(Authority);
        string proofKey = JwtBuilder.CreateProofKey();
        DPoPAccessCredentials currentCredentials = new(
            service,
            CreateAccessJwt(new Did(AccountDid)),
            "initialRefreshToken",
            proofKey,
            "activeNonce",
            new Did(AccountDid))
        {
            GrantedScope = "atproto",
            DPoPNonces = new Dictionary<string, string>
            {
                ["https://oauth.test.internal"] = "activeNonce"
            }
        };
        Assert.True(await agent.Login(currentCredentials, TestContext.Current.CancellationToken));

        DPoPAccessCredentials credentialsSnapshot = new(
            service,
            currentCredentials.AccessToken,
            currentCredentials.RefreshToken,
            proofKey,
            "staleSnapshotNonce",
            currentCredentials.Did)
        {
            DPoPNonces = new Dictionary<string, string>
            {
                ["https://oauth.test.internal"] = "staleSnapshotNonce"
            }
        };

        TaskCompletionSource notificationEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseNotification = new(TaskCreationOptions.RunContinuationsAsynchronously);

        if (rotateNonceDuringRefresh)
        {
            agent.CredentialsUpdatedAsync = async (_, _) =>
            {
                notificationEntered.TrySetResult();
                await releaseNotification.Task;
            };
        }

        Task<CredentialRefreshResult> refresh = agent.RefreshCredentials(credentialsSnapshot, cancellationToken: TestContext.Current.CancellationToken);

        if (rotateNonceDuringRefresh)
        {
            try
            {
                await notificationEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

                using HttpClient httpClient = server.TestServer.CreateClient();
                AtProtoHttpClient<string> client = new();
                AtProtoHttpResult<string> resource = await client.Get(
                    service: service,
                    endpoint: "/resource",
                    credentials: currentCredentials,
                    httpClient: httpClient,
                    cancellationToken: TestContext.Current.CancellationToken);

                Assert.True(resource.Succeeded);
            }
            finally
            {
                releaseNotification.TrySetResult();
            }
        }

        Assert.True((await refresh).Succeeded);
        DPoPAccessCredentials refreshedCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        Assert.Equal(expectedNonce, refreshedCredentials.DPoPNonces["https://oauth.test.internal"]);
    }

    [Fact]
    public async Task RefreshQueuedBeforeMatchingLoginUsesTheLoginNonceStore()
    {
        OAuthTestServer server = new() { ResourceResponseNonce = "rotatedWhileRefreshQueued" };
        using OAuthTestAgent agent = (OAuthTestAgent)CreateAgent(server);
        Uri service = new(Authority);
        string proofKey = JwtBuilder.CreateProofKey();
        DPoPAccessCredentials currentCredentials = new(
            service,
            CreateAccessJwt(new Did(AccountDid)),
            "initialRefreshToken",
            proofKey,
            "activeNonce",
            new Did(AccountDid))
        {
            GrantedScope = "atproto",
            DPoPNonces = new Dictionary<string, string>
            {
                ["https://oauth.test.internal"] = "activeNonce"
            }
        };
        DPoPAccessCredentials credentialsSnapshot = new(
            service,
            currentCredentials.AccessToken,
            currentCredentials.RefreshToken,
            proofKey,
            "staleSnapshotNonce",
            currentCredentials.Did)
        {
            DPoPNonces = new Dictionary<string, string>
            {
                ["https://oauth.test.internal"] = "staleSnapshotNonce"
            }
        };

        agent.CredentialRefreshQueueing = async () =>
        {
            Assert.True(await agent.Login(currentCredentials, TestContext.Current.CancellationToken));

            using HttpClient httpClient = server.TestServer.CreateClient();
            AtProtoHttpClient<string> client = new();
            AtProtoHttpResult<string> resource = await client.Get(
                service: service,
                endpoint: "/resource",
                credentials: currentCredentials,
                httpClient: httpClient,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(resource.Succeeded);
        };

        Assert.True((await agent.RefreshCredentials(credentialsSnapshot, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);

        DPoPAccessCredentials refreshedCredentials = Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
        Assert.Equal("rotatedWhileRefreshQueued", refreshedCredentials.DPoPNonces["https://oauth.test.internal"]);
    }

    [Fact]
    public async Task OriginBoundNonceUpdateDoesNotUseLegacyNonceSetter()
    {
        OAuthTestServer server = new() { ResourceResponseNonce = "resourceNonce" };
        using HttpClient httpClient = server.TestServer.CreateClient();
        DPoPAccessCredentials innerCredentials = CreateCredentials();
        OriginBoundCredentials credentials = new(innerCredentials);
        AtProtoHttpClient<string> client = new();

        AtProtoHttpResult<string> result = await client.Get(
            service: innerCredentials.Service,
            endpoint: "/resource",
            credentials: credentials,
            httpClient: httpClient,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("resourceNonce", ((IOriginBoundDPoPCredential)innerCredentials).NonceStore.Get(innerCredentials.Service));
    }

    private static CustomDPoPCredentials CreateCustomCredentials(string refreshToken) =>
        new(new Uri($"https://{DomainName}"), CreateAccessJwt(new Did(AccountDid)), refreshToken);

    /// <summary>
    /// Delegates proof creation while rejecting legacy nonce writes to origin-bound credentials.
    /// </summary>
    private sealed class OriginBoundCredentials(DPoPAccessCredentials innerCredentials)
        : AccessCredentials(
            service: innerCredentials.Service,
            authenticationType: innerCredentials.AuthenticationType,
            accessToken: innerCredentials.AccessToken,
            refreshToken: innerCredentials.RefreshToken,
            did: innerCredentials.Did),
            IDPoPBoundCredential,
            IOriginBoundDPoPCredential
    {
        private readonly DPoPAccessCredentials _innerCredentials = innerCredentials;

        public string DPoPProofKey
        {
            get => _innerCredentials.DPoPProofKey;
            set => _innerCredentials.DPoPProofKey = value;
        }

        public string DPoPNonce
        {
            get => _innerCredentials.DPoPNonce;
            set => throw new InvalidOperationException("Origin-bound nonce updates must not use the legacy setter.");
        }

        DPoPNonceStore IOriginBoundDPoPCredential.NonceStore
        {
            get => ((IOriginBoundDPoPCredential)_innerCredentials).NonceStore;
            set => ((IOriginBoundDPoPCredential)_innerCredentials).NonceStore = value;
        }

        public override void SetAuthenticationHeaders(HttpRequestMessage httpRequestMessage) =>
            _innerCredentials.SetAuthenticationHeaders(httpRequestMessage);
    }

    /// <summary>
    /// A DPoP bound credential which does not derive from <see cref="DPoPAccessCredentials"/>, as a caller is free to
    /// write, since <see cref="AccessCredentials"/> and <see cref="IDPoPBoundCredential"/> are both public.
    /// </summary>
    private sealed class CustomDPoPCredentials(Uri service, string accessJwt, string refreshToken)
        : AccessCredentials(service, AuthenticationType.OAuth, accessJwt, refreshToken, new Did(AccountDid)), IDPoPBoundCredential
    {
        public string DPoPProofKey { get; set; } = JwtBuilder.CreateProofKey();

        public string DPoPNonce { get; set; } = "nonce";
    }

    private static DPoPAccessCredentials CreateCredentials() => CreateCredentials(new Did(AccountDid));

    private static DPoPAccessCredentials CreateCredentials(Did did) =>
        new(service: new Uri($"https://{DomainName}"),
            accessToken: CreateAccessJwt(did),
            refreshToken: "initialRefreshToken",
            dPoPProofKey: JwtBuilder.CreateProofKey(),
            dPoPNonce: "nonce",
            did: did)
        {
            GrantedScope = "atproto"
        };

    private static string CreateAccessJwt(Did did) =>
        JwtBuilder.CreateJwt(did, issuer: Authority, audience: ServerDid, scope: "atproto");

    private static async Task Login(AtProtoAgent agent)
    {
        Assert.True(await agent.Login(CreateCredentials(), TestContext.Current.CancellationToken));
        Assert.True(agent.HasCredentials);
    }

    private static async Task InvokeBackgroundRefresh(AtProtoAgent agent)
    {
        MethodInfo backgroundRefresh = typeof(AtProtoAgent).GetMethod(
            "BackgroundRefreshCredentials",
            BindingFlags.Instance | BindingFlags.NonPublic)!;

        await (Task)backgroundRefresh.Invoke(agent, null)!;
    }

    private static OAuthTestAgent CreateAgent(
        OAuthTestServer server,
        OAuthOptions? oAuthOptions = null,
        TimeProvider? timeProvider = null) =>
        new(server, timeProvider)
        {
            Options = new AtProtoAgentOptions
            {
                OAuthOptions = oAuthOptions ?? new OAuthOptions("https://client.test/clientMetadata.json"),
                TimeProvider = timeProvider ?? TimeProvider.System
            }
        };

    /// <summary>
    /// An agent whose OAuth exchanges are routed at the in memory test server rather than the network.
    /// </summary>
    private sealed class OAuthTestAgent(OAuthTestServer server, TimeProvider? timeProvider) : AtProtoAgent(
        new Uri($"https://{DomainName}"),
        new TestHttpClientFactory(server.TestServer),
        new AtProtoAgentOptions
        {
            PlcDirectoryServer = new Uri($"https://{DomainName}"),
            OAuthOptions = new OAuthOptions("https://client.test/clientMetadata.json"),
            TimeProvider = timeProvider ?? TimeProvider.System
        })
    {
        private readonly OAuthTestServer _server = server;
        private readonly TimeProvider _timeProvider = timeProvider ?? TimeProvider.System;

        internal Task NotifyCredentialsUpdated(AtProtoCredential credentials, CancellationToken cancellationToken) =>
            InternalOnCredentialsUpdatedCallBack(credentials, cancellationToken);

        /// <summary>
        /// Raises a credential update notification directly, bypassing the freshness check the DPoP nonce callback
        /// applies, so that a notification which reaches the queue later than the credentials which replaced it can
        /// be reproduced.
        /// </summary>
        internal Task RaiseCredentialsUpdated(AccessCredentials credentials, bool credentialsCommitted, CancellationToken cancellationToken) =>
            RaiseCredentialsUpdatedAsync(credentials, credentialsCommitted, cancellationToken);

        public override OAuthClient CreateOAuthClient() =>
            new(httpClientConfigurator: httpClient => httpClient,
                innerHandlerFactory: _server.CreateOAuthHandler,
                loggerFactory: null,
                options: Options?.OAuthOptions,
                timeProvider: _timeProvider);
    }

    /// <summary>
    /// A test server which serves authorization server discovery, a token endpoint and enough of a personal data
    /// server for an OAuth credential refresh to complete.
    /// </summary>
    private sealed class OAuthTestServer
    {
        private int _tokenSerialNumber;
        private int _protectedResourceDiscoveryCount;
        private int _failedTokenTransportAttempts;

        internal string? RefreshRequestedClientId { get; private set; }

        internal string? RefreshRequestedScope { get; private set; }

        internal string? RefreshRequestedToken { get; private set; }

        internal string? RefreshClientAssertion { get; private set; }

        internal List<string> RevocationClientAssertions { get; } = [];

        internal List<string> RevocationClientAssertionJtis { get; } = [];

        internal List<string> RevocationTokenTypeHints { get; } = [];

        internal List<string?> GetSessionNonces { get; } = [];

        internal string? GetSessionError { get; set; }

        internal string? GetSessionChallenge { get; set; }

        internal int GetSessionErrorStatus { get; set; } = StatusCodes.Status401Unauthorized;

        internal bool GateGetSession { get; set; }

        internal TaskCompletionSource GetSessionEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource ReleaseGetSession { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal bool GateRefresh { get; set; }

        internal bool FailProtectedResourceDiscovery { get; set; }

        internal bool FailAuthorizationDiscovery { get; set; }

        internal bool OmitAuthorizeEndpoint { get; set; }

        internal int ProtectedResourceDiscoveryCount => Volatile.Read(ref _protectedResourceDiscoveryCount);

        internal bool FailTokenTransport { get; set; }

        internal int FailedTokenTransportAttempts => Volatile.Read(ref _failedTokenTransportAttempts);

        internal void RecordFailedTokenTransport() => Interlocked.Increment(ref _failedTokenTransportAttempts);

        internal bool ChallengeRevocationNonce { get; set; }

        internal string? TokenError { get; set; }

        internal int TokenErrorStatus { get; set; } = StatusCodes.Status400BadRequest;

        internal bool TokenErrorInHeader { get; set; }

        internal string? TokenResponseNonce { get; set; }

        internal string? IssuedTokenType { get; set; } = "DPoP";

        internal bool IncludeTokenExpiry { get; set; } = true;

        internal string? IssuedAccessToken { get; set; }

        internal string? IssuedRefreshToken { get; set; }

        internal string? ResourceResponseNonce { get; set; }

        internal OAuthTestServer()
        {
            TestServer = TestServerBuilder.CreateServer(DomainName, Handle);
        }

        internal TestServer TestServer { get; }

        internal HttpMessageHandler CreateOAuthHandler() => new SimulatedOAuthTransport(this, TestServer.CreateHandler());

        internal TaskCompletionSource RefreshEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource ReleaseRefresh { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Gets or sets the DID the token endpoint issues tokens for. Defaults to the account being refreshed.
        /// </summary>
        internal Did IssuedDid { get; set; } = new Did(AccountDid);

        /// <summary>
        /// Gets or sets whether the token endpoint omits <c>sub</c>, so that a response which does not identify the account can be exercised.
        /// </summary>
        internal bool OmitIssuedDid { get; set; }

        /// <summary>
        /// Gets or sets whether the revocation endpoint accepts a token, so that a logout which fails at the server
        /// can be exercised.
        /// </summary>
        internal bool RevocationSucceeds { get; set; } = true;

        internal string? LastIssuedRefreshToken { get; private set; }

        /// <summary>
        /// Gets the number of times the token endpoint has been asked to exchange a refresh token, so that a refresh
        /// which should have been declined before reaching the server can be distinguished from one which was made
        /// and then discarded.
        /// </summary>
        internal int RefreshCount => _refreshCount;

        private int _refreshCount;

        private readonly HashSet<string> _consumedRevocationAssertionJtis = new(StringComparer.Ordinal);

        private readonly HashSet<string> _challengedRevocationTokenHints = new(StringComparer.Ordinal);

        private async Task Handle(HttpContext context)
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            switch (request.Path)
            {
                case "/.well-known/oauth-protected-resource":
                    Interlocked.Increment(ref _protectedResourceDiscoveryCount);
                    if (FailProtectedResourceDiscovery)
                    {
                        response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                        return;
                    }

                    response.ContentType = "application/json";
                    await response.WriteAsync($$"""{"authorization_servers":["{{Authority}}"]}""");
                    return;

                case "/.well-known/oauth-authorization-server":
                    if (FailAuthorizationDiscovery)
                    {
                        response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                        return;
                    }

                    string authorizeEndpoint = OmitAuthorizeEndpoint ? string.Empty : $"""
                        "authorization_endpoint": "https://{DomainName}/authorize",
                        """;
                    response.ContentType = "application/json";
                    await response.WriteAsync($$"""
                        {
                          "issuer": "https://{{DomainName}}",
                          {{authorizeEndpoint}}
                          "token_endpoint": "https://{{DomainName}}/token",
                          "jwks_uri": "https://{{DomainName}}/jwks",
                          "revocation_endpoint": "https://{{DomainName}}/revoke",
                          "response_types_supported": [ "code" ],
                          "grant_types_supported": [ "authorization_code", "refresh_token" ]
                        }
                        """);
                    return;

                case "/revoke" when request.Method == HttpMethod.Post.Method:
                    IFormCollection revocationForm = await request.ReadFormAsync();
                    string clientAssertion = revocationForm["client_assertion"].ToString();

                    RevocationClientAssertions.Add(clientAssertion);
                    RevocationTokenTypeHints.Add(revocationForm["token_type_hint"].ToString());

                    if (!string.IsNullOrEmpty(clientAssertion))
                    {
                        string assertionJti = GetAssertionJti(clientAssertion);
                        RevocationClientAssertionJtis.Add(assertionJti);

                        if (!_consumedRevocationAssertionJtis.Add(assertionJti))
                        {
                            response.StatusCode = StatusCodes.Status400BadRequest;
                            response.ContentType = "application/json";
                            await response.WriteAsync("""{"error":"invalid_client","error_description":"Client assertion jti has already been used"}""");
                            return;
                        }
                    }

                    string tokenTypeHint = revocationForm["token_type_hint"].ToString();
                    if (ChallengeRevocationNonce && _challengedRevocationTokenHints.Add(tokenTypeHint))
                    {
                        response.StatusCode = StatusCodes.Status400BadRequest;
                        response.Headers["DPoP-Nonce"] = $"revocationNonce-{tokenTypeHint}";
                        response.ContentType = "application/json";
                        await response.WriteAsync("""{"error":"use_dpop_nonce","error_description":"Authorization server requires nonce in DPoP proof"}""");
                        return;
                    }

                    if (!RevocationSucceeds)
                    {
                        response.StatusCode = StatusCodes.Status400BadRequest;
                        return;
                    }

                    response.ContentType = "application/json";
                    await response.WriteAsync("{}");
                    return;

                case "/jwks":
                    response.ContentType = "application/json";
                    await response.WriteAsync($$"""{"keys":[{{s_signingKeyJson}}]}""");
                    return;

                case "/token" when request.Method == HttpMethod.Post.Method:
                    int refreshAttempt = Interlocked.Increment(ref _refreshCount);
                    IFormCollection form = await request.ReadFormAsync();
                    RefreshRequestedClientId = form["client_id"].ToString();
                    RefreshRequestedScope = form["scope"].ToString();
                    RefreshRequestedToken = form["refresh_token"].ToString();
                    RefreshClientAssertion = form["client_assertion"].ToString();

                    if (GateRefresh)
                    {
                        RefreshEntered.TrySetResult();
                        await ReleaseRefresh.Task.ConfigureAwait(false);
                    }

                    if (TokenError is string tokenError)
                    {
                        response.StatusCode = TokenErrorStatus;
                        response.Headers["DPoP-Nonce"] = $"changed-nonce-{refreshAttempt}";
                        response.ContentType = "application/json";
                        if (TokenErrorInHeader)
                        {
                            response.Headers.WWWAuthenticate = "DPoP error=\"use_dpop_nonce\"";
                        }

                        await response.WriteAsync(TokenErrorInHeader ? "{}" : $$"""{"error":"{{tokenError}}"}""");
                        return;
                    }

                    LastIssuedRefreshToken = IssuedRefreshToken ?? $"refreshToken{Interlocked.Increment(ref _tokenSerialNumber)}";

                    if (TokenResponseNonce is string tokenResponseNonce)
                    {
                        response.Headers["DPoP-Nonce"] = tokenResponseNonce;
                    }

                    response.ContentType = "application/json";
                    string tokenType = IssuedTokenType is null ? "null" : $"\"{IssuedTokenType}\"";
                    string tokenExpiry = IncludeTokenExpiry ? "\"expires_in\": 900," : string.Empty;
                    string subject = OmitIssuedDid ? string.Empty : $"\"sub\": \"{IssuedDid}\",";
                    await response.WriteAsync($$"""
                        {
                          "access_token": "{{IssuedAccessToken ?? CreateAccessJwt(IssuedDid)}}",
                          "token_type": {{tokenType}},
                          {{subject}}
                          {{tokenExpiry}}
                          "refresh_token": "{{LastIssuedRefreshToken}}",
                          "scope": "atproto"
                        }
                        """);
                    return;

                case "/xrpc/com.atproto.server.describeServer":
                    response.ContentType = "application/json";
                    await response.WriteAsync($$"""{"did":"{{ServerDid}}","availableUserDomains":[".{{DomainName}}"]}""");
                    return;

                case "/resource":
                    if (ResourceResponseNonce is string resourceResponseNonce)
                    {
                        response.Headers["DPoP-Nonce"] = resourceResponseNonce;
                    }

                    response.ContentType = "application/json";
                    await response.WriteAsync("\"ok\"");
                    return;

                case "/xrpc/com.atproto.server.getSession":
                    JsonWebToken proof = new(request.Headers["DPoP"].ToString());
                    GetSessionNonces.Add(proof.TryGetClaim("nonce", out System.Security.Claims.Claim? nonceClaim) ? nonceClaim.Value : null);
                    if (GetSessionNonces.Count == 1)
                    {
                        response.StatusCode = StatusCodes.Status401Unauthorized;
                        response.Headers["DPoP-Nonce"] = "rotatedPdsNonce";
                        response.ContentType = "application/json";
                        await response.WriteAsync("""{"error":"use_dpop_nonce","error_description":"Authorization server requires nonce in DPoP proof"}""");
                        return;
                    }

                    if (GetSessionError is string getSessionError)
                    {
                        if (GateGetSession)
                        {
                            GetSessionEntered.TrySetResult();
                            await ReleaseGetSession.Task.WaitAsync(context.RequestAborted);
                        }

                        response.StatusCode = GetSessionErrorStatus;
                        if (GetSessionChallenge is string challenge)
                        {
                            response.Headers.WWWAuthenticate = challenge;
                        }

                        response.ContentType = "application/json";
                        await response.WriteAsync($$"""{"error":"{{getSessionError}}","message":"Original request failed."}""");
                        return;
                    }

                    response.ContentType = "application/json";
                    await response.WriteAsync($$"""{"handle":"{{DomainName}}","did":"{{AccountDid}}","active":true}""");
                    return;

                default:
                    response.StatusCode = StatusCodes.Status404NotFound;
                    return;
            }
        }

        /// <summary>
        /// Simulates a failure after an OAuth token request enters the transport.
        /// </summary>
        private sealed class SimulatedOAuthTransport(OAuthTestServer server, HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                if (server.FailTokenTransport && request.Method == HttpMethod.Post && request.RequestUri?.AbsolutePath == "/token")
                {
                    server.RecordFailedTokenTransport();
                    return Task.FromException<HttpResponseMessage>(new HttpRequestException("Simulated token transport failure."));
                }

                return base.SendAsync(request, cancellationToken);
            }
        }
    }
}
