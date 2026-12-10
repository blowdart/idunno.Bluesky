// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Chat;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace idunno.Bluesky.Integration.Test;

[ExcludeFromCodeCoverage]
public class ChatDefectTests
{
    private const string ConversationJson = """{"id":"convo-1","rev":"rev-1","members":[],"muted":false,"unreadCount":0}""";

    private static readonly Did s_did = new("did:plc:hfgp6pj3akhqxntgqwramlbg");

    private static AccessCredentials CreateCredentials() => new(
        service: TestServerBuilder.DefaultUri,
        authenticationType: AuthenticationType.UsernamePassword,
        accessToken: JwtBuilder.CreateJwt(s_did, TestServerBuilder.DefaultUri.ToString()),
        refreshToken: "refreshToken");

    private static TestServer CreateServer(string path, string responseBody, Action<JsonElement>? inspectBody = null) =>
        TestServerBuilder.CreateServer(
            TestServerBuilder.DefaultUri,
            async context =>
            {
                if (context.Request.Path != path)
                {
                    context.Response.StatusCode = (int)HttpStatusCode.NotFound;
                    return;
                }

                if (inspectBody is not null)
                {
                    using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: TestContext.Current.CancellationToken);
                    inspectBody(body.RootElement);
                }

                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(responseBody, TestContext.Current.CancellationToken);
            });

    private static BlueskyAgent CreateAgent(TestServer server) =>
        new(new TestHttpClientFactory(server)) { Credentials = CreateCredentials(), Service = TestServerBuilder.DefaultUri };

    [Fact]
    public async Task EnableJoinGroupLinkSerializesTheRequestAndParsesTheJoinLink()
    {
        string? sentConversationId = null;
        using TestServer server = CreateServer(
            "/xrpc/chat.bsky.group.enableJoinLink",
            """{"joinLink":{"code":"abc","enabledStatus":"enabled","requireApproval":false,"joinRule":"anyone","createdAt":"2026-01-01T00:00:00Z"}}""",
            body => sentConversationId = body.GetProperty("convoId").GetString());
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<Chat.Group.Model.EnableJoinLinkResponse> result = await agent.EnableJoinGroupLink("convo-1", TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("convo-1", sentConversationId);
        Assert.Equal("abc", result.Result.JoinLink.Code);
    }

    [Fact]
    public async Task RejectJoinGroupRequestSerializesTheRequest()
    {
        JsonElement? sent = null;
        using TestServer server = CreateServer(
            "/xrpc/chat.bsky.group.rejectJoinRequest",
            "{}",
            body => sent = body.Clone());
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<EmptyResponse> result = await agent.RejectJoinGroupRequest("convo-1", s_did, TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("convo-1", sent!.Value.GetProperty("convoId").GetString());
        Assert.Equal(s_did.ToString(), sent.Value.GetProperty("member").GetString());
    }

    [Fact]
    public async Task UpdateJoinGroupRequestsReadSerializesTheRequest()
    {
        string? sentConversationId = null;
        using TestServer server = CreateServer(
            "/xrpc/chat.bsky.group.updateJoinRequestsRead",
            "{}",
            body => sentConversationId = body.GetProperty("convoId").GetString());
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<EmptyResponse> result = await agent.UpdateJoinGroupRequestsRead("convo-1", TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("convo-1", sentConversationId);
    }

    [Theory]
    [InlineData(true, "{}")]
    [InlineData(true, """{"convo":null}""")]
    [InlineData(false, "{}")]
    [InlineData(false, """{"convo":null}""")]
    public async Task LockAndUnlockConversationRejectAResponseWithoutAConversation(bool lockConversation, string responseBody)
    {
        string path = lockConversation ? "/xrpc/chat.bsky.convo.lockConvo" : "/xrpc/chat.bsky.convo.unlockConvo";
        using TestServer server = CreateServer(path, responseBody);
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<ConversationView> result = lockConversation
            ? await agent.LockConversation("convo-1", TestContext.Current.CancellationToken)
            : await agent.UnlockConversation("convo-1", TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal("InvalidResponse", result.AtErrorDetail?.Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LockAndUnlockConversationReturnTheConversation(bool lockConversation)
    {
        string path = lockConversation ? "/xrpc/chat.bsky.convo.lockConvo" : "/xrpc/chat.bsky.convo.unlockConvo";
        using TestServer server = CreateServer(path, $$"""{"convo":{{ConversationJson}}}""");
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<ConversationView> result = lockConversation
            ? await agent.LockConversation("convo-1", TestContext.Current.CancellationToken)
            : await agent.UnlockConversation("convo-1", TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal("convo-1", result.Result.Id);
    }

    [Fact]
    public async Task GetConversationLogPreservesUnknownEntriesWithoutConversationIdOrRevision()
    {
        using TestServer server = CreateServer(
            "/xrpc/chat.bsky.convo.getLog",
            """{"logs":[{"$type":"chat.bsky.convo.defs#logFuture","futureField":1},{"$type":"chat.bsky.convo.defs#logFuture","convoId":"convo-1","rev":"rev-2"}]}""");
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<Logs> result = await agent.GetConversationLog(cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        LogBase[] logs = [.. result.Result];
        Assert.Equal(2, logs.Length);
        Assert.Equal(typeof(LogBase), logs[0].GetType());
        Assert.Equal(string.Empty, logs[0].ConversationId);
        Assert.Equal("chat.bsky.convo.defs#logFuture", logs[0].ExtensionData!["$type"].GetString());
        Assert.Equal(1, logs[0].ExtensionData!["futureField"].GetInt32());
        using JsonDocument serialized = JsonDocument.Parse(JsonSerializer.Serialize(logs[0], BlueskyJsonSerializerOptions.Default));
        Assert.False(serialized.RootElement.TryGetProperty("convoId", out _));
        Assert.False(serialized.RootElement.TryGetProperty("rev", out _));
        Assert.Equal("convo-1", logs[1].ConversationId);
        Assert.Equal("rev-2", logs[1].Revision);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetConversationLogInfersTheSystemMessageViewWhenTheReferencedMessageHasNoType(bool includeType)
    {
        string type = includeType ? "\"$type\":\"chat.bsky.convo.defs#systemMessageView\"," : string.Empty;
        using TestServer server = CreateServer(
            "/xrpc/chat.bsky.convo.getLog",
            """{"logs":[{"$type":"chat.bsky.convo.defs#logLockConvo","convoId":"convo-1","rev":"rev-1","relatedProfiles":[],"message":{"""
                + type
                + "\"id\":\"m1\",\"rev\":\"rev-1\",\"sentAt\":\"2026-01-01T00:00:00Z\""
                + ""","data":{"$type":"chat.bsky.convo.defs#systemMessageDataLockConvo","lockedBy":{"did":"did:plc:hfgp6pj3akhqxntgqwramlbg"}}}}]}""");
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<Logs> result = await agent.GetConversationLog(cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Chat.LockConversation entry = Assert.IsType<Chat.LockConversation>(Assert.Single(result.Result));
        SystemMessageView message = Assert.IsType<SystemMessageView>(entry.Message);
        Assert.Equal("m1", message.Id);
    }

    [Fact]
    public async Task GetConversationLogStillRequiresTheTypeOnAUnionMessage()
    {
        using TestServer server = CreateServer(
            "/xrpc/chat.bsky.convo.getLog",
            """
            {"logs":[{"$type":"chat.bsky.convo.defs#logCreateMessage","convoId":"convo-1","rev":"rev-1","relatedProfiles":[],
              "message":{"id":"m1","rev":"rev-1","sender":{"did":"did:plc:hfgp6pj3akhqxntgqwramlbg"},"text":"hi","sentAt":"2026-01-01T00:00:00Z"}}]}
            """);
        using BlueskyAgent agent = CreateAgent(server);

        AtProtoHttpResult<Logs> result = await agent.GetConversationLog(cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Equal("InvalidResponse", result.AtErrorDetail?.Error);
    }
}
