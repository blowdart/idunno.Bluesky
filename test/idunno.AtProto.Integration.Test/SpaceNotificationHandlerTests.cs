// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text;
using System.Text.Json;

using idunno.AtProto.Space;

namespace idunno.AtProto.Integration.Test;

public sealed class SpaceNotificationHandlerTests
{
    private const string SpaceUri = "at:space/did:plc:ewvi7nxzyoun6zhxsrcy6jgr/app.bsky.bookmark/bookmark";
    private const string Token = "registered-token";
    private const string Data32 = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    /// <summary>
    /// Confirms an authenticated registration confirmation echoes the challenge.
    /// </summary>
    [Fact]
    public async Task ConfirmRegistration_ValidToken_EchoesChallenge()
    {
        SpaceNotificationHandler handler = new(new TestReceiver());

        SpaceNotificationResponse response = await handler.ConfirmRegistration(
            Body($$"""{"space":"{{SpaceUri}}","token":"{{Token}}","challenge":"abc123"}"""),
            TestContext.Current.CancellationToken);

        Assert.True(response.Succeeded);
        Assert.Equal(200, response.StatusCode);
        using JsonDocument document = JsonDocument.Parse(response.Body);
        Assert.Equal("abc123", document.RootElement.GetProperty("challenge").GetString());
    }

    /// <summary>
    /// Confirms each known update variant is authenticated, parsed to its concrete type and passed to the receiver.
    /// </summary>
    [Theory]
    [InlineData($$$"""{"$type":"com.atproto.space.defs#repoWrite","repo":"did:plc:writer","repoRev":"3k4duaz5vfs2b","data":{"$bytes":"{{{Data32}}}"},"spaceRev":"3k4duaz5vfs2b"}""", typeof(SpaceRepoWrite))]
    [InlineData("""{"$type":"com.atproto.space.defs#repoRemoved","repo":"did:plc:writer","spaceRev":"3k4duaz5vfs2c"}""", typeof(SpaceRepoRemoved))]
    [InlineData("""{"$type":"com.atproto.space.notifySpaceUpdate#spaceDeleted"}""", typeof(SpaceDeletedUpdate))]
    [InlineData("""{"$type":"com.atproto.space.notifySpaceUpdate#registrationExpired","spaceRev":"3k4duaz5vfs2d"}""", typeof(SpaceRegistrationExpired))]
    public async Task NotifySpaceUpdate_KnownVariant_ReturnsNoContentAndDeliversUpdate(string update, Type expectedType)
    {
        TestReceiver receiver = new();
        SpaceNotificationHandler handler = new(receiver);

        SpaceNotificationResponse response = await handler.NotifySpaceUpdate(
            NotifyBody(update),
            TestContext.Current.CancellationToken);

        Assert.True(response.Succeeded);
        Assert.Equal(204, response.StatusCode);
        Assert.True(response.Body.IsEmpty);
        SpaceUpdate received = Assert.Single(receiver.Updates);
        Assert.IsType(expectedType, received);
    }

    /// <summary>
    /// Confirms that authentication failures, unknown spaces and malformed bodies are rejected without delivering an update.
    /// </summary>
    [Theory]
    [InlineData(SpaceUri, "wrong-token", """{"$type":"com.atproto.space.notifySpaceUpdate#spaceDeleted"}""", 401, "AuthenticationRequired")]
    [InlineData("at:space/did:plc:ewvi7nxzyoun6zhxsrcy6jgr/app.bsky.bookmark/other", Token, """{"$type":"com.atproto.space.notifySpaceUpdate#spaceDeleted"}""", 400, "SpaceNotFound")]
    [InlineData(SpaceUri, Token, """{"$type":"com.atproto.space.notifySpaceUpdate#somethingNew"}""", 400, "InvalidRequest")]
    [InlineData(SpaceUri, Token, """{"$type":"com.atproto.space.defs#repoWrite","repo":"did:plc:writer","repoRev":"3k4duaz5vfs2b","data":{"$bytes":"AQID"},"spaceRev":"3k4duaz5vfs2b"}""", 400, "InvalidRequest")]
    [InlineData(SpaceUri, Token, """{"$type":"com.atproto.space.notifySpaceUpdate#registrationExpired"}""", 400, "InvalidRequest")]
    [InlineData(SpaceUri, Token, """{"repo":"did:plc:writer"}""", 400, "InvalidRequest")]
    [InlineData(SpaceUri + "/did:plc:writer/app.bsky.feed.post/3k4duaz5vfs2b", Token, """{"$type":"com.atproto.space.notifySpaceUpdate#spaceDeleted"}""", 400, "InvalidRequest")]
    [InlineData("not-a-space", Token, """{"$type":"com.atproto.space.notifySpaceUpdate#spaceDeleted"}""", 400, "InvalidRequest")]
    public async Task NotifySpaceUpdate_InvalidRequest_ReturnsFailure(
        string space,
        string token,
        string update,
        int expectedStatus,
        string expectedError)
    {
        TestReceiver receiver = new();
        SpaceNotificationHandler handler = new(receiver);

        SpaceNotificationResponse response = await handler.NotifySpaceUpdate(
            Body($$"""{"space":"{{space}}","token":"{{token}}","update":{{update}}}"""),
            TestContext.Current.CancellationToken);

        Assert.False(response.Succeeded);
        Assert.Equal(expectedStatus, response.StatusCode);
        Assert.Equal(expectedError, response.Error);
        Assert.Empty(receiver.Updates);
    }

    /// <summary>
    /// Confirms an unrecognized update variant is not disclosed as invalid to an unauthenticated caller.
    /// </summary>
    [Fact]
    public async Task NotifySpaceUpdate_UnknownVariantWithWrongToken_ReturnsUnauthorized()
    {
        SpaceNotificationHandler handler = new(new TestReceiver());

        SpaceNotificationResponse response = await handler.NotifySpaceUpdate(
            Body($$$"""{"space":"{{{SpaceUri}}}","token":"wrong","update":{"$type":"com.atproto.space.notifySpaceUpdate#somethingNew"}}"""),
            TestContext.Current.CancellationToken);

        Assert.Equal(401, response.StatusCode);
    }

    /// <summary>
    /// Confirms a receiver that cannot retain an update produces a retryable 503 response.
    /// </summary>
    [Fact]
    public async Task NotifySpaceUpdate_ReceiverRejects_ReturnsUnavailable()
    {
        SpaceNotificationHandler handler = new(new TestReceiver { Accept = false });

        SpaceNotificationResponse response = await handler.NotifySpaceUpdate(
            NotifyBody("""{"$type":"com.atproto.space.notifySpaceUpdate#spaceDeleted"}"""),
            TestContext.Current.CancellationToken);

        Assert.Equal(503, response.StatusCode);
        Assert.Equal("Unavailable", response.Error);
    }

    /// <summary>
    /// Confirms oversized and malformed bodies are rejected by both callbacks.
    /// </summary>
    [Theory]
    [InlineData(SpaceNotificationHandler.MaximumRequestBodySize + 1, 413)]
    [InlineData(0, 400)]
    public async Task Callbacks_InvalidBody_ReturnsFailure(int length, int expectedStatus)
    {
        SpaceNotificationHandler handler = new(new TestReceiver());
        byte[] body = new byte[length];
        Array.Fill(body, (byte)' ');

        SpaceNotificationResponse confirm = await handler.ConfirmRegistration(body, TestContext.Current.CancellationToken);
        SpaceNotificationResponse notify = await handler.NotifySpaceUpdate(body, TestContext.Current.CancellationToken);

        Assert.Equal(expectedStatus, confirm.StatusCode);
        Assert.Equal(expectedStatus, notify.StatusCode);
        Assert.Equal("InvalidRequest", confirm.Error);
    }

    /// <summary>
    /// Confirms a registration confirmation without a challenge is rejected.
    /// </summary>
    [Fact]
    public async Task ConfirmRegistration_MissingChallenge_ReturnsBadRequest()
    {
        SpaceNotificationHandler handler = new(new TestReceiver());

        SpaceNotificationResponse response = await handler.ConfirmRegistration(
            Body($$"""{"space":"{{SpaceUri}}","token":"{{Token}}"}"""),
            TestContext.Current.CancellationToken);

        Assert.Equal(400, response.StatusCode);
        Assert.Equal("InvalidRequest", response.Error);
    }

    private static byte[] NotifyBody(string update) =>
        Body($$"""{"space":"{{SpaceUri}}","token":"{{Token}}","update":{{update}}}""");

    private static byte[] Body(string json) => Encoding.UTF8.GetBytes(json);

    /// <summary>
    /// A receiver that knows only <see cref="SpaceUri"/> and records the updates it accepts.
    /// </summary>
    private sealed class TestReceiver : ISpaceNotificationReceiver
    {
        public List<SpaceUpdate> Updates { get; } = [];

        public bool Accept { get; init; } = true;

        public ValueTask<string?> GetNotificationToken(SpaceAtUri space, CancellationToken cancellationToken) =>
            ValueTask.FromResult(space.ToString() == SpaceUri ? Token : null);

        public ValueTask<bool> ReceiveUpdate(SpaceAtUri space, SpaceUpdate update, CancellationToken cancellationToken)
        {
            if (Accept)
            {
                Updates.Add(update);
            }

            return ValueTask.FromResult(Accept);
        }
    }
}
