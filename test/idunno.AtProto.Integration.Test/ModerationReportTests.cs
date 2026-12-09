// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.AtProto.Admin;
using idunno.AtProto.Authentication;
using idunno.AtProto.Moderation;
using idunno.AtProto.Repo;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace idunno.AtProto.Integration.Test;

public class ModerationReportTests
{
    private const string LabelerDid = "did:plc:labeler";

    private const string UnknownSubjectJson = """{"$type":"com.example.moderation#futureSubject","id":"abc"}""";

    [Theory]
    [InlineData("com.atproto.repo.strongRef")]
    [InlineData("com.atproto.admin.defs#repoRef")]
    public async Task CreateModerationReportSendsTheSubjectDiscriminatorAndAcceptsUnknownResponseSubjects(string discriminator)
    {
        SubjectType subject = discriminator == "com.atproto.repo.strongRef"
            ? new StrongReference(
                new AtUri("at://did:plc:ec72yg6n2sydzjvtovvdlxrk/app.bsky.feed.post/3kzmmwnqk2s2b"),
                new Cid("bafyreid27zk7lbis4zw5fz4podbvbs4fc5ivwji3dmrwa6zggnj4bnd57u"))
            : new RepoReference { Did = new Did("did:plc:ec72yg6n2sydzjvtovvdlxrk") };

        TestServer server = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            Assert.Equal(HttpMethods.Post, context.Request.Method);
            Assert.Equal("/xrpc/com.atproto.moderation.createReport", context.Request.Path);
            Assert.Equal($"{LabelerDid}#atproto_labeler", context.Request.Headers["atproto-proxy"].ToString());

            using JsonDocument body = await JsonDocument.ParseAsync(context.Request.Body);
            JsonElement sentSubject = body.RootElement.GetProperty("subject");
            Assert.Equal("$type", sentSubject.EnumerateObject().First().Name);
            Assert.Equal(discriminator, sentSubject.GetProperty("$type").GetString());

            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync($$"""
                {"id":42,"reasonType":"com.atproto.moderation.defs#reasonSpam","subject":{{UnknownSubjectJson}},"reportedBy":"did:plc:owner","createdAt":"2024-01-02T03:04:05.000Z"}
                """);
        });
        using AtProtoAgent agent = new(TestServerBuilder.DefaultUri, new TestHttpClientFactory(server));
        agent.Credentials = new AccessCredentials(
            service: TestServerBuilder.DefaultUri,
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: JwtBuilder.CreateJwt(new Did("did:plc:owner")),
            refreshToken: "refresh",
            did: new Did("did:plc:owner"));

        AtProtoHttpResult<ModerationReport> result = await agent.CreateModerationReport(
            labelerDid: new Did(LabelerDid),
            reportSubject: subject,
            reasonType: "com.atproto.moderation.defs#reasonSpam",
            reason: null,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        UnknownSubject unknown = Assert.IsType<UnknownSubject>(result.Result.Subject);
        Assert.Equal("com.example.moderation#futureSubject", unknown.TypeDiscriminator);
        Assert.Equal("abc", unknown.Value.GetProperty("id").GetString());
    }
}
