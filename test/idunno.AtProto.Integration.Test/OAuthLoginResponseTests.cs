// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;

using idunno.AtProto.Authentication;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace idunno.AtProto.Integration.Test;

[ExcludeFromCodeCoverage]
public class OAuthLoginResponseTests
{
    private const string DomainName = "login.test.internal";
    private const string ServerDid = $"did:web:{DomainName}";
    private const string Authority = $"https://{DomainName}/";
    private const string AccountDid = "did:plc:loginaccount";
    private const string ClientId = "https://client.test/clientMetadata.json";

    private static readonly Uri s_authority = new(Authority);
    private static readonly Uri s_service = new($"https://{DomainName}");
    private static readonly Uri s_returnUri = new("https://client.test/callback");

    private static readonly string s_signingKeyJson = CreatePublicSigningKeyJson();

    [Fact]
    public async Task LoginAndRefreshRetainGrantedScopeFromOpaqueTokenResponses()
    {
        LoginTestServer server = new()
        {
            IssueOpaqueAccessToken = true,
            ResponseScope = "atproto repo:app.bsky.feed.post?action=create"
        };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState state = client.State!;

        DPoPAccessCredentials? credentials = await client.ProcessOAuth2LoginResponse(
            CallbackData(state.State),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.Equal("opaque-access-token", credentials.AccessToken);
        Assert.Equal(server.ResponseScope, credentials.GrantedScope);
        Assert.Equal("atproto", credentials.RequestedScope);

        DPoPAccessCredentials? refreshed = await CreateClient(server).RefreshCredentials(
            refreshCredential: new DPoPRefreshCredential(credentials),
            authority: s_authority,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(refreshed);
        Assert.Equal("opaque-access-token", refreshed.AccessToken);
        Assert.Equal(server.ResponseScope, refreshed.GrantedScope);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AuthorityOnlyLoginReturnsTheResolvedPds(bool restoreState)
    {
        Uri pds = new("https://pds.other.test:8443");
        LoginTestServer server = new() { Pds = pds, IssueOpaqueAccessToken = true };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUriFromAuthority(s_authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState state = OAuthLoginState.FromJson(client.State!.ToJson())!;
        Assert.Null(state.ExpectedService);

        DPoPAccessCredentials? credentials = restoreState
            ? await CreateClient(server).ProcessOAuth2Response(state, CallbackData(state.State), TestContext.Current.CancellationToken)
            : await client.ProcessOAuth2LoginResponse(CallbackData(state.State), cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.Equal(pds, credentials.Service);
        Assert.Equal(new Did(AccountDid), credentials.Did);
        Assert.Equal("opaque-access-token", credentials.AccessToken);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LoginSupportsPathBearingAuthorizationServerIssuers(bool didStarted, bool restoreState)
    {
        string issuer = $"https://{DomainName}/tenant";
        Uri authority = new(issuer);
        LoginTestServer server = new()
        {
            MetadataAuthority = issuer,
            MetadataIssuer = issuer,
            IssueOpaqueAccessToken = true
        };
        OAuthClient client = CreateClient(server);
        if (didStarted)
        {
            await client.BuildOAuth2LoginUriForDid(
                new Did(AccountDid),
                s_returnUri,
                cancellationToken: TestContext.Current.CancellationToken);
        }
        else
        {
            await client.BuildOAuth2LoginUriFromAuthority(
                authority,
                s_returnUri,
                cancellationToken: TestContext.Current.CancellationToken);
        }

        OAuthLoginState state = OAuthLoginState.FromJson(client.State!.ToJson())!;
        Assert.Equal(issuer, state.ExpectedAuthority);
        Assert.Equal(issuer, state.ExpectedIssuer);
        Assert.Equal("/.well-known/oauth-authorization-server/tenant", server.AuthorizationMetadataPath);

        DPoPAccessCredentials? credentials = restoreState
            ? await CreateClient(server).ProcessOAuth2Response(
                state,
                CallbackData(state.State, issuer),
                TestContext.Current.CancellationToken)
            : await client.ProcessOAuth2LoginResponse(
                CallbackData(state.State, issuer),
                cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.Equal(new Did(AccountDid), credentials.Did);
        Assert.Equal(s_service, credentials.Service);

        DPoPAccessCredentials? refreshed = await CreateClient(server).RefreshCredentials(
            new DPoPRefreshCredential(credentials),
            authority,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(refreshed);
        Assert.Equal("opaque-access-token", refreshed.AccessToken);
        Assert.Equal("/.well-known/oauth-authorization-server/tenant", server.AuthorizationMetadataPath);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfidentialPathIssuerUsesFullIssuerInClientAssertions(bool restoreState)
    {
        string issuer = $"https://{DomainName}/tenant";
        Uri authority = new(issuer);
        LoginTestServer server = new()
        {
            MetadataAuthority = issuer,
            MetadataIssuer = issuer,
            IssueOpaqueAccessToken = true
        };
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        OAuthOptions options = new(ClientId, s_returnUri)
        {
            ClientSigningKey = OAuthClientSigningKey.FromPem(key.ExportPkcs8PrivateKeyPem(), "active")
        };
        OAuthClient client = CreateClient(server, options);

        await client.BuildOAuth2LoginUriFromAuthority(authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState state = OAuthLoginState.FromJson(client.State!.ToJson())!;
        DPoPAccessCredentials? credentials = restoreState
            ? await CreateClient(server, options).ProcessOAuth2Response(
                state,
                CallbackData(state.State, issuer),
                TestContext.Current.CancellationToken)
            : await client.ProcessOAuth2LoginResponse(
                CallbackData(state.State, issuer),
                cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.Equal(issuer, new JsonWebToken(server.ParClientAssertion!).Audiences.Single());
        Assert.Equal(issuer, new JsonWebToken(server.TokenClientAssertion!).Audiences.Single());

        DPoPAccessCredentials? refreshed = await CreateClient(server, options).RefreshCredentials(
            new DPoPRefreshCredential(credentials),
            authority,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(refreshed);
        Assert.Equal(issuer, new JsonWebToken(server.TokenClientAssertion!).Audiences.Single());
    }

    [Fact]
    public async Task TokenAndRevocationEndpointDiscoveryPreserveIssuerPathAndPort()
    {
        string issuer = $"https://{DomainName}:8443/tenant";
        LoginTestServer server = new() { MetadataIssuer = issuer };
        using AtProtoAgent agent = new(s_service, new TestHttpClientFactory(server.TestServer));
        Uri authority = new(issuer);

        Assert.Equal(
            new Uri($"{issuer}/token"),
            await agent.GetTokenEndpoint(authority, TestContext.Current.CancellationToken));
        Assert.Equal(
            new Uri($"{issuer}/revoke"),
            await agent.GetRevocationEndpoint(authority, TestContext.Current.CancellationToken));
        Assert.Equal("/.well-known/oauth-authorization-server/tenant", server.AuthorizationMetadataPath);
    }

    [Fact]
    public async Task ServerStartedLoginRejectsDifferentAuthorizationServerPaths()
    {
        string issuer = $"https://{DomainName}/tenant";
        LoginTestServer server = new()
        {
            MetadataAuthority = issuer,
            MetadataIssuer = issuer,
            IssueOpaqueAccessToken = true
        };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUriFromAuthority(new Uri(issuer), s_returnUri, cancellationToken: TestContext.Current.CancellationToken);
        string callback = CallbackData(client.State!.State, issuer);
        server.MetadataAuthority = $"https://{DomainName}/another-tenant";

        await Assert.ThrowsAsync<OAuthException>(() =>
            client.ProcessOAuth2LoginResponse(callback, cancellationToken: TestContext.Current.CancellationToken));

        Assert.Null(client.State);
    }

    [Fact]
    public async Task AuthorityOnlyLoginResolvesDidWebSubjects()
    {
        LoginTestServer server = new() { TokenSubject = ServerDid, IssueOpaqueAccessToken = true };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUriFromAuthority(s_authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);

        DPoPAccessCredentials? credentials = await client.ProcessOAuth2LoginResponse(
            CallbackData(client.State!.State),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.Equal(new Did(ServerDid), credentials.Did);
        Assert.Equal(s_service, credentials.Service);
    }

    [Theory]
    [InlineData("pds")]
    [InlineData("authority")]
    [InlineData("document")]
    public async Task ServerStartedLoginRejectsUnboundSubjectBeforePublishingCredentials(string mismatch)
    {
        LoginTestServer server = new() { IssueOpaqueAccessToken = true };
        using AtProtoAgent agent = new(s_service, new TestHttpClientFactory(server.TestServer));
        AccessCredentials original = new(s_service, AuthenticationType.UsernamePassword, "old-access", "old-refresh", new Did(AccountDid));
        await agent.Login(original, TestContext.Current.CancellationToken);
        int notifications = 0;
        agent.Authenticated += (_, _) => notifications++;
        agent.CredentialsUpdatedAsync = (_, _) =>
        {
            notifications++;
            return Task.CompletedTask;
        };

        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(s_service, s_authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);
        string callback = CallbackData(client.State!.State);
        switch (mismatch)
        {
            case "pds":
                server.Pds = new Uri("https://other-pds.example");
                break;
            case "authority":
                server.MetadataAuthority = "https://other-authority.example";
                break;
            case "document":
                server.DocumentSubject = "did:plc:someoneelse";
                break;
        }

        await Assert.ThrowsAsync<OAuthException>(() => agent.ProcessOAuth2LoginResponse(client, callback, TestContext.Current.CancellationToken));
        Assert.Same(original, agent.Credentials);
        Assert.Equal(0, notifications);
        Assert.Null(client.State);
        if (mismatch == "pds")
        {
            Assert.Equal(0, server.ResourceMetadataRequests);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandleStartedLoginRejectsAnotherAccountOnTheSameAuthority(bool restored)
    {
        using TestDns dns = TestDns.WithTextRecordsFor(DomainName, $"did={AccountDid}");
        LoginTestServer server = new() { IssueOpaqueAccessToken = true };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            handle: new Handle(DomainName),
            cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState state = OAuthLoginState.FromJson(client.State!.ToJson())!;
        Assert.Equal(AccountDid, state.ExpectedDid);
        server.TokenSubject = "did:plc:someoneelse";

        if (restored)
        {
            await Assert.ThrowsAsync<OAuthException>(() =>
                CreateClient(server).ProcessOAuth2Response(state, CallbackData(state.State), TestContext.Current.CancellationToken));
        }
        else
        {
            await Assert.ThrowsAsync<OAuthException>(() =>
                client.ProcessOAuth2LoginResponse(CallbackData(state.State), cancellationToken: TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task HandleStartedLoginRejectsAnUnclaimedHandleBeforeAuthorization()
    {
        using TestDns dns = TestDns.WithTextRecordsFor(DomainName, $"did={AccountDid}");
        LoginTestServer server = new() { ClaimedHandle = "another.example" };
        OAuthClient client = CreateClient(server);

        await Assert.ThrowsAsync<OAuthException>(() => client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            handle: new Handle(DomainName),
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(client.State);
        Assert.Null(server.RequestedClientId);
    }

    [Fact]
    public async Task HandleStartedLoginDoesNotContactAnUnexpectedPds()
    {
        using TestDns dns = TestDns.WithTextRecordsFor(DomainName, $"did={AccountDid}");
        LoginTestServer server = new() { Pds = new Uri("https://unexpected.example") };
        OAuthClient client = CreateClient(server);

        await Assert.ThrowsAsync<OAuthException>(() => client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            handle: new Handle(DomainName),
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(0, server.ResourceMetadataRequests);
        Assert.Null(client.State);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HandleStartedLoginAcceptsTheVerifiedAccount(bool restored)
    {
        using TestDns dns = TestDns.WithTextRecordsFor(DomainName, $"did={AccountDid}");
        LoginTestServer server = new() { IssueOpaqueAccessToken = true };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            handle: new Handle(DomainName),
            cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState state = OAuthLoginState.FromJson(client.State!.ToJson())!;

        DPoPAccessCredentials? credentials = restored
            ? await CreateClient(server).ProcessOAuth2Response(state, CallbackData(state.State), TestContext.Current.CancellationToken)
            : await client.ProcessOAuth2LoginResponse(CallbackData(state.State), cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.Equal(new Did(AccountDid), credentials.Did);
    }

    [Theory]
    [InlineData("invalid-json")]
    [InlineData("duplicate-authorities")]
    [InlineData("oversized")]
    [InlineData("unavailable")]
    [InlineData("wrong-content-type")]
    public async Task ServerStartedLoginRejectsInvalidResourceMetadata(string failure)
    {
        LoginTestServer server = new();
        OAuthClient client = CreateClient(server, maximumResponseSize: 1024);
        await client.BuildOAuth2LoginUriFromAuthority(s_authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);
        string callback = CallbackData(client.State!.State);

        switch (failure)
        {
            case "invalid-json":
                server.ResourceMetadataBody = "{";
                break;
            case "duplicate-authorities":
                server.ResourceMetadataBody = $$"""{"authorization_servers":["{{Authority}}"],"authorization_servers":["{{Authority}}"]}""";
                break;
            case "oversized":
                server.ResourceMetadataBody = new string(' ', 1025);
                break;
            case "unavailable":
                server.ResourceMetadataStatus = StatusCodes.Status503ServiceUnavailable;
                break;
            case "wrong-content-type":
                server.ResourceMetadataContentType = "text/plain";
                break;
        }

        await Assert.ThrowsAsync<OAuthException>(() =>
            client.ProcessOAuth2LoginResponse(callback, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(client.State);
    }

    [Fact]
    public async Task CancelledSubjectDiscoveryPreservesANewerLogin()
    {
        LoginTestServer server = new() { GateResourceMetadata = true };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUriFromAuthority(s_authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);
        string callback = CallbackData(client.State!.State);
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<DPoPAccessCredentials?> processing = client.ProcessOAuth2LoginResponse(callback, cancellationToken: cancellation.Token);

        try
        {
            await server.ResourceMetadataEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
            await client.BuildOAuth2LoginUriFromAuthority(s_authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);
            OAuthLoginState newerState = client.State!;

            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processing);
            Assert.Equal(newerState, client.State);
        }
        finally
        {
            server.ResourceMetadataRelease.TrySetResult();
            await cancellation.CancelAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DidStartedLoginBindsTheExpectedAccount(bool matches)
    {
        LoginTestServer server = new() { IssueOpaqueAccessToken = true };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUriForDid(
            did: new Did(AccountDid),
            returnUri: s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(1, server.DidDocumentRequests);
        Assert.Equal(1, server.ResourceMetadataRequests);
        Assert.Equal(AccountDid, server.LoginHint);
        OAuthLoginState state = OAuthLoginState.FromJson(client.State!.ToJson())!;
        server.TokenSubject = matches ? AccountDid : "did:plc:someoneelse";

        if (matches)
        {
            DPoPAccessCredentials? credentials = await CreateClient(server).ProcessOAuth2Response(
                state, CallbackData(state.State), TestContext.Current.CancellationToken);
            Assert.NotNull(credentials);
            Assert.Equal(new Did(AccountDid), credentials.Did);
        }
        else
        {
            await Assert.ThrowsAsync<OAuthException>(() =>
                CreateClient(server).ProcessOAuth2Response(state, CallbackData(state.State), TestContext.Current.CancellationToken));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("&iss=https%3A%2F%2Fwrong.example")]
    [InlineData("&iss=https%3A%2F%2Flogin.test.internal&iss=https%3A%2F%2Flogin.test.internal")]
    public async Task LoginRejectsMissingWrongOrDuplicateCallbackIssuerBeforeTokenExchange(string issuer)
    {
        LoginTestServer server = new();
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(s_service, s_authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<OAuthException>(() =>
            client.ProcessOAuth2LoginResponse($"?code=authorizationCode&state={client.State!.State}{issuer}", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Empty(server.TokenNonces);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublicClientsRetryNonceChallengesWithoutAddingClientAssertions(bool restoreState)
    {
        LoginTestServer server = new() { ChallengeNonce = true };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState state = client.State!;
        DPoPAccessCredentials? credentials = restoreState
            ? await CreateClient(server).ProcessOAuth2Response(state, CallbackData(state.State), TestContext.Current.CancellationToken)
            : await client.ProcessOAuth2LoginResponse(CallbackData(state.State), cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.Empty(server.ParClientAssertion!);
        Assert.Empty(server.TokenClientAssertion!);
        DPoPAccessCredentials? refreshed = await CreateClient(server).RefreshCredentials(
            refreshCredential: new DPoPRefreshCredential(credentials),
            authority: s_authority,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(refreshed);
        Assert.Empty(server.TokenClientAssertion!);
    }

    [Fact]
    public async Task LoginResourceRequestsAndRefreshKeepNoncesAtTheirDestinationOrigins()
    {
        Uri service = new("https://pds.other.test:8443");
        LoginTestServer server = new() { Pds = service };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            service: service,
            authority: s_authority,
            returnUri: s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState state = OAuthLoginState.FromJson(client.State!.ToJson())!;
        Assert.Equal("par-success-nonce", state.DPoPNonces[s_authority.GetLeftPart(UriPartial.Authority)]);

        DPoPAccessCredentials? credentials = await CreateClient(server).ProcessOAuth2Response(
            state,
            CallbackData(state.State),
            TestContext.Current.CancellationToken);
        Assert.NotNull(credentials);
        Assert.Equal("par-success-nonce", Assert.Single(server.TokenNonces));
        using HttpClient httpClient = server.TestServer.CreateClient();
        AtProtoHttpClient<string> resourceClient = new();
        AtProtoHttpResult<string> resource = await resourceClient.Get(
            service: service,
            endpoint: "/resource",
            credentials: credentials,
            httpClient: httpClient,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(resource.Succeeded);
        Assert.Equal([null, "pds-nonce"], server.ResourceNonces);

        DPoPAccessCredentials restored = new(
            service: service,
            accessToken: credentials.AccessToken,
            refreshToken: credentials.RefreshToken,
            dPoPProofKey: credentials.DPoPProofKey,
            dPoPNonce: credentials.DPoPNonce,
            did: credentials.Did)
        {
            DPoPNonces = credentials.DPoPNonces
        };
        server.IssuedNonce = "refresh-success-nonce";
        DPoPAccessCredentials? refreshed = await CreateClient(server).RefreshCredentials(
            refreshCredential: new DPoPRefreshCredential(restored),
            authority: s_authority,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(refreshed);
        Assert.Equal("serverIssuedNonce", server.TokenNonces[^1]);
        Assert.Equal("refresh-success-nonce", refreshed.DPoPNonces[s_authority.GetLeftPart(UriPartial.Authority)]);
        Assert.Equal("pds-rotated-nonce", refreshed.DPoPNonces[service.GetLeftPart(UriPartial.Authority)]);

        resource = await resourceClient.Get(
            service: service,
            endpoint: "/resource",
            credentials: refreshed,
            httpClient: httpClient,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(resource.Succeeded);
        Assert.Equal("pds-rotated-nonce", server.ResourceNonces[^1]);
        Assert.Equal("refresh-success-nonce", refreshed.DPoPNonces[s_authority.GetLeftPart(UriPartial.Authority)]);
        DPoPAccessCredentials? refreshedAgain = await CreateClient(server).RefreshCredentials(
            refreshCredential: new DPoPRefreshCredential(refreshed),
            authority: s_authority,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(refreshedAgain);
        Assert.Equal("refresh-success-nonce", server.TokenNonces[^1]);
    }

    [Theory]
    [InlineData("""["ES256"]""", "ES256")]
    [InlineData("""["PS256"]""", "PS256")]
    [InlineData("""["RS256"]""", "RS256")]
    [InlineData("""["PS256","ES256"]""", "ES256")]
    public async Task NewLoginsNegotiateProofAlgorithmsAndKeepTheKeyAfterStateRestorationAndRefresh(string advertised, string expected)
    {
        LoginTestServer server = new() { DPoPAlgorithms = advertised };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState state = OAuthLoginState.FromJson(client.State!.ToJson())!;
        Assert.Equal(expected, new JsonWebKey(state.ProofKey).Alg);

        server.DPoPAlgorithms = """["unsupported"]""";
        DPoPAccessCredentials? credentials = await CreateClient(server).ProcessOAuth2Response(
            state,
            CallbackData(state.State),
            TestContext.Current.CancellationToken);
        Assert.NotNull(credentials);
        Assert.Equal(expected, server.TokenProofAlgorithm);
        Assert.Equal(state.ProofKey, credentials.DPoPProofKey);
        DPoPAccessCredentials? refreshed = await CreateClient(server).RefreshCredentials(
            refreshCredential: new DPoPRefreshCredential(credentials),
            authority: s_authority,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.NotNull(refreshed);
        Assert.Equal(state.ProofKey, refreshed.DPoPProofKey);
        Assert.Equal(expected, server.TokenProofAlgorithm);
    }

    [Theory]
    [InlineData("""[]""")]
    [InlineData("""["none","HS256","ES384"]""")]
    [InlineData("""["es256"]""")]
    public async Task NewLoginsFailExplicitlyWhenNoProofAlgorithmOverlaps(string advertised)
    {
        LoginTestServer server = new() { DPoPAlgorithms = advertised };
        OAuthClient client = CreateClient(server);
        await Assert.ThrowsAsync<OAuthException>(() => client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null(client.State);
        Assert.Null(server.RequestedClientId);
    }

    [Theory]
    [InlineData("""["ES256"]""", true)]
    [InlineData("""["RS256","ES256"]""", true)]
    [InlineData("""["RS256"]""", false)]
    [InlineData("""[]""", false)]
    public async Task ConfidentialLoginsRequireASupportedConfiguredSigningAlgorithm(string algorithms, bool compatible)
    {
        LoginTestServer server = new() { ClientSigningAlgorithms = algorithms };
        OAuthOptions options = new(ClientId, s_returnUri) { ClientSigningKey = OAuthClientSigningKey.Generate("active") };
        OAuthClient client = CreateClient(server, options);
        if (!compatible)
        {
            await Assert.ThrowsAsync<OAuthException>(() => client.BuildOAuth2LoginUri(
                service: s_service,
                authority: s_authority,
                returnUri: s_returnUri,
                cancellationToken: TestContext.Current.CancellationToken));
            Assert.Null(server.ParClientAssertion);
            return;
        }

        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("active", new JsonWebToken(server.ParClientAssertion!).Kid);
        Assert.Equal("active", client.State!.ClientSigningKeyId);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExpectedDidIsValidatedBeforePublishingLoginCredentials(bool hasExistingSession, bool matches)
    {
        LoginTestServer server = new();
        using AtProtoAgent agent = new(s_service, new TestHttpClientFactory(server.TestServer));
        AccessCredentials? originalCredentials = null;
        Did expectedDid = new(matches ? AccountDid : "did:plc:originalaccount");

        if (hasExistingSession)
        {
            originalCredentials = new AccessCredentials(
                service: s_service,
                authenticationType: AuthenticationType.UsernamePassword,
                accessToken: CreateAccessJwt(expectedDid),
                refreshToken: "originalRefreshToken",
                did: expectedDid);
            Assert.True(await agent.Login(originalCredentials, TestContext.Current.CancellationToken));
        }

        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            s_service, s_authority, s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState savedState = OAuthLoginState.FromJson(client.State!.ToJson())!;
        OAuthClient restoredClient = CreateClient(server);
        restoredClient.State = savedState;

        if (matches)
        {
            Assert.True(await agent.ProcessOAuth2LoginResponse(
                restoredClient, CallbackData(savedState.State), expectedDid, TestContext.Current.CancellationToken));
            Assert.True(agent.HasCredentials);
            Assert.Equal(expectedDid, agent.Credentials.Did);
            Assert.IsType<DPoPAccessCredentials>(agent.Credentials);
            Assert.NotSame(originalCredentials, agent.Credentials);
        }
        else
        {
            OAuthException exception = await Assert.ThrowsAsync<OAuthException>(() =>
                agent.ProcessOAuth2LoginResponse(
                    restoredClient, CallbackData(savedState.State), expectedDid, TestContext.Current.CancellationToken));
            Assert.Contains(expectedDid.ToString(), exception.Message, StringComparison.Ordinal);
            Assert.Contains(AccountDid, exception.Message, StringComparison.Ordinal);
            Assert.Equal(hasExistingSession, agent.HasCredentials);
            if (hasExistingSession)
            {
                Assert.Same(originalCredentials, agent.Credentials);
                Assert.Equal(s_service, agent.Service);
            }
        }

        Assert.Null(restoredClient.State);
    }

    [Fact]
    public async Task ExistingAgentLoginOverloadStillAcceptsValidatedCredentialsWithoutAnExpectedDid()
    {
        LoginTestServer server = new();
        using AtProtoAgent agent = new(s_service, new TestHttpClientFactory(server.TestServer));
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            s_service, s_authority, s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);
        string callbackData = CallbackData(client.State!.State);

        Assert.True(await agent.ProcessOAuth2LoginResponse(client, callbackData, TestContext.Current.CancellationToken));
        Assert.True(agent.HasCredentials);
        Assert.Equal(new Did(AccountDid), agent.Credentials.Did);
    }

    [Fact]
    [SuppressMessage("Usage", "xUnit1051:Calls to methods which accept CancellationToken should use TestContext.Current.CancellationToken", Justification = "This regression verifies source compatibility of a default literal; null validation prevents any network operation.")]
    public async Task ExistingAgentLoginOverloadAcceptsADefaultLiteralCancellationToken()
    {
        LoginTestServer server = new();
        using AtProtoAgent agent = new(s_service, new TestHttpClientFactory(server.TestServer));

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            agent.ProcessOAuth2LoginResponse(null!, "?code=test", default));
    }

    [Fact]
    public async Task ExpectedDidOverloadRejectsNullArgumentsBeforeProcessingTheCallback()
    {
        LoginTestServer server = new();
        using AtProtoAgent agent = new(s_service, new TestHttpClientFactory(server.TestServer));

        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            agent.ProcessOAuth2LoginResponse(null!, "?code=test", new Did(AccountDid), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentNullException>(() =>
            agent.ProcessOAuth2LoginResponse(CreateClient(server), "?code=test", null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ProgressiveRequestsUseOneClientIdWithDifferentParScopesAndPreserveCallbackAndRefreshContext()
    {
        string[] initialScopes = ["atproto", "rpc:app.bsky.feed.getTimeline?aud=did%3Aweb%3Aapi.bsky.app%23bsky_appview"];
        string[] expandedScopes =
        [
            .. initialScopes,
            new OAuthPermissionSet("app.bsky.authCreatePosts", "did:web:api.bsky.app#bsky_appview"),
            new OAuthPermissionSet("app.bsky.authDeleteContent")
        ];
        string clientId = QueryHelpers.AddQueryString("http://localhost/", "scope", string.Join(" ", expandedScopes));
        OAuthOptions options = new(clientId, s_returnUri, expandedScopes);
        LoginTestServer server = new();

        foreach (string[] scopes in new[] { initialScopes, expandedScopes })
        {
            OAuthClient client = CreateClient(server, options);
            await client.BuildOAuth2LoginUri(
                service: s_service,
                authority: s_authority,
                returnUri: s_returnUri,
                scopes: scopes,
                cancellationToken: TestContext.Current.CancellationToken);

            string expectedScope = string.Join(" ", scopes);
            Assert.Equal(clientId, server.RequestedClientId);
            Assert.Equal(expectedScope, server.RequestedScopes);
            Assert.Equal(string.Join(" ", expandedScopes), QueryHelpers.ParseQuery(new Uri(server.RequestedClientId!).Query)["scope"]);

            OAuthLoginState savedState = OAuthLoginState.FromJson(client.State!.ToJson())!;
            OAuthClient restoredClient = CreateClient(server, options);
            DPoPAccessCredentials? credentials = await restoredClient.ProcessOAuth2Response(
                savedState, CallbackData(savedState.State), TestContext.Current.CancellationToken);

            Assert.NotNull(credentials);
            Assert.Equal(clientId, server.TokenRequestedClientId);
            Assert.Equal(clientId, credentials.OAuthClientId);
            Assert.Equal(expectedScope, credentials.RequestedScope);

            DPoPAccessCredentials? refreshed = await CreateClient(server, options).RefreshCredentials(
                new DPoPRefreshCredential(credentials),
                s_authority,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.NotNull(refreshed);
            Assert.Equal(clientId, server.RefreshRequestedClientId);
            Assert.Equal(expectedScope, server.RefreshRequestedScopes);
        }
    }

    [Fact]
    public async Task LocalhostClientWithCallbackQueryDeclaresTheFullAppScopesSentToPar()
    {
        const string clientId = "http://localhost?redirect_uri=http://127.0.0.1/Bluesky/Callback&scope=atproto%20include%3Aapp.bsky.authFullApp%3Faud%3Ddid%253Aweb%253Aapi.bsky.app%2523bsky_appview";
        OAuthOptions options = new(clientId, new Uri("http://127.0.0.1:5251/Bluesky/Callback"))
        {
            Scopes = ["atproto"],
            PermissionSets = [new("app.bsky.authFullApp", "did:web:api.bsky.app#bsky_appview")]
        };
        LoginTestServer server = new();
        OAuthClient client = CreateClient(server, options);

        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: options.ReturnUri!,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(clientId, server.RequestedClientId);
        Assert.Equal(string.Join(" ", options.GetRequestedScopes()), server.RequestedScopes);
        Assert.Equal(server.RequestedScopes, QueryHelpers.ParseQuery(new Uri(server.RequestedClientId!).Query)["scope"].ToString());
        Assert.Equal("http://127.0.0.1/Bluesky/Callback", QueryHelpers.ParseQuery(new Uri(clientId).Query)["redirect_uri"].ToString());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task LoginAndRefreshRequestsUsePermissionSetsUnlessScopesAreExplicitlyOverridden(bool localhost, bool overrideScopes)
    {
        LoginTestServer server = new();
        OAuthOptions options = new(localhost ? "http://localhost" : ClientId, s_returnUri)
        {
            Scopes = ["atproto", "blob:image/*"],
            PermissionSets = [new("com.example.authBasic", "did:web:api.example.com#appview")]
        };
        OAuthClient client = CreateClient(server, options);
        string[]? scopes = overrideScopes ? ["atproto", new OAuthPermissionSet("com.example.authOther")] : null;
        string expected = string.Join(" ", scopes ?? options.GetRequestedScopes());

        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            scopes: scopes,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expected, server.RequestedScopes);
        if (localhost)
        {
            Assert.Equal(expected, QueryHelpers.ParseQuery(new Uri(server.RequestedClientId!).Query)["scope"]);
        }
        else
        {
            Assert.Equal(ClientId, server.RequestedClientId);
        }

        OAuthLoginState savedState = OAuthLoginState.FromJson(client.State!.ToJson())!;
        Assert.Equal(expected, savedState.RequestedScope);
        Assert.Equal(server.RequestedClientId, savedState.OAuthClientId);

        options.Scopes = ["atproto", "blob:video/*"];
        options.PermissionSets = [new("com.example.authChanged")];
        OAuthClient restoredClient = CreateClient(server, options);
        DPoPAccessCredentials? credentials = await restoredClient.ProcessOAuth2Response(
            savedState,
            CallbackData(savedState.State),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.Equal(server.RequestedClientId, server.TokenRequestedClientId);
        Assert.Equal(expected, credentials.RequestedScope);
        Assert.Equal(server.RequestedClientId, credentials.OAuthClientId);
        OAuthClient refreshClient = CreateClient(server, options);
        DPoPAccessCredentials? refreshed = await refreshClient.RefreshCredentials(
            new DPoPRefreshCredential(credentials),
            s_authority,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(refreshed);
        Assert.Equal(expected, refreshed.RequestedScope);
        Assert.Equal(credentials.OAuthClientId, refreshed.OAuthClientId);
        Assert.Equal(expected, server.RefreshRequestedScopes);
        Assert.Equal(server.RequestedClientId, server.RefreshRequestedClientId);
    }

    [Fact]
    public async Task LoginAndRefreshWarnForAnAffectedGrantedSpaceAuthority()
    {
        const string accountDid = "did:web:localhost%3A8080";
        const string granted = "atproto space:my.bulletin.board?authority=did:web:localhost%3A8080&skey=self&action=read_self";
        using FakeLoggerProvider provider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(provider));
        LoginTestServer server = new() { TokenSubject = accountDid, ResponseScope = granted };
        OAuthOptions options = new(ClientId, s_returnUri)
        {
            Scopes = ["atproto", "space:my.bulletin.board?skey=self&action=read_self"]
        };
        OAuthClient client = CreateClient(server, options, loggerFactory);

        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState state = client.State!;
        DPoPAccessCredentials? credentials = await client.ProcessOAuth2LoginResponse(
            CallbackData(state.State),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.NotNull(credentials.Did);
        Assert.Equal(accountDid, credentials.Did.ToString());
        Assert.Single(provider.Collector.GetSnapshot(), record => record.Id.Id == 608 && record.Level == LogLevel.Warning);

        DPoPAccessCredentials? refreshed = await client.RefreshCredentials(
            new DPoPRefreshCredential(credentials),
            s_authority,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(refreshed);
        Assert.Equal(2, provider.Collector.GetSnapshot().Count(record => record.Id.Id == 608 && record.Level == LogLevel.Warning));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LoginRetainsTheParSigningKeyAcrossRotationAndRefresh(bool restoreState)
    {
        LoginTestServer server = new();
        using System.Security.Cryptography.ECDsa activeKey = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using System.Security.Cryptography.ECDsa previousKey = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        OAuthOptions options = new(ClientId, s_returnUri)
        {
            ClientSigningKey = OAuthClientSigningKey.FromPem(activeKey.ExportPkcs8PrivateKeyPem(), "active")
        };
        options.AdditionalClientSigningKeys.Add(OAuthClientSigningKey.FromPem(previousKey.ExportPkcs8PrivateKeyPem(), "previous"));
        OAuthClient client = CreateClient(server, options);

        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);

        OAuthLoginState savedState = OAuthLoginState.FromJson(client.State!.ToJson())!;
        Assert.Equal("active", savedState.ClientSigningKeyId);
        Assert.Equal("active", new JsonWebToken(server.ParClientAssertion!).Kid);
        OAuthClientSigningKey originalKey = options.ClientSigningKey;
        options.ClientSigningKey = Assert.Single(options.AdditionalClientSigningKeys);
        options.AdditionalClientSigningKeys.Clear();
        options.AdditionalClientSigningKeys.Add(originalKey);

        DPoPAccessCredentials? credentials = restoreState
            ? await CreateClient(server, options).ProcessOAuth2Response(
                savedState, CallbackData(savedState.State), cancellationToken: TestContext.Current.CancellationToken)
            : await client.ProcessOAuth2LoginResponse(
                CallbackData(savedState.State), cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.Equal("active", credentials.ClientSigningKeyId);
        Assert.Equal("active", new JsonWebToken(server.TokenClientAssertion!).Kid);

        DPoPAccessCredentials? refreshed = await CreateClient(server, options).RefreshCredentials(
            new DPoPRefreshCredential(credentials),
            s_authority,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(refreshed);
        Assert.Equal("active", refreshed.ClientSigningKeyId);
        Assert.Equal("active", new JsonWebToken(server.TokenClientAssertion!).Kid);
    }

    [Theory]
    [InlineData("atproto transition:generic", true)]
    [InlineData("transition:generic", false)]
    public async Task RefreshValidatesTheTokenResponseScopeWhenTheAccessTokenHasNoScopeClaim(string responseScope, bool accepted)
    {
        LoginTestServer server = new() { OmitJwtScope = true };
        OAuthClient client = CreateClient(server);
        DPoPAccessCredentials credentials = new(
            s_service,
            CreateAccessJwt(new Did(AccountDid)),
            "refreshToken",
            JwtBuilder.CreateProofKey(),
            "nonce",
            new Did(AccountDid))
        {
            OAuthClientId = ClientId,
            RequestedScope = "atproto"
        };
        server.ResponseScope = responseScope;

        Task<DPoPAccessCredentials?> refresh = client.RefreshCredentials(
            new DPoPRefreshCredential(credentials),
            s_authority,
            cancellationToken: TestContext.Current.CancellationToken);

        if (accepted)
        {
            Assert.NotNull(await refresh);
        }
        else
        {
            await Assert.ThrowsAsync<OAuthException>(() => refresh);
        }
    }

    [Theory]
    [InlineData(true, "atproto transition:generic", true)]
    [InlineData(true, "transition:generic", false)]
    [InlineData(false, "", false)]
    [InlineData(false, "transition:generic", false)]
    public async Task RefreshAfterNonceRetryValidatesTheFinalResponseScopeBeforeTheJwtScopeClaim(
        bool omitJwtScope,
        string responseScope,
        bool accepted)
    {
        LoginTestServer server = new() { ChallengeNonce = true, OmitJwtScope = omitJwtScope, ResponseScope = responseScope };
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        OAuthOptions options = new(ClientId, s_returnUri)
        {
            ClientSigningKey = OAuthClientSigningKey.FromPem(key.ExportPkcs8PrivateKeyPem(), "active")
        };
        DPoPAccessCredentials credentials = new(
            s_service,
            CreateAccessJwt(new Did(AccountDid)),
            "refreshToken",
            JwtBuilder.CreateProofKey(),
            "nonce",
            new Did(AccountDid))
        {
            OAuthClientId = ClientId,
            RequestedScope = "atproto"
        };

        Task<DPoPAccessCredentials?> refresh = CreateClient(server, options).RefreshCredentials(
            new DPoPRefreshCredential(credentials),
            s_authority,
            cancellationToken: TestContext.Current.CancellationToken);

        if (accepted)
        {
            Assert.NotNull(await refresh);
        }
        else
        {
            await Assert.ThrowsAsync<OAuthException>(() => refresh);
        }

        Assert.Equal(["refresh_token", "refresh_token"], server.AssertionOperations);
    }

    [Theory]
    [InlineData("text/plain", true, "atproto", true)]
    [InlineData(null, true, "atproto", true)]
    [InlineData("application/json; charset=utf-8", true, "atproto", true)]
    [InlineData("text/plain", false, "transition:generic", false)]
    [InlineData(null, false, "transition:generic", false)]
    [InlineData("text/plain", false, "", false)]
    public async Task RefreshValidatesTheResponseScopeRegardlessOfTheTokenResponseContentType(
        string? contentType,
        bool omitJwtScope,
        string responseScope,
        bool accepted)
    {
        LoginTestServer server = new()
        {
            OmitJwtScope = omitJwtScope,
            ResponseScope = responseScope,
            TokenResponseContentType = contentType
        };

        Task<DPoPAccessCredentials?> refresh = CreateClient(server).RefreshCredentials(
            CreateRefreshCredential(),
            s_authority,
            cancellationToken: TestContext.Current.CancellationToken);

        if (accepted)
        {
            Assert.NotNull(await refresh);
        }
        else
        {
            await Assert.ThrowsAsync<OAuthException>(() => refresh);
        }
    }

    [Fact]
    public async Task RefreshDoesNotReuseTheScopeCapturedByAnEarlierRefresh()
    {
        LoginTestServer server = new() { OmitJwtScope = true, ResponseScope = "atproto" };
        OAuthClient client = CreateClient(server);

        Assert.NotNull(await client.RefreshCredentials(
            CreateRefreshCredential(),
            s_authority,
            cancellationToken: TestContext.Current.CancellationToken));

        server.OmitResponseScope = true;

        await Assert.ThrowsAsync<OAuthException>(() => client.RefreshCredentials(
            CreateRefreshCredential(),
            s_authority,
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfidentialLoginAndRefreshNonceRetriesCreateFreshClientAssertions(bool restoreState)
    {
        LoginTestServer server = new() { ChallengeNonce = true };
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        OAuthOptions options = new(ClientId, s_returnUri)
        {
            ClientSigningKey = OAuthClientSigningKey.FromPem(key.ExportPkcs8PrivateKeyPem(), "active")
        };
        OAuthClient client = CreateClient(server, options);
        await client.BuildOAuth2LoginUri(s_service, s_authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState state = OAuthLoginState.FromJson(client.State!.ToJson())!;

        DPoPAccessCredentials? credentials = restoreState
            ? await CreateClient(server, options).ProcessOAuth2Response(
                state, CallbackData(state.State), cancellationToken: TestContext.Current.CancellationToken)
            : await client.ProcessOAuth2LoginResponse(
                CallbackData(state.State), cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        DPoPAccessCredentials? refreshed = await CreateClient(server, options).RefreshCredentials(
            new DPoPRefreshCredential(credentials), s_authority, cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(refreshed);
        Assert.Equal("active", refreshed.ClientSigningKeyId);
        Assert.Equal(["par", "par", "authorization_code", "authorization_code", "refresh_token", "refresh_token"], server.AssertionOperations);
        Assert.Equal(6, server.AssertionJtis.Count);
        Assert.Equal(6, server.AssertionJtis.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData("https://CLIENT.test/callback", "https://client.test/callback")]
    [InlineData("https://client.test", "https://client.test/")]
    [InlineData("dev.idunno.bluesky:/callback", "dev.idunno.bluesky:/callback")]
    public async Task LoginUsesTheNormalizedRedirectUriForParAndTokenExchange(string callback, string expected)
    {
        LoginTestServer server = new();
        Uri returnUri = new(callback);
        OAuthClient client = CreateClient(server, new OAuthOptions(ClientId, returnUri));

        await client.BuildOAuth2LoginUri(s_service, s_authority, returnUri, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(expected, server.ParRedirectUri);
        OAuthLoginState state = OAuthLoginState.FromJson(client.State!.ToJson())!;
        DPoPAccessCredentials? credentials = await CreateClient(server, new OAuthOptions(ClientId, returnUri)).ProcessOAuth2Response(
            state, expected + CallbackData(state.State), cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.Equal(expected, server.TokenRedirectUri);
        Assert.Equal(state.CodeVerifier, server.TokenCodeVerifier);
        Assert.Equal(Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(state.CodeVerifier))), server.ParCodeChallenge);
    }

    [Fact]
    public async Task LoginRejectsARemovedParSigningKeyBeforeTokenExchange()
    {
        LoginTestServer server = new();
        using ECDsa key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        OAuthOptions options = new(ClientId, s_returnUri)
        {
            ClientSigningKey = OAuthClientSigningKey.FromPem(key.ExportPkcs8PrivateKeyPem(), "original")
        };
        OAuthClient client = CreateClient(server, options);
        await client.BuildOAuth2LoginUri(s_service, s_authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState state = OAuthLoginState.FromJson(client.State!.ToJson())!;
        options.ClientSigningKey = OAuthClientSigningKey.FromPem(key.ExportPkcs8PrivateKeyPem(), "replacement");
        OAuthClient restored = CreateClient(server, options);

        await Assert.ThrowsAsync<OAuthException>(() => restored.ProcessOAuth2Response(
            state, CallbackData(state.State), cancellationToken: TestContext.Current.CancellationToken));

        Assert.Null(server.TokenClientAssertion);
        AssertLoginStateCleared(restored);
    }

    [Fact]
    public async Task LoginWithALocalhostClientIdRecordsNoClientSigningKey()
    {
        LoginTestServer server = new();
        OAuthOptions options = new("http://localhost", s_returnUri);
        OAuthClient client = CreateClient(server, options);

        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);

        OAuthLoginState savedState = OAuthLoginState.FromJson(client.State!.ToJson())!;
        DPoPAccessCredentials? credentials = await CreateClient(server, options).ProcessOAuth2Response(
            savedState,
            CallbackData(savedState.State),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);
        Assert.Null(credentials.ClientSigningKeyId);
    }

    [Fact]
    public async Task ASuccessfullyProcessedLoginResponseDiscardsTheLoginState()
    {
        LoginTestServer server = new();
        OAuthClient client = CreateClient(server);

        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            clientId: ClientId,
            stateExtraProperties: new Dictionary<string, string> { ["retained"] = "private" },
            cancellationToken: TestContext.Current.CancellationToken);

        DPoPAccessCredentials? credentials = await client.ProcessOAuth2LoginResponse(
            CallbackData(client.State!.State),
            clientId: ClientId,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);

        // The authorize state carries a single use code verifier which the server has now spent, and the proof key is a
        // private key. Neither has any further use, and both are readable through State until they are discarded.
        AssertLoginStateCleared(client);
    }

    [Theory]
    [InlineData(true, false, "DPoP")]
    [InlineData(false, true, "scope")]
    public async Task ALoginResponseWhichFailsValidationDiscardsTheLoginState(bool issueBearerToken, bool omitResponseScope, string expectedError)
    {
        LoginTestServer server = new()
        {
            IssueBearerToken = issueBearerToken,
            IssueOpaqueAccessToken = true,
            OmitResponseScope = omitResponseScope
        };
        OAuthClient client = CreateClient(server);

        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            clientId: ClientId,
            cancellationToken: TestContext.Current.CancellationToken);

        OAuthException exception = await Assert.ThrowsAsync<OAuthException>(
            () => client.ProcessOAuth2LoginResponse(
                CallbackData(client.State!.State),
                clientId: ClientId,
                cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains(expectedError, exception.Message, StringComparison.Ordinal);
        AssertLoginStateCleared(client);
    }

    [Theory]
    [InlineData("success", "build")]
    [InlineData("success", "restore")]
    [InlineData("success", "restoreSame")]
    [InlineData("protocolError", "build")]
    [InlineData("protocolError", "restore")]
    [InlineData("protocolError", "restoreSame")]
    [InlineData("cancellation", "build")]
    [InlineData("cancellation", "restore")]
    [InlineData("cancellation", "restoreSame")]
    public async Task CompletingAnOlderResponsePreservesANewerInstalledLogin(string outcome, string replacement)
    {
        LoginTestServer server = new() { GateTokenRequests = true, ReturnTokenError = outcome == "protocolError" };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            s_service, s_authority, s_returnUri,
            stateExtraProperties: new Dictionary<string, string> { ["login"] = "original" },
            cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState originalState = client.State!;
        client.State = originalState;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<DPoPAccessCredentials?> processing = client.ProcessOAuth2LoginResponse(
            CallbackData(originalState.State), cancellationToken: cancellation.Token);

        try
        {
            await server.TokenEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
            if (replacement == "build")
            {
                await client.BuildOAuth2LoginUri(
                    s_service, s_authority, s_returnUri,
                    stateExtraProperties: new Dictionary<string, string> { ["login"] = "new" },
                    cancellationToken: TestContext.Current.CancellationToken);
            }
            else if (replacement == "restore")
            {
                OAuthClient other = CreateClient(server);
                await other.BuildOAuth2LoginUri(
                    s_service, s_authority, s_returnUri,
                    stateExtraProperties: new Dictionary<string, string> { ["login"] = "restored" },
                    cancellationToken: TestContext.Current.CancellationToken);
                client.State = other.State!;
            }
            else
            {
                client.State = originalState;
            }

            OAuthLoginState newerState = client.State!;
            object? newerCache = GetPrivateField(client, "_oidcClient");
            if (outcome == "cancellation")
            {
                await cancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processing);
            }
            else
            {
                server.TokenRelease.TrySetResult();
                DPoPAccessCredentials? credentials = await processing;
                if (outcome == "success")
                {
                    Assert.NotNull(credentials);
                    Assert.Equal(originalState.ProofKey, credentials.DPoPProofKey);
                }
                else
                {
                    Assert.Null(credentials);
                }
            }

            Assert.Equal(newerState, client.State);
            Assert.Equal(newerState.CorrelationId, GetPrivateField(client, "_correlationId"));
            Assert.Equal(newerState.ProofKey, GetPrivateField(client, "_proofKey"));
            Assert.Same(newerCache, GetPrivateField(client, "_oidcClient"));
            if (newerCache is null)
            {
                AssertOidcClientCleared(client);
            }
            else
            {
                Assert.Equal(newerState.ProofKey, GetPrivateField(client, "_oidcClientProofKey"));
            }

            server.GateTokenRequests = false;
            server.ReturnTokenError = false;
            Assert.NotNull(await client.ProcessOAuth2LoginResponse(
                CallbackData(newerState.State), cancellationToken: TestContext.Current.CancellationToken));
            AssertLoginStateCleared(client);
        }
        finally
        {
            server.TokenRelease.TrySetResult();
            await cancellation.CancelAsync();
        }
    }

    [Theory]
    [InlineData("protocolError")]
    [InlineData("cancellation")]
    [InlineData("exchangeException")]
    public async Task AnUnsuccessfulExchangeDiscardsAllLoginState(string outcome)
    {
        LoginTestServer server = new()
        {
            GateTokenRequests = true,
            ReturnTokenError = outcome == "protocolError",
            ThrowDuringTokenExchange = outcome == "exchangeException"
        };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            s_service, s_authority, s_returnUri,
            stateExtraProperties: new Dictionary<string, string> { ["retained"] = "private" },
            cancellationToken: TestContext.Current.CancellationToken);
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<DPoPAccessCredentials?> processing = client.ProcessOAuth2LoginResponse(
            CallbackData(client.State!.State), cancellationToken: cancellation.Token);
        try
        {
            await server.TokenEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
            if (outcome == "cancellation")
            {
                await cancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processing);
            }
            else
            {
                server.TokenRelease.TrySetResult();
                // Duende reports both protocol errors and exceptions from the HTTP exchange as an error result.
                Assert.Null(await processing);
            }

            AssertLoginStateCleared(client);
        }
        finally
        {
            server.TokenRelease.TrySetResult();
            await cancellation.CancelAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOlderExchangeCannotPublishItsCachedKeyAfterStateIsReplaced(bool restoreSameState)
    {
        LoginTestServer server = new() { GateTokenRequests = true };
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            s_service, s_authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState originalState = client.State!;
        OAuthClient other = CreateClient(server);
        await other.BuildOAuth2LoginUri(
            s_service, s_authority, s_returnUri, cancellationToken: TestContext.Current.CancellationToken);
        OAuthLoginState newerState = restoreSameState ? originalState : other.State!;

        IEnumerable<string> ReplaceStateBeforeCreatingClient()
        {
            client.State = newerState;
            yield return "atproto";
        }

        Task<DPoPAccessCredentials?> processing = client.ProcessOAuth2LoginResponse(
            CallbackData(originalState.State),
            scopes: ReplaceStateBeforeCreatingClient(),
            cancellationToken: TestContext.Current.CancellationToken);
        try
        {
            await server.TokenEntered.Task.WaitAsync(TestContext.Current.CancellationToken);
            AssertOidcClientCleared(client);
            server.TokenRelease.TrySetResult();
            Assert.NotNull(await processing);
            Assert.Equal(newerState, client.State);
            AssertOidcClientCleared(client);
        }
        finally
        {
            server.TokenRelease.TrySetResult();
        }
    }

    [Fact]
    public async Task ProcessingARestoredLoginSignsTheTokenRequestWithThatLoginsProofKey()
    {
        LoginTestServer server = new();

        // A client which has already prepared a login of its own, so it is holding an OidcClient configured with that
        // login's proof key.
        OAuthClient client = CreateClient(server);
        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            clientId: ClientId,
            cancellationToken: TestContext.Current.CancellationToken);

        string abandonedProofKey = client.State!.ProofKey;

        // A second, genuine login prepared elsewhere, as an application which restores saved state would supply.
        OAuthClient other = CreateClient(server);
        await other.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            clientId: ClientId,
            cancellationToken: TestContext.Current.CancellationToken);

        OAuthLoginState restoredState = other.State!;
        Assert.NotEqual(abandonedProofKey, restoredState.ProofKey);

        server.ClearRecordedProofKeyThumbprints();

        DPoPAccessCredentials? credentials = await client.ProcessOAuth2Response(
            restoredState,
            CallbackData(restoredState.State),
            TestContext.Current.CancellationToken);

        Assert.NotNull(credentials);

        // The token the authorization server issues is bound to the key the token request was signed with, so the
        // credentials would carry a proof key the token was never bound to had the abandoned login's client been reused.
        Assert.Equal(restoredState.ProofKey, credentials.DPoPProofKey);
        Assert.Equal(Thumbprint(restoredState.ProofKey), server.TokenRequestProofKeyThumbprint);
        Assert.NotEqual(Thumbprint(abandonedProofKey), server.TokenRequestProofKeyThumbprint);
    }

    [Fact]
    public async Task BuildingALogoutUriDoesNotCarryTheAccessTokenAndLeavesTheLoginStateIntact()
    {
        LoginTestServer server = new();
        OAuthClient client = CreateClient(server);

        await client.BuildOAuth2LoginUri(
            service: s_service,
            authority: s_authority,
            returnUri: s_returnUri,
            clientId: ClientId,
            cancellationToken: TestContext.Current.CancellationToken);

        OAuthLoginState stateBeforeLogout = client.State!;

        string accessJwt = CreateAccessJwt(new Did(AccountDid));

        DPoPAccessCredentials credentials = new(
            service: s_service,
            accessToken: accessJwt,
            refreshToken: "refresh",
            dPoPProofKey: JwtBuilder.CreateProofKey(),
            dPoPNonce: "nonce",
            did: new Did(AccountDid));

        Uri logoutUri = await client.BuildOAuth2LogoutUri(
            credentials,
            authority: s_authority,
            clientId: ClientId,
            returnUri: s_returnUri,
            cancellationToken: TestContext.Current.CancellationToken);

        // The logout address is handed to a browser, so a token in it reaches the address bar, the history and any
        // Referer header the logout page goes on to send.
        Assert.DoesNotContain(accessJwt, logoutUri.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("id_token_hint", logoutUri.ToString(), StringComparison.OrdinalIgnoreCase);

        // Building a logout address is not a login, so it must not have replaced the proof key of the login in progress.
        Assert.Equal(stateBeforeLogout, client.State);
    }

    private static string CallbackData(string state, string? issuer = null) =>
        $"?code=authorizationCode&state={state}&iss={Uri.EscapeDataString(issuer ?? Authority.TrimEnd('/'))}";

    private static object? GetPrivateField(OAuthClient client, string name) =>
        typeof(OAuthClient).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(client);

    private static void AssertLoginStateCleared(OAuthClient client)
    {
        Assert.Null(client.State);
        Assert.Equal(Guid.Empty, GetPrivateField(client, "_correlationId"));
        foreach (string field in new[]
        {
            "_loginGeneration", "_authorizeState", "_expectedAuthority", "_expectedService", "_proofKey",
            "_stateExtraProperties", "_loginClientId", "_loginRequestedScope", "_loginSigningKeyId", "_loginNonces"
        })
        {
            Assert.Null(GetPrivateField(client, field));
        }

        AssertOidcClientCleared(client);
    }

    private static void AssertOidcClientCleared(OAuthClient client)
    {
        foreach (string field in new[] { "_oidcClient", "_oidcClientProofKey", "_oidcClientAuthority", "_oidcClientSigningKeyId" })
        {
            Assert.Null(GetPrivateField(client, field));
        }
    }

    /// <summary>
    /// Creates a refresh credential for the test account whose original request asked for the <c>atproto</c> scope.
    /// </summary>
    private static DPoPRefreshCredential CreateRefreshCredential() =>
        new(new DPoPAccessCredentials(
            s_service,
            CreateAccessJwt(new Did(AccountDid)),
            "refreshToken",
            JwtBuilder.CreateProofKey(),
            "nonce",
            new Did(AccountDid))
        {
            OAuthClientId = ClientId,
            RequestedScope = "atproto"
        });

    private static OAuthClient CreateClient(
        LoginTestServer server,
        OAuthOptions? options = null,
        ILoggerFactory? loggerFactory = null,
        int maximumResponseSize = AtProtoHttpClient.DefaultMaximumResponseSize) =>
        new(httpClientConfigurator: httpClient => httpClient,
            innerHandlerFactory: server.TestServer.CreateHandler,
            loggerFactory: loggerFactory,
            options: options ?? new OAuthOptions(ClientId, s_returnUri))
        {
            MaximumResponseSize = maximumResponseSize
        };

    private static string CreateAccessJwt(Did did) =>
        JwtBuilder.CreateJwt(did, issuer: Authority, audience: ServerDid, scope: "atproto");

    /// <summary>
    /// Gets the thumbprint of the public part of the specified <paramref name="proofKey"/>.
    /// </summary>
    private static string Thumbprint(string proofKey)
    {
        JsonWebKey key = new(proofKey);

        return Base64UrlEncoder.Encode(key.ComputeJwkThumbprint());
    }

    private static string CreatePublicSigningKeyJson()
    {
        using RSA rsa = RSA.Create(2048);

        RSAParameters parameters = rsa.ExportParameters(false);

        string modulus = Base64UrlEncoder.Encode(parameters.Modulus!);
        string exponent = Base64UrlEncoder.Encode(parameters.Exponent!);

        return $$"""{"kty":"RSA","use":"sig","alg":"RS256","kid":"test","n":"{{modulus}}","e":"{{exponent}}"}""";
    }

    /// <summary>
    /// A test server which serves enough of an authorization server and a personal data server for an OAuth login to
    /// be prepared and its response processed, recording the proof key each token request was signed with.
    /// </summary>
    private sealed class LoginTestServer
    {
        private readonly List<string> _tokenRequestProofKeyThumbprints = [];
#if NET9_0_OR_GREATER
        private readonly Lock _lock = new();
#else
        private readonly object _lock = new();
#endif

        internal LoginTestServer()
        {
            TestServer = TestServerBuilder.CreateServer(DomainName, Handle);
        }

        internal TestServer TestServer { get; }

        /// <summary>
        /// Gets or sets a value indicating whether the token endpoint issues a bearer token rather than a DPoP bound one.
        /// </summary>
        internal bool IssueBearerToken { get; set; }

        internal string DPoPAlgorithms { get; set; } = """["ES256","PS256","RS256"]""";

        internal string ClientSigningAlgorithms { get; set; } = """["ES256"]""";

        internal string? TokenProofAlgorithm { get; private set; }

        internal List<string?> TokenNonces { get; } = [];

        internal List<string?> ResourceNonces { get; } = [];

        internal string IssuedNonce { get; set; } = "serverIssuedNonce";

        internal bool ChallengeNonce { get; set; }

        internal bool OmitJwtScope { get; set; }

        internal bool IssueOpaqueAccessToken { get; set; }

        internal string ResponseScope { get; set; } = "atproto";

        /// <summary>
        /// Gets or sets the subject DID issued in access tokens.
        /// </summary>
        internal string TokenSubject { get; set; } = AccountDid;

        internal Uri Pds { get; set; } = s_service;

        internal int DidDocumentRequests { get; private set; }

        internal string? DocumentSubject { get; set; }

        internal string ClaimedHandle { get; set; } = DomainName;

        internal string MetadataAuthority { get; set; } = Authority;

        internal string MetadataIssuer { get; set; } = Authority.TrimEnd('/');

        internal string? AuthorizationMetadataPath { get; private set; }

        internal string? ResourceMetadataBody { get; set; }

        internal int ResourceMetadataStatus { get; set; } = StatusCodes.Status200OK;

        internal string ResourceMetadataContentType { get; set; } = "application/json";

        internal int ResourceMetadataRequests { get; private set; }

        internal bool GateResourceMetadata { get; set; }

        internal TaskCompletionSource ResourceMetadataEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource ResourceMetadataRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Gets or sets a value indicating whether the token response omits its top level <c>scope</c> member.
        /// </summary>
        internal bool OmitResponseScope { get; set; }

        /// <summary>
        /// Gets or sets the <c>Content-Type</c> of successful token responses; <see langword="null"/> sends none.
        /// </summary>
        internal string? TokenResponseContentType { get; set; } = "application/json";

        internal bool GateTokenRequests { get; set; }

        internal bool ReturnTokenError { get; set; }

        internal bool ThrowDuringTokenExchange { get; set; }

        internal TaskCompletionSource TokenEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal TaskCompletionSource TokenRelease { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal List<string> AssertionJtis { get; } = [];

        internal List<string> AssertionOperations { get; } = [];

        internal string? RequestedScopes { get; private set; }

        internal string? ParClientAssertion { get; private set; }

        internal string? ParRedirectUri { get; private set; }

        internal string? ParCodeChallenge { get; private set; }

        internal string? TokenRedirectUri { get; private set; }

        internal string? TokenCodeVerifier { get; private set; }

        internal string? TokenClientAssertion { get; private set; }

        internal string? RequestedClientId { get; private set; }

        internal string? LoginHint { get; private set; }

        internal string? TokenRequestedClientId { get; private set; }

        internal string? RefreshRequestedScopes { get; private set; }

        internal string? RefreshRequestedClientId { get; private set; }

        internal string? TokenRequestProofKeyThumbprint
        {
            get
            {
                lock (_lock)
                {
                    return _tokenRequestProofKeyThumbprints.Count == 0 ? null : _tokenRequestProofKeyThumbprints[^1];
                }
            }
        }

        internal void ClearRecordedProofKeyThumbprints()
        {
            lock (_lock)
            {
                _tokenRequestProofKeyThumbprints.Clear();
            }
        }

        private async Task Handle(HttpContext context)
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;
            Uri metadataIssuer = new(MetadataIssuer);
            string authorityPath = metadataIssuer.AbsolutePath.TrimEnd('/');
            string authorityBase = $"{metadataIssuer.GetLeftPart(UriPartial.Authority)}{authorityPath}";
            string metadataPath = $"/.well-known/oauth-authorization-server{authorityPath}";
            string Endpoint(string name) => $"{authorityPath}/{name}";

            if (request.Path.Value?.StartsWith("/did:plc:", StringComparison.Ordinal) == true ||
                request.Path == "/.well-known/did.json")
            {
                DidDocumentRequests++;
                response.ContentType = "application/json";
                string did = DocumentSubject ?? TokenSubject;
                await response.WriteAsync($$"""
                    {
                      "id": "{{did}}",
                      "alsoKnownAs": [ "at://{{ClaimedHandle}}" ],
                      "service": [
                        { "id": "#atproto_pds", "type": "AtprotoPersonalDataServer", "serviceEndpoint": "{{Pds}}" }
                      ]
                    }
                    """);
                return;
            }

            switch (request.Path.Value)
            {
                case "/.well-known/oauth-protected-resource":
                    ResourceMetadataRequests++;
                    if (GateResourceMetadata)
                    {
                        ResourceMetadataEntered.TrySetResult();
                        await ResourceMetadataRelease.Task.WaitAsync(context.RequestAborted);
                    }

                    response.StatusCode = ResourceMetadataStatus;
                    response.ContentType = ResourceMetadataContentType;
                    await response.WriteAsync(ResourceMetadataBody ?? $$"""{"authorization_servers":["{{MetadataAuthority}}"]}""");
                    return;

                case var _ when request.Path == metadataPath:
                    AuthorizationMetadataPath = request.Path.Value;
                    response.ContentType = "application/json";
                    await response.WriteAsync($$"""
                        {
                          "issuer": "{{MetadataIssuer}}",
                          "authorization_endpoint": "{{authorityBase}}/authorize",
                          "token_endpoint": "{{authorityBase}}/token",
                          "revocation_endpoint": "{{authorityBase}}/revoke",
                          "pushed_authorization_request_endpoint": "{{authorityBase}}/par",
                          "end_session_endpoint": "{{authorityBase}}/logout",
                          "jwks_uri": "{{authorityBase}}/jwks",
                          "response_types_supported": [ "code" ],
                          "dpop_signing_alg_values_supported": {{DPoPAlgorithms}},
                          "token_endpoint_auth_signing_alg_values_supported": {{ClientSigningAlgorithms}},
                          "grant_types_supported": [ "authorization_code", "refresh_token" ],
                          "code_challenge_methods_supported": [ "S256" ]
                        }
                        """);
                    return;

                case var path when path == Endpoint("jwks"):
                    response.ContentType = "application/json";
                    await response.WriteAsync($$"""{"keys":[{{s_signingKeyJson}}]}""");
                    return;

                case var path when path == Endpoint("par") && request.Method == HttpMethod.Post.Method:
                    IFormCollection form = await request.ReadFormAsync();
                    RequestedScopes = form["scope"].ToString();
                    ParClientAssertion = form["client_assertion"].ToString();
                    ParRedirectUri = form["redirect_uri"].ToString();
                    ParCodeChallenge = form["code_challenge"].ToString();
                    RequestedClientId = form["client_id"].ToString();
                    LoginHint = form["login_hint"].ToString();
                    if (!await ValidateClientAssertionAudience(context, ParClientAssertion))
                    {
                        return;
                    }

                    if (ChallengeNonce && await ChallengeOrRejectAssertion(context, ParClientAssertion, "par"))
                    {
                        return;
                    }

                    response.StatusCode = StatusCodes.Status201Created;
                    response.Headers["DPoP-Nonce"] = "par-success-nonce";
                    response.ContentType = "application/json";
                    await response.WriteAsync("""{"request_uri":"urn:ietf:params:oauth:request_uri:test","expires_in":90}""");
                    return;

                case var path when path == Endpoint("token") && request.Method == HttpMethod.Post.Method:
                    if (GateTokenRequests)
                    {
                        TokenEntered.TrySetResult();
                        await TokenRelease.Task.WaitAsync(context.RequestAborted);
                    }

                    if (ThrowDuringTokenExchange)
                    {
                        throw new InvalidOperationException("Token exchange failed.");
                    }

                    if (ReturnTokenError)
                    {
                        response.StatusCode = StatusCodes.Status400BadRequest;
                        response.ContentType = "application/json";
                        await response.WriteAsync("""{"error":"invalid_grant"}""", context.RequestAborted);
                        return;
                    }

                    RecordProofKey(request);
                    TokenProofAlgorithm = new JsonWebToken(request.Headers["DPoP"].ToString()).Alg;
                    JsonWebToken tokenProof = new(request.Headers["DPoP"].ToString());
                    TokenNonces.Add(tokenProof.TryGetClaim("nonce", out Claim? tokenNonce) ? tokenNonce.Value : null);
                    IFormCollection tokenForm = await request.ReadFormAsync();
                    TokenClientAssertion = tokenForm["client_assertion"].ToString();
                    TokenRedirectUri = tokenForm["redirect_uri"].ToString();
                    TokenCodeVerifier = tokenForm["code_verifier"].ToString();
                    if (!await ValidateClientAssertionAudience(context, TokenClientAssertion))
                    {
                        return;
                    }

                    if (ChallengeNonce && await ChallengeOrRejectAssertion(context, TokenClientAssertion, tokenForm["grant_type"].ToString()))
                    {
                        return;
                    }

                    if (tokenForm["grant_type"] == "refresh_token")
                    {
                        RefreshRequestedScopes = tokenForm["scope"].ToString();
                        RefreshRequestedClientId = tokenForm["client_id"].ToString();
                    }
                    else
                    {
                        TokenRequestedClientId = tokenForm["client_id"].ToString();
                    }

                    string scopeMember = OmitResponseScope ? string.Empty : $",\n  \"scope\": \"{ResponseScope}\"";
                    response.Headers["DPoP-Nonce"] = IssuedNonce;
                    response.ContentType = TokenResponseContentType;
                    await response.WriteAsync($$"""
                        {
                          "access_token": "{{(IssueOpaqueAccessToken ? "opaque-access-token" : OmitJwtScope ? JwtBuilder.CreateJwt(new Did(TokenSubject), issuer: Authority, audience: ServerDid) : CreateAccessJwt(new Did(TokenSubject)))}}",
                          "token_type": "{{(IssueBearerToken ? "Bearer" : "DPoP")}}",
                          "sub": "{{TokenSubject}}",
                          "expires_in": 900,
                          "refresh_token": "refreshToken"{{scopeMember}}
                        }
                        """);
                    return;

                case "/resource":
                    JsonWebToken resourceProof = new(request.Headers["DPoP"].ToString());
                    string? resourceNonce = resourceProof.TryGetClaim("nonce", out Claim? nonceClaim) ? nonceClaim.Value : null;
                    ResourceNonces.Add(resourceNonce);
                    response.ContentType = "application/json";
                    if (resourceNonce is not ("pds-nonce" or "pds-rotated-nonce"))
                    {
                        response.StatusCode = StatusCodes.Status401Unauthorized;
                        response.Headers["DPoP-Nonce"] = "pds-nonce";
                        await response.WriteAsync("""{"error":"use_dpop_nonce"}""");
                        return;
                    }

                    response.Headers["DPoP-Nonce"] = "pds-rotated-nonce";
                    await response.WriteAsync("{}");
                    return;

                case "/xrpc/com.atproto.server.describeServer":
                    response.ContentType = "application/json";
                    await response.WriteAsync($$"""{"did":"{{ServerDid}}","availableUserDomains":[".{{DomainName}}"]}""");
                    return;

                default:
                    response.StatusCode = StatusCodes.Status404NotFound;
                    return;
            }
        }

        private async Task<bool> ChallengeOrRejectAssertion(HttpContext context, string assertion, string operation)
        {
            string? jti = string.IsNullOrEmpty(assertion) ? null : new JsonWebToken(assertion).Id;
            bool reused = jti is not null && AssertionJtis.Contains(jti, StringComparer.Ordinal);
            if (jti is not null)
            {
                AssertionJtis.Add(jti);
            }
            AssertionOperations.Add(operation);
            string nonce = $"{operation}-nonce";
            JsonWebToken proof = new(context.Request.Headers["DPoP"].ToString());

            if (reused || !proof.TryGetClaim("nonce", out System.Security.Claims.Claim? nonceClaim) || nonceClaim.Value != nonce)
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                context.Response.ContentType = "application/json";
                context.Response.Headers["DPoP-Nonce"] = nonce;
                await context.Response.WriteAsync(reused
                    ? """{"error":"invalid_client","error_description":"Reused client assertion"}"""
                    : """{"error":"use_dpop_nonce"}""");
                return true;
            }

            return false;
        }

        private async Task<bool> ValidateClientAssertionAudience(HttpContext context, string assertion)
        {
            if (string.IsNullOrEmpty(assertion))
            {
                return true;
            }

            JsonWebToken clientAssertion = new(assertion);
            if (clientAssertion.TryGetClaim("aud", out Claim? audience) &&
                string.Equals(audience.Value, MetadataIssuer, StringComparison.Ordinal))
            {
                return true;
            }

            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("""{"error":"invalid_client","error_description":"Invalid client assertion audience"}""");
            return false;
        }

        private void RecordProofKey(HttpRequest request)
        {
            if (!request.Headers.TryGetValue("DPoP", out Microsoft.Extensions.Primitives.StringValues proofValues))
            {
                return;
            }

            JsonWebToken proof = new(proofValues.ToString());

            if (!proof.TryGetHeaderValue("jwk", out System.Text.Json.JsonElement jwk))
            {
                return;
            }

            JsonWebKey key = new(jwk.GetRawText());

            lock (_lock)
            {
                _tokenRequestProofKeyThumbprints.Add(Base64UrlEncoder.Encode(key.ComputeJwkThumbprint()));
            }
        }
    }
}
