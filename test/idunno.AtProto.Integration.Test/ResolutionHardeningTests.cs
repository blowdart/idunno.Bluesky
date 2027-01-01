// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Text;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;

namespace idunno.AtProto.Integration.Test;

[ExcludeFromCodeCoverage]
public class ResolutionHardeningTests
{
    private const string DidDocumentWithoutAPersonalDataServer = """
        {
            "@context": [
                "https://www.w3.org/ns/did/v1"
            ],
            "id": "did:plc:identifier",
            "service": [
                {
                    "id": "#atproto_labeler",
                    "type": "AtprotoLabeler",
                    "serviceEndpoint": "https://labeler.example.org"
                }
            ]
        }
        """;

    [Fact]
    public async Task ResolvePdsReturnsNullWhenTheDidDocumentHasNoPersonalDataServer()
    {
        Uri server = new("https://test.invalid");
        const string did = "did:plc:identifier";

        TestServer testServer = TestServerBuilder.CreateServer(server, async context =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            if (request.Host.Host == "plc.directory" && request.Path.Value == $"/{did}")
            {
                response.StatusCode = 200;
                response.ContentType = "application/json";
                await response.WriteAsync(DidDocumentWithoutAPersonalDataServer);
                return;
            }

            response.StatusCode = 404;
        });

        using (AtProtoAgent agent = new(server, new TestHttpClientFactory(testServer)))
        {
            Uri? pds = await agent.ResolvePds(new Did(did), TestContext.Current.CancellationToken);

            Assert.Null(pds);
        }
    }

    [Theory]
    [InlineData("#atproto_pds")]
    [InlineData("did:plc:identifier#atproto_pds")]
    public async Task ResolvePdsAcceptsRelativeOrAbsoluteServiceIdentifiers(string serviceId)
    {
        Uri server = new("https://test.invalid");
        const string did = "did:plc:identifier";
        string didDocument = $$"""
            {
                "id": "{{did}}",
                "service": [
                    {
                        "id": "{{serviceId}}",
                        "type": "AtprotoPersonalDataServer",
                        "serviceEndpoint": "https://pds.example.org"
                    },
                    null
                ]
            }
            """;

        TestServer testServer = TestServerBuilder.CreateServer(server, async context =>
        {
            if (context.Request.Host.Host == "plc.directory" && context.Request.Path.Value == $"/{did}")
            {
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(didDocument);
                return;
            }

            context.Response.StatusCode = 404;
        });

        using (AtProtoAgent agent = new(server, new TestHttpClientFactory(testServer)))
        {
            Uri? pds = await agent.ResolvePds(new Did(did), TestContext.Current.CancellationToken);

            Assert.Equal(new Uri("https://pds.example.org"), pds);
        }
    }

    [Theory]
    [InlineData("https://pds.example.org")]
    [InlineData("https://other.example.org")]
    public async Task ResolvePdsRejectsAPdsServiceIdentifiedTwice(string secondEndpoint)
    {
        Uri server = new("https://test.invalid");
        const string did = "did:plc:identifier";
        string didDocument = $$"""
            {
                "id": "{{did}}",
                "service": [
                    {
                        "id": "#atproto_pds",
                        "type": "AtprotoPersonalDataServer",
                        "serviceEndpoint": "https://pds.example.org"
                    },
                    {
                        "id": "{{did}}#atproto_pds",
                        "type": "AtprotoPersonalDataServer",
                        "serviceEndpoint": "{{secondEndpoint}}"
                    }
                ]
            }
            """;

        TestServer testServer = TestServerBuilder.CreateServer(server, async context =>
        {
            if (context.Request.Host.Host == "plc.directory" && context.Request.Path.Value == $"/{did}")
            {
                context.Response.StatusCode = 200;
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(didDocument);
                return;
            }

            context.Response.StatusCode = 404;
        });

        using (AtProtoAgent agent = new(server, new TestHttpClientFactory(testServer)))
        {
            Uri? pds = await agent.ResolvePds(new Did(did), TestContext.Current.CancellationToken);

            Assert.Null(pds);
        }
    }

    [Theory]
    [InlineData("did:plc:identifier")]
    [InlineData("did:plc:identifier\n")]
    [InlineData("did:plc:identifier\r\n")]
    [InlineData("  did:plc:identifier  ")]
    public async Task ResolveHandleTrimsTheWellKnownResponse(string wellKnownResponse)
    {
        Handle handle = new(TestServerBuilder.DefaultDomainName);

        using TestDns dns = TestDns.WithNoTextRecords();

        TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/plain";
            await context.Response.WriteAsync(wellKnownResponse);
        });

        using (HttpClient httpClient = testServer.CreateClient())
        {
            Did? did = await AtProtoServer.ResolveHandle(handle, httpClient, cancellationToken: TestContext.Current.CancellationToken);

            Assert.NotNull(did);
            Assert.Equal("did:plc:identifier", did.Value);
        }
    }

    [Fact]
    public async Task ResolveHandleDoesNotFollowAnInsecureRedirect()
    {
        using TestDns dns = TestDns.WithNoTextRecords();
        int requests = 0;
        using TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, context =>
        {
            requests++;
            context.Response.Redirect("http://redirect.example/identity");
            return Task.CompletedTask;
        });
        using HttpClient client = testServer.CreateClient();

        Did? did = await AtProtoServer.ResolveHandle(
            new Handle(TestServerBuilder.DefaultDomainName), client, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(did);
        Assert.Equal(1, requests);
    }

    [Theory]
    [InlineData(null, 1, 2, true)]
    [InlineData(null, 2, 2, false)]
    [InlineData(0, 1, 1, false)]
    [InlineData(2, 2, 3, true)]
    public async Task ResolveHandleHonoursTheConfiguredRedirectLimit(int? limit, int redirects, int expectedRequests, bool succeeds)
    {
        using TestDns dns = TestDns.WithNoTextRecords();
        List<(string Host, string? Path)> requests = [];
        using TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            requests.Add((context.Request.Host.Host, context.Request.Path.Value));
            if (requests.Count <= redirects)
            {
                string destination = requests.Count == 1 ? "https://redirect.example/identity" : "/final";
                context.Response.Redirect(destination, permanent: true);
                return;
            }

            await context.Response.WriteAsync("did:plc:identifier");
        });
        AtProtoAgentOptions options = new();
        if (limit is int maximum)
        {
            options.MaximumHandleResolutionRedirects = maximum;
        }

        using AtProtoAgent agent = new(TestServerBuilder.DefaultUri, new TestHttpClientFactory(testServer), options);

        Did? did = await agent.ResolveHandle(new Handle(TestServerBuilder.DefaultDomainName), TestContext.Current.CancellationToken);

        Assert.Equal(expectedRequests, requests.Count);
        Assert.Equal((TestServerBuilder.DefaultDomainName, "/.well-known/atproto-did"), requests[0]);
        if (expectedRequests > 1)
        {
            Assert.Equal(("redirect.example", "/identity"), requests[1]);
        }

        if (expectedRequests > 2)
        {
            Assert.Equal(("redirect.example", "/final"), requests[2]);
        }

        Assert.Equal(succeeds ? "did:plc:identifier" : null, did?.Value);
    }

    [Theory]
    [InlineData(false, 1, "https://redirect.example/identity", true, 510)]
    [InlineData(true, 1, "https://redirect.example/identity", false, 513)]
    [InlineData(true, 1, "/identity", true, 510)]
    [InlineData(true, 1, "https://{host}/identity", true, 510)]
    [InlineData(true, 1, "https://{HOST}/identity", true, 510)]
    [InlineData(true, 1, "https://{host}:443/identity", true, 510)]
    [InlineData(true, 1, "https://{host}:8443/identity", false, 513)]
    [InlineData(false, 1, "http://redirect.example/identity", false, 512)]
    [InlineData(false, 0, "http://redirect.example/identity", false, 512)]
    [InlineData(true, 1, "http://{host}/identity", false, 512)]
    [InlineData(false, 0, "https://redirect.example/identity", false, 511)]
    [InlineData(false, 1, "https://user:secret@redirect.example/identity", false, 514)]
    public async Task ResolveHandleAppliesTheRedirectPolicyAndLogsTheOutcome(
        bool sameOriginOnly,
        int limit,
        string location,
        bool succeeds,
        int expectedEventId)
    {
        using TestDns dns = TestDns.WithNoTextRecords();
        string destination = location
            .Replace("{host}", TestServerBuilder.DefaultDomainName, StringComparison.Ordinal)
            .Replace("{HOST}", TestServerBuilder.DefaultDomainName.ToUpperInvariant(), StringComparison.Ordinal);
        int requests = 0;
        using TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            if (++requests == 1)
            {
                context.Response.Redirect(destination);
                return;
            }

            await context.Response.WriteAsync("did:plc:identifier");
        });
        using FakeLoggerProvider provider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Debug).AddProvider(provider));
        AtProtoAgentOptions options = new(loggerFactory)
        {
            MaximumHandleResolutionRedirects = limit,
            RestrictHandleResolutionRedirectsToSameOrigin = sameOriginOnly
        };
        using AtProtoAgent agent = new(TestServerBuilder.DefaultUri, new TestHttpClientFactory(testServer), options);

        Did? did = await agent.ResolveHandle(new Handle(TestServerBuilder.DefaultDomainName), TestContext.Current.CancellationToken);

        Assert.Equal(succeeds ? "did:plc:identifier" : null, did?.Value);
        Assert.Equal(succeeds ? 2 : 1, requests);
        Assert.Single(provider.Collector.GetSnapshot(), record => record.Id.Id == expectedEventId);
        Assert.DoesNotContain(provider.Collector.GetSnapshot(), record => record.Message.Contains("secret", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ResolveHandleRejectsARedirectWhenTheClientSendsCookiesByDefault()
    {
        using TestDns dns = TestDns.WithNoTextRecords();
        int requests = 0;
        using TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, context =>
        {
            requests++;
            context.Response.Redirect("https://redirect.example/identity");
            return Task.CompletedTask;
        });
        using HttpClient client = testServer.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", "session=value");
        using FakeLoggerProvider provider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.SetMinimumLevel(LogLevel.Debug).AddProvider(provider));

        Did? did = await AtProtoServer.ResolveHandle(
            handle: new Handle(TestServerBuilder.DefaultDomainName),
            httpClient: client,
            loggerFactory: loggerFactory,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(did);
        Assert.Equal(1, requests);
        Assert.Single(provider.Collector.GetSnapshot(), record => record.Id.Id == 515);
    }

    [Theory]
    [InlineData("https://192.0.2.1/atproto-did")]
    [InlineData("https://127.0.0.1/atproto-did")]
    [InlineData("https://10.0.0.1/atproto-did")]
    public async Task ResolveHandleBlocksARedirectToANonPublicAddressThroughTheProtectedTransport(string target)
    {
        using TestDns dns = TestDns.WithNoTextRecords();
        using RedirectThroughTransportHandler handler = new(
            Agent.CreateHttpMessageHandler(httpClientOptions: null, loggerFactory: null),
            new Uri(target));
        using HttpClient client = new(handler) { Timeout = TimeSpan.FromSeconds(30) };

        Did? did = await AtProtoServer.ResolveHandle(
            handle: new Handle(TestServerBuilder.DefaultDomainName),
            httpClient: client,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(did);
        Assert.Equal(1, handler.WellKnownRequests);
        HttpRequestException transportException = Assert.IsType<HttpRequestException>(handler.TargetException);
        Assert.IsType<idunno.Security.SsrfException>(transportException.InnerException);
    }

    /// <summary>
    /// Answers the handle's well-known request in-process with a redirect, and sends every other request, including the
    /// redirect target, through the protected transport so its connection-time SSRF checks run.
    /// </summary>
    private sealed class RedirectThroughTransportHandler(HttpMessageHandler innerHandler, Uri target) : DelegatingHandler(innerHandler)
    {
        internal int WellKnownRequests { get; private set; }

        internal Exception? TargetException { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host == TestServerBuilder.DefaultDomainName)
            {
                WellKnownRequests++;
                HttpResponseMessage redirect = new(System.Net.HttpStatusCode.Found);
                redirect.Headers.Location = target;

                return redirect;
            }

            try
            {
                return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (HttpRequestException exception)
            {
                TargetException = exception;
                throw;
            }
        }
    }

    [Fact]
    public async Task ResolveHandleDoesNotReadAnOverLongWellKnownResponse()
    {
        Handle handle = new(TestServerBuilder.DefaultDomainName);

        using TestDns dns = TestDns.WithNoTextRecords();

        // A response longer than the default maximum must be rejected rather than read into memory.
        string overLongResponse = "did:plc:" + new string('a', AtProtoServer.DefaultMaximumWellKnownResponseSize);

        TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/plain";
            await context.Response.WriteAsync(overLongResponse);
        });

        using (HttpClient httpClient = testServer.CreateClient())
        {
            Did? did = await AtProtoServer.ResolveHandle(handle, httpClient, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Null(did);
        }
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    public async Task ResolveDidDocumentForAHandleHonoursTheConfiguredWellKnownResponseSize(int maximumWellKnownResponseSize)
    {
        Handle handle = new(TestServerBuilder.DefaultDomainName);

        using TestDns dns = TestDns.WithNoTextRecords();

        // Comfortably under the default well known maximum, but over the one the caller asks for.
        string response = "did:plc:" + new string('a', maximumWellKnownResponseSize * 2);

        using TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/plain";
            await context.Response.WriteAsync(response);
        });

        using HttpClient httpClient = testServer.CreateClient();

        await Assert.ThrowsAsync<ArgumentException>(async () => await IdentityResolution.ResolveDidDocumentAsync(
            handle,
            httpClient: httpClient,
            maximumWellKnownResponseSize: maximumWellKnownResponseSize,
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ResolveHandleDoesNotBufferAnOverLongWellKnownResponseIntoMemory()
    {
        Handle handle = new(TestServerBuilder.DefaultDomainName);

        using TestDns dns = TestDns.WithNoTextRecords();

        const int chunkSize = 64 * 1024;
        const int maximumChunks = 1024;
        int bytesWritten = 0;

        byte[] chunk = new byte[chunkSize];
        Array.Fill(chunk, (byte)'a');

        TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/plain";

            // Deliberately omit Content-Length so the size cannot be rejected up front, then stream far more
            // than the maximum. A client which reads the body to completion before inspecting it will drain all of this.
            for (int i = 0; i < maximumChunks && !context.RequestAborted.IsCancellationRequested; i++)
            {
                await context.Response.Body.WriteAsync(chunk, context.RequestAborted);
                Interlocked.Add(ref bytesWritten, chunkSize);
            }
        });

        using (HttpClient httpClient = testServer.CreateClient())
        {
            Did? did = await AtProtoServer.ResolveHandle(handle, httpClient, cancellationToken: TestContext.Current.CancellationToken);

            Assert.Null(did);
        }

        // Only the bounded read should have been satisfied, so the server must have been stopped long before
        // it wrote everything it was prepared to write.
        Assert.True(
            Volatile.Read(ref bytesWritten) < chunkSize * maximumChunks,
            $"The whole response body was read into memory: the server wrote {Volatile.Read(ref bytesWritten)} bytes.");
    }

    [Fact]
    public async Task ResolveHandleDoesNotDisposeACallerSuppliedHttpClient()
    {
        Handle handle = new(TestServerBuilder.DefaultDomainName);

        using TestDns dns = TestDns.WithNoTextRecords();

        TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/plain";
            await context.Response.WriteAsync("did:plc:identifier");
        });

        using (HttpClient httpClient = testServer.CreateClient())
        {
            Did? did = await IdentityResolution.ResolveHandleAsync(
                handle,
                httpClient: httpClient,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.NotNull(did);

            // The caller owns the client it supplied, so it must still be usable afterwards.
            using (HttpResponseMessage response = await httpClient.GetAsync(
                new Uri(TestServerBuilder.DefaultUri, "/.well-known/atproto-did"),
                TestContext.Current.CancellationToken))
            {
                Assert.True(response.IsSuccessStatusCode);
            }
        }
    }

    [Fact]
    public async Task ResolveAuthorizationServerPreservesThePortOfThePds()
    {
        Uri pds = new("https://test.internal:8443");
        Uri? requestedUri = null;

        TestServer testServer = TestServerBuilder.CreateServer("*", async context =>
        {
            HttpRequest request = context.Request;

            requestedUri = new Uri($"{request.Scheme}://{request.Host}{request.Path}");

            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("""{ "authorization_servers": [ "https://auth.example.org" ] }""");
        });

        using (AtProtoAgent agent = new(pds, new TestHttpClientFactory(testServer)))
        {
            Uri? authorizationServer = await agent.ResolveAuthorizationServer(pds, TestContext.Current.CancellationToken);

            Assert.Equal(new Uri("https://auth.example.org"), authorizationServer);
            Assert.NotNull(requestedUri);
            Assert.Equal(8443, requestedUri.Port);
        }
    }

    [Theory]
    [InlineData("""{ "authorization_servers": [ "http://auth.example.org" ] }""")]
    [InlineData("""{ "authorization_servers": [ "not a uri" ] }""")]
    [InlineData("""{ "authorization_servers": [ "" ] }""")]
    [InlineData("""{ "authorization_servers": [ 42 ] }""")]
    [InlineData("""{ "authorization_servers": [ ] }""")]
    [InlineData("""{ "authorization_servers": "https://auth.example.org" }""")]
    [InlineData("""{ }""")]
    public async Task ResolveAuthorizationServerReturnsNullForUnusableMetadata(string metadata)
    {
        Uri pds = TestServerBuilder.DefaultUri;

        TestServer testServer = TestServerBuilder.CreateServer(pds, async context =>
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(metadata);
        });

        using (AtProtoAgent agent = new(pds, new TestHttpClientFactory(testServer)))
        {
            Uri? authorizationServer = await agent.ResolveAuthorizationServer(pds, TestContext.Current.CancellationToken);

            Assert.Null(authorizationServer);
        }
    }

    [Fact]
    public async Task ResolveAuthorizationServerSkipsUnusableEntriesAndReturnsTheFirstSecureOne()
    {
        Uri pds = TestServerBuilder.DefaultUri;

        TestServer testServer = TestServerBuilder.CreateServer(pds, async context =>
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                """{ "authorization_servers": [ "", "http://insecure.example.org", "https://auth.example.org" ] }""");
        });

        using (AtProtoAgent agent = new(pds, new TestHttpClientFactory(testServer)))
        {
            Uri? authorizationServer = await agent.ResolveAuthorizationServer(pds, TestContext.Current.CancellationToken);

            Assert.Equal(new Uri("https://auth.example.org"), authorizationServer);
        }
    }

    [Fact]
    public void TheDefaultResolutionHttpClientIsProtectedAgainstServerSideRequestForgery()
    {
        using (HttpClientLease lease = new(httpClient: null, timeout: null))
        {
            Assert.NotNull(lease.Client);
        }

        object? handler = typeof(HttpClientLease)
            .GetField("s_httpMessageHandler", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            ?.GetValue(null);

        Assert.NotNull(handler);

        // A plain HttpClientHandler would let the static resolvers, which fetch from hosts chosen by whoever owns the
        // handle being resolved, reach loopback and private addresses. The SSRF protected handler vets the addresses a
        // request is about to connect to through a connect callback.
        Assert.IsNotType<HttpClientHandler>(handler);
        SocketsHttpHandler socketsHttpHandler = Assert.IsType<SocketsHttpHandler>(handler);
        Assert.NotNull(socketsHttpHandler.ConnectCallback);
        Assert.False(socketsHttpHandler.AllowAutoRedirect);
    }

    [Fact]
    public void ALeaseDisposesOnlyTheHttpClientItCreated()
    {
        HttpClient callerSuppliedClient = new();

        using (HttpClientLease lease = new(callerSuppliedClient, timeout: null))
        {
            Assert.Same(callerSuppliedClient, lease.Client);
        }

        // Disposal of a caller supplied client is the caller's business, so the client must still be usable.
        callerSuppliedClient.Timeout = TimeSpan.FromSeconds(30);
        callerSuppliedClient.Dispose();

        HttpClient createdClient;

        using (HttpClientLease lease = new(httpClient: null, timeout: null))
        {
            createdClient = lease.Client;
        }

        Assert.Throws<ObjectDisposedException>(() => createdClient.Timeout = TimeSpan.FromSeconds(30));
    }

    [Fact]
    public void ALeaseAppliesTheRequestedTimeoutToAClientItCreates()
    {
        TimeSpan timeout = TimeSpan.FromSeconds(17);

        using (HttpClientLease lease = new(httpClient: null, timeout: timeout))
        {
            Assert.Equal(timeout, lease.Client.Timeout);
        }
    }

    [Fact]
    public async Task ReadContentAsStringReturnsNullWhenTheContentLengthHeaderExceedsTheMaximum()
    {
        using (HttpContent content = new ByteArrayContent(Encoding.UTF8.GetBytes(new string('a', 64))))
        {
            Assert.Null(await InvokeReadContentAsString(content, 32));
        }
    }

    [Theory]
    [InlineData(31, false)]
    [InlineData(32, false)]
    [InlineData(33, true)]
    public async Task ReadContentAsStringStopsAtTheMaximumLengthWhenTheContentLengthIsNotKnown(int contentLength, bool expectedToBeRejected)
    {
        // A chunked response carries no content length, so the read itself has to be bounded.
        using (Stream contentStream = new MemoryStream(Encoding.UTF8.GetBytes(new string('a', contentLength))))
        using (HttpContent content = new StreamContent(contentStream))
        {
            string? result = await InvokeReadContentAsString(content, 32);

            if (expectedToBeRejected)
            {
                Assert.Null(result);
            }
            else
            {
                Assert.NotNull(result);
                Assert.Equal(contentLength, result.Length);
            }
        }
    }

    [Fact]
    public void TheWellKnownResponseIsCappedByDefaultAtFourKilobytes()
    {
        // The host a handle resolves through is chosen by whoever owns the handle, so the amount read from it is bounded
        // by a default rather than by whatever the host chooses to send.
        Assert.Equal(4096, AtProtoServer.DefaultMaximumWellKnownResponseSize);
        Assert.Equal(AtProtoServer.DefaultMaximumWellKnownResponseSize, new AtProtoAgentOptions().MaximumWellKnownResponseSize);
    }

    [Fact]
    public async Task ResolveHandleHonoursAConfiguredMaximumWellKnownResponseSize()
    {
        Handle handle = new(TestServerBuilder.DefaultDomainName);
        const string wellKnownResponse = "did:plc:identifier";

        using TestDns dns = TestDns.WithNoTextRecords();

        TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "text/plain";
            await context.Response.WriteAsync(wellKnownResponse);
        });

        using (HttpClient httpClient = testServer.CreateClient())
        {
            Did? resolvedWithinTheLimit = await AtProtoServer.ResolveHandle(
                handle,
                httpClient,
                maximumWellKnownResponseSize: wellKnownResponse.Length,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.NotNull(resolvedWithinTheLimit);

            Did? resolvedBeyondTheLimit = await AtProtoServer.ResolveHandle(
                handle,
                httpClient,
                maximumWellKnownResponseSize: wellKnownResponse.Length - 1,
                cancellationToken: TestContext.Current.CancellationToken);

            Assert.Null(resolvedBeyondTheLimit);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public async Task AnInvalidMaximumWellKnownResponseSizeThrows(int maximumWellKnownResponseSize)
    {
        Handle handle = new(TestServerBuilder.DefaultDomainName);

        TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, context =>
        {
            context.Response.StatusCode = 404;
            return Task.CompletedTask;
        });

        using (HttpClient httpClient = testServer.CreateClient())
        {
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                () => AtProtoServer.ResolveHandle(
                    handle,
                    httpClient,
                    maximumWellKnownResponseSize: maximumWellKnownResponseSize,
                    cancellationToken: TestContext.Current.CancellationToken));
        }

        Assert.Throws<ArgumentOutOfRangeException>(
            () => new AtProtoAgentOptions { MaximumWellKnownResponseSize = maximumWellKnownResponseSize });
    }

    private static async Task<string?> InvokeReadContentAsString(HttpContent content, int maximumLength)
    {
        System.Reflection.MethodInfo method = typeof(AtProtoServer).Assembly
            .GetType("idunno.AtProto.HttpContentReader", throwOnError: true)!
            .GetMethod(
                "ReadAsString",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public)!;

        return await (Task<string?>)method.Invoke(null, [content, maximumLength, TestContext.Current.CancellationToken])!;
    }
}
