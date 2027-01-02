// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.AtProto.Jetstream.Spaces;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace idunno.AtProto.Integration.Test;

[ExcludeFromCodeCoverage]
public class JetstreamSpacesStatusTests
{
    private const string SpaceUri = "at:space/did:plc:owner/app.bsky.bookmark/self";

    [Fact]
    public async Task TheStatusIsReadFromTheSpacesEndpointWithoutCredentials()
    {
        string domainName = TestServerBuilder.CreateRandomHostName();

        using TestServer testServer = TestServerBuilder.CreateServer(domainName, async context =>
        {
            Assert.Equal("/xrpc/network.bsky.jetstream.spaces.getStatus", context.Request.Path);
            Assert.Equal("?limit=2&cursor=a%2Fb", context.Request.QueryString.Value);
            Assert.False(context.Request.Headers.ContainsKey("Authorization"));
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync($$"""
                {
                  "archiveId":"archive-1",
                  "phase":"live",
                  "error":"source failures",
                  "knownSpaces":3,
                  "completedSpaces":1,
                  "cursor":"next",
                  "sources":[
                    {"space":"{{SpaceUri}}","complete":true,"authorization":"authorized","credentialExpiresAt":"2026-12-31T12:00:00Z"},
                    {"space":"at:space/did:plc:owner/app.bsky.bookmark/other","complete":false,"error":"refused","authorization":"somethingNew"}
                  ],
                  "account":{"connected":true,"receivedCursor":"42","appliedCursor":"41","error":"lagging","replayGapAt":"2026-12-30T00:00:00Z"}
                }
                """, TestContext.Current.CancellationToken);
        });

        AtProtoHttpResult<JetstreamSpacesStatus> result = await AtProtoServer.GetJetstreamSpacesStatus(
            new Uri($"wss://{domainName}"),
            testServer.CreateClient(),
            limit: 2,
            cursor: "a/b",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        JetstreamSpacesStatus status = result.Result;
        Assert.Equal("archive-1", status.ArchiveId);
        Assert.Equal("live", status.Phase);
        Assert.Equal("source failures", status.Error);
        Assert.Equal(3, status.KnownSpaces);
        Assert.Equal(1, status.CompletedSpaces);
        Assert.Equal("next", status.Cursor);
        Assert.Equal(2, status.Sources.Count);

        JetstreamSpacesSourceStatus authorized = status.Sources[0];
        Assert.Equal(new SpaceAtUri(SpaceUri), authorized.Space);
        Assert.True(authorized.Complete);
        Assert.Null(authorized.Error);
        Assert.Equal(JetstreamSpacesAuthorizationState.Authorized, authorized.Authorization);
        Assert.Equal(new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero), authorized.CredentialExpiresAt);

        JetstreamSpacesSourceStatus refused = status.Sources[1];
        Assert.False(refused.Complete);
        Assert.Equal("refused", refused.Error);
        Assert.Equal(JetstreamSpacesAuthorizationState.Unknown, refused.Authorization);
        Assert.Equal("somethingNew", refused.AuthorizationValue);
        Assert.Null(refused.CredentialExpiresAt);

        Assert.True(status.Account.Connected);
        Assert.Equal("42", status.Account.ReceivedCursor);
        Assert.Equal("41", status.Account.AppliedCursor);
        Assert.Equal("lagging", status.Account.Error);
        Assert.Equal(new DateTimeOffset(2026, 12, 30, 0, 0, 0, TimeSpan.Zero), status.Account.ReplayGapAt);
    }

    [Theory]
    [InlineData("getStatus", 1)]
    [InlineData("getStatusAfterWithdrawal", 0)]
    public async Task ACapturedStatusIsRead(string capture, int spaces)
    {
        string body;
        using (Stream fixture = typeof(JetstreamSpacesStatusTests).Assembly.GetManifestResourceStream(
            "idunno.AtProto.Integration.Test.TestData.JetstreamSpacesStatusResponses.json")
            ?? throw new InvalidOperationException("The captured jetstream-spaces status fixture is missing."))
        using (JsonDocument captured = JsonDocument.Parse(fixture))
        {
            body = captured.RootElement.GetProperty(capture).GetRawText();
        }

        string domainName = TestServerBuilder.CreateRandomHostName();
        using TestServer testServer = TestServerBuilder.CreateServer(domainName, async context =>
        {
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(body, TestContext.Current.CancellationToken);
        });

        AtProtoHttpResult<JetstreamSpacesStatus> result = await AtProtoServer.GetJetstreamSpacesStatus(
            new Uri($"http://{domainName}"),
            testServer.CreateClient(),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        JetstreamSpacesStatus status = result.Result;
        Assert.Equal("AP5GO3AF6WEEAHBVUQWFZDTIN2", status.ArchiveId);
        Assert.Equal("steady", status.Phase);
        Assert.Equal(spaces, status.KnownSpaces);
        Assert.Equal(spaces, status.CompletedSpaces);
        Assert.Equal(spaces, status.Sources.Count);
        Assert.True(status.Account.Connected);
        Assert.Equal("0", status.Account.ReceivedCursor);
        Assert.Equal("0", status.Account.AppliedCursor);

        if (spaces == 1)
        {
            JetstreamSpacesSourceStatus source = status.Sources[0];
            Assert.Equal(new SpaceAtUri("at:space/did:plc:iqt2nd7dycl2upg6qrh2oqkq/com.example.board/3n5za3qu7dmwr"), source.Space);
            Assert.True(source.Complete);
            Assert.Equal(JetstreamSpacesAuthorizationState.Authorized, source.Authorization);
            Assert.Equal(new DateTimeOffset(2027, 1, 1, 3, 22, 47, TimeSpan.Zero), source.CredentialExpiresAt);
        }
    }
    [Fact]
    public async Task AMinimalStatusIsReadWithoutPagingParameters()
    {
        string domainName = TestServerBuilder.CreateRandomHostName();

        using TestServer testServer = TestServerBuilder.CreateServer(domainName, async context =>
        {
            Assert.False(context.Request.QueryString.HasValue);
            context.Response.StatusCode = StatusCodes.Status200OK;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                """{"phase":"starting","knownSpaces":0,"completedSpaces":0,"sources":[],"account":{"connected":false,"receivedCursor":"0","appliedCursor":"0"}}""",
                TestContext.Current.CancellationToken);
        });

        AtProtoHttpResult<JetstreamSpacesStatus> result = await AtProtoServer.GetJetstreamSpacesStatus(
            new Uri($"https://{domainName}"),
            testServer.CreateClient(),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Null(result.Result.ArchiveId);
        Assert.Null(result.Result.Cursor);
        Assert.Empty(result.Result.Sources);
        Assert.False(result.Result.Account.Connected);
        Assert.Null(result.Result.Account.ReplayGapAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1001)]
    public async Task ALimitTheSidecarWouldRejectIsNotSent(int limit)
    {
        using HttpClient httpClient = new();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(nameof(limit), () => AtProtoServer.GetJetstreamSpacesStatus(
            TestServerBuilder.DefaultUri,
            httpClient,
            limit: limit,
            cancellationToken: TestContext.Current.CancellationToken));
    }
}
