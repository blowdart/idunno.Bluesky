// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;

using idunno.AtProto;
using idunno.Bluesky.Feed;
using idunno.Bluesky.Graph;
using idunno.Bluesky.Unspecced;
using idunno.Bluesky.Unspecced.Model;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace idunno.Bluesky.Integration.Test;

#pragma warning disable BSKYUnspecced

[ExcludeFromCodeCoverage]
public class RecommendationEndpointTests
{
    private const string SyntheticFeed = """
        {
            "uri":"at://did:plc:test/app.bsky.feed.generator/test",
            "cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu",
            "did":"did:web:feeds.example.com",
            "creator":{"did":"did:plc:test","handle":"test.invalid"},
            "displayName":"Synthetic feed",
            "indexedAt":"2026-01-01T00:00:00Z"
        }
        """;

    private const string SyntheticStarterPack = """
        {
            "uri":"at://did:plc:test/app.bsky.graph.starterpack/test",
            "cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu",
            "record":{
                "$type":"app.bsky.graph.starterpack",
                "name":"Synthetic starter pack.",
                "list":"at://did:plc:test/app.bsky.graph.list/test",
                "createdAt":"2026-01-01T00:00:00Z"
            },
            "creator":{"did":"did:plc:test","handle":"test.invalid"},
            "indexedAt":"2026-01-01T00:00:00Z",
            "list":{
                "uri":"at://did:plc:test/app.bsky.graph.list/test",
                "cid":"bafyreiaxqkvwjv5y45xq7huunf6mjvh7tf6ls44imkgjkqi3uthn57vjxu",
                "name":"Synthetic list",
                "purpose":"app.bsky.graph.defs#curatelist"
            },
            "listItemsSample":[],
            "feeds":[]
        }
        """;

    [Fact]
    public async Task OnboardingStarterPacksPreserveRecommendationIdentifier()
    {
        using TestServer server = CreateServer(
            "/xrpc/app.bsky.unspecced.getOnboardingSuggestedStarterPacks",
            $$"""{"starterPacks":[{{SyntheticStarterPack}}],"recIdStr":"onboarding-rec"}""",
            request => Assert.Equal("5", request.Query["limit"].ToString()));
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<RecommendationReadOnlyCollection<StarterPackView>> result =
            await agent.GetOnboardingSuggestedStarterPacks(
                limit: 5,
                cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("onboarding-rec", result.Result.RecommendationId);
        Assert.Single(result.Result);
        Assert.NotNull(BlueskyServer.BlueskyJsonSerializerOptions.GetTypeInfo(typeof(GetSuggestedStarterPacksResponse)));
    }

    [Theory]
    [InlineData(1, true)]
    [InlineData(25, false)]
    public async Task UnspeccedSuggestedFeedsPreserveRecommendationIdentifier(int limit, bool includeRecommendationId)
    {
        string recommendationId = includeRecommendationId ? ",\"recIdStr\":\"feed-rec\"" : string.Empty;
        using TestServer server = CreateServer(
            "/xrpc/app.bsky.unspecced.getSuggestedFeeds",
            $$"""{"feeds":[{{SyntheticFeed}},null]{{recommendationId}}}""",
            request => Assert.Equal(limit.ToString(System.Globalization.CultureInfo.InvariantCulture), request.Query["limit"].ToString()));
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<RecommendationReadOnlyCollection<GeneratorView>> result =
            await agent.GetSuggestedFeedsWithRecommendation(
                limit: limit,
                cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(includeRecommendationId ? "feed-rec" : null, result.Result.RecommendationId);
        Assert.Equal("at://did:plc:test/app.bsky.feed.generator/test", Assert.Single(result.Result).Uri.ToString());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(26)]
    public async Task UnspeccedSuggestedFeedsRejectOutOfRangeLimits(int limit)
    {
        using TestServer server = CreateServer("/xrpc/app.bsky.unspecced.getSuggestedFeeds", """{"feeds":[]}""");
        using BlueskyAgent agent = CreateAgent(server);
        using HttpClient client = server.CreateClient();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            agent.GetSuggestedFeedsWithRecommendation(limit: limit, cancellationToken: TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            BlueskyServer.GetSuggestedFeedsWithRecommendation(
                limit: limit,
                service: TestServerBuilder.DefaultUri,
                accessCredentials: null,
                httpClient: client,
                cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UnspeccedSuggestedFeedsOmitDefaultLimitAndPreserveErrors()
    {
        using TestServer server = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            Assert.Equal("/xrpc/app.bsky.unspecced.getSuggestedFeeds", context.Request.Path.ToString());
            Assert.Empty(context.Request.Query);
            context.Response.StatusCode = (int)HttpStatusCode.BadRequest;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(
                """{"error":"InvalidRequest","message":"Synthetic error"}""",
                TestContext.Current.CancellationToken);
        });
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<RecommendationReadOnlyCollection<GeneratorView>> result =
            await agent.GetSuggestedFeedsWithRecommendation(cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal(HttpStatusCode.BadRequest, result.StatusCode);
        Assert.Equal("InvalidRequest", result.AtErrorDetail?.Error);
    }

    [Theory]
    [InlineData("/xrpc/app.bsky.unspecced.getOnboardingSuggestedStarterPacksSkeleton", "starterPacks")]
    [InlineData("/xrpc/app.bsky.unspecced.getSuggestedFeedsSkeleton", "feeds")]
    [InlineData("/xrpc/app.bsky.unspecced.getSuggestedStarterPacksSkeleton", "starterPacks")]
    public async Task SkeletonEndpointsPreserveRecommendationIdentifierAndQuery(
        string endpoint,
        string collectionName)
    {
        string body = $$"""{"{{collectionName}}":["at://did:plc:test/app.bsky.graph.starterpack/test"],"recIdStr":"skeleton-rec"}""";
        using TestServer server = CreateServer(
            endpoint,
            body,
            request =>
            {
                Assert.Equal("did:plc:test", request.Query["viewer"].ToString());
                Assert.Equal("7", request.Query["limit"].ToString());
            });
        using BlueskyAgent agent = CreateAgent(server);

        Did viewer = new("did:plc:test");
        AtProtoHttpResult<RecommendationReadOnlyCollection<AtUri>> result = endpoint switch
        {
            "/xrpc/app.bsky.unspecced.getOnboardingSuggestedStarterPacksSkeleton" =>
                await agent.GetOnboardingSuggestedStarterPacksSkeleton(viewer, 7, TestContext.Current.CancellationToken),
            "/xrpc/app.bsky.unspecced.getSuggestedFeedsSkeleton" =>
                await agent.GetSuggestedFeedsSkeleton(viewer, 7, TestContext.Current.CancellationToken),
            "/xrpc/app.bsky.unspecced.getSuggestedStarterPacksSkeleton" =>
                await agent.GetSuggestedStarterPacksSkeleton(viewer, 7, TestContext.Current.CancellationToken),
            _ => throw new ArgumentOutOfRangeException(nameof(endpoint))
        };

        Assert.True(result.Succeeded);
        Assert.Equal("skeleton-rec", result.Result.RecommendationId);
        Assert.Equal("at://did:plc:test/app.bsky.graph.starterpack/test", Assert.Single(result.Result).ToString());
        Assert.NotNull(BlueskyServer.BlueskyJsonSerializerOptions.GetTypeInfo(typeof(GetStarterPacksSkeletonResponse)));
        Assert.NotNull(BlueskyServer.BlueskyJsonSerializerOptions.GetTypeInfo(typeof(GetSuggestedFeedsSkeletonResponse)));
    }

    private static BlueskyAgent CreateAgent(TestServer server) =>
        new(new TestHttpClientFactory(server), new BlueskyAgentOptions { PublicAppViewUri = TestServerBuilder.DefaultUri })
        {
            Service = TestServerBuilder.DefaultUri
        };

    private static TestServer CreateServer(string endpoint, string body, Action<HttpRequest>? inspect = null) =>
        TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            Assert.Equal(endpoint, context.Request.Path.ToString());
            inspect?.Invoke(context.Request);
            context.Response.StatusCode = (int)HttpStatusCode.OK;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(body, TestContext.Current.CancellationToken);
        });
}

#pragma warning restore BSKYUnspecced
