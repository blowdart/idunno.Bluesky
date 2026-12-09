// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Embed.External;
using idunno.Bluesky.Unspecced;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace idunno.Bluesky.Integration.Test;

#pragma warning disable BSKYUnspecced

// The live Atmosphere endpoints currently return 403 "not enabled", so every response body in this class is a synthetic fixture
// written in the canonical lexicon shape rather than a captured response.
[ExcludeFromCodeCoverage]
public class AtmosphereEndpointTests
{
    private const string ArticleView =
        """{"$type":"app.bsky.embed.external#viewArticle","uri":"https://example.com/article","title":"Article","description":"Description","providerId":"standard.site"}""";

    private const string GalleryView =
        """{"$type":"app.bsky.embed.external#viewGallery","uri":"at://did:plc:hfgp6pj3akhqxntgqwramlbg/social.grain.gallery/3mgallery","title":"Gallery","description":"Description","items":[],"photoCount":4}""";

    private const string UnknownView = """{"$type":"app.bsky.embed.external#viewFuture","futureField":"preserved"}""";

    private const string RecordUri = "at://did:plc:hfgp6pj3akhqxntgqwramlbg/site.standard.document/3mwqgs7dp2s2a";

    private const string RecordCid = "bafyreihcxcofz3zyrmgismvprjradsr7srdmaqy2y6ze7nt5slasfr3bsm";

    private const string Labeler = "did:plc:ar7c4by46qjdydhdevvrndac";

    private static readonly Did s_did = new("did:plc:hfgp6pj3akhqxntgqwramlbg");

    private static AccessCredentials CreateCredentials() => new(
        service: TestServerBuilder.DefaultUri,
        authenticationType: AuthenticationType.UsernamePassword,
        accessToken: JwtBuilder.CreateJwt(s_did, TestServerBuilder.DefaultUri.ToString()),
        refreshToken: "refreshToken",
        did: s_did);

    private static BlueskyAgent CreateAgent(TestServer testServer, bool authenticated = true) => authenticated
        ? new(new TestHttpClientFactory(testServer)) { Credentials = CreateCredentials(), Service = TestServerBuilder.DefaultUri }
        : new(new TestHttpClientFactory(testServer)) { Service = TestServerBuilder.DefaultUri };

    private static TestServer CreateServer(string path, string responseBody, CapturedRequest captured) =>
        TestServerBuilder.CreateServer(
            TestServerBuilder.DefaultUri,
            async context =>
            {
                if (context.Request.Path == path)
                {
                    captured.Method = context.Request.Method;
                    captured.QueryString = context.Request.QueryString.Value ?? string.Empty;
                    captured.Labelers = context.Request.Headers["atproto-accept-labelers"].ToString();
                    captured.Proxy = context.Request.Headers["atproto-proxy"].ToString();
                    using StreamReader reader = new(context.Request.Body);
                    captured.Body = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);

                    context.Response.StatusCode = (int)HttpStatusCode.OK;
                    context.Response.ContentType = "application/json";
                    await context.Response.WriteAsync(responseBody, TestContext.Current.CancellationToken);
                }
                else
                {
                    context.Response.StatusCode = (int)HttpStatusCode.NotFound;
                }
            });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetAtmosphereActivityRecommendationsSendsTheViewerAndParsesTheSkeleton(bool authenticated)
    {
        CapturedRequest captured = new();
        using TestServer testServer = CreateServer(
            "/xrpc/app.bsky.unspecced.getAtmosphereActivityRecommendations",
            $$"""{"items":[{"uri":"{{RecordUri}}","feedContext":"context-1"},{"uri":"{{RecordUri}}"},null],"recIdStr":"rec-1"}""",
            captured);
        using BlueskyAgent agent = CreateAgent(testServer, authenticated);

        AtProtoHttpResult<RecommendationReadOnlyCollection<AtmosphereActivityRecommendation>> result = await agent.GetAtmosphereActivityRecommendations(
            limit: 25,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("GET", captured.Method);
        Assert.Contains("limit=25", captured.QueryString, StringComparison.Ordinal);
        Assert.Equal(BlueskyServer.AppViewProxy, captured.Proxy);
        Assert.Equal("rec-1", result.Result.RecommendationId);
        Assert.Equal(2, result.Result.Count);
        Assert.Equal(new AtUri(RecordUri), result.Result.First().Uri);
        Assert.Equal("context-1", result.Result.First().FeedContext);
        Assert.Null(result.Result.Last().FeedContext);

        if (authenticated)
        {
            Assert.Contains($"viewer={Uri.EscapeDataString(s_did.ToString())}", captured.QueryString, StringComparison.Ordinal);
        }
        else
        {
            Assert.DoesNotContain("viewer=", captured.QueryString, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetAtmosphereExploreGalleryRecommendationsSendsTheViewerAndParsesTheSkeleton(bool authenticated)
    {
        CapturedRequest captured = new();
        using TestServer testServer = CreateServer(
            "/xrpc/app.bsky.unspecced.getAtmosphereExploreGalleryRecommendations",
            """{"galleries":[{"uri":"at://did:plc:hfgp6pj3akhqxntgqwramlbg/social.grain.gallery/3mgallery"}],"recIdStr":"rec-2"}""",
            captured);
        using BlueskyAgent agent = CreateAgent(testServer, authenticated);

        AtProtoHttpResult<RecommendationReadOnlyCollection<AtmosphereExploreGallery>> result = await agent.GetAtmosphereExploreGalleryRecommendations(
            limit: 100,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Contains("limit=100", captured.QueryString, StringComparison.Ordinal);
        Assert.Equal(BlueskyServer.AppViewProxy, captured.Proxy);
        Assert.Equal("rec-2", result.Result.RecommendationId);
        Assert.Equal(new AtUri("at://did:plc:hfgp6pj3akhqxntgqwramlbg/social.grain.gallery/3mgallery"), Assert.Single(result.Result).Uri);
        Assert.Equal(authenticated, captured.QueryString.Contains("viewer=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetAtmosphereRecommendedActivitySendsLanguagesAndLabelersAndParsesHydratedItems()
    {
        CapturedRequest captured = new();
        using TestServer testServer = CreateServer(
            "/xrpc/app.bsky.unspecced.getAtmosphereRecommendedActivity",
            $$"""{"items":[{"view":{{ArticleView}},"feedContext":"context-1"},{"view":{{GalleryView}}},{"view":{{UnknownView}}}],"recIdStr":"rec-3"}""",
            captured);
        using BlueskyAgent agent = CreateAgent(testServer);

        AtProtoHttpResult<RecommendationReadOnlyCollection<AtmosphereRecommendedActivityItem>> result = await agent.GetAtmosphereRecommendedActivity(
            limit: 1,
            languages: ["en", "fr&x=y"],
            subscribedLabelers: [new Did(Labeler)],
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Contains("limit=1", captured.QueryString, StringComparison.Ordinal);
        Assert.Contains("langs=en", captured.QueryString, StringComparison.Ordinal);
        Assert.Contains("langs=fr%26x%3Dy", captured.QueryString, StringComparison.Ordinal);
        Assert.DoesNotContain("viewer=", captured.QueryString, StringComparison.Ordinal);
        Assert.Contains(Labeler, captured.Labelers, StringComparison.Ordinal);
        Assert.Equal("rec-3", result.Result.RecommendationId);

        AtmosphereRecommendedActivityItem[] items = [.. result.Result];
        Assert.Equal(3, items.Length);
        ArticleView article = Assert.IsType<ArticleView>(items[0].View);
        Assert.Equal("standard.site", article.ProviderId);
        Assert.Equal("context-1", items[0].FeedContext);
        Assert.Equal(4, Assert.IsType<GalleryView>(items[1].View).PhotoCount);
        Assert.Equal(typeof(View), items[2].View.GetType());
        Assert.Equal("app.bsky.embed.external#viewFuture", items[2].View.ExtensionData!["$type"].GetString());
        Assert.Equal("preserved", items[2].View.ExtensionData!["futureField"].GetString());
    }

    [Fact]
    public async Task GetAtmosphereRecommendedActivityRejectsBlankLanguages()
    {
        using TestServer testServer = CreateServer("/unused", "{}", new CapturedRequest());
        using BlueskyAgent agent = CreateAgent(testServer);

        await Assert.ThrowsAsync<ArgumentException>(() => agent.GetAtmosphereRecommendedActivity(
            languages: [" "],
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("activity", 0)]
    [InlineData("activity", 101)]
    [InlineData("gallery", 0)]
    [InlineData("gallery", 101)]
    [InlineData("recommended", 0)]
    [InlineData("recommended", 101)]
    public async Task RecommendationEndpointsRejectAnOutOfRangeLimit(string endpoint, int limit)
    {
        using TestServer testServer = CreateServer("/unused", "{}", new CapturedRequest());
        using BlueskyAgent agent = CreateAgent(testServer);

        Func<Task> call = endpoint switch
        {
            "activity" => () => agent.GetAtmosphereActivityRecommendations(limit, TestContext.Current.CancellationToken),
            "gallery" => () => agent.GetAtmosphereExploreGalleryRecommendations(limit, TestContext.Current.CancellationToken),
            _ => () => agent.GetAtmosphereRecommendedActivity(limit: limit, cancellationToken: TestContext.Current.CancellationToken),
        };

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(call);
    }

    [Theory]
    [InlineData("/xrpc/app.bsky.unspecced.getAtmosphereActivityRecommendations", """{"items":[]}""")]
    [InlineData("/xrpc/app.bsky.unspecced.getAtmosphereActivityRecommendations", """{"items":[{"feedContext":"x"}],"recIdStr":"1"}""")]
    [InlineData("/xrpc/app.bsky.unspecced.getAtmosphereExploreGalleryRecommendations", """{"galleries":[]}""")]
    [InlineData("/xrpc/app.bsky.unspecced.getAtmosphereRecommendedActivity", """{"items":[]}""")]
    [InlineData("/xrpc/app.bsky.unspecced.getAtmosphereRecommendedActivity", """{"items":[{"feedContext":"x"}],"recIdStr":"1"}""")]
    [InlineData("/xrpc/app.bsky.unspecced.getAtmosphereApps", """{}""")]
    [InlineData("/xrpc/app.bsky.unspecced.getAtmosphereRecordViews", """{}""")]
    [InlineData("/xrpc/app.bsky.unspecced.getAtmosphereTimeline", """{"cursor":"x"}""")]
    [InlineData("/xrpc/app.bsky.unspecced.getAtmosphereTimelineV2", """{"feed":[]}""")]
    public async Task EndpointsFailWhenRequiredResponseFieldsAreMissing(string path, string responseBody)
    {
        using TestServer testServer = CreateServer(path, responseBody, new CapturedRequest());
        using BlueskyAgent agent = CreateAgent(testServer);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        AtErrorDetail? error = path switch
        {
            "/xrpc/app.bsky.unspecced.getAtmosphereActivityRecommendations" =>
                (await agent.GetAtmosphereActivityRecommendations(cancellationToken: cancellationToken)).AtErrorDetail,
            "/xrpc/app.bsky.unspecced.getAtmosphereExploreGalleryRecommendations" =>
                (await agent.GetAtmosphereExploreGalleryRecommendations(cancellationToken: cancellationToken)).AtErrorDetail,
            "/xrpc/app.bsky.unspecced.getAtmosphereRecommendedActivity" =>
                (await agent.GetAtmosphereRecommendedActivity(cancellationToken: cancellationToken)).AtErrorDetail,
            "/xrpc/app.bsky.unspecced.getAtmosphereApps" =>
                (await agent.GetAtmosphereApps(cancellationToken: cancellationToken)).AtErrorDetail,
            "/xrpc/app.bsky.unspecced.getAtmosphereRecordViews" =>
                (await agent.GetAtmosphereRecordViews([new AtmosphereRecordReference(new AtUri(RecordUri))], cancellationToken: cancellationToken)).AtErrorDetail,
            "/xrpc/app.bsky.unspecced.getAtmosphereTimeline" =>
                (await agent.GetAtmosphereTimeline(cancellationToken: cancellationToken)).AtErrorDetail,
            _ => (await agent.GetAtmosphereTimelineV2(cancellationToken: cancellationToken)).AtErrorDetail,
        };

        Assert.Equal("InvalidResponse", error?.Error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("featured apps")]
    public async Task GetAtmosphereAppsSendsTheCategoryOnlyWhenSpecified(string? category)
    {
        CapturedRequest captured = new();
        using TestServer testServer = CreateServer(
            "/xrpc/app.bsky.unspecced.getAtmosphereApps",
            """
            {"apps":[{"id":"app-1","title":"App","description":"An app","logo":"https://example.com/logo.png","banner":"https://example.com/banner.png","url":"https://example.com","category":"featured apps","profile":{"did":"did:plc:hfgp6pj3akhqxntgqwramlbg","handle":"app.example.com"}},{}]}
            """,
            captured);
        using BlueskyAgent agent = CreateAgent(testServer, authenticated: false);

        AtProtoHttpResult<IReadOnlyCollection<AtmosphereApp>> result = await agent.GetAtmosphereApps(
            category: category,
            subscribedLabelers: [new Did(Labeler)],
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(category is null ? string.Empty : "?category=featured%20apps", captured.QueryString);
        Assert.Contains(Labeler, captured.Labelers, StringComparison.Ordinal);
        Assert.Equal(2, result.Result.Count);
        AtmosphereApp app = result.Result.First();
        Assert.Equal("app-1", app.Id);
        Assert.Equal("App", app.Title);
        Assert.Equal(new Uri("https://example.com/logo.png"), app.Logo);
        Assert.Equal(new Uri("https://example.com/banner.png"), app.Banner);
        Assert.Equal(new Uri("https://example.com"), app.Url);
        Assert.Equal("featured apps", app.Category);
        Assert.Equal("app.example.com", app.Profile?.Handle.ToString());
        Assert.Null(result.Result.Last().Id);
    }

    [Fact]
    public async Task GetAtmosphereAppsRejectsACategoryLongerThanTheLexiconLimit()
    {
        using TestServer testServer = CreateServer("/unused", "{}", new CapturedRequest());
        using BlueskyAgent agent = CreateAgent(testServer);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => agent.GetAtmosphereApps(
            category: new string('a', 101),
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetAtmosphereRecordViewSendsTheUriAndOptionalCid(bool withCid)
    {
        CapturedRequest captured = new();
        using TestServer testServer = CreateServer(
            "/xrpc/app.bsky.unspecced.getAtmosphereRecordView",
            $$"""{"view":{{ArticleView}},"associatedRefs":[{"uri":"{{RecordUri}}","cid":"{{RecordCid}}"}],"associatedRecords":[{"$type":"site.standard.document","title":"Article"}]}""",
            captured);
        using BlueskyAgent agent = CreateAgent(testServer);

        AtProtoHttpResult<AtmosphereRecordView> result = await agent.GetAtmosphereRecordView(
            new AtUri(RecordUri),
            cid: withCid ? new Cid(RecordCid) : null,
            subscribedLabelers: [new Did(Labeler)],
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("GET", captured.Method);
        Assert.Contains($"uri={Uri.EscapeDataString(RecordUri)}", captured.QueryString, StringComparison.Ordinal);
        Assert.Equal(withCid, captured.QueryString.Contains($"cid={RecordCid}", StringComparison.Ordinal));
        Assert.Contains(Labeler, captured.Labelers, StringComparison.Ordinal);
        Assert.IsType<ArticleView>(result.Result.View);
        Assert.Equal(new AtUri(RecordUri), Assert.Single(result.Result.AssociatedRefs!).Uri);
        Assert.Equal("Article", Assert.Single(result.Result.AssociatedRecords!).GetProperty("title").GetString());
    }

    [Fact]
    public async Task GetAtmosphereRecordViewAcceptsAnEmptyObjectForAMissingRecord()
    {
        using TestServer testServer = CreateServer("/xrpc/app.bsky.unspecced.getAtmosphereRecordView", "{}", new CapturedRequest());
        using BlueskyAgent agent = CreateAgent(testServer);

        AtProtoHttpResult<AtmosphereRecordView> result = await agent.GetAtmosphereRecordView(
            new AtUri(RecordUri),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Null(result.Result.View);
        Assert.Null(result.Result.AssociatedRefs);
        Assert.Null(result.Result.AssociatedRecords);
    }

    [Fact]
    public async Task GetAtmosphereRecordViewsPostsTheRecordReferencesAndPreservesUnknownViews()
    {
        CapturedRequest captured = new();
        using TestServer testServer = CreateServer(
            "/xrpc/app.bsky.unspecced.getAtmosphereRecordViews",
            $$"""{"views":[{"view":{{GalleryView}}},{},{"view":{{UnknownView}}}]}""",
            captured);
        using BlueskyAgent agent = CreateAgent(testServer);

        AtProtoHttpResult<IReadOnlyCollection<AtmosphereRecordView>> result = await agent.GetAtmosphereRecordViews(
            [new AtmosphereRecordReference(new AtUri(RecordUri), new Cid(RecordCid)), new AtmosphereRecordReference(new AtUri(RecordUri))],
            subscribedLabelers: [new Did(Labeler)],
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("POST", captured.Method);
        Assert.Contains(Labeler, captured.Labelers, StringComparison.Ordinal);

        using JsonDocument body = JsonDocument.Parse(captured.Body);
        JsonElement[] records = [.. body.RootElement.GetProperty("records").EnumerateArray()];
        Assert.Equal(2, records.Length);
        Assert.Equal(RecordUri, records[0].GetProperty("uri").GetString());
        Assert.Equal(RecordCid, records[0].GetProperty("cid").GetString());
        Assert.False(records[1].TryGetProperty("cid", out _));

        AtmosphereRecordView[] views = [.. result.Result];
        Assert.Equal(3, views.Length);
        Assert.IsType<GalleryView>(views[0].View);
        Assert.Null(views[1].View);
        Assert.Equal("app.bsky.embed.external#viewFuture", views[2].View!.ExtensionData!["$type"].GetString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(26)]
    public async Task GetAtmosphereRecordViewsRejectsAnOutOfRangeNumberOfRecords(int count)
    {
        using TestServer testServer = CreateServer("/unused", "{}", new CapturedRequest());
        using BlueskyAgent agent = CreateAgent(testServer);

        AtmosphereRecordReference[] records = [.. Enumerable.Repeat(new AtmosphereRecordReference(new AtUri(RecordUri)), count)];

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => agent.GetAtmosphereRecordViews(
            records,
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task GetAtmosphereRecordViewsRejectsNullEntries()
    {
        using TestServer testServer = CreateServer("/unused", "{}", new CapturedRequest());
        using BlueskyAgent agent = CreateAgent(testServer);

        await Assert.ThrowsAsync<ArgumentNullException>(() => agent.GetAtmosphereRecordViews(
            [null!],
            cancellationToken: TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("recordView")]
    [InlineData("recordViews")]
    [InlineData("timeline")]
    [InlineData("timelineV2")]
    public async Task AuthenticatedEndpointsRequireAnAuthenticatedAgent(string endpoint)
    {
        using TestServer testServer = CreateServer("/unused", "{}", new CapturedRequest());
        using BlueskyAgent agent = CreateAgent(testServer, authenticated: false);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        Func<Task> call = endpoint switch
        {
            "recordView" => () => agent.GetAtmosphereRecordView(new AtUri(RecordUri), cancellationToken: cancellationToken),
            "recordViews" => () => agent.GetAtmosphereRecordViews([new AtmosphereRecordReference(new AtUri(RecordUri))], cancellationToken: cancellationToken),
            "timeline" => () => agent.GetAtmosphereTimeline(cancellationToken: cancellationToken),
            _ => () => agent.GetAtmosphereTimelineV2(cancellationToken: cancellationToken),
        };

        await Assert.ThrowsAsync<AuthenticationRequiredException>(call);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("page two")]
    public async Task GetAtmosphereTimelineSendsTheCursorAndPreservesUnknownFeedItems(string? cursor)
    {
        CapturedRequest captured = new();
        using TestServer testServer = CreateServer(
            "/xrpc/app.bsky.unspecced.getAtmosphereTimeline",
            $$"""
            {
              "cursor": "next",
              "feed": [
                {
                  "$type": "app.bsky.unspecced.getAtmosphereTimeline#activityItem",
                  "record": { "uri": "{{RecordUri}}", "cid": "{{RecordCid}}", "indexedAt": "2026-01-01T00:00:00Z" },
                  "collection": "site.standard.document",
                  "viewerState": { "subscribed": true },
                  "view": {{ArticleView}}
                },
                { "$type": "app.bsky.unspecced.getAtmosphereTimeline#futureItem", "futureField": 1 }
              ]
            }
            """,
            captured);
        using BlueskyAgent agent = CreateAgent(testServer);

        AtProtoHttpResult<AtmosphereTimeline> result = await agent.GetAtmosphereTimeline(
            cursor: cursor,
            subscribedLabelers: [new Did(Labeler)],
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(cursor is null ? string.Empty : "?cursor=page%20two", captured.QueryString);
        Assert.Contains(Labeler, captured.Labelers, StringComparison.Ordinal);
        Assert.Equal("next", result.Result.Cursor);

        AtmosphereTimelineFeedItem[] feed = [.. result.Result.Feed];
        Assert.Equal(2, feed.Length);
        AtmosphereTimelineActivityItem activity = Assert.IsType<AtmosphereTimelineActivityItem>(feed[0]);
        Assert.Equal(new AtUri(RecordUri), activity.Record.Uri);
        Assert.True(activity.ViewerState.Subscribed);
        Assert.IsType<ArticleView>(activity.View);
        Assert.Equal(typeof(AtmosphereTimelineFeedItem), feed[1].GetType());
        Assert.Equal("app.bsky.unspecced.getAtmosphereTimeline#futureItem", feed[1].ExtensionData!["$type"].GetString());
        Assert.Equal(1, feed[1].ExtensionData!["futureField"].GetInt32());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("page two")]
    public async Task GetAtmosphereTimelineV2SendsTheCursorAndPreservesUnknownVariants(string? cursor)
    {
        CapturedRequest captured = new();
        using TestServer testServer = CreateServer(
            "/xrpc/app.bsky.unspecced.getAtmosphereTimelineV2",
            $$"""
            {
              "cursor": "next",
              "feed": [
                {
                  "$type": "app.bsky.unspecced.getAtmosphereTimelineV2#activityItem",
                  "ref": { "uri": "{{RecordUri}}", "cid": "{{RecordCid}}" },
                  "collection": "site.standard.document",
                  "indexedAt": "2026-01-01T00:00:00Z",
                  "actor": "did:plc:hfgp6pj3akhqxntgqwramlbg",
                  "subject": { "ref": { "uri": "{{RecordUri}}", "cid": "{{RecordCid}}" }, "view": {{ArticleView}} }
                },
                { "$type": "app.bsky.unspecced.getAtmosphereTimelineV2#futureItem", "futureField": 1 }
              ],
              "relatedViews": [ {{GalleryView}}, {{UnknownView}} ]
            }
            """,
            captured);
        using BlueskyAgent agent = CreateAgent(testServer);

        AtProtoHttpResult<AtmosphereTimelineV2> result = await agent.GetAtmosphereTimelineV2(
            cursor: cursor,
            subscribedLabelers: [new Did(Labeler)],
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(cursor is null ? string.Empty : "?cursor=page%20two", captured.QueryString);
        Assert.Contains(Labeler, captured.Labelers, StringComparison.Ordinal);
        Assert.Equal("next", result.Result.Cursor);

        AtmosphereTimelineV2FeedItem[] feed = [.. result.Result.Feed];
        Assert.Equal(2, feed.Length);
        AtmosphereTimelineV2ActivityItem activity = Assert.IsType<AtmosphereTimelineV2ActivityItem>(feed[0]);
        Assert.Equal(new AtUri(RecordUri), activity.Reference.Uri);
        Assert.Equal(s_did, activity.Actor);
        Assert.IsType<ArticleView>(activity.Subject.View);
        Assert.Equal(typeof(AtmosphereTimelineV2FeedItem), feed[1].GetType());
        Assert.Equal("app.bsky.unspecced.getAtmosphereTimelineV2#futureItem", feed[1].ExtensionData!["$type"].GetString());

        View[] relatedViews = [.. result.Result.RelatedViews];
        Assert.Equal(2, relatedViews.Length);
        Assert.IsType<GalleryView>(relatedViews[0]);
        Assert.Equal("app.bsky.embed.external#viewFuture", relatedViews[1].ExtensionData!["$type"].GetString());
    }

    [ExcludeFromCodeCoverage]
    private sealed class CapturedRequest
    {
        public string Method { get; set; } = string.Empty;

        public string QueryString { get; set; } = string.Empty;

        public string Labelers { get; set; } = string.Empty;

        public string Proxy { get; set; } = string.Empty;

        public string Body { get; set; } = string.Empty;
    }
}
