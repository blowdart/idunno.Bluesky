// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;
using System.Text.Json.Nodes;

using Duende.IdentityModel.OidcClient.DPoP;

using idunno.AtProto.Authentication;
using idunno.AtProto.Authentication.Models;
using idunno.AtProto.Repo;
using idunno.AtProto.Repo.Models;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace idunno.AtProto.Integration.Test;

public class AuthenticationTests
{
    private readonly JsonSerializerOptions _jsonSerializerOptions;

    public AuthenticationTests()
    {
        _jsonSerializerOptions = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        _jsonSerializerOptions.TypeInfoResolverChain.Insert(0, SourceGenerationContext.Default);
        _jsonSerializerOptions.TypeInfoResolverChain.Insert(0, AtProto.SourceGenerationContext.Default);
    }

    [Fact]
    public async Task CreateSessionAcceptsOpaqueTokensFromTheLegacyWireFields()
    {
        const string domainName = "test.invalid";
        const string expectedDid = "did:plc:ec72yg6n2sydzjvtovvdlxrk";
        const string expectedAccessToken = "opaque-access-token";
        const string expectedRefreshToken = "opaque-refresh-token";

        string? sentIdentifier;
        string? sentPassword;
        string? authFactorToken;

        TestServer testServer = TestServerBuilder.CreateServer(domainName, async context =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            if (request.Path == "/.well-known/atproto-did")
            {
                response.StatusCode = 200;
                response.ContentType = "text/plain";
                await response.WriteAsync(expectedDid);
            }
            else if (request.Path == $"/{expectedDid}")
            {
                response.StatusCode = 200;
                DidDocument didDocument = new(
                    id: $"did:web:{domainName}",
                    context: ["https://www.w3.org/ns/did/v1"],
                    alsoKnownAs: null,
                    verificationMethods: null,
                    services:
                    [
                        new(
                            id : "#atproto_pds",
                            type : "atprotopds",
                            serviceEndpoint : new Uri($"https://{domainName}")
                            )
                    ]);
                await response.WriteAsJsonAsync(didDocument, _jsonSerializerOptions);
            }
            else if (request.Path == "/xrpc/com.atproto.server.createSession" && request.Method == HttpMethod.Post.Method)
            {
                string requestBody = await new StreamReader(request.Body).ReadToEndAsync();

                CreateSessionRequest? createSessionRequest = JsonSerializer.Deserialize<CreateSessionRequest>(requestBody, _jsonSerializerOptions);

                if (createSessionRequest is null)
                {
                    response.StatusCode = 400;
                    return;
                }

                if (createSessionRequest.Identifier != expectedDid)
                {
                    response.StatusCode = 400;
                    var errorResponse = new AtErrorDetail()
                    {
                        Error = "InvalidIdentifier",
                        Message = $"Invalid identifier {createSessionRequest.Identifier}."
                    };
                    await response.WriteAsJsonAsync(errorResponse);
                }

                response.StatusCode = 200;

                sentIdentifier = createSessionRequest.Identifier;
                sentPassword = createSessionRequest.Password;
                authFactorToken = createSessionRequest.AuthFactorToken;

                response.ContentType = "application/json";
                await response.WriteAsync($$"""
                    {
                      "accessJwt": "{{expectedAccessToken}}",
                      "refreshJwt": "{{expectedRefreshToken}}",
                      "handle": "{{domainName}}",
                      "did": "{{expectedDid}}"
                    }
                    """, context.RequestAborted);
            }
        });

        using (var agent = new AtProtoAgent(
            new Uri($"https://{domainName}"),
            new TestHttpClientFactory(testServer),
            new AtProtoAgentOptions()
            {
                PlcDirectoryServer = new Uri($"https://{domainName}")
            }))
        {
            AtProtoHttpResult<bool> loginResult = await agent.Login(
                did: expectedDid,
                password: "password",
                authFactorToken: null,
                service: new Uri("http://test.invalid"),
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(loginResult.Succeeded);
            Assert.True(loginResult.Result);
            Assert.True(agent.HasCredentials);
            Assert.Equal(expectedDid, agent.Did?.ToString());
            Assert.Equal(expectedAccessToken, agent.Credentials?.AccessToken);
            Assert.Equal(expectedRefreshToken, agent.Credentials?.RefreshToken);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateSessionOnlySendsAllowTakendownWhenRequested(bool? allowTakendown)
    {
        const string expectedDid = "did:plc:ec72yg6n2sydzjvtovvdlxrk";
        JsonObject? sentBody = null;

        using TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            Assert.Equal("/xrpc/com.atproto.server.createSession", context.Request.Path);
            sentBody = JsonNode.Parse(await new StreamReader(context.Request.Body).ReadToEndAsync())!.AsObject();

            CreateSessionResponse createSessionResponse = new(
                accessJwt: JwtBuilder.CreateJwt(expectedDid, $"did:web:{TestServerBuilder.DefaultDomainName}"),
                refreshJwt: "refreshToken",
                handle: "test.invalid",
                did: expectedDid);
            await context.Response.WriteAsJsonAsync(createSessionResponse, _jsonSerializerOptions);
        });
        using HttpClient httpClient = testServer.CreateClient();

        AtProtoHttpResult<Session> result = allowTakendown is null
            ? await AtProtoServer.CreateSession(
                identifier: expectedDid,
                password: "password",
                authFactorToken: null,
                service: TestServerBuilder.DefaultUri,
                httpClient: httpClient,
                cancellationToken: TestContext.Current.CancellationToken)
            : await AtProtoServer.CreateSession(
                identifier: expectedDid,
                password: "password",
                authFactorToken: null,
                allowTakendown: allowTakendown.Value,
                service: TestServerBuilder.DefaultUri,
                httpClient: httpClient,
                cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.NotNull(sentBody);
        if (allowTakendown == true)
        {
            Assert.True(sentBody["allowTakendown"]!.GetValue<bool>());
        }
        else
        {
            Assert.False(sentBody.ContainsKey("allowTakendown"));
        }
    }

    [Fact]
    public async Task ApiEndpointRotatingDPoPNonceInA200ResponseUpdatesCredentialsAndRaisesEvent()
    {
        int callCount = 0;
        bool cycleDPopNonce = true;

        Uri server = new("https://test.invalid");
        const string endpoint = "/xrpc/com.atproto.repo.createRecord";

        const string repo = "did:plc:identifier";
        const string collection = "test.idunno.lexiconType";

        TestServer testServer = TestServerBuilder.CreateServer(server, async context =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            if (request.Headers.Authorization.Count == 0)
            {
                response.StatusCode = 401;
                return;
            }
            else if (request.Path == endpoint && request.Body is not null)
            {
                JsonNode? requestJson = await JsonSerializer.DeserializeAsync<JsonNode>(request.Body);

                if (requestJson is null)
                {
                    response.StatusCode = 400;
                    return;
                }

                if ((string?)requestJson["repo"] != repo)
                {
                    response.StatusCode = 401;
                    var errorResponse = new AtErrorDetail()
                    {
                        Error = "NotAuthorized"
                    };
                    await response.WriteAsJsonAsync(errorResponse);
                    return;
                }

                if ((string?)requestJson["collection"] != collection)
                {
                    response.StatusCode = 400;
                    var errorResponse = new AtErrorDetail()
                    {
                        Error = "InvalidCollection",
                        Message = $"Invalid collection {(string?)requestJson["repo"]}."
                    };
                    await response.WriteAsJsonAsync(errorResponse);
                    return;
                }

                callCount++;

                if (cycleDPopNonce)
                {
                    // Simulate a DPoP nonce rotation
                    response.Headers.Append("DPoP-Nonce", "newNonce");
                    cycleDPopNonce = false;
                }

                response.StatusCode = 200;
                response.ContentType = "application/json";

                var createRecordResponse = new CreateRecordResponse(
                    new($"at://{(string?)requestJson["repo"]}/{(string?)requestJson["collection"]}/rkey"),
                    new("bafyreihd3v4j"))
                {
                    Commit = null,
                    ValidationStatus = "valid"
                };

                await response.WriteAsJsonAsync(createRecordResponse, _jsonSerializerOptions);
                return;
            }
        });

        using (AtProtoAgent agent = new(server, new TestHttpClientFactory(testServer)))
        {
            bool credentialsUpdatedEventRaised = false;
            string? credentialEventNonce = null;

            var credential = AtProtoCredential.Create(
                server,
                authenticationType: AuthenticationType.OAuth,
                accessToken: JwtBuilder.CreateJwt(new Did("did:plc:identifier")),
                refreshToken: "refreshToken",
                dPoPProofKey: JsonWebKeys.CreateRsaJson(),
                dPoPNonce: "nonce",
                did: new Did("did:plc:identifier"));

            agent.CredentialsUpdated += (sender, args) =>
            {
                credentialsUpdatedEventRaised = true;

                if (args.AccessCredentials is DPoPAccessCredentials dPopAccessCredentials)
                {
                    credentialEventNonce = dPopAccessCredentials.DPoPNonce;
                }
            };

            agent.Credentials = (DPoPAccessCredentials)credential;

            TestRecord recordValue = new() { TestValue = "test" };

            _ = await agent.CreateRecord(
                recordValue,
                collection,
                cancellationToken: TestContext.Current.CancellationToken);

            DPoPAccessCredentials credentials = (DPoPAccessCredentials)agent.Credentials;

            Assert.Equal("newNonce", credentials.DPoPNonce);
            Assert.Equal(1, callCount);

            Assert.True(credentialsUpdatedEventRaised);

            Assert.NotNull(credentialEventNonce);
            Assert.Equal("newNonce", credentialEventNonce);
        }
    }

    [Fact]
    public async Task ApiEndpointRotatingDPoPNonceUpdatesCredentialsWhenNoCredentialsUpdatedCallbackIsSupplied()
    {
        bool cycleDPopNonce = true;

        Uri server = new("https://test.invalid");
        const string endpoint = "/xrpc/com.atproto.repo.createRecord";

        const string repo = "did:plc:identifier";
        const string collection = "test.idunno.lexiconType";

        TestServer testServer = TestServerBuilder.CreateServer(server, async context =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            if (request.Headers.Authorization.Count == 0)
            {
                response.StatusCode = 401;
                return;
            }

            if (request.Path == endpoint)
            {
                if (cycleDPopNonce)
                {
                    // Simulate a DPoP nonce rotation
                    response.Headers.Append("DPoP-Nonce", "newNonce");
                    cycleDPopNonce = false;
                }

                response.StatusCode = 200;
                response.ContentType = "application/json";

                var createRecordResponse = new CreateRecordResponse(
                    new($"at://{repo}/{collection}/rkey"),
                    new("bafyreihd3v4j"))
                {
                    Commit = null,
                    ValidationStatus = "valid"
                };

                await response.WriteAsJsonAsync(createRecordResponse, _jsonSerializerOptions);
            }
        });

        DPoPAccessCredentials credentials = (DPoPAccessCredentials)AtProtoCredential.Create(
            server,
            authenticationType: AuthenticationType.OAuth,
            accessToken: JwtBuilder.CreateJwt(new Did(repo)),
            refreshToken: "refreshToken",
            dPoPProofKey: JsonWebKeys.CreateRsaJson(),
            dPoPNonce: "nonce",
            did: new Did(repo));

        using HttpClient httpClient = testServer.CreateClient();

        // The credentials updated callback is deliberately not supplied. Notification is how a caller persists a nonce
        // change, not what makes the change take effect, so the credential must still be left holding the new nonce.
        AtProtoHttpResult<CreateRecordResult> result = await AtProtoServer.CreateRecord(
            record: new TestRecord() { TestValue = "test" },
            collection: collection,
            creator: new Did(repo),
            rKey: null,
            validate: null,
            swapCommit: null,
            service: server,
            accessCredentials: credentials,
            httpClient: httpClient,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("newNonce", credentials.DPoPNonce);
    }

    [Fact]
    public async Task ApiEndpointRotatingDPoPNonceInA400ResponseUpdatesCredentialsAndRaisesEventAndRetries()
    {
        int callCount = 0;
        bool returnBadRequest = true;

        Uri server = new("https://test.invalid");
        const string endpoint = "/xrpc/com.atproto.repo.createRecord";

        const string repo = "did:plc:identifier";
        const string collection = "test.idunno.lexiconType";

        TestServer testServer = TestServerBuilder.CreateServer(server, async context =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            if (request.Headers.Authorization.Count == 0)
            {
                response.StatusCode = 401;
                return;
            }
            else if (request.Path == endpoint && request.Body is not null)
            {
                JsonNode? requestJson = await JsonSerializer.DeserializeAsync<JsonNode>(request.Body);

                if (requestJson is null)
                {
                    response.StatusCode = 400;
                    return;
                }

                if ((string?)requestJson["repo"] != repo)
                {
                    response.StatusCode = 401;
                    var errorResponse = new AtErrorDetail()
                    {
                        Error = "NotAuthorized"
                    };
                    await response.WriteAsJsonAsync(errorResponse);
                    return;
                }

                if ((string?)requestJson["collection"] != collection)
                {
                    response.StatusCode = 400;
                    var errorResponse = new AtErrorDetail()
                    {
                        Error = "InvalidCollection",
                        Message = $"Invalid collection {(string?)requestJson["repo"]}."
                    };
                    await response.WriteAsJsonAsync(errorResponse);
                    return;
                }

                callCount++;

                if (returnBadRequest)
                {
                    // Simulate a DPoP nonce rotation response
                    response.StatusCode = 401;
                    response.ContentType = "application/json";
                    string responseBody = " {\r\n  \"error\": \"use_dpop_nonce\",\r\n  \"error_description\":\r\n    \"Authorization server requires nonce in DPoP proof\"\r\n }";
                    response.Headers.Append("DPoP-Nonce", "newNonce");
                    await response.WriteAsync(responseBody);
                    return;
                }

                response.StatusCode = 200;
                response.ContentType = "application/json";

                var createRecordResponse = new CreateRecordResponse(
                    new($"at://{(string?)requestJson["repo"]}/{(string?)requestJson["collection"]}/rkey"),
                    new("bafyreihd3v4j"))
                {
                    Commit = null,
                    ValidationStatus = "valid"
                };

                await response.WriteAsJsonAsync(createRecordResponse, _jsonSerializerOptions);
                return;
            }
        });

        using (AtProtoAgent agent = new(server, new TestHttpClientFactory(testServer)))
        {
            bool credentialsUpdatedEventRaised = false;
            string? credentialEventNonce = null;

            agent.CredentialsUpdated += (sender, args) =>
            {
                credentialsUpdatedEventRaised = true;

                if (args.AccessCredentials is DPoPAccessCredentials dPopAccessCredentials)
                {
                    credentialEventNonce = dPopAccessCredentials.DPoPNonce;
                }
            };

            var credential = AtProtoCredential.Create(
                server,
                authenticationType: AuthenticationType.OAuth,
                accessToken: JwtBuilder.CreateJwt(new Did("did:plc:identifier")),
                refreshToken: "refreshToken",
                dPoPProofKey: JsonWebKeys.CreateRsaJson(),
                dPoPNonce: "nonce",
                did: new Did("did:plc:identifier"));

            agent.Credentials = (DPoPAccessCredentials)credential;

            TestRecord recordValue = new() { TestValue = "test" };

            _ = await agent.CreateRecord(
                recordValue,
                collection,
                cancellationToken: TestContext.Current.CancellationToken);

            DPoPAccessCredentials credentials = (DPoPAccessCredentials)agent.Credentials;

            Assert.Equal("newNonce", credentials.DPoPNonce);
            Assert.Equal(2, callCount);

            Assert.True(credentialsUpdatedEventRaised);

            Assert.NotNull(credentialEventNonce);
            Assert.Equal("newNonce", credentialEventNonce);
        }
    }

    [Fact]
    public async Task CreateRecordUsesTheCredentialServiceWhenTheAgentServiceDiffers()
    {
        Uri server = TestServerBuilder.DefaultUri;
        const string endpoint = "/xrpc/com.atproto.repo.createRecord";

        const string repo = "did:plc:identifier";
        const string collection = "test.idunno.lexiconType";

        string? requestHost = null;
        string? authorization = null;
        TestServer testServer = TestServerBuilder.CreateServer(server, async context =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;
            requestHost = request.Host.Host;
            authorization = request.Headers.Authorization.ToString();

            if (request.Headers.Authorization.Count == 0)
            {
                response.StatusCode = 401;
                return;
            }
            else if (request.Path == endpoint && request.Body is not null)
            {
                JsonNode? requestJson = await JsonSerializer.DeserializeAsync<JsonNode>(request.Body);

                if (requestJson is null)
                {
                    response.StatusCode = 400;
                    return;
                }

                if ((string?)requestJson["repo"] != repo)
                {
                    response.StatusCode = 401;
                    var errorResponse = new AtErrorDetail()
                    {
                        Error = "NotAuthorized"
                    };
                    await response.WriteAsJsonAsync(errorResponse);
                    return;
                }

                if ((string?)requestJson["collection"] != collection)
                {
                    response.StatusCode = 400;
                    var errorResponse = new AtErrorDetail()
                    {
                        Error = "InvalidCollection",
                        Message = $"Invalid collection {(string?)requestJson["repo"]}."
                    };
                    await response.WriteAsJsonAsync(errorResponse);
                    return;
                }

                response.StatusCode = 200;
                response.ContentType = "application/json";

                var createRecordResponse = new CreateRecordResponse(
                    new($"at://{(string?)requestJson["repo"]}/{(string?)requestJson["collection"]}/rkey"),
                    new("bafyreihd3v4j"))
                {
                    Commit = null,
                    ValidationStatus = "valid"
                };

                await response.WriteAsJsonAsync(createRecordResponse, _jsonSerializerOptions);
                return;
            }
        });

        using (AtProtoAgent agent = new(server, new TestHttpClientFactory(testServer)))
        {
            AtProtoCredential credential = AtProtoCredential.Create(
                new Uri("https://server.invalid"),
                authenticationType: AuthenticationType.UsernamePassword,
                accessToken: "opaque-access-token",
                refreshToken: "refreshToken",
                did: new Did("did:plc:identifier"));

            agent.Credentials = credential as AccessCredentials;

            agent.Service = TestServerBuilder.DefaultUri;

            TestRecord recordValue = new() { TestValue = "test" };

            AtProtoHttpResult<CreateRecordResult> result = await agent.CreateRecord(recordValue, collection, cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.Succeeded);
            Assert.Equal("server.invalid", requestHost);
            Assert.Equal("Bearer opaque-access-token", authorization);
        }
    }

    [Fact]
    public async Task GetRecordDoesNotUseCredentialsIfTheyDoNotMatchTheService()
    {
        Uri server = TestServerBuilder.DefaultUri;
        const string endpoint = "/xrpc/com.atproto.repo.getRecord";

        const string repo = "did:plc:identifier";
        const string collection = "test.idunno.lexiconType";
        const string rkey = "rkey";

        string jsonReturnValue = """
            {
                "uri" : "at://did:plc:identifier/test.idunno.lexiconType/rkey",
                "cid" : "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4",
                "value" :
                {
                    "testValue" : "test"
                }
            }
            """;

        bool authenticationHeaderWasSent = false;

        TestServer testServer = TestServerBuilder.CreateServer(server, async context =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            if (request.Headers.Authorization.Count != 0)
            {
                authenticationHeaderWasSent = true;
            }

            if (request.Path == endpoint &&
                request.Query["repo"].FirstOrDefault() == repo &&
                request.Query["collection"].FirstOrDefault() == collection &&
                request.Query["rkey"].FirstOrDefault() == rkey)
            {
                response.StatusCode = 200;
                response.ContentType = "application/json";
                await response.WriteAsync(jsonReturnValue);
                return;
            }
        });

        using (AtProtoAgent agent = new(server, new TestHttpClientFactory(testServer)))
        {
            AtProtoCredential credential = AtProtoCredential.Create(
                new Uri("https://server.invalid"),
                authenticationType: AuthenticationType.UsernamePassword,
                accessToken: JwtBuilder.CreateJwt(new Did("did:plc:identifier")),
                refreshToken: "refreshToken",
                did: new Did("did:plc:identifier"));

            agent.Credentials = credential as AccessCredentials;

            agent.Service = TestServerBuilder.DefaultUri;

            AtProtoHttpResult<AtProtoRepositoryRecord<TestRecord>> getRecordResult =
                await agent.GetRecord<TestRecord>(
                    repo: repo,
                    collection: collection,
                    rKey: new RecordKey(rkey),
                    service: TestServerBuilder.DefaultUri,
                    cancellationToken: TestContext.Current.CancellationToken);
            getRecordResult.EnsureSucceeded();

            Assert.False(authenticationHeaderWasSent);
        }
    }

    [Fact]
    public async Task ApiEndpointRotatingDPoPNonceAwaitsCredentialsUpdatedAsync()
    {
        Uri server = new("https://test.invalid");
        TestServer testServer = CreateNonceRotatingServer(server);

        using AtProtoAgent agent = new(server, new TestHttpClientFactory(testServer));

        bool asyncHookCompleted = false;
        string? credentialHookNonce = null;
        TaskCompletionSource callbackEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseCallback = new(TaskCreationOptions.RunContinuationsAsynchronously);

        agent.CredentialsUpdatedAsync = async (args, cancellationToken) =>
        {
            callbackEntered.TrySetResult();
            await releaseCallback.Task.WaitAsync(cancellationToken);

            if (args.AccessCredentials is DPoPAccessCredentials dPoPAccessCredentials)
            {
                credentialHookNonce = dPoPAccessCredentials.DPoPNonce;
            }

            asyncHookCompleted = true;
        };

        agent.Credentials = CreateDPoPCredentials(server);

        Task request = agent.CreateRecord(
            new TestRecord() { TestValue = "test" },
            NonceTestCollection,
            cancellationToken: TestContext.Current.CancellationToken);

        try
        {
            await callbackEntered.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.False(request.IsCompleted);
            Assert.False(asyncHookCompleted);
        }
        finally
        {
            releaseCallback.TrySetResult();
        }

        await request.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.True(asyncHookCompleted);
        Assert.Equal("newNonce", credentialHookNonce);
    }

    [Fact]
    public async Task ApiEndpointRotatingDPoPNonceSurfacesCredentialsUpdatedAsyncExceptions()
    {
        Uri server = new("https://test.invalid");
        TestServer testServer = CreateNonceRotatingServer(server);

        using AtProtoAgent agent = new(server, new TestHttpClientFactory(testServer));

        agent.CredentialsUpdatedAsync = (args, cancellationToken) =>
            throw new InvalidOperationException("Credential persistence failed.");

        agent.Credentials = CreateDPoPCredentials(server);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await agent.CreateRecord(
                new TestRecord() { TestValue = "test" },
                NonceTestCollection,
                cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal("Credential persistence failed.", exception.Message);
    }

    private const string NonceTestCollection = "test.idunno.lexiconType";

    private static DPoPAccessCredentials CreateDPoPCredentials(Uri server)
    {
        return (DPoPAccessCredentials)AtProtoCredential.Create(
            server,
            authenticationType: AuthenticationType.OAuth,
            accessToken: JwtBuilder.CreateJwt(new Did("did:plc:identifier")),
            refreshToken: "refreshToken",
            dPoPProofKey: JsonWebKeys.CreateRsaJson(),
            dPoPNonce: "nonce",
            did: new Did("did:plc:identifier"));
    }

    private TestServer CreateNonceRotatingServer(Uri server)
    {
        bool cycleDPopNonce = true;

        return TestServerBuilder.CreateServer(server, async context =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            if (request.Headers.Authorization.Count == 0)
            {
                response.StatusCode = 401;
                return;
            }

            JsonNode? requestJson = await JsonSerializer.DeserializeAsync<JsonNode>(request.Body);

            if (requestJson is null)
            {
                response.StatusCode = 400;
                return;
            }

            if (cycleDPopNonce)
            {
                response.Headers.Append("DPoP-Nonce", "newNonce");
                cycleDPopNonce = false;
            }

            response.StatusCode = 200;
            response.ContentType = "application/json";

            var createRecordResponse = new CreateRecordResponse(
                new($"at://{(string?)requestJson["repo"]}/{(string?)requestJson["collection"]}/rkey"),
                new("bafyreihd3v4j"))
            {
                Commit = null,
                ValidationStatus = "valid"
            };

            await response.WriteAsJsonAsync(createRecordResponse, _jsonSerializerOptions);
        });
    }
}
