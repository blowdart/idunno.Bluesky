// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text;

using idunno.AtProto.Authentication;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace idunno.AtProto.Test;

[ExcludeFromCodeCoverage]
public class OAuthTokenResponseTests
{
    private static readonly Uri s_authority = new("https://authority.test/");
    private static readonly DateTimeOffset s_now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TokenResponseMetadataSuppliesDidScopeAndExpiryWithoutParsingTheAccessToken()
    {
        FakeTimeProvider timeProvider = new(s_now);
        OAuthClient client = CreateOAuthClient(timeProvider: timeProvider);

        (Did did, DateTimeOffset? expiresOn, string scope) = client.ValidateTokenResponse(
            subject: "did:plc:abcdefghijklmnopqrstuvwx",
            grantedScope: "atproto repo:com.example.post?action=create",
            expiresIn: 1800,
            correlationId: Guid.NewGuid());

        Assert.Equal("did:plc:abcdefghijklmnopqrstuvwx", did.ToString());
        Assert.Equal(s_now.AddMinutes(30), expiresOn);
        Assert.Equal("atproto repo:com.example.post?action=create", scope);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-a-did")]
    public void TokenResponseWithoutAValidSubjectIsRejected(string? subject)
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateTokenResponse(
                subject,
                "atproto",
                60,
                Guid.NewGuid()));

        Assert.Equal("Token response does not contain a valid sub.", exception.Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("transition:generic")]
    public void TokenResponseWithoutAnAcceptedScopeIsRejected(string? scope)
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateTokenResponse(
                "did:plc:abcdefghijklmnopqrstuvwx",
                scope,
                60,
                Guid.NewGuid()));

        Assert.Equal("Token response scope does not contain atproto or begin with ref:.", exception.Message);
    }

    [Fact]
    public void TokenResponseMayOmitExpiryMetadata()
    {
        (Did Did, DateTimeOffset? ExpiresOn, string GrantedScope) result = CreateOAuthClient().ValidateTokenResponse(
            "did:plc:abcdefghijklmnopqrstuvwx",
            "ref:opaque-scope",
            null,
            Guid.NewGuid());

        Assert.Null(result.ExpiresOn);
    }

    [Fact]
    public void NegativeTokenResponseLifetimeIsRejected()
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateTokenResponse(
                "did:plc:abcdefghijklmnopqrstuvwx",
                "atproto",
                -1,
                Guid.NewGuid()));

        Assert.Equal("Token response expires_in is negative.", exception.Message);
    }

    [Fact]
    public void TokenResponseLifetimeOutsideSupportedRangeIsRejected()
    {
        OAuthException exception = Assert.Throws<OAuthException>(
            () => CreateOAuthClient().ValidateTokenResponse(
                "did:plc:abcdefghijklmnopqrstuvwx",
                "atproto",
                long.MaxValue,
                Guid.NewGuid()));

        Assert.Equal("Token response expires_in is outside the supported range.", exception.Message);
        Assert.IsType<ArgumentOutOfRangeException>(exception.InnerException);
    }

    [Fact]
    public async Task TokenResponseHandlerCapturesMetadataAndLeavesBodyReadable()
    {
        const string body = """{"access_token":"opaque token","token_type":"DPoP","sub":"did:plc:abcdefghijklmnopqrstuvwx","scope":"atproto","expires_in":3600}""";
        TokenResponseCapture capture = new();
        using TokenResponseCapturingHandler handler = new(
            capture,
            new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            }));
        using HttpMessageInvoker invoker = new(handler);
        using HttpRequestMessage request = new(HttpMethod.Post, s_authority);

        using HttpResponseMessage response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);
        string returnedBody = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(body, returnedBody);
        Assert.Equal("DPoP", capture.TokenType);
        Assert.Equal("did:plc:abcdefghijklmnopqrstuvwx", capture.Subject);
        Assert.Equal("atproto", capture.Scope);
        Assert.Equal(3600L, capture.ExpiresIn);
    }

    [Fact]
    public async Task TokenResponseHandlerDoesNotCaptureMetadataFromUnsuccessfulResponses()
    {
        TokenResponseCapture capture = new();
        using TokenResponseCapturingHandler handler = new(
            capture,
            new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(
                    """{"access_token":"opaque token","sub":"did:plc:abcdefghijklmnopqrstuvwx","scope":"atproto","expires_in":3600}""",
                    Encoding.UTF8,
                    "application/json")
            }));
        using HttpMessageInvoker invoker = new(handler);
        using HttpRequestMessage request = new(HttpMethod.Post, s_authority);

        using HttpResponseMessage response = await invoker.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Null(capture.Subject);
        Assert.Null(capture.Scope);
        Assert.Null(capture.ExpiresIn);
    }

    [Fact]
    public async Task TokenResponseHandlerRejectsAnOversizedResponseWithoutAContentLength()
    {
        TokenResponseCapture capture = new();
        using StreamContent content = new(new MemoryStream(Encoding.UTF8.GetBytes(new string('x', 64))));
        using TokenResponseCapturingHandler handler = new(
            capture,
            new StaticResponseHandler(new HttpResponseMessage(HttpStatusCode.OK) { Content = content }),
            maximumResponseSize: 16);
        using HttpMessageInvoker invoker = new(handler);
        using HttpRequestMessage request = new(HttpMethod.Post, s_authority);

        await Assert.ThrowsAsync<HttpRequestException>(() => invoker.SendAsync(request, TestContext.Current.CancellationToken));

        Assert.Null(capture.Subject);
    }

    private static OAuthClient CreateOAuthClient(
        ILoggerFactory? loggerFactory = null,
        TimeProvider? timeProvider = null)
    {
        OAuthOptions options = new("https://client.test/clientMetadata.json");

        return new OAuthClient(
            httpClientConfigurator: httpClient => httpClient,
            innerHandlerFactory: () => new HttpClientHandler(),
            loggerFactory: loggerFactory,
            options: options,
            timeProvider: timeProvider ?? new FakeTimeProvider(s_now));
    }

    private sealed class StaticResponseHandler(HttpResponseMessage response) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(response);
    }
}
