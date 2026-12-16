// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text;

using idunno.AtProto.Authentication;
using idunno.Security;

namespace idunno.AtProto.Integration.Test;

[ExcludeFromCodeCoverage]
public class OAuthTransportSsrfTests
{
    private const string ClientId = "https://client.test/clientMetadata.json";
    private const string Authority = "https://192.0.2.1";
    private const string TokenEndpoint = "https://192.0.2.1/token";

    [Theory]
    [InlineData("https://auth.example/tenant")]
    [InlineData("https://auth.example/tenant/")]
    public void IssuerValidationRejectsPathComponents(string issuer)
    {
        Assert.Throws<OAuthException>(() => OAuthIdentityValidator.ValidateIssuer(new Uri(issuer), allowInsecureProtocols: false));
    }

    [Fact]
    public async Task RefreshRejectsTokenEndpointInReservedAddressRange()
    {
        OAuthOptions options = new(ClientId);
        using AtProtoAgent agent = new(new AtProtoAgentOptions { OAuthOptions = options });
        List<DiscoveryAndTransportHandler> handlers = [];
        OAuthClient client = new(
            httpClientConfigurator: httpClient =>
            {
                httpClient.Timeout = TimeSpan.FromSeconds(5);

                return httpClient;
            },
            innerHandlerFactory: () =>
            {
                DiscoveryAndTransportHandler handler = new(agent.OAuthProxyHttpMessageHandlerBuilder(), Authority, TokenEndpoint);
                handlers.Add(handler);

                return handler;
            },
            options: options);
        TokenResponseCapture capture = new();
        DPoPRefreshCredential refreshCredential = new(
            service: new Uri("https://pds.test"),
            refreshToken: "refresh-token",
            dPoPProofKey: JwtBuilder.CreateProofKey(),
            dPoPNonce: string.Empty);

        DPoPAccessCredentials? result = await client.RefreshCredentialsCore(
            refreshCredential: refreshCredential,
            authority: new Uri(Authority),
            tokenResponse: capture,
            clientId: ClientId,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Null(result);
        Assert.True(capture.RequestStarted);
        Assert.Null(capture.StatusCode);
        Assert.Contains(handlers, handler => handler.DiscoveryRequests > 0);

        DiscoveryAndTransportHandler tokenHandler = Assert.Single(
            handlers,
            handler => handler.TokenEndpointException is not null);
        HttpRequestException transportException = Assert.IsType<HttpRequestException>(tokenHandler.TokenEndpointException);
        Assert.IsType<SsrfException>(transportException.InnerException);
    }

    [Fact]
    public async Task SubjectDiscoveryRejectsPdsInReservedAddressRange()
    {
        using AtProtoAgent agent = new(new AtProtoAgentOptions());
        OAuthIdentityValidator validator = new(
            configureClient: client => client,
            createHandler: () => new DidDocumentHandler(agent.OAuthProxyHttpMessageHandlerBuilder()),
            plcDirectory: new Uri("https://plc.example"),
            loggerFactory: Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory.Instance,
            maximumResponseSize: 4096,
            maximumWellKnownResponseSize: 4096,
            allowInsecureProtocols: false);

        OAuthException exception = await Assert.ThrowsAsync<OAuthException>(() =>
            validator.ResolveSubject(new Did("did:plc:loginaccount"), null, TestContext.Current.CancellationToken));

        HttpRequestException transportException = Assert.IsType<HttpRequestException>(exception.InnerException);
        Assert.IsType<SsrfException>(transportException.InnerException);
    }

    [Fact]
    public void SubjectDiscoveryTransportDisablesAutomaticRedirects()
    {
        using AtProtoAgent agent = new(new AtProtoAgentOptions());
        using HttpMessageHandler handler = agent.OAuthProxyHttpMessageHandlerBuilder();

        SocketsHttpHandler sockets = Assert.IsType<SocketsHttpHandler>(handler);
        Assert.False(sockets.AllowAutoRedirect);
        Assert.NotNull(sockets.ConnectCallback);
    }

    /// <summary>
    /// Supplies a DID document but sends its advertised PDS request through the protected transport.
    /// </summary>
    private sealed class DidDocumentHandler(HttpMessageHandler innerHandler) : DelegatingHandler(innerHandler)
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host == "plc.example")
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """{"id":"did:plc:loginaccount","service":[{"id":"#atproto_pds","type":"AtprotoPersonalDataServer","serviceEndpoint":"https://192.0.2.1"}]}""",
                        Encoding.UTF8,
                        "application/json")
                });
            }

            return base.SendAsync(request, cancellationToken);
        }
    }

    /// <summary>
    /// Supplies discovery metadata in-process and forwards token requests through the configured transport.
    /// </summary>
    private sealed class DiscoveryAndTransportHandler(
        HttpMessageHandler innerHandler,
        string authority,
        string tokenEndpoint) : DelegatingHandler(innerHandler)
    {
        private readonly Uri _authority = new(authority);
        private readonly Uri _tokenEndpoint = new(tokenEndpoint);

        internal int DiscoveryRequests { get; private set; }

        internal HttpRequestException? TokenEndpointException { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath.EndsWith("/jwks", StringComparison.Ordinal) == true)
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"keys":[]}""", Encoding.UTF8, "application/json")
                };
            }

            if (request.Method == HttpMethod.Get && request.RequestUri?.AbsolutePath == "/.well-known/oauth-authorization-server")
            {
                DiscoveryRequests++;

                string metadata = $$"""
                    {
                      "issuer": "{{_authority}}",
                      "authorization_endpoint": "{{_authority}}/authorize",
                      "token_endpoint": "{{_tokenEndpoint}}",
                      "jwks_uri": "{{_authority}}/jwks",
                      "response_types_supported": [ "code" ],
                      "grant_types_supported": [ "authorization_code", "refresh_token" ],
                      "dpop_signing_alg_values_supported": [ "ES256" ]
                    }
                    """;

                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(metadata, Encoding.UTF8, "application/json")
                };
            }

            if (request.Method == HttpMethod.Post && request.RequestUri == _tokenEndpoint)
            {
                try
                {
                    return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
                }
                catch (HttpRequestException exception)
                {
                    TokenEndpointException = exception;
                    throw;
                }
            }

            return await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
    }
}
