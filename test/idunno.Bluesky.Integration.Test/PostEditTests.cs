// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.AtProto.Labels;
using idunno.AtProto.Repo;
using idunno.Bluesky.Feed;
using idunno.Bluesky.RichText;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace idunno.Bluesky.Integration.Test;

public class PostEditTests
{
    private const string DidValue = "did:plc:hfgp6pj3akhqxntgqwramlbg";
    private const string OriginalMentionDidValue = "did:web:alice.example";
    private const string ReResolvedMentionDidValue = "did:web:renamed.example";
    private const string PostUri = "at://" + DidValue + "/app.bsky.feed.post/3n4pxpswyck2d";
    private const string OriginalCid = "bafyreic4cplxowqggpnbtkayqquhdqnti6yjzcqi477x6vviwvch76ajkq";
    private const string EditedCid = "bafyreigvguekm4bxifiw7ftezw6fyrmhi74jlbldjxocultev6masnd3fi";
    private const string OriginalTimestamp = "2026-12-15T17:23:43.563Z";
    private const string OriginalRecord = """
        {"$type":"app.bsky.feed.post","text":"Original","langs":["en"],"createdAt":"2026-12-15T17:23:43.563Z","futureField":{"keep":true}}
        """;
    private const string LinkedRecord = """
        {"$type":"app.bsky.feed.post","text":"Visit my site","facets":[{"index":{"byteStart":6,"byteEnd":13},"features":[{"$type":"app.bsky.richtext.facet#link","uri":"https://destination.example/path"}]}],"createdAt":"2026-12-15T17:23:43.563Z"}
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetPostEditStatusRequiresAccountDid(bool hasCredentials)
    {
        using TestServer server = TestServerBuilder.CreateServer(
            TestServerBuilder.DefaultUri,
            _ => throw new InvalidOperationException("The agent must not look up a post without an account DID."));
        using BlueskyAgent agent = new(new TestHttpClientFactory(server))
        {
            Service = TestServerBuilder.DefaultUri,
            Credentials = hasCredentials
                ? new AccessCredentials(
                    service: TestServerBuilder.DefaultUri,
                    authenticationType: AuthenticationType.UsernamePassword,
                    accessToken: "opaque-access-token",
                    refreshToken: "refreshToken")
                : null
        };

        await Assert.ThrowsAsync<AuthenticationRequiredException>(
            () => agent.GetPostEditStatus(new AtUri(PostUri), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EditPostDoesNotWriteWhenAccountChangesAtFinalDeadlineCheck()
    {
        using TestServer server = CreateServer(PostEditabilityState.Editable, _ => throw new InvalidOperationException("The edit must not be sent."));
        using BlueskyAgent agent = CreateAgent(server);
        agent.RecordTimeProvider = new DeadlineCheckTimeProvider(() =>
            agent.Credentials = new(
                service: TestServerBuilder.DefaultUri,
                authenticationType: AuthenticationType.UsernamePassword,
                accessToken: "other-account-access-token",
                refreshToken: "refreshToken",
                did: new Did("did:web:other.example")));

        await Assert.ThrowsAsync<AuthenticationRequiredException>(() => agent.EditPost(
            new AtUri(PostUri),
            "Corrected",
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EditPostReturnsInvalidResponseForMalformedRepositoryPost(bool includeOverlongText)
    {
        string text = includeOverlongText ? $",\"text\":\"{new string('a', 301)}\"" : string.Empty;
        using TestServer server = CreateServer(
            PostEditabilityState.Editable,
            _ => throw new InvalidOperationException("The invalid post must not be written."),
            originalRecord: $$"""{"$type":"app.bsky.feed.post","createdAt":"{{OriginalTimestamp}}"{{text}}}""");
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<PutRecordResult> result = await agent.EditPost(
            new AtUri(PostUri),
            "Corrected",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal("InvalidResponse", result.AtErrorDetail?.Error);
    }

    [Fact]
    public async Task EditPostPreservesTagTargetsAndFacetOrderWhenTextMoves()
    {
        const string record = """
            {"$type":"app.bsky.feed.post","text":"Visit #Cat #Dog","facets":[
                {"index":{"byteStart":6,"byteEnd":10},"features":[{"$type":"app.bsky.richtext.facet#tag","tag":"cat"}]},
                {"index":{"byteStart":11,"byteEnd":15},"features":[{"$type":"app.bsky.richtext.facet#tag","tag":"dog"}]}
            ],"createdAt":"2026-12-15T17:23:43.563Z"}
            """;
        using TestServer server = CreateServer(
            PostEditabilityState.Editable,
            async context =>
            {
                using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
                JsonElement[] facets = [.. body.RootElement.GetProperty("record").GetProperty("facets").EnumerateArray()];
                Assert.Equal(["cat", "dog"], facets.Select(facet => facet.GetProperty("features")[0].GetProperty("tag").GetString()));
                Assert.Equal([11, 6], facets.Select(facet => facet.GetProperty("index").GetProperty("byteStart").GetInt32()));
                await context.Response.WriteAsync($$"""{"uri":"{{PostUri}}","cid":"{{EditedCid}}","validationStatus":"valid"}""", context.RequestAborted);
            },
            originalRecord: record);
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<PutRecordResult> result = await agent.EditPost(
            new AtUri(PostUri),
            "Visit #Dog #Cat",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.AtErrorDetail?.Message);
    }

    [Fact]
    public async Task EditPostPreservesWireValuesAndUsesOriginalCid()
    {
        int writes = 0;
        using TestServer server = CreateServer(PostEditabilityState.Editable, async context =>
        {
            writes++;
            Assert.Equal(HttpMethods.Post, context.Request.Method);
            using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            Assert.Equal(OriginalCid, body.RootElement.GetProperty("swapRecord").GetString());
            Assert.Equal("3n4pxpswyck2d", body.RootElement.GetProperty("rkey").GetString());
            Assert.Equal(DidValue, body.RootElement.GetProperty("repo").GetString());
            Assert.Equal("app.bsky.feed.post", body.RootElement.GetProperty("collection").GetString());
            JsonElement record = body.RootElement.GetProperty("record");
            Assert.Equal("app.bsky.feed.post", record.GetProperty("$type").GetString());
            Assert.Equal(OriginalTimestamp, record.GetProperty("createdAt").GetString());
            Assert.Equal("Corrected", record.GetProperty("text").GetString());
            Assert.True(record.GetProperty("futureField").GetProperty("keep").GetBoolean());
            await context.Response.WriteAsync($$"""{"uri":"{{PostUri}}","cid":"{{EditedCid}}","validationStatus":"valid"}""", context.RequestAborted);
        });
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<PutRecordResult> result = await agent.EditPost(
            uri: new AtUri(PostUri),
            text: "Corrected",
            verifyWithAppView: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.AtErrorDetail?.Message);
        Assert.Equal(1, writes);
        Assert.Equal(new Cid(EditedCid), result.Result.Cid);
    }

    [Fact]
    public async Task EditPostRejectsSelfLabelMergeThatExceedsWireLimit()
    {
        int writes = 0;
        string duplicateLabels = string.Join(",", Enumerable.Repeat("""{"val":"existing"}""", SelfLabels.MaximumLabels));
        string record = $$"""
            {"$type":"app.bsky.feed.post","text":"Original","labels":{"$type":"com.atproto.label.defs#selfLabels","values":[{{duplicateLabels}}]},"createdAt":"{{OriginalTimestamp}}"}
            """;
        using TestServer server = CreateServer(
            PostEditabilityState.Editable,
            _ =>
            {
                writes++;
                throw new InvalidOperationException("An invalid self-label merge must not be written.");
            },
            originalRecord: record);
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<PutRecordResult> result = await agent.EditPost(
            uri: new AtUri(PostUri),
            edit: post =>
            {
                List<SelfLabel> labels = [new("existing"), .. Enumerable.Range(1, SelfLabels.MaximumLabels - 1)
                    .Select(index => new SelfLabel($"new-{index}"))];
                post.Labels = new(labels);
            },
            verifyWithAppView: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal("InvalidPostEdit", result.AtErrorDetail?.Error);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData("my site", 13, 26)]
    [InlineData("my https://example.com", 28, 41)]
    public async Task EditPostPreservesCustomLinkDestinationWhenDisplayTextMoves(string displayText, int originalEnd, int updatedEnd)
    {
        string originalRecord = $$"""
            {"$type":"app.bsky.feed.post","text":"Visit {{displayText}}","facets":[{"index":{"byteStart":6,"byteEnd":{{originalEnd}}},"features":[{"$type":"app.bsky.richtext.facet#link","uri":"https://destination.example/path"}]}],"createdAt":"2026-12-15T17:23:43.563Z"}
            """;
        string updatedText = $"✨ Updated: Visit {displayText}";
        using TestServer server = CreateServer(
            PostEditabilityState.Editable,
            async context =>
            {
                using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
                JsonElement record = body.RootElement.GetProperty("record");
                Assert.Equal(updatedText, record.GetProperty("text").GetString());
                JsonElement facet = Assert.Single(record.GetProperty("facets").EnumerateArray());
                Assert.Equal(19, facet.GetProperty("index").GetProperty("byteStart").GetInt32());
                Assert.Equal(updatedEnd, facet.GetProperty("index").GetProperty("byteEnd").GetInt32());
                Assert.Equal("https://destination.example/path", facet.GetProperty("features")[0].GetProperty("uri").GetString());
                await context.Response.WriteAsync($$"""{"uri":"{{PostUri}}","cid":"{{EditedCid}}","validationStatus":"valid"}""", context.RequestAborted);
            },
            originalRecord: originalRecord);
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<PutRecordResult> result = await agent.EditPost(
            uri: new AtUri(PostUri),
            text: updatedText,
            verifyWithAppView: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.AtErrorDetail?.Message);
    }

    [Fact]
    public async Task EditPostPreservesExistingMentionDidWhenHandleResolvesDifferently()
    {
        string originalRecord = $$"""
            {"$type":"app.bsky.feed.post","text":"Visit @alice.test","facets":[{"index":{"byteStart":6,"byteEnd":17},"features":[{"$type":"app.bsky.richtext.facet#mention","did":"{{OriginalMentionDidValue}}"}]}],"createdAt":"2026-12-15T17:23:43.563Z"}
            """;
        string updatedText = "✨ Corrected @alice.test";
        IFacetExtractor facetExtractor = new DefaultFacetExtractor(
            (_, _) => Task.FromResult<Did?>(new Did(ReResolvedMentionDidValue)));
        using TestServer server = CreateServer(
            PostEditabilityState.Editable,
            async context =>
            {
                using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
                JsonElement record = body.RootElement.GetProperty("record");
                Assert.Equal(updatedText, record.GetProperty("text").GetString());
                JsonElement facet = Assert.Single(record.GetProperty("facets").EnumerateArray());
                Assert.Equal(14, facet.GetProperty("index").GetProperty("byteStart").GetInt32());
                Assert.Equal(25, facet.GetProperty("index").GetProperty("byteEnd").GetInt32());
                Assert.Equal(OriginalMentionDidValue, facet.GetProperty("features")[0].GetProperty("did").GetString());
                await context.Response.WriteAsync($$"""{"uri":"{{PostUri}}","cid":"{{EditedCid}}","validationStatus":"valid"}""", context.RequestAborted);
            },
            originalRecord: originalRecord);
        using BlueskyAgent agent = CreateAgent(server, facetExtractor: facetExtractor);

        AtProtoHttpResult<PutRecordResult> result = await agent.EditPost(
            uri: new AtUri(PostUri),
            text: updatedText,
            verifyWithAppView: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded, result.AtErrorDetail?.Message);
    }

    [Fact]
    public async Task EditPostRejectsAmbiguousExistingLinkTextWithoutWriting()
    {
        using TestServer server = CreateServer(
            PostEditabilityState.Editable,
            _ => throw new InvalidOperationException("An ambiguous link target must not be written."),
            originalRecord: LinkedRecord);
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<PutRecordResult> result = await agent.EditPost(
            uri: new AtUri(PostUri),
            text: "Visit my site and my site",
            verifyWithAppView: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal("InvalidPostEdit", result.AtErrorDetail?.Error);
    }

    [Theory]
    [InlineData(PostEditabilityState.NotIndexed, "PostEditStateUnknown")]
    [InlineData(PostEditabilityState.CidMismatch, "PostEditStateUnknown")]
    [InlineData(PostEditabilityState.AlreadyEdited, "PostEditLimitReached")]
    [InlineData(PostEditabilityState.WindowExpired, "PostEditWindowExpired")]
    [InlineData(PostEditabilityState.InsufficientTime, "PostEditWindowExpired")]
    public async Task EditPostDoesNotWriteWhenAppViewCannotVerifyEditability(PostEditabilityState state, string error)
    {
        using TestServer server = CreateServer(state, _ => throw new InvalidOperationException("An ineligible post must not be written."));
        using BlueskyAgent agent = CreateAgent(server);
        AtUri uri = new(PostUri);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        AtProtoHttpResult<PostEditStatus> status = await agent.GetPostEditStatus(uri, cancellationToken);
        Assert.True(status.Succeeded, status.AtErrorDetail?.Message);
        Assert.Equal(state, status.Result.State);
        if (state == PostEditabilityState.InsufficientTime)
        {
            Assert.True(status.Result.EditDeadline is DateTimeOffset deadline && deadline > status.Result.ServerTime);
            Assert.Equal(TimeSpan.FromSeconds(20), status.Result.TimeRemaining);
        }

        AtProtoHttpResult<PutRecordResult> result = await agent.EditPost(
            uri: uri,
            text: "Corrected",
            verifyWithAppView: true,
            cancellationToken: cancellationToken);
        Assert.False(result.Succeeded);
        Assert.Equal(error, result.AtErrorDetail?.Error);
        if (error == "PostEditStateUnknown")
        {
            Assert.Equal(state, Assert.IsType<PostEditStateUnknownError>(result.AtErrorDetail).State);
        }
    }

    [Fact]
    public async Task GetPostEditStatusReturnsUnknownWhenRepositoryOmitsCid()
    {
        using TestServer server = CreateServer(
            PostEditabilityState.Editable,
            _ => throw new InvalidOperationException("A post without a CID must not be written."),
            includeCid: false);
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<PostEditStatus> status = await agent.GetPostEditStatus(
            new AtUri(PostUri),
            TestContext.Current.CancellationToken);

        Assert.True(status.Succeeded, status.AtErrorDetail?.Message);
        Assert.Equal(PostEditabilityState.Unknown, status.Result.State);
        Assert.Null(status.Result.RecordCid);
    }

    [Theory]
    [InlineData(true, "PostEditStateUnknown")]
    [InlineData(false, "InvalidResponse")]
    public async Task EditPostReturnsExpectedErrorWithoutCidAndDoesNotWrite(bool verifyWithAppView, string expectedError)
    {
        int writes = 0;
        using TestServer server = CreateServer(
            PostEditabilityState.Editable,
            _ =>
            {
                writes++;
                throw new InvalidOperationException("A post without a CID must not be written.");
            },
            includeCid: false);
        using BlueskyAgent agent = CreateAgent(server);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        AtProtoHttpResult<PutRecordResult> result = verifyWithAppView
            ? await agent.EditPost(
                new StrongReference(new AtUri(PostUri), new Cid(OriginalCid)),
                "Corrected",
                verifyWithAppView: true,
                cancellationToken: cancellationToken)
            : await agent.EditPost(
                uri: new AtUri(PostUri),
                text: "Corrected",
                cancellationToken: cancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(expectedError, result.AtErrorDetail?.Error);
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task EditPostRejectsOversizedTextBeforeExtractingFacets()
    {
        using TestServer server = CreateServer(
            PostEditabilityState.Editable,
            _ => throw new InvalidOperationException("An invalid edit must not be written."));
        using BlueskyAgent agent = CreateAgent(server);
        string text = string.Join(' ', Enumerable.Range(0, 60).Select(index => $"@user{index}.example.com"));

        AtProtoHttpResult<PutRecordResult> result = await agent.EditPost(
            uri: new AtUri(PostUri),
            text: text,
            verifyWithAppView: true,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal("InvalidPostEdit", result.AtErrorDetail?.Error);
    }

    [Fact]
    public async Task EditPostRejectsUnverifiedWriteWhenDeadlinePassesDuringEditCallback()
    {
        FixedTimeProvider clock = new(new DateTimeOffset(2026, 12, 15, 17, 28, 0, TimeSpan.Zero));
        int writes = 0;
        using TestServer server = CreateServer(
            PostEditabilityState.Editable,
            _ =>
            {
                writes++;
                throw new InvalidOperationException("An edit past its estimated deadline must not be written.");
            });
        using BlueskyAgent agent = CreateAgent(server, recordTimeProvider: clock);

        AtProtoHttpResult<PutRecordResult> result = await agent.EditPost(
            uri: new AtUri(PostUri),
            edit: post =>
            {
                post.Text = "Corrected";
                clock.Advance(TimeSpan.FromSeconds(44));
            },
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal("PostEditWindowExpired", result.AtErrorDetail?.Error);
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task EditPostIncludesAppViewLookupDurationInVerifiedDeadline()
    {
        FixedTimeProvider clock = new(new DateTimeOffset(2026, 12, 15, 17, 28, 10, TimeSpan.Zero));
        TaskCompletionSource appViewRequestReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource allowAppViewResponse = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int writes = 0;
        using TestServer server = CreateServer(
            PostEditabilityState.Editable,
            _ =>
            {
                writes++;
                throw new InvalidOperationException("An edit past the AppView deadline must not be written.");
            },
            beforeAppViewResponse: async context =>
            {
                appViewRequestReceived.SetResult();
                await allowAppViewResponse.Task.WaitAsync(context.RequestAborted);
            },
            appViewDate: "Tue, 15 Dec 2026 17:28:10 GMT");
        using BlueskyAgent agent = CreateAgent(server, recordTimeProvider: clock);
        CancellationToken token = TestContext.Current.CancellationToken;

        Task<AtProtoHttpResult<PutRecordResult>> editTask = agent.EditPost(
            uri: new AtUri(PostUri),
            text: "Corrected",
            verifyWithAppView: true,
            cancellationToken: token);
        await appViewRequestReceived.Task.WaitAsync(token);
        clock.Advance(TimeSpan.FromSeconds(45));
        allowAppViewResponse.SetResult();
        AtProtoHttpResult<PutRecordResult> result = await editTask;

        Assert.False(result.Succeeded);
        Assert.Equal("PostEditWindowExpired", result.AtErrorDetail?.Error);
        Assert.Equal(0, writes);
    }

    [Fact]
    public async Task EditPostRejectsAStaleStrongReferenceBeforeWriting()
    {
        using TestServer server = CreateServer(PostEditabilityState.Editable, _ => throw new InvalidOperationException("A stale post must not be written."));
        using BlueskyAgent agent = CreateAgent(server);
        StrongReference stale = new(new AtUri(PostUri), new Cid(EditedCid));

        AtProtoHttpResult<PutRecordResult> result = await agent.EditPost(
            stale,
            "Corrected",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.IsType<InvalidSwap>(result.AtErrorDetail);
    }

    /// <summary>Signals the second local deadline check without relying on concurrent scheduling.</summary>
    /// <param name="onFinalCheck">The action to run at the final check.</param>
    private sealed class DeadlineCheckTimeProvider(Action onFinalCheck) : TimeProvider
    {
        private readonly FixedTimeProvider _clock = new();
        private int _reads;

        public override DateTimeOffset GetUtcNow()
        {
            if (++_reads == 2)
            {
                onFinalCheck();
            }

            return _clock.GetUtcNow();
        }
    }

    /// <summary>Creates a mock authenticated agent that routes both lookups to the test server.</summary>
    private static BlueskyAgent CreateAgent(
        TestServer server,
        TimeProvider? recordTimeProvider = null,
        IFacetExtractor? facetExtractor = null)
    {
        BlueskyAgent agent = new(new TestHttpClientFactory(server), new BlueskyAgentOptions { FacetExtractor = facetExtractor })
        {
            RecordTimeProvider = recordTimeProvider ?? new FixedTimeProvider(),
            Service = TestServerBuilder.DefaultUri,
            Credentials = new(
                service: TestServerBuilder.DefaultUri,
                authenticationType: AuthenticationType.UsernamePassword,
                accessToken: "opaque-access-token",
                refreshToken: "refreshToken",
                did: new Did(DidValue))
        };

        return agent;
    }

    /// <summary>Serves the original PDS record and a deterministic AppView snapshot.</summary>
    private static TestServer CreateServer(
        PostEditabilityState state,
        Func<HttpContext, Task> put,
        bool includeCid = true,
        string originalRecord = OriginalRecord,
        Func<HttpContext, Task>? beforeAppViewResponse = null,
        string? appViewDate = null) =>
        TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            context.Response.ContentType = "application/json";
            switch (context.Request.Path.Value)
            {
                case "/xrpc/com.atproto.repo.getRecord":
                    Assert.Equal(DidValue, context.Request.Query["repo"]);
                    Assert.Equal("app.bsky.feed.post", context.Request.Query["collection"]);
                    Assert.Equal("3n4pxpswyck2d", context.Request.Query["rkey"]);
                    string recordCidProperty = includeCid ? $",\"cid\":\"{OriginalCid}\"" : string.Empty;
                    await context.Response.WriteAsync(
                        $$"""{"uri":"{{PostUri}}"{{recordCidProperty}},"value":{{originalRecord}}}""",
                        context.RequestAborted);
                    break;
                case "/xrpc/app.bsky.feed.getPosts":
                    Assert.Equal(PostUri, context.Request.Query["uris"]);
                    context.Response.Headers.Date = appViewDate ?? (state switch
                    {
                        PostEditabilityState.WindowExpired => "Tue, 15 Dec 2026 17:29:00 GMT",
                        PostEditabilityState.InsufficientTime => "Tue, 15 Dec 2026 17:28:24 GMT",
                        _ => "Tue, 15 Dec 2026 17:24:00 GMT"
                    });
                    if (beforeAppViewResponse is not null)
                    {
                        await beforeAppViewResponse(context);
                    }

                    string cid = state == PostEditabilityState.CidMismatch ? EditedCid : OriginalCid;
                    string edited = state == PostEditabilityState.AlreadyEdited ? ",\"editedAt\":\"2026-12-15T17:23:53Z\"" : "";
                    string view = $$"""
                        {"uri":"{{PostUri}}","cid":"{{cid}}","author":{"did":"{{DidValue}}","handle":"test.example"},
                         "record":{{originalRecord}},"indexedAt":"2026-12-15T17:23:44Z"{{edited}}}
                        """;
                    await context.Response.WriteAsync(state == PostEditabilityState.NotIndexed ? """{"posts":[]}""" : $$"""{"posts":[{{view}}]}""", context.RequestAborted);
                    break;
                case "/xrpc/com.atproto.repo.putRecord":
                    await put(context);
                    break;
                default:
                    throw new InvalidOperationException($"Unexpected request: {context.Request.Path}");
            }
        });
}
