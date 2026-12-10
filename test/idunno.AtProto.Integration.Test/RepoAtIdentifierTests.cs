// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Text.Json;

using idunno.AtProto.Authentication;
using idunno.AtProto.Repo;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace idunno.AtProto.Integration.Test;

[ExcludeFromCodeCoverage]
public class RepoAtIdentifierTests
{
    private static readonly Did s_did = "did:plc:test";
    private static readonly Nsid s_collection = "blue.idunno.test";
    private static readonly Cid s_cid = "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4";

    public static TheoryData<string> Repos => ["did:plc:test", "test.example.com"];

    private static AccessCredentials CreateCredentials() => new(
        service: TestServerBuilder.DefaultUri,
        authenticationType: AuthenticationType.UsernamePassword,
        accessToken: JwtBuilder.CreateJwt(s_did, TestServerBuilder.DefaultUri.ToString()),
        refreshToken: "refreshToken");

    private static TestServer CreateServer(string path, string responseJson, Action<string?> captureRepo) =>
        TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            if (request.Path != path)
            {
                response.StatusCode = 404;
                return;
            }

            using JsonDocument body = (await JsonSerializer.DeserializeAsync<JsonDocument>(request.Body))!;
            captureRepo(body.RootElement.GetProperty("repo").GetString());

            response.StatusCode = 200;
            response.ContentType = "application/json";
            await response.WriteAsync(responseJson);
        });

    [Theory]
    [MemberData(nameof(Repos))]
    public async Task CreateRecordSendsTheSuppliedDidOrHandleAsTheRepo(string repo)
    {
        AtIdentifier creator = AtIdentifier.Create(repo);
        string? capturedRepo = null;

        TestServer testServer = CreateServer(
            "/xrpc/com.atproto.repo.createRecord",
            $$"""{"uri":"at://{{s_did}}/{{s_collection}}/3kzmmwnqk2s2b","cid":"{{s_cid}}"}""",
            value => capturedRepo = value);

        AtProtoHttpResult<CreateRecordResult> result = await AtProtoServer.CreateRecord(
            record: new TestRecord { TestValue = "test" },
            collection: s_collection,
            creator: creator,
            rKey: null,
            validate: null,
            swapCommit: null,
            service: TestServerBuilder.DefaultUri,
            accessCredentials: CreateCredentials(),
            httpClient: new TestHttpClientFactory(testServer).CreateClient(),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(repo, capturedRepo);
    }

    [Theory]
    [MemberData(nameof(Repos))]
    public async Task ApplyWritesSendsTheSuppliedDidOrHandleAsTheRepo(string repo)
    {
        AtIdentifier repoIdentifier = AtIdentifier.Create(repo);
        string? capturedRepo = null;

        TestServer testServer = CreateServer(
            "/xrpc/com.atproto.repo.applyWrites",
            """{"results":[{"$type":"com.atproto.repo.applyWrites#deleteResult"}]}""",
            value => capturedRepo = value);

        AtProtoHttpResult<ApplyWritesResults> result = await AtProtoServer.ApplyWrites(
            operations: [new DeleteOperation(s_collection, "3kzmmwnqk2s2b")],
            repo: repoIdentifier,
            validate: null,
            cid: null,
            service: TestServerBuilder.DefaultUri,
            accessCredentials: CreateCredentials(),
            httpClient: new TestHttpClientFactory(testServer).CreateClient(),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(repo, capturedRepo);
    }
}
