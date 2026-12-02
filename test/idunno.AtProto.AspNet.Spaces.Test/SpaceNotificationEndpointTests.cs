// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

using idunno.AtProto.Space;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace idunno.AtProto.AspNet.Spaces.Test;

public sealed class SpaceNotificationEndpointTests
{
    private const string Space = "at:space/did:plc:ewvi7nxzyoun6zhxsrcy6jgr/app.bsky.bookmark/bookmark";
    private const string Token = "registered-token";

    /// <summary>
    /// Confirms an authenticated registration confirmation echoes its challenge as non-cacheable JSON.
    /// </summary>
    [Fact]
    public async Task ConfirmRegistration_ValidRequest_EchoesChallenge()
    {
        using IHost host = await CreateHostAsync();
        using HttpClient client = CreateClient(host);

        using HttpResponseMessage response = await client.PostAsync(
            SpaceNotificationHandler.ConfirmRegistrationPath,
            Json($$"""{"space":"{{Space}}","token":"{{Token}}","challenge":"abc"}"""),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        using JsonDocument document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("abc", document.RootElement.GetProperty("challenge").GetString());
    }

    /// <summary>
    /// Confirms an authenticated update reaches the registered receiver and returns 204 with no body.
    /// </summary>
    [Fact]
    public async Task NotifySpaceUpdate_ValidRequest_ReturnsNoContent()
    {
        using IHost host = await CreateHostAsync();
        using HttpClient client = CreateClient(host);

        using HttpResponseMessage response = await client.PostAsync(
            SpaceNotificationHandler.NotifySpaceUpdatePath,
            Json($$$"""{"space":"{{{Space}}}","token":"{{{Token}}}","update":{"$type":"com.atproto.space.notifySpaceUpdate#spaceDeleted"}}"""),
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.IsType<SpaceDeletedUpdate>(Assert.Single(host.Services.GetRequiredService<UpdateLog>().Updates));
    }

    /// <summary>
    /// Confirms transport-level validation rejects requests before the handler runs.
    /// </summary>
    [Theory]
    [InlineData("http://localhost", "", "application/json", 0, HttpStatusCode.Forbidden, "HttpsRequired")]
    [InlineData("https://localhost", "?x=1", "application/json", 0, HttpStatusCode.BadRequest, "InvalidRequest")]
    [InlineData("https://localhost", "", "text/plain", 0, HttpStatusCode.UnsupportedMediaType, "InvalidRequest")]
    [InlineData("https://localhost", "", "application/json", SpaceNotificationHandler.MaximumRequestBodySize + 1, HttpStatusCode.RequestEntityTooLarge, "InvalidRequest")]
    public async Task NotifySpaceUpdate_InvalidTransport_ReturnsError(
        string baseAddress,
        string query,
        string mediaType,
        int padding,
        HttpStatusCode expectedStatus,
        string expectedError)
    {
        using IHost host = await CreateHostAsync();
        using HttpClient client = host.GetTestClient();
        client.BaseAddress = new Uri(baseAddress);
        string body = $$$"""{"space":"{{{Space}}}","token":"{{{Token}}}","update":{"$type":"com.atproto.space.notifySpaceUpdate#spaceDeleted"}}""" +
            new string(' ', padding);

        using HttpResponseMessage response = await client.PostAsync(
            SpaceNotificationHandler.NotifySpaceUpdatePath + query,
            new StringContent(body, Encoding.UTF8, mediaType),
            TestContext.Current.CancellationToken);

        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(expectedError, (await response.Content.ReadFromJsonAsync<ErrorResponse>(
            TestContext.Current.CancellationToken))?.Error);
        Assert.Empty(host.Services.GetRequiredService<UpdateLog>().Updates);
    }

    /// <summary>
    /// Confirms the callbacks accept only <c>POST</c>.
    /// </summary>
    [Fact]
    public async Task ConfirmRegistration_Get_ReturnsMethodNotAllowed()
    {
        using IHost host = await CreateHostAsync();
        using HttpClient client = CreateClient(host);

        using HttpResponseMessage response = await client.GetAsync(
            SpaceNotificationHandler.ConfirmRegistrationPath,
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode);
    }

    private static StringContent Json(string json) => new(json, Encoding.UTF8, "application/json");

    private static HttpClient CreateClient(IHost host)
    {
        HttpClient client = host.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        return client;
    }

    private static async Task<IHost> CreateHostAsync() =>
        await new HostBuilder()
            .ConfigureWebHost(webHost => webHost
                .UseTestServer()
                .ConfigureServices(services =>
                {
                    services.AddRouting();
                    services.AddSingleton<UpdateLog>();
                    services.AddSpaceNotificationReceiver<TestReceiver>();
                })
                .Configure(app =>
                {
                    app.UseRouting();
                    app.UseEndpoints(endpoints => endpoints.MapSpaceNotificationEndpoints());
                }))
            .StartAsync(TestContext.Current.CancellationToken);

    private sealed record ErrorResponse(string Error, string Message);

    /// <summary>
    /// Collects updates across request scopes.
    /// </summary>
    private sealed class UpdateLog
    {
        public List<SpaceUpdate> Updates { get; } = [];
    }

    /// <summary>
    /// A scoped receiver that knows only <see cref="Space"/>.
    /// </summary>
    private sealed class TestReceiver(UpdateLog log) : ISpaceNotificationReceiver
    {
        public ValueTask<string?> GetNotificationToken(SpaceAtUri space, CancellationToken cancellationToken) =>
            ValueTask.FromResult(space.ToString() == Space ? Token : null);

        public ValueTask<bool> ReceiveUpdate(SpaceAtUri space, SpaceUpdate update, CancellationToken cancellationToken)
        {
            log.Updates.Add(update);
            return ValueTask.FromResult(true);
        }
    }
}
