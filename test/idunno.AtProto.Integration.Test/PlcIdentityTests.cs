// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;

using Duende.IdentityModel.OidcClient.DPoP;

using idunno.AtProto.Authentication;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace idunno.AtProto.Integration.Test;

[ExcludeFromCodeCoverage]
public class PlcIdentityTests
{
    private static readonly Did s_did = "did:plc:test";
    private const string SignedOperation = """{"type":"plc_operation","sig":"signature","future":{"items":[1,true,"value"]}}""";

    private static AccessCredentials CreateCredentials(Uri? service = null) => new(
        service: service ?? TestServerBuilder.DefaultUri,
        authenticationType: AuthenticationType.UsernamePassword,
        accessToken: JwtBuilder.CreateJwt(s_did, TestServerBuilder.DefaultUri.ToString()),
        refreshToken: "refreshToken",
        did: s_did);

    private static AtProtoAgent CreateAgent(TestServer server) => new(
        TestServerBuilder.DefaultUri,
        new TestHttpClientFactory(server))
    {
        Credentials = CreateCredentials()
    };

    private static Task CallAgent(string endpoint, AtProtoAgent agent, CancellationToken cancellationToken) => endpoint switch
    {
        "requestPlcOperationSignature" => agent.RequestPlcOperationSignature(cancellationToken),
        "signPlcOperation" => agent.SignPlcOperation(cancellationToken: cancellationToken),
        "submitPlcOperation" => agent.SubmitPlcOperation(ParseOperation(), cancellationToken),
        _ => throw new ArgumentOutOfRangeException(nameof(endpoint))
    };

    private static JsonElement ParseOperation()
    {
        using JsonDocument document = JsonDocument.Parse(SignedOperation);

        return document.RootElement.Clone();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task SigningPreservesSuppliedFieldsAndDistinguishesOmittedFromEmptyValues(int input)
    {
        JsonObject? methods = input == 0 ? null : new();
        JsonObject? services = input == 0 ? null : new();
        if (input == 2)
        {
            methods!["atproto"] = "did:key:repo";
            services!["custom"] = new JsonObject { ["type"] = "CustomService", ["endpoint"] = "https://service.example" };
        }

        using TestServer server = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            Assert.Equal("POST", context.Request.Method);
            Assert.Equal("/xrpc/com.atproto.identity.signPlcOperation", context.Request.Path);
            Assert.StartsWith("Bearer ", context.Request.Headers.Authorization.ToString(), StringComparison.Ordinal);
            using JsonDocument body = await JsonDocument.ParseAsync(
                context.Request.Body,
                cancellationToken: TestContext.Current.CancellationToken);
            if (input == 0)
            {
                Assert.Empty(body.RootElement.EnumerateObject());
            }
            else
            {
                Assert.Equal(input == 1 ? "" : "authorization-code", body.RootElement.GetProperty("token").GetString());
                Assert.Equal(input == 1 ? 0 : 1, body.RootElement.GetProperty("rotationKeys").GetArrayLength());
                Assert.Equal(input == 1 ? 0 : 1, body.RootElement.GetProperty("alsoKnownAs").GetArrayLength());
                Assert.True(JsonNode.DeepEquals(methods, JsonNode.Parse(body.RootElement.GetProperty("verificationMethods").GetRawText())));
                Assert.True(JsonNode.DeepEquals(services, JsonNode.Parse(body.RootElement.GetProperty("services").GetRawText())));
                if (input == 2)
                {
                    Assert.Equal("did:key:rotation", body.RootElement.GetProperty("rotationKeys")[0].GetString());
                    Assert.Equal("at://alice.example", body.RootElement.GetProperty("alsoKnownAs")[0].GetString());
                }
            }

            context.Response.ContentType = "application/json";
            context.Response.Headers["x-plc-test"] = "preserved";
            context.Response.Headers["ratelimit-limit"] = "100";
            context.Response.Headers["ratelimit-remaining"] = "99";
            context.Response.Headers["ratelimit-reset"] = "1900000000";
            context.Response.Headers["ratelimit-policy"] = "100;w=3600";
            await context.Response.WriteAsync($$"""{"operation":{{SignedOperation}}}""");
        });
        using AtProtoAgent agent = CreateAgent(server);

        AtProtoHttpResult<JsonElement?> result = await agent.SignPlcOperation(
            token: input == 0 ? null : input == 1 ? "" : "authorization-code",
            rotationKeys: input == 0 ? null : input == 1 ? [] : ["did:key:rotation"],
            alsoKnownAs: input == 0 ? null : input == 1 ? [] : ["at://alice.example"],
            verificationMethods: methods,
            services: services,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(SignedOperation), JsonNode.Parse(result.Result.Value.GetRawText())));
        Assert.Equal("preserved", Assert.Single(result.HttpResponseHeaders!.GetValues("x-plc-test")));
        Assert.NotNull(result.RateLimit);
        Assert.Equal(99, result.RateLimit.Remaining);
    }

    [Fact]
    public async Task SignedOperationCanBeSubmittedUnchanged()
    {
        int requests = 0;
        using TestServer server = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            requests++;
            context.Response.ContentType = "application/json";
            if (context.Request.Path == "/xrpc/com.atproto.identity.signPlcOperation")
            {
                await context.Response.WriteAsync($$"""{"operation":{{SignedOperation}}}""");
                return;
            }

            Assert.Equal("/xrpc/com.atproto.identity.submitPlcOperation", context.Request.Path);
            using JsonDocument body = await JsonDocument.ParseAsync(
                context.Request.Body,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(JsonNode.DeepEquals(
                JsonNode.Parse(SignedOperation),
                JsonNode.Parse(body.RootElement.GetProperty("operation").GetRawText())));
            await context.Response.WriteAsync("{}");
        });
        using AtProtoAgent agent = CreateAgent(server);

        AtProtoHttpResult<JsonElement?> signing = await agent.SignPlcOperation(cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(signing.Succeeded);
        AtProtoHttpResult<EmptyResponse> submission = await agent.SubmitPlcOperation(signing.Result.Value, TestContext.Current.CancellationToken);

        Assert.True(submission.Succeeded);
        Assert.Equal(2, requests);
    }

    [Theory]
    [InlineData(false, 200)]
    [InlineData(false, 204)]
    [InlineData(true, 200)]
    [InlineData(true, 204)]
    public async Task RequestAndSubmitUseAuthenticatedPostWithoutLabelerRestrictions(bool submit, int status)
    {
        using TestServer server = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            Assert.Equal("POST", context.Request.Method);
            Assert.Equal(
                submit ? "/xrpc/com.atproto.identity.submitPlcOperation" : "/xrpc/com.atproto.identity.requestPlcOperationSignature",
                context.Request.Path);
            Assert.StartsWith("Bearer ", context.Request.Headers.Authorization.ToString(), StringComparison.Ordinal);
            using StreamReader reader = new(context.Request.Body);
            string body = await reader.ReadToEndAsync(TestContext.Current.CancellationToken);
            if (submit)
            {
                using JsonDocument document = JsonDocument.Parse(body);
                Assert.True(JsonNode.DeepEquals(
                    JsonNode.Parse(SignedOperation),
                    JsonNode.Parse(document.RootElement.GetProperty("operation").GetRawText())));
            }
            else
            {
                Assert.Empty(body);
            }

            context.Response.StatusCode = status;
            if (status != 204)
            {
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync("{}");
            }
        });
        using AtProtoAgent agent = CreateAgent(server);

        AtProtoHttpResult<EmptyResponse> result = submit
            ? await agent.SubmitPlcOperation(ParseOperation(), TestContext.Current.CancellationToken)
            : await agent.RequestPlcOperationSignature(TestContext.Current.CancellationToken);

        Assert.True(result.Succeeded);
        Assert.Equal(status, (int)result.StatusCode);
    }

    [Theory]
    [InlineData("requestPlcOperationSignature", 401, "AuthenticationRequired")]
    [InlineData("signPlcOperation", 400, "InvalidToken")]
    [InlineData("signPlcOperation", 403, "insufficient_scope")]
    [InlineData("signPlcOperation", 400, "FutureError")]
    [InlineData("submitPlcOperation", 403, "insufficient_scope")]
    public async Task ProtocolFailuresPreserveTypedErrorsAndResponseMetadata(string endpoint, int status, string error)
    {
        using TestServer server = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            Assert.Equal($"/xrpc/com.atproto.identity.{endpoint}", context.Request.Path);
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            context.Response.Headers["x-plc-test"] = "failure";
            await context.Response.WriteAsync($$"""{"error":"{{error}}","message":"Denied"}""");
        });
        using AtProtoAgent agent = CreateAgent(server);
        AtErrorDetail? detail;
        if (endpoint == "signPlcOperation")
        {
            AtProtoHttpResult<JsonElement?> result = await agent.SignPlcOperation(cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(result.Succeeded);
            Assert.Null(result.Result);
            Assert.Equal((HttpStatusCode)status, result.StatusCode);
            Assert.Equal("failure", Assert.Single(result.HttpResponseHeaders!.GetValues("x-plc-test")));
            detail = result.AtErrorDetail;
        }
        else
        {
            AtProtoHttpResult<EmptyResponse> result = endpoint == "submitPlcOperation"
                ? await agent.SubmitPlcOperation(ParseOperation(), TestContext.Current.CancellationToken)
                : await agent.RequestPlcOperationSignature(TestContext.Current.CancellationToken);
            Assert.False(result.Succeeded);
            Assert.Equal((HttpStatusCode)status, result.StatusCode);
            detail = result.AtErrorDetail;
        }

        Assert.NotNull(detail);
        Assert.Equal(error, detail.Error);
        Assert.Equal("Denied", detail.Message);
        switch (error)
        {
            case "AuthenticationRequired": Assert.IsType<AuthenticationRequired>(detail); break;
            case "InvalidToken": Assert.IsType<InvalidToken>(detail); break;
            case "insufficient_scope": Assert.IsType<InsufficientScope>(detail); break;
            default: Assert.IsType<AtErrorDetail>(detail); break;
        }
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"operation":null}""")]
    [InlineData("""{"operation":[]}""")]
    [InlineData("""{"operation":"not-an-object"}""")]
    public async Task SigningRejectsMissingOrMalformedRequiredOperation(string response)
    {
        using TestServer server = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(response);
        });
        using AtProtoAgent agent = CreateAgent(server);

        AtProtoHttpResult<JsonElement?> result = await agent.SignPlcOperation(cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result.Succeeded);
        Assert.Null(result.Result);
        Assert.Equal("InvalidResponse", result.AtErrorDetail?.Error);
        Assert.Equal(HttpMethod.Post, result.AtErrorDetail?.HttpMethod);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("\"invalid\"")]
    [InlineData("1")]
    public async Task SubmissionRejectsNonObjectOperationsBeforeSending(string json)
    {
        using TestServer server = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, _ =>
            throw new InvalidOperationException("Invalid input must not reach the network."));
        using AtProtoAgent agent = CreateAgent(server);
        using JsonDocument document = JsonDocument.Parse(json);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            agent.SubmitPlcOperation(document.RootElement, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("requestPlcOperationSignature")]
    [InlineData("signPlcOperation")]
    [InlineData("submitPlcOperation")]
    public async Task IdentityOperationsRequireAuthenticationAndHonorCancellation(string endpoint)
    {
        int requests = 0;
        using TestServer server = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            requests++;
            await Task.Delay(Timeout.Infinite, context.RequestAborted);
        });
        using AtProtoAgent agent = new(TestServerBuilder.DefaultUri, new TestHttpClientFactory(server));

        await Assert.ThrowsAsync<AuthenticationRequiredException>(() => CallAgent(endpoint, agent, TestContext.Current.CancellationToken));
        Assert.Equal(0, requests);
        agent.Credentials = CreateCredentials();
        using CancellationTokenSource cancellation = new();
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => CallAgent(endpoint, agent, cancellation.Token));
    }

    [Theory]
    [InlineData("requestPlcOperationSignature")]
    [InlineData("signPlcOperation")]
    [InlineData("submitPlcOperation")]
    public async Task ServerOperationsRejectCredentialsForAnotherService(string endpoint)
    {
        using HttpClient client = new();
        AccessCredentials credentials = CreateCredentials(new Uri("https://other.invalid"));
        Task Call() => endpoint switch
        {
            "requestPlcOperationSignature" => AtProtoServer.RequestPlcOperationSignature(
                TestServerBuilder.DefaultUri, credentials, client, cancellationToken: TestContext.Current.CancellationToken),
            "signPlcOperation" => AtProtoServer.SignPlcOperation(
                TestServerBuilder.DefaultUri, credentials, client, cancellationToken: TestContext.Current.CancellationToken),
            _ => AtProtoServer.SubmitPlcOperation(
                signedOperation: ParseOperation(),
                service: TestServerBuilder.DefaultUri,
                accessCredentials: credentials,
                httpClient: client,
                cancellationToken: TestContext.Current.CancellationToken)
        };

        await Assert.ThrowsAsync<AccessTokenException>(Call);
    }

    [Theory]
    [InlineData("requestPlcOperationSignature")]
    [InlineData("signPlcOperation")]
    [InlineData("submitPlcOperation")]
    public async Task IdentityOperationsPreserveDPoPAndPersistUpdatedNonce(string endpoint)
    {
        using TestServer server = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            Assert.StartsWith("DPoP ", context.Request.Headers.Authorization.ToString(), StringComparison.Ordinal);
            Assert.False(string.IsNullOrEmpty(context.Request.Headers["DPoP"]));
            context.Response.Headers["DPoP-Nonce"] = "updated-nonce";
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync(endpoint == "signPlcOperation" ? $$"""{"operation":{{SignedOperation}}}""" : "{}");
        });
        using AtProtoAgent agent = CreateAgent(server);
        agent.Credentials = new DPoPAccessCredentials(
            service: TestServerBuilder.DefaultUri,
            accessToken: CreateCredentials().AccessToken,
            refreshToken: "refreshToken",
            dPoPProofKey: JsonWebKeys.CreateRsaJson(),
            dPoPNonce: "original-nonce",
            did: s_did);

        await CallAgent(endpoint, agent, TestContext.Current.CancellationToken);

        Assert.Equal("updated-nonce", Assert.IsType<DPoPAccessCredentials>(agent.Credentials).DPoPNonce);
    }
}
