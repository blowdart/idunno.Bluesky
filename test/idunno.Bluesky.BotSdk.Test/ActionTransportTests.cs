// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.AtProto.Jetstream.Archive;
using idunno.AtProto.Repo;
using idunno.Bluesky;
using idunno.Bluesky.BotSdk.DataProviders;
using idunno.Bluesky.Feed;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

using Xunit;

namespace idunno.Bluesky.BotSdk.Test;

/// <summary>Verifies actual SDK requests and generated response decoding against an in-memory HTTP server.</summary>
public sealed class ActionTransportTests
{
    /// <summary>Sends the original key and complete payload for each repository action and reads it back without reflection.</summary>
    /// <param name="kind">The repository action kind.</param>
    [Theory]
    [InlineData("reply")]
    [InlineData("like")]
    [InlineData("repost")]
    [InlineData("list-item")]
    public async Task PreservesRepositoryPayloadAndKey(string kind)
    {
        BotAction action = Create(kind);
        string uri = $"at://{TestRecords.BotDid}/{ActionRecords.Collection(kind)}/{action.RecordKey}";
        using Transport transport = new(async request =>
        {
            if (request.RequestUri!.Host == "plc.directory")
            {
                return Json(new
                {
                    id = TestRecords.BotDid,
                    service = new[]
                    {
                        new
                        {
                            id = "#atproto_pds",
                            type = "AtprotoPersonalDataServer",
                            serviceEndpoint = "https://pds.example.test"
                        }
                    }
                });
            }
            if (request.Method == HttpMethod.Post)
            {
                using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                Assert.Equal(action.RecordKey, body.RootElement.GetProperty("rkey").GetString());
                Assert.Equal(ActionRecords.Collection(kind), body.RootElement.GetProperty("collection").GetString());
                using JsonDocument expected = JsonDocument.Parse(action.RecordJson);
                Assert.True(JsonElement.DeepEquals(expected.RootElement, body.RootElement.GetProperty("record")));

                return Json(new { uri, cid = TestRecords.CidValue });
            }
            Assert.Contains("rkey=" + action.RecordKey, request.RequestUri!.Query);
            using JsonDocument payload = JsonDocument.Parse(action.RecordJson);

            return Json(new { uri, cid = TestRecords.CidValue, value = payload.RootElement });
        });
        await transport.AuthenticateAsync();
        Assert.True(transport.Remote.Agent.HasCredentials);
        Assert.Equal(TestRecords.BotDid, transport.Remote.Agent.Did!.ToString());
        BotActionResult created = await transport.Remote.CreateRecordAsync(action, CancellationToken.None);
        Assert.True(created.Succeeded);
        Assert.Equal(uri.ToString(), created.RemoteReference);
        string? found = await transport.Remote.FindRecordAsync(action, CancellationToken.None);
        using JsonDocument actual = JsonDocument.Parse(found!);
        using JsonDocument original = JsonDocument.Parse(action.RecordJson);
        Assert.True(JsonElement.DeepEquals(original.RootElement, actual.RootElement));
    }

    /// <summary>Finds a bookmark on a later page even when its post is no longer available in AppView.</summary>
    [Fact]
    public async Task ScansBookmarkPagesIncludingUnavailablePosts()
    {
        BotAction action = Create("bookmark");
        int requests = 0;
        using Transport transport = new(request =>
        {
            requests++;
            bool later = request.RequestUri!.Query.Contains("cursor=next", StringComparison.Ordinal);
            object[] bookmarks = later
                ? [new
                {
                    subject = new { uri = action.SourceUri, cid = TestRecords.CidValue },
                    item = new Dictionary<string, object>
                    {
                        ["$type"] = "app.bsky.feed.defs#notFoundPost",
                        ["uri"] = action.SourceUri,
                        ["notFound"] = true
                    }
                }]
                : [];

            return Task.FromResult(Json(new { bookmarks, cursor = later ? null : "next" }));
        });
        await transport.AuthenticateAsync();
        Assert.True(await transport.Remote.HasBookmarkAsync(action.SourceUri, CancellationToken.None));
        Assert.Equal(2, requests);
    }

    /// <summary>Refuses to report bookmark absence when a later page fails or repeats its cursor.</summary>
    /// <param name="repeatCursor">A value indicating whether the server repeats a cursor rather than failing.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncompleteBookmarkScanCannotAuthorizeWrite(bool repeatCursor)
    {
        int requests = 0;
        using Transport transport = new(_ =>
        {
            requests++;
            if (requests > 1 && !repeatCursor)
            {
                return Task.FromResult(Json(new { error = "InternalServerError" }, HttpStatusCode.ServiceUnavailable));
            }

            return Task.FromResult(Json(new { bookmarks = Array.Empty<object>(), cursor = "next" }));
        });
        await transport.AuthenticateAsync();
        if (repeatCursor)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                transport.Remote.HasBookmarkAsync(TestRecords.Work().SourceUri, CancellationToken.None));
        }
        else
        {
            await Assert.ThrowsAsync<RemoteFailureException>(() =>
                transport.Remote.HasBookmarkAsync(TestRecords.Work().SourceUri, CancellationToken.None));
        }
    }

    /// <summary>Checks unsuccessful bookmark creation responses instead of assuming an empty result means success.</summary>
    [Fact]
    public async Task BookmarkCreateChecksServerResult()
    {
        using Transport transport = new(_ =>
            Task.FromResult(Json(new { error = "InvalidRequest", message = "rejected" }, HttpStatusCode.BadRequest)));
        await transport.AuthenticateAsync();
        await Assert.ThrowsAsync<RemoteFailureException>(() =>
            transport.Remote.CreateBookmarkAsync(Source(), CancellationToken.None));
    }

    /// <summary>Schedules the original action for reconciliation after an expired credential is successfully refreshed.</summary>
    /// <param name="statusCode">The original resource endpoint's expired-token response status.</param>
    /// <param name="target">Whether the failing operation is the target lookup instead of a bookmark write.</param>
    [Theory]
    [InlineData(400, false)]
    [InlineData(401, false)]
    [InlineData(400, true)]
    [InlineData(401, true)]
    public async Task ExpiredActionIsRetryableAfterSuccessfulCredentialRefresh(int statusCode, bool target)
    {
        int resourceRequests = 0;
        int refreshRequests = 0;
        using Transport transport = new(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/xrpc/com.atproto.server.refreshSession")
            {
                refreshRequests++;
                return Task.FromResult(Json(new
                {
                    accessJwt = "rotated-opaque-access",
                    refreshJwt = "rotated-refresh",
                    handle = "bot.example.test",
                    did = TestRecords.BotDid
                }));
            }

            resourceRequests++;
            return Task.FromResult(Json(new { error = "ExpiredToken" }, (HttpStatusCode)statusCode));
        });
        await transport.AuthenticateAsync();

        RemoteFailureException failure = await Assert.ThrowsAsync<RemoteFailureException>(() => target
            ? transport.Remote.TargetAsync(Source().Uri, CancellationToken.None)
            : transport.Remote.CreateBookmarkAsync(Source(), CancellationToken.None));

        Assert.True(failure.Retryable);
        Assert.Equal((HttpStatusCode)statusCode, failure.Status);
        Assert.Equal(1, resourceRequests);
        Assert.Equal(1, refreshRequests);
    }

    /// <summary>Does not schedule another request when the refresh token may already have been consumed.</summary>
    /// <param name="target">Whether the failing operation is the target lookup instead of a bookmark write.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AmbiguousCredentialRefreshDoesNotScheduleAnotherActionAttempt(bool target)
    {
        int resourceRequests = 0;
        int refreshRequests = 0;
        using Transport transport = new(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/xrpc/com.atproto.server.refreshSession")
            {
                refreshRequests++;
                return Task.FromResult(Json(new { error = "UpstreamFailure" }, HttpStatusCode.ServiceUnavailable));
            }

            resourceRequests++;
            return Task.FromResult(Json(new { error = "ExpiredToken" }, HttpStatusCode.Unauthorized));
        });
        await transport.AuthenticateAsync();

        RemoteFailureException failure = await Assert.ThrowsAsync<RemoteFailureException>(() => target
            ? transport.Remote.TargetAsync(Source().Uri, CancellationToken.None)
            : transport.Remote.CreateBookmarkAsync(Source(), CancellationToken.None));

        Assert.False(failure.Retryable);
        Assert.Equal(HttpStatusCode.Unauthorized, failure.Status);
        Assert.Contains(nameof(CredentialRefreshStatus.OutcomeUnknown), failure.Message, StringComparison.Ordinal);
        Assert.Equal(1, resourceRequests);
        Assert.Equal(1, refreshRequests);
    }

    /// <summary>Retains stored bot credentials for a rejected refresh unless the server identifies the refresh token as invalid.</summary>
    /// <param name="statusCode">The token endpoint's HTTP status.</param>
    /// <param name="error">The token endpoint's protocol error.</param>
    /// <param name="invalidToken">Whether the error establishes that the saved refresh token is unusable.</param>
    /// <param name="liveSession">Whether the agent has an expired live session instead of restoring from storage.</param>
    [Theory]
    [InlineData(429, "RateLimitExceeded", false, false)]
    [InlineData(400, "InvalidRequest", false, false)]
    [InlineData(401, "InvalidToken", true, false)]
    [InlineData(401, "ExpiredToken", true, false)]
    [InlineData(429, "RateLimitExceeded", false, true)]
    [InlineData(401, "InvalidToken", true, true)]
    public async Task RejectedBotRefreshOnlyRemovesExplicitlyInvalidCredentials(
        int statusCode,
        string error,
        bool invalidToken,
        bool liveSession)
    {
        BotOptions options = TestRecords.Options();
        options.Handle = "bot.example.test";
        options.AppPassword = "test-password";
        FakeTimeProvider time = new(TestRecords.Start);
        InMemoryDatabaseProvider database = new(options, time, NullLogger<InMemoryDatabaseProvider>.Instance);
        await database.InitializeAsync(CancellationToken.None);
        await database.AcquireOrRenewAsync(CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(40));
        CredentialVault vault = new(options);
        AccessCredentials credentials = new(
            service: new Uri("https://pds.example.test"),
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: "opaque-access-token",
            refreshToken: "saved-refresh-token",
            did: new Did(TestRecords.BotDid),
            expiresOn: DateTimeOffset.UnixEpoch);
        byte[] saved = vault.Encrypt(credentials);
        await database.SaveCredentialsAsync(saved, CancellationToken.None);
        int refreshRequests = 0;
        int loginRequests = 0;
        using Handler handler = new(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/xrpc/com.atproto.server.refreshSession")
            {
                refreshRequests++;
                return Task.FromResult(Json(new { error }, (HttpStatusCode)statusCode));
            }

            loginRequests++;
            return Task.FromResult(Json(new { error = "InvalidRequest" }, HttpStatusCode.BadRequest));
        });
        BlueskyAgent agent = new(new FixtureClientFactory(handler), new BlueskyAgentOptions { EnableBackgroundTokenRefresh = false });
        using BlueskySession session = new(
            agent: agent,
            database: database,
            vault: vault,
            options: options,
            logger: NullLogger<BlueskySession>.Instance);
        if (liveSession)
        {
            Assert.True(await agent.Login(credentials, CancellationToken.None));
        }

        if (invalidToken && !liveSession)
        {
            await Assert.ThrowsAsync<RemoteFailureException>(() => session.AuthenticateAsync(CancellationToken.None));
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => session.AuthenticateAsync(CancellationToken.None));
        }

        byte[]? remaining = await database.LoadCredentialsAsync(CancellationToken.None);
        if (invalidToken)
        {
            Assert.Null(remaining);
        }
        else
        {
            Assert.Equal(saved, remaining);
        }
        Assert.Equal(1, refreshRequests);
        Assert.Equal(invalidToken && !liveSession ? 1 : 0, loginRequests);
    }

    /// <summary>Rejects a restored refresh which the server issues for an account other than Bot:Did before the agent holds that account's credentials.</summary>
    [Fact]
    public async Task RestoredBotRefreshForAnotherAccountIsRejectedBeforeTheAgentHoldsIt()
    {
        BotOptions options = TestRecords.Options();
        options.Handle = "bot.example.test";
        options.AppPassword = "test-password";
        FakeTimeProvider time = new(TestRecords.Start);
        InMemoryDatabaseProvider database = new(options, time, NullLogger<InMemoryDatabaseProvider>.Instance);
        await database.InitializeAsync(CancellationToken.None);
        await database.AcquireOrRenewAsync(CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(40));
        CredentialVault vault = new(options);
        AccessCredentials credentials = new(
            service: new Uri("https://pds.example.test"),
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: "opaque-access-token",
            refreshToken: "saved-refresh-token",
            did: new Did(TestRecords.BotDid),
            expiresOn: DateTimeOffset.UnixEpoch);
        byte[] saved = vault.Encrypt(credentials);
        await database.SaveCredentialsAsync(saved, CancellationToken.None);
        int refreshRequests = 0;
        int loginRequests = 0;
        using Handler handler = new(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/xrpc/com.atproto.server.refreshSession")
            {
                refreshRequests++;
                return Task.FromResult(Json(new
                {
                    accessJwt = "other-opaque-access",
                    refreshJwt = "other-refresh",
                    handle = "other.example.test",
                    did = TestRecords.AuthorDid
                }));
            }

            loginRequests++;
            return Task.FromResult(Json(new { error = "InvalidRequest" }, HttpStatusCode.BadRequest));
        });
        BlueskyAgent agent = new(new FixtureClientFactory(handler), new BlueskyAgentOptions { EnableBackgroundTokenRefresh = false });
        using BlueskySession session = new(
            agent: agent,
            database: database,
            vault: vault,
            options: options,
            logger: NullLogger<BlueskySession>.Instance);

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() => session.AuthenticateAsync(CancellationToken.None));

        Assert.False(agent.HasCredentials);
        Assert.Contains(nameof(CredentialRefreshStatus.InvalidResponse), failure.Message, StringComparison.Ordinal);
        Assert.Equal(saved, await database.LoadCredentialsAsync(CancellationToken.None));
        Assert.Equal(1, refreshRequests);
        Assert.Equal(0, loginRequests);
    }

    /// <summary>Finds manual author membership on a later page of an owned curation list.</summary>
    [Fact]
    public async Task ScansListMembershipPages()
    {
        AtUri list = new($"at://{TestRecords.BotDid}/app.bsky.graph.list/example");
        Did author = new(TestRecords.Work().SourceDid);
        string membership = $"at://{TestRecords.BotDid}/app.bsky.graph.listitem/manual";
        int requests = 0;
        using Transport transport = new(request =>
        {
            requests++;
            bool later = request.RequestUri!.Query.Contains("cursor=next", StringComparison.Ordinal);
            object[] items = later
                ? [new { uri = membership, subject = new { did = author.ToString(), handle = "author.example.test" } }]
                : [];

            return Task.FromResult(ListPage(list, items, later ? null : "next"));
        });
        await transport.AuthenticateAsync();
        Assert.Equal(membership, await transport.Remote.FindListMemberAsync(list, author, CancellationToken.None));
        Assert.Equal(2, requests);
    }

    /// <summary>Refuses to infer absent author membership after a failed page or a pagination loop.</summary>
    /// <param name="repeatCursor">Whether a later page repeats its cursor instead of failing.</param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task IncompleteListScanCannotAuthorizeWrite(bool repeatCursor)
    {
        AtUri list = new($"at://{TestRecords.BotDid}/app.bsky.graph.list/example");
        int requests = 0;
        using Transport transport = new(_ =>
        {
            requests++;

            return Task.FromResult(requests > 1 && !repeatCursor
                ? Json(new { error = "InternalServerError" }, HttpStatusCode.ServiceUnavailable)
                : ListPage(list, [], "next"));
        });
        await transport.AuthenticateAsync();
        if (repeatCursor)
        {
            await Assert.ThrowsAsync<InvalidDataException>(() =>
                transport.Remote.FindListMemberAsync(list, new Did(TestRecords.Work().SourceDid), CancellationToken.None));
        }
        else
        {
            await Assert.ThrowsAsync<RemoteFailureException>(() =>
                transport.Remote.FindListMemberAsync(list, new Did(TestRecords.Work().SourceDid), CancellationToken.None));
        }
        Assert.Equal(2, requests);
    }

    /// <summary>Rejects another account's list before making any HTTP request.</summary>
    [Fact]
    public async Task RejectsUnownedAuthorList()
    {
        using Transport transport = new(_ => throw new InvalidOperationException("An unowned list must not be requested."));
        await transport.AuthenticateAsync();
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            transport.Remote.FindListMemberAsync(
                new AtUri($"at://{TestRecords.Work().SourceDid}/app.bsky.graph.list/example"),
                new Did(TestRecords.Work().SourceDid),
                CancellationToken.None));
        Assert.Contains("owned by the bot", error.Message);
    }

    /// <summary>Rejects moderation and reference lists rather than changing account moderation behavior.</summary>
    /// <param name="purpose">The non-curation list purpose returned by AppView.</param>
    [Theory]
    [InlineData("app.bsky.graph.defs#modlist")]
    [InlineData("app.bsky.graph.defs#referencelist")]
    public async Task RejectsNonCurationAuthorList(string purpose)
    {
        AtUri list = new($"at://{TestRecords.BotDid}/app.bsky.graph.list/example");
        using Transport transport = new(_ => Task.FromResult(ListPage(list, [], null, purpose)));
        await transport.AuthenticateAsync();
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            transport.Remote.FindListMemberAsync(list, new Did(TestRecords.Work().SourceDid), CancellationToken.None));
        Assert.Contains("curation list", error.Message);
    }

    /// <summary>Reports a successful empty authenticated post lookup as an unavailable target rather than a remote failure.</summary>
    [Fact]
    public async Task EmptyTargetLookupIsUnavailable()
    {
        using Transport transport = new(request =>
        {
            Assert.EndsWith("/xrpc/app.bsky.feed.getPosts", request.RequestUri!.AbsolutePath, StringComparison.Ordinal);

            return Task.FromResult(Json(new { posts = Array.Empty<object>() }));
        });
        await transport.AuthenticateAsync();

        Assert.Null(await transport.Remote.TargetAsync(TestRecords.Work().SourceUri, CancellationToken.None));
    }

    /// <summary>Keeps the existing indexing-lag retry classification for explicit missing-target errors.</summary>
    /// <param name="status">The unsuccessful lookup status.</param>
    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.NotFound)]
    public async Task MissingTargetErrorRemainsRetryable(HttpStatusCode status)
    {
        using Transport transport = new(_ =>
            Task.FromResult(Json(new { error = "NotFound", message = "Post not found" }, status)));
        await transport.AuthenticateAsync();

        RemoteFailureException failure = await Assert.ThrowsAsync<RemoteFailureException>(() =>
            transport.Remote.TargetAsync(TestRecords.Work().SourceUri, CancellationToken.None));
        Assert.Equal(status, failure.Status);
        Assert.True(failure.Retryable);
    }

    /// <summary>
    /// Completes a queued reply as not sent when its parent or thread root lookup returns an empty HTTP 200 view,
    /// then sends the next queued action instead of stopping the sender.
    /// </summary>
    /// <param name="unavailable">Which reply reference the authenticated AppView omits.</param>
    [Theory]
    [InlineData("parent")]
    [InlineData("root")]
    public async Task SenderContinuesAfterReplyTargetIsUnavailable(string unavailable)
    {
        FakeTimeProvider time = new(TestRecords.Start);
        BotOptions options = TestRecords.Options();
        options.DeveloperMode = false;
        InMemoryDatabaseProvider database = new(options, time, NullLogger<InMemoryDatabaseProvider>.Instance);
        await database.InitializeAsync(CancellationToken.None);
        await database.AcquireOrRenewAsync(CancellationToken.None);
        time.Advance(TimeSpan.FromSeconds(40));
        await database.LoadStateAsync(CancellationToken.None);
        await database.SaveRequestAsync(new SnapshotRequest { AfterSeq = 10 }, CancellationToken.None);

        StrongReference parent = Source();
        StrongReference root = new(
            new AtUri($"at://{TestRecords.AuthorDid}/app.bsky.feed.post/3mjfhkjsshs1q"),
            new Cid(TestRecords.CidValue));
        StrongReference visible = new(
            new AtUri($"at://{TestRecords.AuthorDid}/app.bsky.feed.post/3mjfhkjsshs3q"),
            new Cid(TestRecords.CidValue));
        BotAction reply = TestRecords.Work(new ReplyReferences(parent, root));
        BotAction like = BotActions.Like(visible, 12, TestRecords.Start);
        await database.HandleAsync(11, [reply], null, CancellationToken.None);
        await database.HandleAsync(12, [like], null, CancellationToken.None);
        AtUri hidden = unavailable == "parent" ? parent.Uri : root.Uri;
        List<string> lookups = [];
        List<string> writes = [];

        using Transport transport = new(
            async request =>
            {
                string path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/xrpc/app.bsky.feed.getPosts", StringComparison.Ordinal))
                {
                    string requested = Uri.UnescapeDataString(request.RequestUri.Query.Split("uris=")[1].Split('&')[0]);
                    lookups.Add(requested);

                    return requested == hidden.ToString()
                        ? Json(new { posts = Array.Empty<object>() })
                        : Json(new { posts = new[] { PostView(requested) } });
                }
                if (path.EndsWith("/xrpc/com.atproto.repo.createRecord", StringComparison.Ordinal))
                {
                    using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync());
                    string collection = body.RootElement.GetProperty("collection").GetString()!;
                    string key = body.RootElement.GetProperty("rkey").GetString()!;
                    writes.Add(collection);

                    return Json(new { uri = $"at://{TestRecords.BotDid}/{collection}/{key}", cid = TestRecords.CidValue });
                }

                throw new InvalidOperationException($"Unexpected request to {request.RequestUri}.");
            },
            database,
            options);
        await transport.AuthenticateAsync();
        WorkerHealth health = new(time);
        using Ownership ownership = new();
        using SenderWorker sender = new(
            database: database,
            ownership: ownership,
            options: options,
            dispatcher: new ActionDispatcher(
                database,
                options,
                NullLogger<ActionDispatcher>.Instance,
                new ActionStatistics(TestRecords.Start),
                TestRecords.Handlers()),
            health: health,
            httpClientFactory: new BotHttpClientFactory(transport.ClientFactory),
            vault: new CredentialVault(options),
            loggerFactory: NullLoggerFactory.Instance,
            logger: NullLogger<SenderWorker>.Instance,
            time: time);

        // Request shutdown up front: each iteration still processes its work with the active token, and
        // only its final idle wait observes shutdown. Any escaped action failure surfaces instead.
        using CancellationTokenSource stopping = new();
        await stopping.CancelAsync();
        for (int iteration = 0; iteration < 2; iteration++)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sender.ProcessIterationAsync(
                session: transport.Session,
                remote: transport.Remote,
                nextPrune: time.GetUtcNow().AddHours(1),
                stoppingToken: stopping.Token,
                leaseToken: CancellationToken.None,
                activeToken: CancellationToken.None));

            BotOperationalSnapshot snapshot = await database.GetOperationalSnapshotAsync(CancellationToken.None);
            Assert.Equal(1, snapshot.RejectedActions);
            Assert.Equal(iteration, snapshot.SentActions);
            Assert.Equal(1 - iteration, snapshot.PendingActions);
            Assert.Equal(0, snapshot.UncertainActions);
        }

        Assert.Equal(["app.bsky.feed.like"], writes);
        Assert.Contains(hidden.ToString(), lookups);
        Assert.Equal(visible.Uri.ToString(), lookups[^1]);
        Assert.Null(await database.NextWorkAsync(CancellationToken.None));
    }

    /// <summary>Builds a minimal AppView post view for a visible synthetic target.</summary>
    /// <param name="uri">The requested post URI.</param>
    /// <returns>The synthetic post view body.</returns>
    private static object PostView(string uri) => new
    {
        uri,
        cid = TestRecords.CidValue,
        author = new { did = TestRecords.AuthorDid, handle = "author.example.test" },
        record = new Dictionary<string, object>
        {
            ["$type"] = "app.bsky.feed.post",
            ["text"] = "Example post",
            ["createdAt"] = TestRecords.Start
        },
        indexedAt = TestRecords.Start,
        viewer = new { }
    };

    /// <summary>Produces a realistic list response for generated SDK decoding without real network access.</summary>
    /// <param name="list">The requested list URI.</param>
    /// <param name="items">The memberships returned on this page.</param>
    /// <param name="cursor">The continuation cursor, if another page exists.</param>
    /// <param name="purpose">The list purpose, defaulting to curation.</param>
    /// <returns>The synthetic successful HTTP response.</returns>
    private static HttpResponseMessage ListPage(
        AtUri list,
        object[] items,
        string? cursor,
        string purpose = "app.bsky.graph.defs#curatelist")
    {
        Dictionary<string, object> page = new()
        {
            ["list"] = new
            {
                uri = list.ToString(),
                cid = TestRecords.CidValue,
                creator = new { did = TestRecords.BotDid, handle = "bot.example.test" },
                name = "Example",
                purpose,
                indexedAt = TestRecords.Start
            },
            ["items"] = items
        };
        if (cursor is not null)
        {
            page["cursor"] = cursor;
        }

        return Json(page);
    }

    /// <summary>Builds complete saved intent for a built-in transport test.</summary>
    /// <param name="kind">The built-in action kind.</param>
    /// <returns>The stable test action.</returns>
    private static BotAction Create(string kind) => kind switch
    {
        "reply" => TestRecords.Work(),
        "like" => BotActions.Like(Source(), 11, TestRecords.Start),
        "repost" => BotActions.Repost(Source(), 11, TestRecords.Start),
        "bookmark" => BotActions.Bookmark(Source(), 11),
        "list-item" => BotActions.AddAuthorToList(
            Source(),
            11,
            new AtUri($"at://{TestRecords.BotDid}/app.bsky.graph.list/example"),
            TestRecords.Start),
        _ => throw new ArgumentException("Unknown test kind.", nameof(kind))
    };

    /// <summary>Constructs the source's exact URI and CID without fetching a real post.</summary>
    /// <returns>The synthetic source reference.</returns>
    private static StrongReference Source() => new(
        TestRecords.Work().SourceUri,
        new Cid(TestRecords.CidValue));

    /// <summary>Encodes a synthetic SDK server response using test-only reflection serialization.</summary>
    /// <param name="value">The synthetic response body.</param>
    /// <param name="status">The HTTP result status.</param>
    /// <returns>The in-memory response owned by the caller.</returns>
    private static HttpResponseMessage Json(object value, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(JsonSerializer.Serialize(value), Encoding.UTF8, "application/json")
        };

    /// <summary>Owns an authenticated SDK agent with synthetic credentials and an in-memory HTTP transport.</summary>
    private sealed class Transport : IDisposable
    {
        private readonly Handler _handler;
        public BlueskySession Session { get; }
        public BlueskyActionRemote Remote { get; }
        public IHttpClientFactory ClientFactory { get; }

        /// <summary>Initializes a new instance of the transport fixture without opening storage or network connections.</summary>
        /// <param name="send">The synthetic server response callback.</param>
        /// <param name="database">The provider shared with a sender under test, or <see langword="null"/> for an unused one.</param>
        /// <param name="options">The bot options shared with a sender under test, or <see langword="null"/> for defaults.</param>
        public Transport(
            Func<HttpRequestMessage, Task<HttpResponseMessage>> send,
            IDatabaseProvider? database = null,
            BotOptions? options = null)
        {
            _handler = new Handler(send);
            options ??= TestRecords.Options();
            ClientFactory = new FixtureClientFactory(_handler);
            BlueskyAgent agent = new(ClientFactory, new BlueskyAgentOptions
            {
                EnableBackgroundTokenRefresh = false
            });
            Session = new BlueskySession(
                agent,
                database ?? new SqliteDatabaseProvider(
                    "Data Source=unused-transport-test.db",
                    options,
                    TimeProvider.System,
                    NullLogger<SqliteDatabaseProvider>.Instance),
                new CredentialVault(options),
                options,
                NullLogger<BlueskySession>.Instance);
            Remote = new BlueskyActionRemote(
                Session,
                options,
                ClientFactory);
        }

        public async Task AuthenticateAsync()
        {
            AccessCredentials credentials = new(
                new Uri("https://pds.example.test"),
                AuthenticationType.UsernamePassword,
                "opaque-access-token",
                "synthetic-refresh-token",
                new Did(TestRecords.BotDid));
            await Session.Agent.Login(credentials);
        }

        public void Dispose()
        {
            Session.Dispose();
            _handler.Dispose();
        }
    }

    /// <summary>Routes HTTP requests to the test callback rather than the network.</summary>
    /// <param name="send">The in-memory server response callback.</param>
    private sealed class Handler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            send(request);
    }

    /// <summary>Shares the fixture-owned transport across SDK clients without disposing it prematurely.</summary>
    /// <param name="handler">The fixture-owned HTTP handler.</param>
    private sealed class FixtureClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }
}
