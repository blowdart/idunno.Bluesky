// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Text;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.AtProto.Server;
using idunno.Bluesky.Video;

using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace idunno.Bluesky.Integration.Test;

[ExcludeFromCodeCoverage]
public class VideoTests
{
    [Fact]
    public async Task VideoLogicRunsThroughFlowAsExpectedAndPassesMimeTypes()
    {
        Did expectedDid = "did:plc:test";
        string expectedJobId = "jobId";
        string expectedFilename = "test.mp4";
        string expectedLink = "bafkreiazmokgmpqpez2l4pyd2rleluqzw6tjef7hmj76ugsk53s6gh5l2i";

        string expectedServiceAuth = JwtBuilder.CreateJwt(
            did: null,
            issuer: expectedDid.ToString(),
            audience: "did:web:pds.test.internal",
            lxm: "com.atproto.repo.uploadBlob");

        AccessCredentials expectedCredentials = new(
                service: TestServerBuilder.DefaultUri,
                authenticationType: AuthenticationType.UsernamePassword,
                accessToken: JwtBuilder.CreateJwt(expectedDid, TestServerBuilder.DefaultUri.ToString()),
                refreshToken: "refreshToken");

        byte[] expectedBlob = Encoding.ASCII.GetBytes("expectedBlob");

        string? sentMimeType = null;

        int requestSequence = 0;
        int serviceAuthSequence = 0;
        int uploadVideoSequence = 0;

        int jobStatusCallCount = 0;

        TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            if (request.Host.Host == TestServerBuilder.DefaultUri.Host)
            {
                if (request.Path == "/xrpc/com.atproto.server.describeServer")
                {
                    response.StatusCode = 200;
                    var serverDescription = new ServerDescription(
                        did: $"{expectedDid}",
                        contact: new idunno.AtProto.Server.Contact($"test@{request.Host.Host}"),
                        links: new Links
                        {
                            PrivacyPolicy = new Uri($"https://{request.Host.Host}/privacy"),
                            TermsOfService = new Uri($"https://{request.Host.Host}/terms")
                        },
                        availableUserDomains: [request.Host.Host],
                        inviteCodeRequired: false,
                        phoneVerificationRequired: false,
                        blobUploadLimit: 10000000);
                    await response.WriteAsJsonAsync(serverDescription);
                    return;
                }

                if (request.Path == "/xrpc/com.atproto.server.getServiceAuth")
                {
                    if (request.Headers.Authorization.Count != 1)
                    {
                        response.StatusCode = 401;
                        return;
                    }
                    else if (request.Headers.Authorization.ToString() != $"Bearer {expectedCredentials.AccessToken}")
                    {
                        response.StatusCode = 403;
                        return;
                    }
                    else
                    {
                        serviceAuthSequence = Interlocked.Increment(ref requestSequence);

                        response.StatusCode = 200;
                        response.ContentType = "application/json";
                        await response.WriteAsync("{\n");
                        await response.WriteAsync("    \"token\": ");
                        await response.WriteAsync($"\"{expectedServiceAuth}\"\n");
                        await response.WriteAsync("}");
                        return;
                    }
                }
            }

            if (request.Host.Host == "video.bsky.app")
            {
                if (request.Path == "/xrpc/app.bsky.video.uploadVideo" &&
                    request.Query.Count != 0 &&
                    request.Query["name"].Count == 1 &&
                    request.Query["name"].ToString() == expectedFilename &&
                    request.Query["did"].Count == 1 &&
                    request.Query["did"].ToString() == expectedDid &&
                    request.ContentType is not null)
                {
                    uploadVideoSequence = Interlocked.Increment(ref requestSequence);
                    sentMimeType = request.ContentType;

                    if (request.Headers.Authorization.Count != 1)
                    {
                        response.StatusCode = 401;
                        return;
                    }
                    else if (request.Headers.Authorization.ToString() != $"Bearer {expectedServiceAuth}")
                    {
                        response.StatusCode = 403;
                        return;
                    }
                    else
                    {
                        byte[] body;

                        using (MemoryStream ms = new())
                        {
                            await request.Body.CopyToAsync(ms);
                            body = ms.ToArray();
                        }

                        if (!body.SequenceEqual(expectedBlob))
                        {
                            response.StatusCode = 500;
                            return;
                        }

                        response.StatusCode = 200;
                        response.ContentType = "application/json";

                        await response.WriteAsync("{");
                        await response.WriteAsync($"\"did\":\"did:plc:test\",");
                        await response.WriteAsync($"\"jobId\":\"jobId\",");
                        await response.WriteAsync($"\"state\":\"JOB_STATE_CREATED\"");
                        await response.WriteAsync("}");
                        return;
                    }
                }

                if (request.Path == "/xrpc/app.bsky.video.getJobStatus" &&
                    request.Query.Count != 0 &&
                    request.Query["jobId"].Count == 1 &&
                    request.Query["jobId"].ToString() == expectedJobId)
                {
                    if (jobStatusCallCount == 0)
                    {
                        response.StatusCode = 200;
                        response.ContentType = "application/json";

                        await response.WriteAsync("{");
                        await response.WriteAsync("\"jobStatus\":");
                        await response.WriteAsync("{");
                        await response.WriteAsync($"\"did\":\"did:plc:test\",");
                        await response.WriteAsync($"\"jobId\":\"jobId\",");
                        await response.WriteAsync($"\"state\":\"JOB_STATE_CREATED\"");
                        await response.WriteAsync("}");
                        await response.WriteAsync("}");

                        jobStatusCallCount++;

                        return;
                    }

                    if (jobStatusCallCount == 1)
                    {
                        response.StatusCode = 200;
                        response.ContentType = "application/json";

                        await response.WriteAsync("{");
                        await response.WriteAsync("\"jobStatus\":");
                        await response.WriteAsync("{");
                        await response.WriteAsync($"\"did\":\"did:plc:test\",");
                        await response.WriteAsync($"\"jobId\":\"jobId\",");
                        await response.WriteAsync($"\"progress\":\"25\",");
                        await response.WriteAsync($"\"state\":\"JOB_STATE_ENCODING\"");
                        await response.WriteAsync("}");
                        await response.WriteAsync("}");

                        jobStatusCallCount++;

                        return;
                    }

                    if (jobStatusCallCount == 2)
                    {
                        response.StatusCode = 200;
                        response.ContentType = "application/json";

                        await response.WriteAsync("{");
                        await response.WriteAsync("\"jobStatus\":");
                        await response.WriteAsync("{");
                        await response.WriteAsync($"\"did\":\"did:plc:test\",");
                        await response.WriteAsync($"\"jobId\":\"jobId\",");
                        await response.WriteAsync($"\"state\":\"JOB_STATE_SCANNING\"");
                        await response.WriteAsync("}");
                        await response.WriteAsync("}");

                        jobStatusCallCount++;

                        return;
                    }

                    if (jobStatusCallCount == 3)
                    {
                        response.StatusCode = 200;
                        response.ContentType = "application/json";

                        await response.WriteAsync("{");
                        await response.WriteAsync("\"jobStatus\":");
                        await response.WriteAsync("{");
                        await response.WriteAsync($"\"did\":\"did:plc:test\",");
                        await response.WriteAsync($"\"jobId\":\"jobId\",");
                        await response.WriteAsync($"\"state\":\"JOB_STATE_SCANNED\"");
                        await response.WriteAsync("}");
                        await response.WriteAsync("}");

                        jobStatusCallCount++;

                        return;
                    }

                    if (jobStatusCallCount == 4)
                    {
                        response.StatusCode = 200;
                        response.ContentType = "application/json";

                        await response.WriteAsync("{");
                        await response.WriteAsync("\"jobStatus\":");
                        await response.WriteAsync("{");
                        await response.WriteAsync("\"blob\":");
                        await response.WriteAsync("{");
                        await response.WriteAsync($"\"$type\":\"blob\",");
                        await response.WriteAsync("\"ref\":");
                        await response.WriteAsync("{");
                        await response.WriteAsync($"\"$link\":\"bafkreiazmokgmpqpez2l4pyd2rleluqzw6tjef7hmj76ugsk53s6gh5l2i\"");
                        await response.WriteAsync("},");
                        await response.WriteAsync($"\"mimeType\":\"{sentMimeType}\",");
                        await response.WriteAsync($"\"size\":\"1024\"");
                        await response.WriteAsync("},");
                        await response.WriteAsync($"\"did\":\"did:plc:test\",");
                        await response.WriteAsync($"\"jobId\":\"jobId\",");
                        await response.WriteAsync($"\"message\":\"Video processed successfully\",");
                        await response.WriteAsync($"\"state\":\"JOB_STATE_COMPLETED\"");
                        await response.WriteAsync("}");
                        await response.WriteAsync("}");

                        jobStatusCallCount++;

                        return;
                    }
                }
            }
        });

        HttpClient httpClient = new TestHttpClientFactory(testServer).CreateClient();

        using (var agent = new BlueskyAgent(new TestHttpClientFactory(testServer)))
        {
            int statusRetryCount = 0;
            int maxStatusRetries = 5;

            agent.Credentials = expectedCredentials;
            agent.Service = TestServerBuilder.DefaultUri;

            AtProtoHttpResult<JobStatus> uploadResult = await agent.UploadVideo(expectedFilename, expectedBlob, "video/mp4", TestContext.Current.CancellationToken);

            Assert.True(uploadResult.Succeeded);
            Assert.Equal(JobState.Created, uploadResult.Result.State);
            Assert.Equal(expectedJobId, uploadResult.Result.JobId);
            Assert.Equal(expectedDid, uploadResult.Result.Did);

            // Wait for processing to finish.
            while (uploadResult.Succeeded &&
                   uploadResult.Result.State != JobState.Completed &&
                   uploadResult.Result.State != JobState.Failed &&
                   statusRetryCount < maxStatusRetries)
            {
                statusRetryCount++;
                uploadResult = await agent.GetJobStatus(uploadResult.Result.JobId, TestContext.Current.CancellationToken);
            }

            Assert.True(uploadResult.Succeeded);
            Assert.Equal(JobState.Completed, uploadResult.Result.State);
            Assert.Equal(expectedJobId, uploadResult.Result.JobId);
            Assert.Equal(expectedDid, uploadResult.Result.Did);
            Assert.NotNull(uploadResult.Result.Blob);
            Assert.Equal(expectedLink, uploadResult.Result.Blob.Reference.Link);
            Assert.Equal("video/mp4", uploadResult.Result.Blob.MimeType);
        }

        Assert.Equal(1, serviceAuthSequence);
        Assert.Equal(2, uploadVideoSequence);
    }

    [Theory]
    [InlineData("\"jobId\":12345")]
    [InlineData("\"jobId\":null")]
    [InlineData("\"jobId\":\"\"")]
    [InlineData("\"jobId\":\"   \"")]
    [InlineData("\"jobId\":[\"jobId\"]")]
    [InlineData("\"jobId\":{\"value\":\"jobId\"}")]
    [InlineData("\"jobId\":true")]
    [InlineData("\"notAJobId\":\"jobId\"")]
    public async Task UploadVideoReturnsTheConflictResultWhenTheAlreadyExistsJobIdIsUnusable(string jobIdJson)
    {
        int jobStatusCallCount = 0;

        AtProtoHttpResult<JobStatus> uploadResult = await UploadVideoAgainstAConflictingServer(jobIdJson, () => jobStatusCallCount++);

        Assert.False(uploadResult.Succeeded);
        Assert.Equal(HttpStatusCode.Conflict, uploadResult.StatusCode);
        Assert.NotNull(uploadResult.AtErrorDetail);
        Assert.Equal("already_exists", uploadResult.AtErrorDetail.Error);

        // An unusable job id must not be followed up on, the original conflict is returned to the caller instead.
        Assert.Equal(0, jobStatusCallCount);
    }

    [Fact]
    public async Task UploadVideoFollowsTheAlreadyExistsJobIdWhenItIsUsable()
    {
        int jobStatusCallCount = 0;

        AtProtoHttpResult<JobStatus> uploadResult = await UploadVideoAgainstAConflictingServer("\"jobId\":\"jobId\"", () => jobStatusCallCount++);

        Assert.True(uploadResult.Succeeded);
        Assert.Equal("jobId", uploadResult.Result.JobId);
        Assert.Equal(1, jobStatusCallCount);
    }

    /// <summary>
    /// Uploads a video to a server which always answers the upload with a 409 <c>already_exists</c> carrying <paramref name="jobIdJson"/>.
    /// </summary>
    private static async Task<AtProtoHttpResult<JobStatus>> UploadVideoAgainstAConflictingServer(string jobIdJson, Action onJobStatusRequested)
    {
        Did expectedDid = "did:plc:test";

        string expectedServiceAuth = JwtBuilder.CreateJwt(
            did: null,
            issuer: expectedDid.ToString(),
            audience: "did:web:pds.test.internal",
            lxm: "com.atproto.repo.uploadBlob");

        AccessCredentials expectedCredentials = new(
            service: TestServerBuilder.DefaultUri,
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: JwtBuilder.CreateJwt(expectedDid, TestServerBuilder.DefaultUri.ToString()),
            refreshToken: "refreshToken");

        TestServer testServer = TestServerBuilder.CreateServer(TestServerBuilder.DefaultUri, async context =>
        {
            HttpRequest request = context.Request;
            HttpResponse response = context.Response;

            if (request.Host.Host == TestServerBuilder.DefaultUri.Host)
            {
                if (request.Path == "/xrpc/com.atproto.server.describeServer")
                {
                    response.StatusCode = 200;
                    var serverDescription = new ServerDescription(
                        did: $"{expectedDid}",
                        contact: new idunno.AtProto.Server.Contact($"test@{request.Host.Host}"),
                        links: new Links
                        {
                            PrivacyPolicy = new Uri($"https://{request.Host.Host}/privacy"),
                            TermsOfService = new Uri($"https://{request.Host.Host}/terms")
                        },
                        availableUserDomains: [request.Host.Host],
                        inviteCodeRequired: false,
                        phoneVerificationRequired: false,
                        blobUploadLimit: 10000000);
                    await response.WriteAsJsonAsync(serverDescription);
                    return;
                }

                if (request.Path == "/xrpc/com.atproto.server.getServiceAuth")
                {
                    response.StatusCode = 200;
                    response.ContentType = "application/json";
                    await response.WriteAsync($"{{\"token\":\"{expectedServiceAuth}\"}}");
                    return;
                }
            }

            if (request.Host.Host == "video.bsky.app")
            {
                if (request.Path == "/xrpc/app.bsky.video.uploadVideo")
                {
                    response.StatusCode = 409;
                    response.ContentType = "application/json";
                    await response.WriteAsync($"{{\"error\":\"already_exists\",\"message\":\"Video already processed\",{jobIdJson}}}");
                    return;
                }

                if (request.Path == "/xrpc/app.bsky.video.getJobStatus")
                {
                    onJobStatusRequested();

                    response.StatusCode = 200;
                    response.ContentType = "application/json";
                    await response.WriteAsync("{\"jobStatus\":{\"did\":\"did:plc:test\",\"jobId\":\"jobId\",\"state\":\"JOB_STATE_COMPLETED\"}}");
                    return;
                }
            }
        });

        using var agent = new BlueskyAgent(new TestHttpClientFactory(testServer))
        {
            Credentials = expectedCredentials,
            Service = TestServerBuilder.DefaultUri
        };

        return await agent.UploadVideo("test.mp4", Encoding.ASCII.GetBytes("video"), "video/mp4", TestContext.Current.CancellationToken);
    }
}