// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.CommandLine;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Labeler.Moderation;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace idunno.Bluesky.Labeler.Cli.Test;

public class PolicyCliTests
{
    private const string Issuer = "did:plc:labeler";
    private const string RecordCid = "bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4";
    private const string Declaration = """
        {
          "$type":"app.bsky.labeler.service",
          "createdAt":"2026-01-01T00:00:00+00:00",
          "policies":{
            "labelValues":["custom-spam"],
            "labelValueDefinitions":[{
              "identifier":"custom-spam","blurs":"content","severity":"alert",
              "locales":[{"lang":"en","name":"Spam","description":"Unwanted messages."}],
              "futureDefinitionField":{"preserve":true}
            }],
            "futurePolicyField":[1,2]
          },
          "subjectTypes":["account","record"],
          "futureField":{"preserve":true}
        }
        """;
    private static readonly string[] s_updateScopes = ["atproto", "repo:app.bsky.labeler.service?action=create", "repo:app.bsky.labeler.service?action=update"];

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PublicationSignInRequestsOnlyTheRequiredRecordWriteActions(bool create)
    {
        Uri metadata = new("https://labeler.example/native-client-metadata.json");
        OAuthOptions options = Program.CreatePolicyOAuthOptions(metadata, create);
        Assert.Equal(metadata.AbsoluteUri, options.ClientId);
        Assert.Equal(create
            ? ["atproto", "repo:app.bsky.labeler.service?action=create"]
            : s_updateScopes, options.Scopes);
    }

    [Theory]
    [InlineData("Publishing", "publication", Issuer, "v1", null, true)]
    [InlineData("VerifiedActive", "publication", Issuer, "v1", null, true)]
    [InlineData("Conflict", "publication", Issuer, "v1", null, false)]
    [InlineData("Unverified", "publication", Issuer, "v1", null, false)]
    [InlineData("Withdrawing", "publication", Issuer, "v1", null, false)]
    [InlineData("Publishing", "replacement", Issuer, "v1", null, false)]
    [InlineData("Publishing", null, Issuer, "v1", null, false)]
    [InlineData("Publishing", "publication", "did:plc:other", "v1", null, false)]
    [InlineData("Publishing", "publication", Issuer, "v2", null, false)]
    [InlineData("Publishing", "publication", Issuer, "v1", RecordCid, false)]
    public void RecoveryRequiresTheExactLivePublicationNotJustTheSameVersion(
        string phase,
        string? operationId,
        string issuer,
        string version,
        string? previousCid,
        bool expected)
    {
        Program.PolicyDefinition definition = Definition();
        Program.PolicyState intent = new(
            Issuer: Issuer, Phase: "Publishing", PublicationOperationId: "publication", Definition: definition);
        Program.PolicyState current = intent with
        {
            Phase = phase,
            PublicationOperationId = operationId,
            Issuer = issuer,
            Definition = definition with { Version = version },
            PreviousCid = previousCid
        };
        Assert.Equal(expected, Program.MatchesPolicyPublication(current, intent));
        Assert.False(Program.MatchesPolicyPublication(current, intent with { PublicationOperationId = null }));
        Assert.False(Program.MatchesPolicyPublication(current with { Definition = null }, intent));
    }

    [Theory]
    [InlineData(true, true, "Matches", 0)]
    [InlineData(false, true, "Mismatch", 5)]
    [InlineData(false, false, "Missing", 5)]
    public async Task ReadOnlyPolicyCheckOnlyReadsStateAndPublicDeclaration(
        bool expectedMatch,
        bool recordExists,
        string expectedStatus,
        int expectedFailure)
    {
        List<string> methods = [];
        Program.PolicyState state = new(Issuer, "VerifiedActive", Definition: Definition());
        (Program.PolicyCheckResult? result, int failure) = await Program.CheckPublishedPolicyAsync(
            sender: (command, _) =>
            {
                methods.Add(command.Method);
                Assert.Equal("Read-only test comparison.", command.Reason);
                string json = """{"succeeded":true,"moderation":{"policy":""" +
                    JsonSerializer.Serialize(state, Program.PolicyJsonContext.Default.PolicyState) + "}}";
                return Task.FromResult(new Program.AdministrationReply(json, HttpStatusCode.OK));
            },
            readPublicPolicy: (issuer, _) =>
            {
                Assert.Equal(Issuer, issuer.Value);
                JsonNode? declaration = recordExists
                    ? JsonNode.Parse(expectedMatch ? Declaration : """{"different":true}""")
                    : null;
                return Task.FromResult(new Program.PublicPolicyDeclaration(
                    recordExists,
                    recordExists ? RecordCid : null,
                    declaration));
            },
            reason: "Read-only test comparison.",
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(expectedFailure, failure);
        Assert.NotNull(result);
        Assert.Equal(expectedStatus, result.Status);
        Assert.Equal(recordExists ? RecordCid : null, result.ObservedCid);
        Assert.Equal(["getPolicy"], methods);
    }

    [Theory]
    [InlineData("Matches", RecordCid, "✅  Status: Matches")]
    [InlineData("Mismatch", RecordCid, "📄⚠️  Status: Mismatch")]
    [InlineData("Missing", null, "🔎❌  Status: Public declaration missing")]
    [InlineData("NoSelectedPolicy", null, "📋❌  Status: No selected policy")]
    public async Task ReadOnlyPolicyCheckShowsOutcomeIconsWithoutDuplicateMatchField(
        string status,
        string? cid,
        string expectedStatus)
    {
        Program.PolicyCheckResult result = new(status, Issuer, cid);
        using StringWriter output = new();
        await Program.WritePolicyCheckResultAsync(result: result, output: output, verbose: false);

        Assert.Equal(
            expectedStatus + Environment.NewLine +
            $"🔗  Issuer DID: {Issuer}" + Environment.NewLine +
            $"🆔  Observed CID: {cid ?? "(none)"}" + Environment.NewLine,
            output.ToString());

        using StringWriter jsonOutput = new();
        await Program.WritePolicyCheckResultAsync(result: result, output: jsonOutput, verbose: true);
        using JsonDocument document = JsonDocument.Parse(jsonOutput.ToString());
        Assert.Equal(status, document.RootElement.GetProperty("status").GetString());
        Assert.Equal(Issuer, document.RootElement.GetProperty("issuer").GetString());
        Assert.Equal(cid, document.RootElement.GetProperty("observedCid").GetString());
        Assert.False(document.RootElement.TryGetProperty("matches", out _));
    }

    [Fact]
    public async Task ReadOnlyPolicyCheckSanitizesTerminalControlCharacters()
    {
        Program.PolicyCheckResult result = new("Mismatch", "did:plc:labeler\u001b[31m", "cid\nforged");
        using StringWriter output = new();
        await Program.WritePolicyCheckResultAsync(result: result, output: output, verbose: false);

        Assert.Contains("did:plc:labeler [31m", output.ToString(), StringComparison.Ordinal);
        Assert.Contains("cid forged", output.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\u001b", output.ToString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeclarationPublicationWaitsForWithdrawalAndRenewsPausedAuthority(bool paused)
    {
        WithdrawalClock clock = new();
        Program.PolicyState intent = new(
            Issuer: Issuer,
            Phase: "Withdrawing",
            PublicationOperationId: "publication",
            Definition: Definition(),
            Withdrawal: new(paused ? "Authorization expired." : null));
        int reads = 0;
        int resumes = 0;
        Task<(Program.PolicyState? State, int Failure)> pending = Program.WaitForPolicyWithdrawalAsync(
            sender: (command, _) =>
            {
                if (command.Method == "resumePolicyPublication")
                {
                    resumes++;
                    Assert.Equal("publication", command.OperationId);
                }
                else
                {
                    Assert.Equal("getPolicy", command.Method);
                    reads++;
                }
                Program.PolicyState state = reads == 1 ? intent : intent with { Phase = "Publishing", Withdrawal = null };
                return Task.FromResult(new Program.AdministrationReply(
                    """{"succeeded":true,"moderation":{"policy":""" +
                    JsonSerializer.Serialize(state, Program.PolicyJsonContext.Default.PolicyState) + "}}",
                    HttpStatusCode.OK));
            },
            reason: "Confirm withdrawn values.",
            intent: intent,
            clock: clock,
            cancellationToken: TestContext.Current.CancellationToken);
        await clock.Registered.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.False(pending.IsCompleted);
        Assert.Equal(1, reads);
        Assert.Equal(paused ? 1 : 0, resumes);
        clock.Advance(TimeSpan.FromSeconds(5));
        (Program.PolicyState? ready, int failure) = await pending;
        Assert.Equal(0, failure);
        Assert.NotNull(ready);
        Assert.True(Program.MatchesPolicyPublication(ready, intent));
    }

    [Fact]
    public async Task CancellingWithdrawalWaitDoesNotPermitADeclarationWrite()
    {
        WithdrawalClock clock = new();
        Program.PolicyState intent = new(
            Issuer: Issuer,
            Phase: "Withdrawing",
            PublicationOperationId: "publication",
            Definition: Definition());
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Task<(Program.PolicyState? State, int Failure)> pending = Program.WaitForPolicyWithdrawalAsync(
            sender: (_, _) => Task.FromResult(new Program.AdministrationReply(
                """{"succeeded":true,"moderation":{"policy":""" +
                JsonSerializer.Serialize(intent, Program.PolicyJsonContext.Default.PolicyState) + "}}",
                HttpStatusCode.OK)),
            reason: "Confirmed cleanup.",
            intent: intent,
            clock: clock,
            cancellationToken: cancellation.Token);
        await clock.Registered.Task.WaitAsync(TestContext.Current.CancellationToken);
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending);
        Assert.False(Program.MatchesPolicyPublication(intent, intent));
    }

    /// <summary>Signals actual delay registration before tests advance the shared fixed clock.</summary>
    private sealed class WithdrawalClock() : FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero))
    {
        internal TaskCompletionSource Registered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>Registers the real fake timer before releasing the test's phase barrier.</summary>
        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ITimer timer = base.CreateTimer(callback, state, dueTime, period);
            Registered.TrySetResult();
            return timer;
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ConditionalPublicationUsesGeneratedEnvelopesAndPreservesExactDeclaration(bool create, bool conflict)
    {
        using PublicationHandler handler = new(create, conflict);
        ServiceCollection services = new();
        services.AddHttpClient("idunno.atproto").ConfigurePrimaryHttpMessageHandler(() => handler);
        using ServiceProvider provider = services.BuildServiceProvider();
        DateTimeOffset instant = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        Uri pds = new("https://pds.example");
        using PublicationAgent labeler = new(
            service: pds,
            httpClientFactory: provider.GetRequiredService<IHttpClientFactory>());
        string header = Convert.ToBase64String(Encoding.UTF8.GetBytes("""{"alg":"none"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string claims = Convert.ToBase64String(Encoding.UTF8.GetBytes(
            $$"""{"sub":"{{Issuer}}","exp":{{instant.AddHours(1).ToUnixTimeSeconds()}}}"""))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        labeler.Credentials = new(
            service: pds,
            authenticationType: AuthenticationType.UsernamePassword,
            accessToken: $"{header}.{claims}.",
            refreshToken: "test-refresh",
            did: new Did(Issuer));
        (bool succeeded, HttpStatusCode status, string? error) = await Program.WritePolicyRecordAsync(
            labeler: labeler, policy: Definition().ToPolicy(), previousCid: create ? null : RecordCid,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(!conflict, succeeded);
        Assert.Equal(conflict ? HttpStatusCode.BadRequest : HttpStatusCode.OK, status);
        Assert.Equal(conflict ? "InvalidSwap" : null, error);
        Assert.Equal(1, handler.Writes);
    }

    [Theory]
    [InlineData("status")]
    [InlineData("version", "--version", "v1")]
    [InlineData("versions", "--after-version", "v1", "--limit", "8")]
    [InlineData("history", "--after-sequence", "1", "--limit", "8")]
    [InlineData("operation", "--operation-id", "publication")]
    [InlineData("save", "--file", "policy.json", "--reason", "Reviewed", "--operation-id", "draft", "--yes")]
    [InlineData("begin", "--version", "v1", "--expected-revision", "1", "--create", "--reason", "Reviewed", "--operation-id", "publication", "--yes")]
    [InlineData("verify", "--reason", "Reviewed", "--yes")]
    [InlineData("verify", "--check-only")]
    [InlineData("abandon", "--expected-revision", "2", "--reason", "Reviewed", "--operation-id", "abandon", "--yes")]
    public void ExplicitPolicyCommandsParseWithoutGenericMethodOrCallerOverrides(params string[] arguments)
    {
        RootCommand root = [];
        root.Subcommands.Add(Program.CreatePolicyCommand());
        Assert.Empty(root.Parse(["policy", .. arguments]).Errors);
        Assert.NotEmpty(root.Parse(["policy", .. arguments, "--method", "changeTeam"]).Errors);
        Assert.NotEmpty(root.Parse(["policy", .. arguments, "--caller", Issuer]).Errors);
    }

    [Theory]
    [InlineData("getPolicy")]
    [InlineData("getPolicyVersion")]
    [InlineData("getPolicyVersions")]
    [InlineData("getPolicyHistory")]
    [InlineData("getPolicyOperation")]
    public void ConfidentialPolicyReadsRemainPostRequests(string method)
    {
        Assert.False(Program.IsRemoteGetMethod(method));
        Uri uri = Program.BuildRemoteRequestUri(
            adminUrl: new("https://labeler.example"), lxm: $"dev.idunno.labeler.admin.{method}",
            method: method, operationId: "confidential", reason: "confidential", afterSequence: 1, limit: 8);
        Assert.Empty(uri.Query);
    }

    /// <summary>Builds complete intent with omitted defaults and unknown nested fields.</summary>
    private static Program.PolicyDefinition Definition()
    {
        using JsonDocument document = JsonDocument.Parse(Declaration);
        return new(
            Version: "v1", Declaration: document.RootElement.Clone(),
            AllowAccounts: true, AllowRecords: true, Rules: "Reviewed moderation policy.");
    }

    /// <summary>Supplies explicit authentication for transport-only tests without evaluating credential expiry.</summary>
    /// <param name="service">The test PDS.</param>
    /// <param name="httpClientFactory">The configured request-capture factory.</param>
    private sealed class PublicationAgent(Uri service, IHttpClientFactory httpClientFactory)
        : AtProtoAgent(service, httpClientFactory, new() { EnableBackgroundTokenRefresh = false })
    {
        /// <inheritdoc/>
        public override bool HasCredentials => Credentials is not null && Did is not null;
    }

    /// <summary>Checks the actual SDK request and supplies deterministic conditional-write outcomes.</summary>
    private sealed class PublicationHandler(bool create, bool conflict) : HttpMessageHandler
    {
        /// <summary>Gets the number of writes actually attempted.</summary>
        public int Writes { get; private set; }

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Writes++;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(create ? "/xrpc/com.atproto.repo.createRecord" : "/xrpc/com.atproto.repo.putRecord", request.RequestUri!.AbsolutePath);
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            Assert.Equal(Issuer, body.RootElement.GetProperty("repo").GetString());
            Assert.Equal("app.bsky.labeler.service", body.RootElement.GetProperty("collection").GetString());
            Assert.Equal("self", body.RootElement.GetProperty("rkey").GetString());
            Assert.True(body.RootElement.GetProperty("validate").GetBoolean());
            Assert.False(body.RootElement.TryGetProperty("swapCommit", out _));
            if (create)
            {
                Assert.False(body.RootElement.TryGetProperty("swapRecord", out _));
            }
            else
            {
                Assert.Equal(RecordCid, body.RootElement.GetProperty("swapRecord").GetString());
            }

            JsonElement record = body.RootElement.GetProperty("record");
            Assert.Equal("app.bsky.labeler.service", record.GetProperty("$type").GetString());
            Assert.Equal("2026-01-01T00:00:00+00:00", record.GetProperty("createdAt").GetString());
            Assert.True(record.GetProperty("futureField").GetProperty("preserve").GetBoolean());
            JsonElement policies = record.GetProperty("policies");
            Assert.Equal(2, policies.GetProperty("futurePolicyField").GetArrayLength());
            JsonElement definition = policies.GetProperty("labelValueDefinitions")[0];
            Assert.False(definition.TryGetProperty("defaultSetting", out _));
            Assert.True(definition.GetProperty("futureDefinitionField").GetProperty("preserve").GetBoolean());
            return new(conflict ? HttpStatusCode.BadRequest : HttpStatusCode.OK)
            {
                Content = new StringContent(conflict
                    ? """{"error":"InvalidSwap","message":"Concurrent conditional update."}"""
                    : $$"""{"uri":"at://{{Issuer}}/app.bsky.labeler.service/self","cid":"{{RecordCid}}"}""",
                    Encoding.UTF8,
                    "application/json")
            };
        }
    }
}
