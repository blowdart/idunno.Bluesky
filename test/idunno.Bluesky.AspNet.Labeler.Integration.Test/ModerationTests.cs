// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.Bluesky.Labeler;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;
using idunno.Bluesky.Labeler.Maintenance;
using idunno.Bluesky.Labeler.Moderation;
using idunno.Bluesky.Labeler.Storage;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging.Testing;

namespace idunno.Bluesky.AspNet.Labeler.Integration.Test;

/// <summary>Shared constants, request builders and server construction for the moderation integration test classes, which are separate classes so xUnit runs them in parallel.</summary>
public abstract partial class ModerationTestBase
{
    protected static readonly Did s_administrator = new("did:plc:administration-actor");
    protected static readonly Did s_reporter = new("did:plc:reporter");
    protected const string Cid = "bafyreihdwdcefgh4dqkjv67uzcmw7ojee6xedzdetojuzjevtenxquvyku";
    protected const string Declaration = """
        {"$type":"app.bsky.labeler.service","createdAt":"2026-01-01T00:00:00Z",
         "policies":{"labelValues":["spam"],"labelValueDefinitions":[]},"subjectTypes":["account","record"]}
        """;
    protected const string Report = """
        {"reasonType":"tools.ozone.report.defs#reasonMisleadingSpam","reason":"Please review.",
         "subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:subject"}}
        """;
}

/// <summary>Core moderation workflow, publication and administration tests.</summary>
public class ModerationTests : ModerationTestBase
{
    [Theory]
    [InlineData("account", 0)]
    [InlineData("record", 4)]
    public async Task CaseLabelChoicesUseOneSnapshotForDisplayedAndRequestedSequence(string kind, int replacementCommit)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(
            key: key,
            identity: identity,
            controlDatabaseTime: true);
        await VerifyPolicyAsync(fixture);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller caller = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        ILabelModerationStore cases = fixture.Services.GetRequiredService<ILabelModerationStore>();
        Did did = new("did:plc:subject");
        AtUri record = new("at://did:plc:subject/app.bsky.feed.post/case-label-snapshot");
        Cid cid = new(Cid);
        bool recordSubject = kind == "record";
        LabelReportSubject subject = recordSubject
            ? LabelReportSubject.Record(record, cid)
            : LabelReportSubject.Account(did);
        LabelTarget target = recordSubject ? LabelTarget.Record(record, cid) : LabelTarget.Account(did);
        string uri = recordSubject ? record.ToString() : did.Value;
        Cid? labelCid = recordSubject ? cid : null;
        DateTimeOffset now = fixture.DatabaseClock.GetUtcNow();
        await fixture.Store.AppendAsync(
            operationId: "case-label-snapshot-original",
            labels: [new(key.CreateLabel(
                source: TestServerBuilder.s_issuer,
                uri: uri,
                value: "spam",
                creationTimestamp: now,
                cid: labelCid))],
            cancellationToken: token);
        LabelCaseReceipt opened = Assert.IsType<LabelCaseReceipt>((
            await cases.ChangeCaseAsync(
                caller: caller,
                change: new(
                    operationId: "open-case-label-snapshot",
                    subject: subject,
                    action: LabelCaseAction.Open,
                    reason: "Inspect the reported record."),
                cancellationToken: token)).Result);
        SqliteLabelStore store = (SqliteLabelStore)fixture.Store;
        int transactions = 0;
        bool replacementWritten = false;
        if (replacementCommit > 0)
        {
            store.AfterCommitAsync = async (_, _) =>
            {
                if (++transactions == replacementCommit)
                {
                    store.AfterCommitAsync = null;
                    await fixture.Store.AppendAsync(
                        operationId: "case-label-snapshot-replacement",
                        labels: [new(key.CreateLabel(
                            source: TestServerBuilder.s_issuer,
                            uri: uri,
                            value: "spam",
                            creationTimestamp: now.AddSeconds(1),
                            cid: labelCid))],
                        cancellationToken: token);
                    replacementWritten = true;
                }
            };
        }

        AdministrationResponse response;
        try
        {
            response = await fixture.Services.GetRequiredService<AdministrationDispatcher>().DispatchAsync(
                caller,
                new(
                    Method: "getCaseLabels",
                    Reason: "Inspect the case label snapshot.",
                    Moderation: new(CaseId: opened.Case.Id)),
                token);
        }
        finally
        {
            store.AfterCommitAsync = null;
        }

        Assert.Equal(replacementCommit > 0, replacementWritten);
        Assert.True(response.Succeeded, response.Message);
        ModerationLabelChoiceView choice = Assert.Single(response.Moderation!.LabelChoices!);
        Assert.True(choice.Applied);
        Assert.Equal(1, choice.Sequence);
        Assert.Equal(1, Assert.Single(choice.AppliedVersions!).Sequence);
        Assert.False(choice.UriWide);
        if (!recordSubject)
        {
            Assert.Empty(response.Moderation.AccountLabels!);
            Assert.Empty(response.Moderation.AccountLabelChoices!);
        }

        LabelDecisionSnapshot latest = (await fixture.Store.ReadDecisionAsync(
            target,
            "spam",
            token)).Result!;
        Assert.Equal(replacementWritten ? 2 : 1, latest.CurrentLabel!.Sequence);
    }

    [Theory]
    [InlineData("at://not a did/app.bsky.feed.post/1")]
    [InlineData("at://did:plc:x/bad..nsid/1")]
    [InlineData("at://did:plc:x/app.bsky.feed.post/bad key!")]
    public async Task MalformedLocalMuteSubjectsReturnInvalidRequestAndPreserveHost(string subject)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        AdministrationDispatcher dispatcher = fixture.Services.GetRequiredService<AdministrationDispatcher>();
        using LocalAdministrationHost host = new(
            endpoint: "unused",
            dispatcher: dispatcher,
            store: team,
            logger: NullLogger<LocalAdministrationHost>.Instance);
        string command = $$$"""
            {"method":"changeMute","operationId":"malformed-mute","reason":"Reject an invalid subject.",
             "moderation":{"muteSubject":{{{JsonSerializer.Serialize(subject)}}}}}
            """;
        using MemoryStream responseStream = new();
        await host.ProcessAsync(
            stream: responseStream,
            peer: "uid:0",
            stoppingToken: token,
            preReadPayload: Encoding.UTF8.GetBytes(command));
        responseStream.Position = 0;
        using JsonDocument response = JsonDocument.Parse(await LabelerLocalAdministration.ReadFrameAsync(
            responseStream, AdministrationWire.MaximumResponseBytes, token));
        Assert.False(response.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.Equal("InvalidRequest", response.RootElement.GetProperty("error").GetString());
        IReadOnlyList<LabelAdministrationReceipt> audit = (await team.GetAdministrationAuditAsync(
            administrator, cancellationToken: token)).Result!;
        Assert.Contains(audit, receipt => !receipt.Succeeded && receipt.Actor == administrator.Actor &&
            receipt.Reason == "Malformed local administrative invocation.");
        AdministrationResponse mutes = await dispatcher.DispatchAsync(
            caller: administrator,
            command: new(Method: "getMutes", Limit: 100, Moderation: new()),
            token: token);
        Assert.True(mutes.Succeeded, mutes.Message);
        Assert.Empty(mutes.Moderation!.Mutes!);
        Assert.Empty((await fixture.Services.GetRequiredService<ILabelModerationStore>()
            .GetCasesAsync(caller: administrator, cancellationToken: token)).Result!);
        Assert.Equal(0, (await fixture.Store.GetStateAsync(token)).IssuedThrough);

        using MemoryStream nextResponse = new();
        await host.ProcessAsync(
            stream: nextResponse,
            peer: "uid:0",
            stoppingToken: token,
            preReadPayload: """{"method":"getTeam"}"""u8.ToArray());
        nextResponse.Position = 0;
        using JsonDocument next = JsonDocument.Parse(await LabelerLocalAdministration.ReadFrameAsync(
            nextResponse, AdministrationWire.MaximumResponseBytes, token));
        Assert.True(next.RootElement.GetProperty("succeeded").GetBoolean());
    }

    [Theory]
    [InlineData("notaturi", false)]
    [InlineData("at://did:plc:x/bad..nsid/1", false)]
    [InlineData("at://did:plc:x/app.bsky.feed.post/bad key!", false)]
    [InlineData("at://not a did/app.bsky.feed.post/1", false)]
    [InlineData("at://did:plc:x/bad..nsid/1", true)]
    [InlineData("at://did:plc:x/app.bsky.feed.post/bad key!", true)]
    [InlineData("at://not a did/app.bsky.feed.post/1", true)]
    public async Task MalformedIntakeSubjectsAreRejectedBeforeAuthenticationWithoutWrites(string uri, bool repoRef)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        IReadOnlyList<LabelAdministrationReceipt> before = (await team.GetAdministrationAuditAsync(
            administrator, cancellationToken: token)).Result!;
        string subject = repoRef
            ? JsonSerializer.Serialize(new Dictionary<string, string> { ["$type"] = "com.atproto.admin.defs#repoRef", ["did"] = uri })
            : JsonSerializer.Serialize(new Dictionary<string, string> { ["$type"] = "com.atproto.repo.strongRef", ["uri"] = uri, ["cid"] = Cid });
        foreach (bool appeal in new[] { false, true })
        {
            string method = appeal ? "tools.ozone.inbox.appealActionedSubject" : "com.atproto.moderation.createReport";
            string body = appeal
                ? $$$"""{"subject":{{{subject}}},"action":{"$type":"tools.ozone.inbox.appealActionedSubject#labelRef","val":"spam"}}"""
                : $$"""{"subject":{{subject}},"reasonType":"tools.ozone.report.defs#reasonMisleadingSpam"}""";
            using HttpRequestMessage request = new(HttpMethod.Post, "/xrpc/" + method)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            AdministrationTests.AddTrustedProxyHeaders(request);
            using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using JsonDocument error = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
            Assert.Equal(appeal ? "InvalidAppealSubject" : "InvalidRequest", error.RootElement.GetProperty("error").GetString());
        }

        Assert.Equal(before, (await team.GetAdministrationAuditAsync(administrator, cancellationToken: token)).Result!);
        Assert.Empty((await fixture.Services.GetRequiredService<ILabelReportStore>()
            .GetReportsAsync(administrator, cancellationToken: token)).Result!);
        Assert.Empty((await fixture.Services.GetRequiredService<ILabelAppealStore>()
            .GetAppealsAsync(caller: administrator, cancellationToken: token)).Result!);
        Assert.Empty((await fixture.Services.GetRequiredService<ILabelModerationStore>()
            .GetCasesAsync(caller: administrator, cancellationToken: token)).Result!);
        Assert.Equal(0, (await fixture.Store.GetStateAsync(token)).IssuedThrough);
        Assert.DoesNotContain(fixture.Services.GetFakeLogCollector().GetSnapshot(), entry => entry.Level >= LogLevel.Error);
    }

    [Theory]
    [InlineData("", 1)]
    [InlineData(" ", 1)]
    [InlineData("a", 129)]
    [InlineData("\u00e9", 65)]
    [InlineData("\0", 1)]
    public async Task InvalidAppealLabelValuesReturnInputErrorsWithOrWithoutAuthentication(string value, int repetitions)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        IReadOnlyList<LabelAdministrationReceipt> before = (await team.GetAdministrationAuditAsync(
            administrator, cancellationToken: token)).Result!;
        string label = string.Concat(Enumerable.Repeat(value, repetitions));
        string body = $$$"""
            {"subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:reporter"},
             "action":{"$type":"tools.ozone.inbox.appealActionedSubject#labelRef","val":{{{JsonSerializer.Serialize(label)}}}}}
            """;
        const string method = "tools.ozone.inbox.appealActionedSubject";
        foreach (bool authenticated in new[] { false, true })
        {
            using HttpRequestMessage request = new(HttpMethod.Post, "/xrpc/" + method)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            AdministrationTests.AddTrustedProxyHeaders(request);
            if (authenticated)
            {
                request.Headers.Authorization = new("Bearer", AdministrationTests.Token(
                    key: key,
                    now: fixture.Clock.GetUtcNow(),
                    audience: TestServerBuilder.s_issuer.Value,
                    method: method,
                    actor: s_reporter.Value));
            }
            using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            using JsonDocument error = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
            Assert.Equal("InvalidAppealSubject", error.RootElement.GetProperty("error").GetString());
        }
        Assert.Equal(before, (await team.GetAdministrationAuditAsync(administrator, cancellationToken: token)).Result!);
        Assert.Empty((await fixture.Services.GetRequiredService<ILabelAppealStore>()
            .GetAppealsAsync(caller: administrator, cancellationToken: token)).Result!);
        Assert.Equal(0, (await fixture.Store.GetStateAsync(token)).IssuedThrough);
        Assert.DoesNotContain(fixture.Services.GetFakeLogCollector().GetSnapshot(), entry => entry.Level >= LogLevel.Error);
    }

    [Theory]
    [InlineData("a", 128)]
    [InlineData("\u00e9", 64)]
    public void AppealLabelValuesAtUtf8ByteLimitRemainValid(string value, int repetitions)
    {
        string label = string.Concat(Enumerable.Repeat(value, repetitions));
        string body = $$$"""
            {"subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:reporter"},
             "action":{"$type":"tools.ozone.inbox.appealActionedSubject#labelRef","val":{{{JsonSerializer.Serialize(label)}}}}}
            """;
        Assert.Equal(label, ModerationWire.ParseOzoneAppeal(Encoding.UTF8.GetBytes(body)).LabelValue);
    }

    [Theory]
    [InlineData("")]
    [InlineData("v2")]
    [InlineData("v3")]
    [InlineData("unavailable")]
    public async Task SavedDraftPublicationButtonsSelectOnlyAvailableDraftsWithoutStartingPublication(string requested)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity, remoteEnabled: false, xenonUi: true);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        LabelPolicyState active = (await fixture.Services.GetRequiredService<LabelPolicyService>()
            .GetVerifiedStateAsync(cancellationToken: token)).Result!;
        LabelAdministrationCaller administrator = (await fixture.Services.GetRequiredService<ILabelAdministrationStore>()
            .AuthenticateLocalAsync("uid:0", token)).Result!;
        AdministrationDispatcher dispatcher = fixture.Services.GetRequiredService<AdministrationDispatcher>();
        using JsonDocument declaration = JsonDocument.Parse(Declaration);
        foreach (string version in new[] { "v2", "v3" })
        {
            AdministrationResponse saved = await dispatcher.DispatchAsync(
                caller: administrator,
                command: new(
                    Method: "savePolicy",
                    OperationId: "save-button-" + version,
                    Reason: "Save a publication navigation fixture.",
                    Moderation: new(
                        PolicyVersion: version,
                        Declaration: declaration.RootElement,
                        AllowAccounts: true,
                        AllowRecords: true,
                        Rules: "Keep the existing label.")),
                token: token);
            Assert.True(saved.Succeeded, saved.Message);
        }

        using HttpRequestMessage request = new(HttpMethod.Get, "/Xenon/Policy?publish=" + Uri.EscapeDataString(requested));
        request.Headers.Add("X-Test-Did", s_administrator.Value);
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        string html = await response.Content.ReadAsStringAsync(token);
        foreach (string version in new[] { "v2", "v3" })
        {
            Assert.Contains($"href=\"/Xenon/Policy?publish={version}#policy-publication\"", html, StringComparison.Ordinal);
            Assert.Contains($"data-policy-publish=\"{version}\"", html, StringComparison.Ordinal);
            Assert.Contains(requested == version
                ? $"<option value=\"{version}\" selected=\"selected\">"
                : $"<option value=\"{version}\">", html, StringComparison.Ordinal);
        }
        Assert.Contains("class=\"policy-action-button\"", html, StringComparison.Ordinal);
        Assert.Contains("fa-icon fa-download", html, StringComparison.Ordinal);
        Assert.Contains("fa-icon fa-globe", html, StringComparison.Ordinal);
        Assert.Contains("fa-icon fa-circle-xmark", html, StringComparison.Ordinal);
        Assert.Contains("name=\"confirmed\" value=\"true\" required", html, StringComparison.Ordinal);
        Assert.Contains("Publish this policy and withdraw labels it no longer includes.", html, StringComparison.Ordinal);
        Assert.Contains("If publication fails, labels already withdrawn will stay withdrawn.", html, StringComparison.Ordinal);
        Assert.Contains("class=\"table-pagination policy-draft-count\">2 saved drafts", html, StringComparison.Ordinal);
        Assert.DoesNotContain("irreversible batched negation", html, StringComparison.Ordinal);
        Assert.True(html.IndexOf("policy-draft-count", StringComparison.Ordinal) >
            html.IndexOf("data-policy-publish=\"v2\"", StringComparison.Ordinal));
        LabelPolicyState unchanged = (await fixture.Services.GetRequiredService<ILabelPolicyStore>().ReadPolicyStateAsync(token))!;
        Assert.Equal(active.Revision, unchanged.Revision);
        Assert.Equal(LabelPolicyPhase.VerifiedActive, unchanged.Phase);
    }

    [Theory]
    [InlineData(false, true, "token-audience-mismatch")]
    [InlineData(false, false, "token-method-mismatch")]
    [InlineData(true, true, "token-audience-mismatch")]
    [InlineData(true, false, "token-method-mismatch")]
    public async Task AuthenticationLogsIdentifyFailedCheckWithoutLeakingRequestContents(bool appeal, bool wrongAudience, string category)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity);
        string method = appeal ? "tools.ozone.inbox.appealActionedSubject" : "com.atproto.moderation.createReport";
        const string privateReason = "Confidential appeal diagnostic sentinel";
        string body = appeal
            ? $$"""
                {"subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:reporter"},
                 "action":{"$type":"tools.ozone.inbox.appealActionedSubject#labelRef","val":"spam"},
                 "reason":"{{privateReason}}"}
                """
            : Report;
        string assertion = AdministrationTests.Token(
            key: key,
            now: fixture.Clock.GetUtcNow(),
            audience: wrongAudience ? "did:plc:other#atproto_labeler" : TestServerBuilder.s_issuer.Value + "#atproto_labeler",
            method: wrongAudience ? method : "dev.idunno.labeler.admin.issueLabel",
            actor: s_reporter.Value);
        using HttpRequestMessage request = new(HttpMethod.Post, "/xrpc/" + method)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        AdministrationTests.AddTrustedProxyHeaders(request);
        request.Headers.Authorization = new("Bearer", assertion);
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        FakeLogRecord record = Assert.Single(fixture.Services.GetFakeLogCollector().GetSnapshot(),
            entry => entry.Id.Id == 2 && entry.Category == typeof(LabelerModerationHost).FullName);
        Assert.Equal(LogLevel.Warning, record.Level);
        Assert.Contains(method, record.Message, StringComparison.Ordinal);
        Assert.Contains(category, record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(assertion, record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(privateReason, record.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(s_reporter.Value, record.Message, StringComparison.Ordinal);
        Assert.Null(record.Exception);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        IReadOnlyList<LabelAdministrationReceipt> audit = (await team.GetAdministrationAuditAsync(
            administrator, cancellationToken: token)).Result!;
        Assert.DoesNotContain(audit, entry => entry.Action == "appeal-intake");
    }

    [Fact]
    public async Task MissingAppealLabelLogsSpecificReasonAndRequestIdentifier()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity);
        const string body = """
            {"subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:reporter"},
             "action":{"$type":"tools.ozone.inbox.appealActionedSubject#labelRef","val":"spam"}}
            """;
        using HttpRequestMessage request = new(HttpMethod.Post, "/xrpc/tools.ozone.inbox.appealActionedSubject")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        AdministrationTests.AddTrustedProxyHeaders(request);
        request.Headers.Authorization = new("Bearer", AdministrationTests.Token(
            key: key,
            now: fixture.Clock.GetUtcNow(),
            audience: TestServerBuilder.s_issuer.Value,
            method: "tools.ozone.inbox.appealActionedSubject",
            actor: s_reporter.Value));
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        FakeLogRecord record = Assert.Single(fixture.Services.GetFakeLogCollector().GetSnapshot(),
            entry => entry.Id.Id == 3 && entry.Category == typeof(LabelerModerationHost).FullName);
        Assert.Contains("label-missing", record.Message, StringComparison.Ordinal);
        Assert.Contains(record.StructuredState!, entry => entry.Key == "RequestId" && !string.IsNullOrWhiteSpace(entry.Value));
        Assert.Null(record.Exception);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        IReadOnlyList<LabelAdministrationReceipt> audit = (await team.GetAdministrationAuditAsync(
            administrator, cancellationToken: token)).Result!;
        LabelAdministrationReceipt rejected = Assert.Single(audit, entry => entry.Action == "appeal-intake");
        Assert.False(rejected.Succeeded);
        Assert.Equal(s_reporter, rejected.Actor);
        Assert.Equal("label-missing", rejected.Reason);
        ModerationReportAuthenticationResult authentication = await ServiceAuthentication.VerifyModerationAppealAsync(
            token: request.Headers.Authorization.Parameter!,
            labeler: TestServerBuilder.s_issuer,
            httpClient: identity,
            timeProvider: fixture.Clock,
            cancellationToken: token);
        LabelServiceResult<LabelAdministrationReceipt> replay = await fixture.Services.GetRequiredService<ILabelReportStore>()
            .AuditRejectedAppealAsync(authentication, "label-missing", token);
        Assert.False(replay.Succeeded);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, replay.Error.Code);
        IReadOnlyList<LabelAdministrationReceipt> afterReplay = (await team.GetAdministrationAuditAsync(
            administrator, cancellationToken: token)).Result!;
        Assert.Single(afterReplay, entry => entry.Action == "appeal-intake");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task HostedWithdrawalPublishesNegationsBeforeAllowingTheNewDeclaration(bool remoteEnabled)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase());
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(
            key: key,
            identity: identity,
            remoteEnabled: remoteEnabled,
            xenonUi: true,
            handles: new PublicationHandles(remoteEnabled ? new Handle("labeler.example") : Handle.Invalid));
        await fixture.Clock.WithdrawalRegistrations.Reader.ReadAsync(token);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        LabelPolicyService verifier = fixture.Services.GetRequiredService<LabelPolicyService>();
        LabelServiceResult<LabelPolicyState> active = await verifier.GetVerifiedStateAsync(cancellationToken: token);
        Assert.True(active.Succeeded, active.Error?.Message);
        LabelPolicyState activeState = active.Result!;
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        await fixture.Store.AppendAsync("initial-label", [new(key.CreateLabel(
            source: TestServerBuilder.s_issuer,
            uri: "did:plc:subject",
            value: "spam",
            creationTimestamp: activeState.DatabaseTime))], cancellationToken: token);
        using JsonDocument declaration = JsonDocument.Parse(Declaration.Replace("[\"spam\"]", "[]", StringComparison.Ordinal));
        AdministrationDispatcher dispatcher = fixture.Services.GetRequiredService<AdministrationDispatcher>();
        AdministrationResponse saved = await dispatcher.DispatchAsync(
            caller: administrator,
            command: new(
                Method: "savePolicy",
                OperationId: "draft-reduced",
                Reason: "Withdraw spam.",
                Moderation: new(
                    PolicyVersion: "v2",
                    Declaration: declaration.RootElement,
                    AllowAccounts: true,
                    AllowRecords: true,
                    Rules: "Retire spam.")),
            token: token);
        Assert.True(saved.Succeeded, saved.Message);
        using HttpRequestMessage confirmationPage = new(HttpMethod.Get, "/Xenon/Policy");
        confirmationPage.Headers.Add("X-Test-Did", s_administrator.Value);
        using HttpResponseMessage confirmation = await fixture.Client.SendAsync(confirmationPage, token);
        Assert.Equal(HttpStatusCode.OK, confirmation.StatusCode);
        string form = await confirmation.Content.ReadAsStringAsync(token);
        const string prefix = "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"";
        int start = form.IndexOf(prefix, StringComparison.Ordinal);
        Assert.NotEqual(-1, start);
        string antiforgery = form[(start + prefix.Length)..].Split('"')[0];
        using HttpRequestMessage unconfirmed = new(HttpMethod.Post, "/Xenon/Policy?handler=Publish")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(antiforgery),
                ["version"] = "v2",
                ["revision"] = activeState.Revision.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["operationId"] = "unconfirmed-publication",
                ["reason"] = "Must not withdraw without confirmation."
            })
        };
        unconfirmed.Headers.Add("X-Test-Did", s_administrator.Value);
        unconfirmed.Headers.Add("Cookie", string.Join("; ", confirmation.Headers.GetValues("Set-Cookie")
            .Select(cookie => cookie.Split(';')[0])));
        using HttpResponseMessage rejected = await fixture.Client.SendAsync(unconfirmed, token);
        Assert.Equal(HttpStatusCode.Redirect, rejected.StatusCode);
        Assert.EndsWith("#policy-publication", rejected.Headers.Location!.OriginalString, StringComparison.Ordinal);
        using HttpRequestMessage redirected = new(HttpMethod.Get, rejected.Headers.Location);
        redirected.Headers.Add("X-Test-Did", s_administrator.Value);
        redirected.Headers.Add("Cookie", string.Join("; ", rejected.Headers.GetValues("Set-Cookie")
            .Select(cookie => cookie.Split(';')[0])));
        using HttpResponseMessage errorPage = await fixture.Client.SendAsync(redirected, token);
        Assert.Equal(HttpStatusCode.OK, errorPage.StatusCode);
        Assert.Contains("Select the confirmation checkbox before publishing.", await errorPage.Content.ReadAsStringAsync(token), StringComparison.Ordinal);

        foreach ((string pageHandler, string field, string value, string expected) in new[]
        {
            ("Publish", "revision", "invalid", "The submitted policy information was invalid."),
            ("Publish", "revision", "-1", "The submitted policy information was invalid."),
            ("Publish", "revision", "999", "The policy changed or a publication attempt is already pending."),
            ("Publish", "resumeWithdrawal", "true", "publication"),
            ("SignInAndPublish", "labelerHandle", "invalid handle", "Enter the labeler account"),
            ("SignInAndPublish", "labelerHandle", "beanslabeltest.bsky.social", "publication")
        })
        {
            Dictionary<string, string> fields = new()
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(antiforgery),
                ["confirmed"] = "true",
                ["version"] = "v2",
                ["operationId"] = "failed-publication",
                ["reason"] = "Exercise publication failure redirects.",
                [field] = value
            };
            using HttpRequestMessage failure = new(HttpMethod.Post, "/Xenon/Policy?handler=" + pageHandler)
            {
                Content = new FormUrlEncodedContent(fields)
            };
            failure.Headers.Add("X-Test-Did", s_administrator.Value);
            failure.Headers.Add("Cookie", string.Join("; ", confirmation.Headers.GetValues("Set-Cookie")
                .Select(cookie => cookie.Split(';')[0])));
            using HttpResponseMessage failed = await fixture.Client.SendAsync(failure, token);
            Assert.Equal(HttpStatusCode.Redirect, failed.StatusCode);
            Assert.EndsWith("#policy-publication", failed.Headers.Location!.OriginalString, StringComparison.Ordinal);
            using HttpRequestMessage reload = new(HttpMethod.Get, failed.Headers.Location);
            reload.Headers.Add("X-Test-Did", s_administrator.Value);
            reload.Headers.Add("Cookie", string.Join("; ", failed.Headers.GetValues("Set-Cookie")
                .Select(cookie => cookie.Split(';')[0])));
            using HttpResponseMessage reloaded = await fixture.Client.SendAsync(reload, token);
            Assert.Equal(HttpStatusCode.OK, reloaded.StatusCode);
            Assert.Contains(expected, await reloaded.Content.ReadAsStringAsync(token), StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(LabelPolicyPhase.VerifiedActive, (await fixture.Services.GetRequiredService<ILabelPolicyStore>()
            .ReadPolicyStateAsync(token))!.Phase);
        AdministrationResponse started = await dispatcher.DispatchAsync(
            caller: administrator,
            command: new(
                Method: "beginPolicyPublication",
                OperationId: "publish-reduced",
                Reason: "Confirm permanent withdrawal.",
                Moderation: new(PolicyVersion: "v2", ExpectedRevision: activeState.Revision, PreviousCid: Cid)),
            token: token);
        Assert.True(started.Succeeded, started.Message);
        Assert.Equal("Withdrawing", started.Moderation!.Policy!.Phase);
        using HttpRequestMessage get = new(HttpMethod.Get, "/Xenon/Policy");
        get.Headers.Add("X-Test-Did", s_administrator.Value);
        using HttpResponseMessage page = await fixture.Client.SendAsync(get, token);
        string html = await page.Content.ReadAsStringAsync(token);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.Contains("Label withdrawal in progress", html, StringComparison.Ordinal);
        Assert.Contains("Removing: spam", html, StringComparison.Ordinal);
        Assert.Contains("Labels already withdrawn will stay withdrawn.", html, StringComparison.Ordinal);
        Assert.Contains("Resume cleanup", html, StringComparison.Ordinal);
        Assert.Contains("Last withdrawal attempt:", html, StringComparison.Ordinal);
        Assert.Contains("Last progress:", html, StringComparison.Ordinal);
        Assert.Contains("Waiting for withdrawals to start", html, StringComparison.Ordinal);
        Assert.DoesNotContain("Cleanup may be running or paused.", html, StringComparison.Ordinal);
        int reads = handler.DeclarationReads;
        handler.Declaration = declaration.RootElement.GetRawText();
        Assert.False((await verifier.GetVerifiedStateAsync(forceVerification: true, cancellationToken: token)).Succeeded);
        Assert.Equal(reads, handler.DeclarationReads);
        ILabelPolicyStore policies = fixture.Services.GetRequiredService<ILabelPolicyStore>();
        for (int batch = 0; batch < 3; batch++)
        {
            fixture.Clock.Advance(TimeSpan.FromSeconds(5));
            await fixture.Clock.WithdrawalRegistrations.Reader.ReadAsync(token);
            LabelPolicyState state = (await policies.ReadPolicyStateAsync(token))!;
            Assert.Equal(batch == 2 ? LabelPolicyPhase.Publishing : LabelPolicyPhase.Withdrawing, state.Phase);
            if (batch == 0)
            {
                AdministrationResponse status = await dispatcher.DispatchAsync(
                    caller: administrator, command: new(Method: "getPolicy"), token: token);
                JsonElement statusJson = JsonSerializer.SerializeToElement(status, AdministrationJsonContext.Default.AdministrationResponse);
                JsonElement progress = statusJson.GetProperty("moderation").GetProperty("policy").GetProperty("withdrawal");
                DateTimeOffset activityAt = progress.GetProperty("lastActivityAt").GetDateTimeOffset();
                DateTimeOffset progressAt = progress.GetProperty("lastProgressAt").GetDateTimeOffset();
                using HttpRequestMessage progressRequest = new(HttpMethod.Get, "/Xenon/Policy");
                progressRequest.Headers.Add("X-Test-Did", s_administrator.Value);
                using HttpResponseMessage progressPage = await fixture.Client.SendAsync(progressRequest, token);
                Assert.Equal(HttpStatusCode.OK, progressPage.StatusCode);
                string progressHtml = WebUtility.HtmlDecode(await progressPage.Content.ReadAsStringAsync(token));
                Assert.Contains(activityAt.ToString("O"), progressHtml, StringComparison.Ordinal);
                Assert.Contains(progressAt.ToString("O"), progressHtml, StringComparison.Ordinal);
            }
        }
        using HttpRequestMessage publicationPage = new(HttpMethod.Get, "/Xenon/Policy");
        publicationPage.Headers.Add("X-Test-Did", s_administrator.Value);
        using HttpResponseMessage publicationResponse = await fixture.Client.SendAsync(publicationPage, token);
        Assert.Equal(HttpStatusCode.OK, publicationResponse.StatusCode);
        string publicationHtml = await publicationResponse.Content.ReadAsStringAsync(token);
        Assert.Contains(
            $"name=\"labelerHandle\" value=\"{(remoteEnabled ? "labeler.example" : string.Empty)}\"",
            publicationHtml,
            StringComparison.Ordinal);
        Assert.Equal(!remoteEnabled, publicationHtml.Contains("The labeler account handle could not be resolved.", StringComparison.Ordinal));
        LabelStoreState stream = await fixture.Store.GetStateAsync(token);
        Assert.Equal(2, stream.IssuedThrough);
        Assert.Equal(stream.IssuedThrough, stream.PublishedThrough);
        LabelDistributionPage labels = await fixture.Store.ReadDistributionAsync(
            streamId: stream.StreamId,
            after: 0,
            through: stream.PublishedThrough,
            uriPatterns: [],
            sources: [],
            cancellationToken: token);
        Assert.True(Assert.Single(labels.Labels).SignedLabel.Label.IsNegationLabel);
        Assert.True((await verifier.GetVerifiedStateAsync(forceVerification: true, cancellationToken: token)).Succeeded);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PolicyAbandonmentRequiresConfirmationAndCurrentRevisionAndRedirects(bool withdrawing)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(
            key: key,
            identity: identity,
            xenonUi: true,
            handles: new PublicationHandles(new Handle("labeler.example")));
        await fixture.Clock.WithdrawalRegistrations.Reader.ReadAsync(token);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        ILabelPolicyStore policies = fixture.Services.GetRequiredService<ILabelPolicyStore>();
        LabelPolicyState active = (await fixture.Services.GetRequiredService<LabelPolicyService>()
            .GetVerifiedStateAsync(cancellationToken: token)).Result!;
        LabelAdministrationCaller administrator = (await fixture.Services.GetRequiredService<ILabelAdministrationStore>()
            .AuthenticateLocalAsync("uid:0", token)).Result!;
        if (withdrawing)
        {
            await fixture.Store.AppendAsync("label-before-abandonment", [new(key.CreateLabel(
                source: TestServerBuilder.s_issuer,
                uri: "did:plc:subject",
                value: "spam",
                creationTimestamp: active.DatabaseTime))], cancellationToken: token);
        }
        using JsonDocument declaration = JsonDocument.Parse(Declaration.Replace("[\"spam\"]", "[]", StringComparison.Ordinal));
        AdministrationDispatcher dispatcher = fixture.Services.GetRequiredService<AdministrationDispatcher>();
        AdministrationResponse saved = await dispatcher.DispatchAsync(
            caller: administrator,
            command: new(
                Method: "savePolicy",
                OperationId: "save-abandon-draft",
                Reason: "Prepare interrupted publication.",
                Moderation: new(PolicyVersion: "abandon-v2", Declaration: declaration.RootElement, AllowAccounts: true, AllowRecords: true, Rules: "Retire spam.")),
            token: token);
        Assert.True(saved.Succeeded, saved.Message);
        AdministrationResponse started = await dispatcher.DispatchAsync(
            caller: administrator,
            command: new(
                Method: "beginPolicyPublication",
                OperationId: "interrupted-publication",
                Reason: "Begin interrupted publication.",
                Moderation: new(PolicyVersion: "abandon-v2", ExpectedRevision: active.Revision)),
            token: token);
        Assert.True(started.Succeeded, started.Message);
        LabelPolicyState pending = (await policies.ReadPolicyStateAsync(token))!;
        Assert.Equal(withdrawing ? LabelPolicyPhase.Withdrawing : LabelPolicyPhase.Publishing, pending.Phase);
        LabelStoreState before = await fixture.Store.GetStateAsync(token);
        using HttpRequestMessage get = new(HttpMethod.Get, "/Xenon/Policy");
        get.Headers.Add("X-Test-Did", s_administrator.Value);
        using HttpResponseMessage page = await fixture.Client.SendAsync(get, token);
        string html = await page.Content.ReadAsStringAsync(token);
        Assert.Contains("Abandon pending publication", html, StringComparison.Ordinal);
        Assert.Contains("Labels already withdrawn will stay withdrawn.", html, StringComparison.Ordinal);
        const string prefix = "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"";
        int start = html.IndexOf(prefix, StringComparison.Ordinal);
        Assert.NotEqual(-1, start);
        string antiforgery = WebUtility.HtmlDecode(html[(start + prefix.Length)..].Split('"')[0]);
        string cookies = string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';')[0]));
        foreach ((string confirmed, string revision, string reason, string expected) in new[]
        {
            ("false", pending.Revision.ToString(), "Cancel.", "Select the confirmation checkbox before cancelling"),
            ("true", "invalid", "Cancel.", "submitted policy information was invalid"),
            ("true", active.Revision.ToString(), "Cancel.", "The publication attempt changed. Reload it before cancelling."),
            ("true", pending.Revision.ToString(), " ", "reason"),
            ("true", pending.Revision.ToString(), string.Concat(Enumerable.Repeat("\u754c", 1400)), "reason"),
            ("true", pending.Revision.ToString(), "Restart with a correct declaration CID.", "Publication abandoned")
        })
        {
            using HttpRequestMessage post = new(HttpMethod.Post, "/Xenon/Policy?handler=AbandonPublication")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = antiforgery,
                    ["confirmed"] = confirmed,
                    ["revision"] = revision,
                    ["reason"] = reason,
                    ["operationId"] = Guid.NewGuid().ToString("N")
                })
            };
            post.Headers.Add("X-Test-Did", s_administrator.Value);
            post.Headers.Add("Cookie", cookies);
            using HttpResponseMessage response = await fixture.Client.SendAsync(post, token);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.EndsWith("#policy-publication", response.Headers.Location!.OriginalString, StringComparison.Ordinal);
            using HttpRequestMessage reload = new(HttpMethod.Get, response.Headers.Location);
            reload.Headers.Add("X-Test-Did", s_administrator.Value);
            reload.Headers.Add("Cookie", string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';')[0])));
            using HttpResponseMessage refreshed = await fixture.Client.SendAsync(reload, token);
            Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
            string refreshedHtml = WebUtility.HtmlDecode(await refreshed.Content.ReadAsStringAsync(token));
            Assert.Contains(expected, refreshedHtml, StringComparison.OrdinalIgnoreCase);
            LabelPolicyState current = (await policies.ReadPolicyStateAsync(token))!;
            if (expected == "Publication abandoned")
            {
                Assert.Equal(LabelPolicyPhase.Conflict, current.Phase);
                Assert.DoesNotContain("Abandon pending publication", refreshedHtml, StringComparison.Ordinal);
                Assert.Contains("abandon-v2 (retry interrupted publication)", refreshedHtml, StringComparison.Ordinal);
                Assert.DoesNotContain("No drafts to publish", refreshedHtml, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal(pending.Revision, current.Revision);
                Assert.Equal(pending.Phase, current.Phase);
            }
        }
        LabelStoreState after = await fixture.Store.GetStateAsync(token);
        Assert.Equal(before.IssuedThrough, after.IssuedThrough);
        AdministrationResponse restarted = await dispatcher.DispatchAsync(
            caller: administrator,
            command: new(
                Method: "beginPolicyPublication",
                OperationId: "restart-publication",
                Reason: "Use observed PDS declaration.",
                Moderation: new(PolicyVersion: "abandon-v2", ExpectedRevision: (await policies.ReadPolicyStateAsync(token))!.Revision, PreviousCid: Cid)),
            token: token);
        Assert.True(restarted.Succeeded, restarted.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WebPublicationCapturesCurrentCidAndStopsOnLookupFailure(bool missing)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        DeclarationHandler lookup = new(key.ExportPublicKeyMultibase());
        await using TestServerBuilder fixture = await CreateAsync(
            key: key,
            identity: identity,
            xenonUi: true,
            handles: new PublicationHandles(new Handle("labeler.example")),
            publicationLookup: lookup);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        LabelPolicyState active = (await fixture.Services.GetRequiredService<LabelPolicyService>()
            .GetVerifiedStateAsync(cancellationToken: token)).Result!;
        LabelAdministrationCaller administrator = (await fixture.Services.GetRequiredService<ILabelAdministrationStore>()
            .AuthenticateLocalAsync("uid:0", token)).Result!;
        using JsonDocument declaration = JsonDocument.Parse(Declaration);
        AdministrationResponse saved = await fixture.Services.GetRequiredService<AdministrationDispatcher>().DispatchAsync(
            caller: administrator,
            command: new(
                Method: "savePolicy",
                OperationId: "save-auto-cid",
                Reason: "Save an updated policy.",
                Moderation: new(PolicyVersion: "auto-cid-v2", Declaration: declaration.RootElement, AllowAccounts: true, AllowRecords: true, Rules: "Updated rules.")),
            token: token);
        Assert.True(saved.Succeeded, saved.Message);
        using HttpRequestMessage get = new(HttpMethod.Get, "/Xenon/Policy");
        get.Headers.Add("X-Test-Did", s_administrator.Value);
        using HttpResponseMessage page = await fixture.Client.SendAsync(get, token);
        string html = await page.Content.ReadAsStringAsync(token);
        Assert.DoesNotContain("name=\"previousCid\"", html, StringComparison.Ordinal);
        const string prefix = "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"";
        int start = html.IndexOf(prefix, StringComparison.Ordinal);
        Assert.NotEqual(-1, start);
        string antiforgery = WebUtility.HtmlDecode(html[(start + prefix.Length)..].Split('"')[0]);
        string cookies = string.Join("; ", page.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';')[0]));
        foreach (HttpStatusCode status in new[] { HttpStatusCode.InternalServerError, HttpStatusCode.OK })
        {
            lookup.DeclarationStatus = status == HttpStatusCode.OK && missing ? HttpStatusCode.BadRequest : status;
            using HttpRequestMessage post = new(HttpMethod.Post, "/Xenon/Policy?handler=Publish")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["__RequestVerificationToken"] = antiforgery,
                    ["confirmed"] = "true",
                    ["revision"] = active.Revision.ToString(),
                    ["reason"] = "Publish updated policy.",
                    ["operationId"] = Guid.NewGuid().ToString("N"),
                    ["version"] = "auto-cid-v2",
                    ["previousCid"] = "must-not-trust-a-posted-cid"
                })
            };
            post.Headers.Add("X-Test-Did", s_administrator.Value);
            post.Headers.Add("Cookie", cookies);
            using HttpResponseMessage response = await fixture.Client.SendAsync(post, token);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            LabelPolicyState state = (await fixture.Services.GetRequiredService<ILabelPolicyStore>().ReadPolicyStateAsync(token))!;
            if (status == HttpStatusCode.OK)
            {
                Assert.Equal(LabelPolicyPhase.Publishing, state.Phase);
                Assert.Equal(missing ? null : Cid, state.PreviousCid?.ToString());
            }
            else
            {
                Assert.Equal(active.Revision, state.Revision);
                Assert.Equal(LabelPolicyPhase.VerifiedActive, state.Phase);
                using HttpRequestMessage reload = new(HttpMethod.Get, response.Headers.Location);
                reload.Headers.Add("X-Test-Did", s_administrator.Value);
                reload.Headers.Add("Cookie", string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';')[0])));
                using HttpResponseMessage refreshed = await fixture.Client.SendAsync(reload, token);
                Assert.Contains("Publication has not started.", await refreshed.Content.ReadAsStringAsync(token), StringComparison.Ordinal);
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task VerificationTabUsesSubmissionAloneAndRetainsItsTabAfterFailure(bool unavailable)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase());
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(
            key: key,
            identity: identity,
            xenonUi: true);
        using HttpRequestMessage get = new(HttpMethod.Get, "/Xenon/Policy");
        get.Headers.Add("X-Test-Did", s_administrator.Value);
        using HttpResponseMessage page = await fixture.Client.SendAsync(get, token);
        string html = await page.Content.ReadAsStringAsync(token);
        Assert.True(html.IndexOf(">Verification</a>", StringComparison.Ordinal) > html.IndexOf(">Publication</a>", StringComparison.Ordinal));
        string verification = html[html.IndexOf("<div id=\"policy-verification\"", StringComparison.Ordinal)..];
        Assert.Contains("can activate the policy", verification, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"reason\"", verification, StringComparison.Ordinal);
        Assert.DoesNotContain("name=\"confirmed\"", verification, StringComparison.Ordinal);
        const string prefix = "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"";
        int start = verification.IndexOf(prefix, StringComparison.Ordinal);
        Assert.NotEqual(-1, start);
        string antiforgery = verification[(start + prefix.Length)..].Split('"')[0];
        if (unavailable)
        {
            handler.Declaration = Declaration.Replace("[\"spam\"]", "[]", StringComparison.Ordinal);
        }
        using HttpRequestMessage post = new(HttpMethod.Post, "/Xenon/Policy?handler=Verify")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = WebUtility.HtmlDecode(antiforgery)
            })
        };
        post.Headers.Add("X-Test-Did", s_administrator.Value);
        post.Headers.Add("Cookie", string.Join("; ", page.Headers.GetValues("Set-Cookie")
            .Select(cookie => cookie.Split(';')[0])));
        using HttpResponseMessage response = await fixture.Client.SendAsync(post, token);
        Assert.Equal(unavailable ? HttpStatusCode.OK : HttpStatusCode.Redirect, response.StatusCode);
        if (unavailable)
        {
            string failed = await response.Content.ReadAsStringAsync(token);
            Assert.Contains("data-policy-verification-submitted=\"true\"", failed, StringComparison.Ordinal);
            Assert.DoesNotContain("Confirm policy verification before submitting.", failed, StringComparison.Ordinal);
        }
        else
        {
            Assert.EndsWith("#policy-verification", response.Headers.Location!.ToString(), StringComparison.Ordinal);
            Assert.Equal(LabelPolicyPhase.VerifiedActive, (await fixture.Services.GetRequiredService<ILabelPolicyStore>()
                .ReadPolicyStateAsync(token))!.Phase);
        }
    }

    [Fact]
    public async Task HostedWithdrawalResumesFromDurableCheckpointOnRestartWithoutRemoteAdministration()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder original = await CreateAsync(key, identity);
        await original.Clock.WithdrawalRegistrations.Reader.ReadAsync(token);
        LabelPolicyState active = (await original.Services.GetRequiredService<LabelPolicyService>()
            .GetVerifiedStateAsync(cancellationToken: token)).Result!;
        LabelAdministrationCaller administrator = (await original.Services.GetRequiredService<ILabelAdministrationStore>()
            .AuthenticateLocalAsync("uid:0", token)).Result!;
        await original.Store.AppendAsync("initial-label", [new(key.CreateLabel(
            source: TestServerBuilder.s_issuer,
            uri: "did:plc:subject",
            value: "spam",
            creationTimestamp: active.DatabaseTime))], cancellationToken: token);
        using JsonDocument declaration = JsonDocument.Parse(Declaration.Replace("[\"spam\"]", "[]", StringComparison.Ordinal));
        ILabelPolicyStore policies = original.Services.GetRequiredService<ILabelPolicyStore>();
        Assert.True((await policies.SavePolicyAsync(
            caller: administrator,
            operationId: "draft-reduced",
            policy: new(
                version: "v2",
                declaration: declaration.RootElement,
                allowAccounts: true,
                allowRecords: true,
                rules: "Retire spam."),
            reason: "Withdraw spam.",
            cancellationToken: token)).Succeeded);
        Assert.True((await policies.BeginPolicyPublicationAsync(
            caller: administrator,
            operationId: "publish-reduced",
            version: "v2",
            expectedRevision: active.Revision,
            previousCid: new(Cid),
            reason: "Confirm permanent withdrawal.",
            cancellationToken: token)).Succeeded);
        original.Clock.Advance(TimeSpan.FromSeconds(5));
        await original.Clock.WithdrawalRegistrations.Reader.ReadAsync(token);
        LabelPolicyState checkpoint = (await policies.ReadPolicyStateAsync(token))!;
        Assert.Equal(LabelPolicyPhase.Withdrawing, checkpoint.Phase);
        Assert.Equal(1, (await original.Store.GetStateAsync(token)).IssuedThrough);
        await original.StopAsync();

        await using TestServerBuilder restarted = await TestServerBuilder.CreateAsync(
            database: original.DatabasePath,
            configureAdministration: services =>
            {
                services.AddLabelerModeration(issuer: TestServerBuilder.s_issuer, httpClient: identity);
                services.AddLabelerAdministration(new(TestServerBuilder.s_issuer, "labeler_admin"), key, identity);
            },
            remoteAdministrationEnabled: false,
            moderation: true);
        await restarted.Clock.WithdrawalRegistrations.Reader.ReadAsync(token);
        ILabelPolicyStore recoveredPolicies = restarted.Services.GetRequiredService<ILabelPolicyStore>();
        LabelPolicyState recovered = (await recoveredPolicies.ReadPolicyStateAsync(token))!;
        Assert.Equal("publish-reduced", recovered.PublicationOperationId);
        Assert.Equal(checkpoint.Revision + 1, recovered.Revision);
        Assert.Equal(LabelPolicyPhase.Withdrawing, recovered.Phase);
        Assert.Equal(2, (await restarted.Store.GetStateAsync(token)).IssuedThrough);
        restarted.Clock.Advance(TimeSpan.FromSeconds(5));
        await restarted.Clock.WithdrawalRegistrations.Reader.ReadAsync(token);
        Assert.Equal(LabelPolicyPhase.Publishing, (await recoveredPolicies.ReadPolicyStateAsync(token))!.Phase);
        LabelStoreState stream = await restarted.Store.GetStateAsync(token);
        Assert.Equal(2, stream.IssuedThrough);
        Assert.Equal(stream.IssuedThrough, stream.PublishedThrough);
    }

    [Theory]
    [InlineData(10001)]
    [InlineData(15005000)]
    [InlineData(863999999999)]
    public void RegistrationRejectsFractionalMillisecondFreshness(long ticks)
    {
        ServiceCollection services = new();
        services.AddSqliteLabelStorage("Data Source=registration-only.db");
        using HttpClient identity = new();
        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
            services.AddLabelerModeration(
                issuer: TestServerBuilder.s_issuer,
                httpClient: identity,
                options: new() { VerificationFreshness = TimeSpan.FromTicks(ticks) }));
        Assert.Contains(nameof(LabelerModerationOptions.VerificationFreshness), exception.ParamName!, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1500)]
    [InlineData(86400000)]
    public void RegistrationAcceptsWholeMillisecondFreshness(int milliseconds)
    {
        ServiceCollection services = new();
        services.AddSqliteLabelStorage("Data Source=registration-only.db");
        using HttpClient identity = new();
        Assert.Same(services, services.AddLabelerModeration(
            issuer: TestServerBuilder.s_issuer,
            httpClient: identity,
            options: new() { VerificationFreshness = TimeSpan.FromMilliseconds(milliseconds) }));
    }

    [Theory]
    [InlineData(1500)]
    [InlineData(86400000)]
    public async Task WholeMillisecondFreshnessPersistsExactlyAndPolicyHealthSucceeds(int milliseconds)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        TimeSpan freshness = TimeSpan.FromMilliseconds(milliseconds);
        await using TestServerBuilder fixture = await CreateAsync(
            key: key,
            identity: identity,
            options: new() { VerificationFreshness = freshness },
            controlDatabaseTime: true);
        LabelPolicyState state = (await fixture.Services.GetRequiredService<ILabelPolicyStore>()
            .ReadPolicyStateAsync(TestContext.Current.CancellationToken))!;
        Assert.Equal(freshness, state.VerificationFreshness);
        Assert.True((await fixture.Services.GetRequiredService<LabelPolicyService>()
            .GetVerifiedStateAsync(cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        using HttpResponseMessage health = await fixture.Client.GetAsync(
            "/health/labeler/moderation", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScheduledVerificationRefreshesActivePolicyOrRecordsDriftWithoutTraffic(bool drift)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase());
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        LabelPolicyService verifier = fixture.Services.GetRequiredService<LabelPolicyService>();
        Assert.True((await verifier.GetVerifiedStateAsync(cancellationToken: token)).Succeeded);
        ILabelPolicyStore store = fixture.Services.GetRequiredService<ILabelPolicyStore>();
        LabelPolicyState before = (await store.ReadPolicyStateAsync(token))!;
        if (drift)
        {
            handler.Declaration = Declaration.Replace("\"spam\"", "\"scam\"", StringComparison.Ordinal);
        }
        fixture.Clock.Advance(TimeSpan.FromMinutes(5));
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        LabelPolicyState after = (await store.ReadPolicyStateAsync(token))!;
        Assert.Equal(2, handler.DeclarationReads);
        Assert.Equal(drift ? LabelPolicyPhase.Conflict : LabelPolicyPhase.VerifiedActive, after.Phase);
        if (drift)
        {
            Assert.Null(after.VerifiedUntil);
        }
        else
        {
            Assert.True(after.VerifiedUntil >= before.VerifiedUntil);
            Assert.True(after.Revision > before.Revision);
            Assert.Equal(TimeSpan.FromMinutes(30), after.VerificationFreshness);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScheduledVerificationDoesNotActivatePendingOrAbandonedPublication(bool abandon)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase());
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        ILabelPolicyStore store = fixture.Services.GetRequiredService<ILabelPolicyStore>();
        if (abandon)
        {
            LabelAdministrationCaller administrator = (await fixture.Services.GetRequiredService<ILabelAdministrationStore>()
                .AuthenticateLocalAsync("uid:0", token)).Result!;
            LabelPolicyState pending = (await store.ReadPolicyStateAsync(token))!;
            Assert.True((await store.AbandonPolicyPublicationAsync(
                caller: administrator,
                operationId: "abandon-for-verifier",
                expectedRevision: pending.Revision,
                reason: "Stop publication.",
                cancellationToken: token)).Succeeded);
        }
        fixture.Clock.Advance(TimeSpan.FromMinutes(5));
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        Assert.Equal(0, handler.DeclarationReads);
        Assert.Equal(abandon ? LabelPolicyPhase.Conflict : LabelPolicyPhase.Publishing,
            (await store.ReadPolicyStateAsync(token))!.Phase);
    }

    [Theory]
    [InlineData(5000, HttpStatusCode.OK)]
    [InlineData(5001, HttpStatusCode.ServiceUnavailable)]
    public async Task HealthRespectsDatabaseClockRollbackTolerance(int rollbackMilliseconds, HttpStatusCode expected)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity, controlDatabaseTime: true);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        await VerifyPolicyAsync(fixture);
        LabelPolicyState state = (await fixture.Services.GetRequiredService<ILabelPolicyStore>().ReadPolicyStateAsync(token))!;
        await using Microsoft.Data.Sqlite.SqliteConnection connection = new($"Data Source={fixture.DatabasePath};Pooling=False");
        await connection.OpenAsync(token);
        await using Microsoft.Data.Sqlite.SqliteCommand update = connection.CreateCommand();
        update.CommandText = """
            UPDATE label_policy_gate
            SET payload=CAST(json_set(CAST(payload AS TEXT),'$.VerifiedUntil', @deadline) AS BLOB)
            WHERE id=1
            """;
        update.Parameters.AddWithValue("@deadline", state.VerifiedUntil!.Value.AddMilliseconds(rollbackMilliseconds).ToUnixTimeMilliseconds());
        Assert.Equal(1, await update.ExecuteNonQueryAsync(token));
        using HttpResponseMessage response = await fixture.Client.GetAsync("/health/labeler/moderation", token);
        Assert.Equal(expected, response.StatusCode);
    }

    [Fact]
    public async Task HealthReadsStoredFreshnessWithoutStartingRemoteVerification()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase());
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        using HttpResponseMessage pending = await fixture.Client.GetAsync("/health/labeler/moderation", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, pending.StatusCode);
        Assert.Equal(0, handler.DeclarationReads);
        Assert.True((await fixture.Services.GetRequiredService<LabelPolicyService>()
            .GetVerifiedStateAsync(cancellationToken: token)).Succeeded);
        handler.BlockDeclarationReads = true;
        using HttpResponseMessage fresh = await fixture.Client.GetAsync("/health/labeler/moderation", token);
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        Assert.Equal(1, handler.DeclarationReads);
        fixture.Clock.Advance(TimeSpan.FromMinutes(5));
        await handler.DeclarationRequested.Task.WaitAsync(token);
        fixture.Clock.Advance(TimeSpan.FromMinutes(26));
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        await using Microsoft.Data.Sqlite.SqliteConnection connection = new($"Data Source={fixture.DatabasePath};Pooling=False");
        await connection.OpenAsync(token);
        await using Microsoft.Data.Sqlite.SqliteCommand expire = connection.CreateCommand();
        expire.CommandText = """
            UPDATE label_policy_gate
            SET payload=CAST(json_set(CAST(payload AS TEXT),'$.VerifiedUntil',
                CAST((julianday('now')-2440587.5)*86400000 AS INTEGER)-1) AS BLOB)
            WHERE id=1
            """;
        Assert.Equal(1, await expire.ExecuteNonQueryAsync(token));
        LabelPolicyState expired = (await fixture.Services.GetRequiredService<ILabelPolicyStore>().ReadPolicyStateAsync(token))!;
        Assert.True(expired.VerifiedUntil <= expired.DatabaseTime);
        using HttpResponseMessage unhealthy = await fixture.Client.GetAsync("/health/labeler/moderation", token);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, unhealthy.StatusCode);
        Assert.Equal(2, handler.DeclarationReads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StandardReportWorksWithRemoteAdministrationDisabledAndDoesNotCreateTeamAuthority(bool legacy)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase());
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(TestContext.Current.CancellationToken);
        await VerifyPolicyAsync(fixture);
        using MetricCollector<long> metrics = new(
            fixture.Services.GetRequiredService<IMeterFactory>(), LabelerModerationHost.MeterName,
            "idunno.bluesky.labeler.moderation.reports");
        using HttpRequestMessage request = ReportRequest(key, fixture.Clock.GetUtcNow(), legacy: legacy);
        string assertion = request.Headers.Authorization!.Parameter!;
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument output = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, output.RootElement.GetProperty("id").GetInt64());
        Assert.Equal(s_reporter.Value, output.RootElement.GetProperty("reportedBy").GetString());
        Assert.Equal("com.atproto.admin.defs#repoRef", output.RootElement.GetProperty("subject").GetProperty("$type").GetString());
        Assert.False(output.RootElement.TryGetProperty("succeeded", out _));
        Assert.False(output.RootElement.TryGetProperty("caseId", out _));
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        Assert.Equal(1, handler.DeclarationReads);
        using HttpRequestMessage replay = ReportRequest(key, fixture.Clock.GetUtcNow());
        replay.Headers.Authorization = new("Bearer", assertion);
        using HttpResponseMessage replayed = await fixture.Client.SendAsync(replay, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.StatusCode);
        using HttpResponseMessage administration = await fixture.Client.GetAsync(
            "/xrpc/dev.idunno.labeler.admin.getTeam", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, administration.StatusCode);
        Assert.Equal(0, (await fixture.Store.GetStateAsync(TestContext.Current.CancellationToken)).IssuedThrough);
        Assert.Contains(metrics.GetMeasurementSnapshot(), measurement => measurement.Value == 1 &&
            measurement.Tags.Any(tag => tag.Key == "outcome" && Equals(tag.Value, "accepted")));
        Assert.All(metrics.GetMeasurementSnapshot(), measurement => Assert.All(measurement.Tags, tag => Assert.Equal("outcome", tag.Key)));
    }

    [Fact]
    public async Task OutOfScopeReportReasonsReturnNormalReceiptsButAreAutomaticallyHandled()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        string declaration = Declaration.TrimEnd()[..^1] + ""","reasonTypes":["tools.ozone.report.defs#reasonOther"]}""";
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()) { Declaration = declaration });
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity, declarationJson: declaration);
        await VerifyPolicyAsync(fixture);
        using HttpRequestMessage request = ReportRequest(key, fixture.Clock.GetUtcNow());
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument output = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        Assert.Equal("tools.ozone.report.defs#reasonMisleadingSpam", output.RootElement.GetProperty("reasonType").GetString());
        Assert.False(output.RootElement.TryGetProperty("resolutionReason", out _));
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller caller = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        LabelModerationReport report = (await fixture.Services.GetRequiredService<ILabelReportStore>().GetReportAsync(
            caller, output.RootElement.GetProperty("id").GetInt64(), token)).Result!;
        Assert.Equal("Not Applicable", report.ResolutionReason);
        Assert.NotNull(report.DecisionOperationId);
        Assert.Equal(0, (await fixture.Store.GetStateAsync(token)).IssuedThrough);
        using HttpRequestMessage replay = ReportRequest(key, fixture.Clock.GetUtcNow());
        replay.Headers.Authorization = request.Headers.Authorization;
        using HttpResponseMessage replayed = await fixture.Client.SendAsync(replay, token);
        Assert.Equal(HttpStatusCode.Unauthorized, replayed.StatusCode);
    }

    [Theory]
    [InlineData("""{"reasonType":"x","subject":null}""")]
    [InlineData("""{"reasonType":"x","reportedBy":"did:plc:forged","subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:subject"}}""")]
    [InlineData("""{"reasonType":"x","reasonType":"y","subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:subject"}}""")]
    [InlineData("""{"reasonType":"x","subject":{"$type":"chat.bsky.convo.defs#messageRef","did":"did:plc:subject"}}""")]
    [InlineData("""{"reasonType":"x","subject":{"$type":"com.atproto.repo.strongRef","uri":"at://subject.example/app.bsky.feed.post/key","cid":"bafyreihdwdcefgh4dqkjv67uzcmw7ojee6xedzdetojuzjevtenxquvyku"}}""")]
    [InlineData("""{"reasonType":"x","subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:subject"},"modTool":{"name":"tool","meta":{"x":1,"x":2}}}""")]
    [InlineData("""{"reasonType":"\uD800","subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:subject"}}""")]
    [InlineData("""{"\uD800":"x","subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:subject"}}""")]
    [InlineData("""{"reasonType":"x","subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:subject"},"modTool":{"name":"tool","meta":{"x":"\uD800"}}}""")]
    public async Task RejectsMalformedUnsupportedAndForgedInputBeforeAuthentication(string body)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase());
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        using HttpRequestMessage request = ReportRequest(key, fixture.Clock.GetUtcNow(), body);
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(0, handler.DeclarationReads);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller caller = (await team.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result!;
        Assert.Empty((await fixture.Services.GetRequiredService<ILabelReportStore>().GetReportsAsync(
            caller, cancellationToken: TestContext.Current.CancellationToken)).Result!);
    }

    [Fact]
    public async Task AdmissionWindowUsesFakeTimeAndBoundsRequestsBeforeIdentityResolution()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase());
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(
            key, identity, new LabelerModerationOptions { ReportsPerMinute = 1 });
        for (int index = 0; index < 2; index++)
        {
            using HttpRequestMessage request = ReportRequest(key, fixture.Clock.GetUtcNow());
            request.Headers.Authorization = new("Bearer", "not-a-service-token");
            using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(index == 0 ? HttpStatusCode.Unauthorized : HttpStatusCode.TooManyRequests, response.StatusCode);
        }

        fixture.Clock.Advance(TimeSpan.FromMinutes(1));
        using HttpRequestMessage afterWindow = ReportRequest(key, fixture.Clock.GetUtcNow());
        afterWindow.Headers.Authorization = new("Bearer", "not-a-service-token");
        using HttpResponseMessage admitted = await fixture.Client.SendAsync(afterWindow, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, admitted.StatusCode);
        Assert.Equal(0, handler.DeclarationReads);
    }

    [Fact]
    public async Task PolicyDriftQueuesReportsButLeavesDistributionRoutingReady()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase());
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity, remoteEnabled: true);
        using HttpResponseMessage initiallyReady = await fixture.Client.GetAsync("/health/labeler/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, initiallyReady.StatusCode);
        LabelPolicyService verifier = fixture.Services.GetRequiredService<LabelPolicyService>();
        Assert.True((await verifier.GetVerifiedStateAsync(cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        handler.Declaration = Declaration.Replace("\"spam\"", "\"scam\"", StringComparison.Ordinal);
        Assert.False((await verifier.GetVerifiedStateAsync(forceVerification: true, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        using HttpRequestMessage request = ReportRequest(key, fixture.Clock.GetUtcNow());
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument queued = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        long pendingId = queued.RootElement.GetProperty("id").GetInt64();
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result!;
        ILabelReportStore reports = fixture.Services.GetRequiredService<ILabelReportStore>();
        Assert.Empty((await reports.GetReportsAsync(administrator, cancellationToken: TestContext.Current.CancellationToken)).Result!);
        using HttpResponseMessage distribution = await fixture.Client.GetAsync(
            "/xrpc/com.atproto.label.queryLabels?uriPatterns=*", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, distribution.StatusCode);
        using HttpResponseMessage health = await fixture.Client.GetAsync("/health/labeler/ready", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using HttpResponseMessage moderation = await fixture.Client.GetAsync("/health/labeler/moderation", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, moderation.StatusCode);
        handler.Declaration = Declaration;
        Assert.False((await verifier.GetVerifiedStateAsync(forceVerification: true, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        LabelPolicyState conflict = (await fixture.Services.GetRequiredService<ILabelPolicyStore>()
            .ReadPolicyStateAsync(TestContext.Current.CancellationToken))!;
        using HttpRequestMessage inspect = AdministrativeRequest(
            key: key, now: fixture.Clock.GetUtcNow(), method: "getPolicy", command: new());
        using HttpResponseMessage inspected = await fixture.Client.SendAsync(inspect, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, inspected.StatusCode);
        using HttpRequestMessage reconcile = AdministrativeRequest(
            key: key,
            now: fixture.Clock.GetUtcNow(),
            method: "beginPolicyPublication",
            command: new(
                OperationId: "reconcile", Reason: "Recover detected drift.",
                Moderation: new(PolicyVersion: "v1", ExpectedRevision: conflict.Revision, PreviousCid: Cid)));
        using HttpResponseMessage reconciled = await fixture.Client.SendAsync(reconcile, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, reconciled.StatusCode);
        LabelPolicyState recovered = (await verifier.GetVerifiedStateAsync(
            forceVerification: true, cancellationToken: TestContext.Current.CancellationToken)).Result!;
        LabelPendingReportBatchResult promoted = (await fixture.Services.GetRequiredService<ILabelReportStore>()
            .ProcessPendingReportsAsync(recovered.Revision, 100, TestContext.Current.CancellationToken)).Result!;
        Assert.Equal(1, promoted.Processed);
        LabelModerationReport report = Assert.Single((await reports.GetReportsAsync(
            administrator, cancellationToken: TestContext.Current.CancellationToken)).Result!);
        Assert.Equal(pendingId, report.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReportIntakeQueuesWithoutWaitingForRemotePolicyVerification(bool health)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase()) { BlockDeclarationReads = true };
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(
            key, identity, new LabelerModerationOptions { MaximumConcurrentReports = 1 });
        using HttpRequestMessage request = health
            ? new(HttpMethod.Get, "/health/labeler/moderation")
            : ReportRequest(key, fixture.Clock.GetUtcNow());
        if (health)
        {
            using HttpResponseMessage storedHealth = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, storedHealth.StatusCode);
            Assert.Equal(0, handler.DeclarationReads);
            return;
        }
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, handler.DeclarationReads);
        Assert.Equal(LabelPolicyPhase.Publishing, (await fixture.Services.GetRequiredService<ILabelPolicyStore>()
            .ReadPolicyStateAsync(TestContext.Current.CancellationToken))!.Phase);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result!;
        Assert.Empty((await fixture.Services.GetRequiredService<ILabelReportStore>()
            .GetReportsAsync(administrator, cancellationToken: TestContext.Current.CancellationToken)).Result!);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvalidRemoteDeclarationDurablyConflictsWithoutRefreshingPermission(bool deep)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase());
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        Assert.True((await fixture.Services.GetRequiredService<LabelPolicyService>().GetVerifiedStateAsync(
            cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        handler.Declaration = Declaration.TrimEnd()[..^1] + ",\"invalid\":" +
            (deep ? new string('[', 33) + "0" + new string(']', 33) : "\"" + new string('x', 65536) + "\"") + "}";
        LabelServiceResult<LabelPolicyState> result = await fixture.Services.GetRequiredService<LabelPolicyService>()
            .GetVerifiedStateAsync(forceVerification: true, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(result.Succeeded);
        Assert.Equal(LabelServiceErrorCode.PolicyUnavailable, result.Error!.Code);
        Assert.Equal(LabelPolicyPhase.Conflict, (await fixture.Services.GetRequiredService<ILabelPolicyStore>()
            .ReadPolicyStateAsync(TestContext.Current.CancellationToken))!.Phase);
        handler.Declaration = Declaration;
        Assert.False((await fixture.Services.GetRequiredService<LabelPolicyService>().GetVerifiedStateAsync(
            forceVerification: true, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
    }

    [Fact]
    public async Task AVerifierBoundToAnotherIssuerCannotReuseFreshPermission()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase());
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(TestContext.Current.CancellationToken);
        Assert.True((await fixture.Services.GetRequiredService<LabelPolicyService>()
            .GetVerifiedStateAsync(cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        LabelPolicyService wrongIssuer = new(
            issuer: s_reporter,
            store: fixture.Services.GetRequiredService<ILabelPolicyStore>(),
            httpClient: identity);
        Assert.Equal(LabelServiceErrorCode.PolicyUnavailable, (await wrongIssuer.GetVerifiedStateAsync(
            cancellationToken: TestContext.Current.CancellationToken)).Error!.Code);
        Assert.Equal(1, handler.DeclarationReads);
    }

    [Theory]
    [InlineData("""{"\uD800":true}""")]
    [InlineData("""{"value":"\uD800"}""")]
    [InlineData("""{"value":0.0}""")]
    [InlineData("""{"value":1e0}""")]
    public async Task InvalidPolicyExtensionsReturnInvalidRequestOnLocalAndHttpsAdministration(string extension)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity, remoteEnabled: true);
        string json = Declaration.TrimEnd()[..^1] + ",\"invalid\":" + extension + "}";
        using JsonDocument declaration = JsonDocument.Parse(json);
        LabelAdministrationCaller caller = (await fixture.Services.GetRequiredService<ILabelAdministrationStore>()
            .AuthenticateLocalAsync("uid:0", token)).Result!;
        AdministrationResponse local = await fixture.Services.GetRequiredService<AdministrationDispatcher>().DispatchAsync(
            caller,
            new(
                Method: "savePolicy", OperationId: "invalid", Reason: "Validate input.",
                Moderation: new(
                    PolicyVersion: "v2", Declaration: declaration.RootElement,
                    AllowAccounts: true, AllowRecords: true, Rules: "Review.")),
            token);
        Assert.False(local.Succeeded);
        Assert.Equal("InvalidRequest", local.Error);
        using HttpRequestMessage request = AdministrativeRequest(
            key: key, now: fixture.Clock.GetUtcNow(), method: "savePolicy", command: new());
        request.Content = new StringContent(
            """{"operationId":"invalid","reason":"Validate input.","moderation":{"policyVersion":"v2","declaration":""" +
                json + ""","allowAccounts":true,"allowRecords":true,"rules":"Review."}}""",
            Encoding.UTF8,
            "application/json");
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument output = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        Assert.Equal("InvalidRequest", output.RootElement.GetProperty("error").GetString());
        Assert.Single((await fixture.Services.GetRequiredService<ILabelPolicyStore>()
            .GetPolicyVersionsAsync(caller, cancellationToken: token)).Result!);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(2, false, false)]
    [InlineData(2, true, false)]
    [InlineData(0, false, true)]
    [InlineData(2, false, true)]
    public async Task BothAdministrativeAdaptersConsumeTheSameCaseAndPolicyServices(int actions, bool concurrentPolicyRefresh, bool keyless)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        DeclarationHandler handler = new(key.ExportPublicKeyMultibase()) { BlockSubjectResolution = concurrentPolicyRefresh };
        using HttpClient identity = new(handler);
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity, remoteEnabled: true);
        // A late startup verifier can otherwise refresh the policy between action preparation and commit.
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(TestContext.Current.CancellationToken);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result!;
        AdministrationDispatcher dispatcher = fixture.Services.GetRequiredService<AdministrationDispatcher>();
        using JsonDocument subject = JsonDocument.Parse("""{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:subject"}""");
        AdministrationResponse local = await dispatcher.DispatchAsync(
            caller: administrator,
            command: new(
                Method: "changeCase", OperationId: "open", Reason: "Independent manual review.",
                Moderation: new(Action: LabelCaseAction.Open, Subject: subject.RootElement)),
            token: TestContext.Current.CancellationToken);
        Assert.True(local.Succeeded, local.Message);
        using HttpRequestMessage request = new(HttpMethod.Post, "/xrpc/dev.idunno.labeler.admin.getCase");
        request.Content = new StringContent(
            JsonSerializer.Serialize(
                new AdministrationCommand(Moderation: new(CaseId: local.Moderation!.Event!.Case.Id)),
                AdministrationJsonContext.Default.AdministrationCommand),
            Encoding.UTF8,
            "application/json");
        AdministrationTests.AddTrustedProxyHeaders(request);
        request.Headers.Authorization = new("Bearer", AdministrationTests.Token(
            key: key, now: fixture.Clock.GetUtcNow(), method: "dev.idunno.labeler.admin.getCase"));
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument output = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(local.Moderation.Event.Case.Id, output.RootElement.GetProperty("moderation").GetProperty("case").GetProperty("id").GetInt64());
        Assert.True((await dispatcher.DispatchAsync(
            administrator, new(Method: "getPolicy"), TestContext.Current.CancellationToken)).Succeeded);
        AdministrationCommand decision = new(
            Method: "decideCase",
            OperationId: "decision",
            Reason: "Complete the independent review.",
            Moderation: new(
                CaseId: local.Moderation.Event.Case.Id,
                ExpectedRevision: local.Moderation.Event.Case.Revision,
                PolicyVersion: "v1",
                Actions: actions == 0 ? [] : [new(LabelOperationKind.Issue, "spam"), new(LabelOperationKind.Negate, "other")]));
        if (keyless)
        {
            AdministrationDispatcher keylessDispatcher = new(
                store: fixture.Store,
                administration: team,
                maintenance: fixture.Services.GetRequiredService<ILabelMaintenanceStore>(),
                httpClient: identity,
                signingKeyRing: null,
                policy: fixture.Services.GetRequiredService<ILabelIssuancePolicyProvider>(),
                publicEndpoint: null,
                clock: fixture.Clock,
                host: fixture.Host,
                retirementWorker: fixture.Services.GetRequiredService<RetirementWorker>());
            Assert.True((await keylessDispatcher.DispatchAsync(
                administrator, new(Method: "getPublicationState"), TestContext.Current.CancellationToken)).Succeeded);
            AdministrationResponse completed = await keylessDispatcher.DispatchAsync(
                administrator, decision, TestContext.Current.CancellationToken);
            Assert.Equal(actions == 0, completed.Succeeded);
            if (actions != 0)
            {
                Assert.Equal("IssuanceClosed", completed.Error);
            }
            Assert.Equal(0, (await fixture.Store.GetStateAsync(TestContext.Current.CancellationToken)).IssuedThrough);
            return;
        }
        using HttpRequestMessage decide = new(HttpMethod.Post, "/xrpc/dev.idunno.labeler.admin.decideCase");
        decide.Content = new StringContent(
            JsonSerializer.Serialize(decision, AdministrationJsonContext.Default.AdministrationCommand),
            Encoding.UTF8,
            "application/json");
        AdministrationTests.AddTrustedProxyHeaders(decide);
        decide.Headers.Authorization = new("Bearer", AdministrationTests.Token(
            key: key, now: fixture.Clock.GetUtcNow(), method: "dev.idunno.labeler.admin.decideCase"));
        Task<HttpResponseMessage> pendingDecision = fixture.Client.SendAsync(decide, TestContext.Current.CancellationToken);
        if (concurrentPolicyRefresh)
        {
            await handler.SubjectRequested.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.True((await fixture.Services.GetRequiredService<LabelPolicyService>().GetVerifiedStateAsync(
                forceVerification: true,
                cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
            handler.ReleaseSubject.TrySetResult();
        }
        using HttpResponseMessage decided = await pendingDecision;
        if (concurrentPolicyRefresh)
        {
            Assert.Equal(HttpStatusCode.BadRequest, decided.StatusCode);
            using JsonDocument failure = JsonDocument.Parse(await decided.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
            Assert.Equal("PolicyUnavailable", failure.RootElement.GetProperty("error").GetString());
            Assert.Equal(0, (await fixture.Store.GetStateAsync(TestContext.Current.CancellationToken)).IssuedThrough);
            return;
        }
        Assert.True(
            decided.StatusCode == HttpStatusCode.OK,
            await decided.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        AdministrationResponse recovered = await dispatcher.DispatchAsync(
            administrator, new(Method: "getCaseDecision", OperationId: "decision"), TestContext.Current.CancellationToken);
        Assert.True(recovered.Succeeded, recovered.Message);
        Assert.Equal(actions, recovered.Moderation!.Decision!.Actions.Length);
        Assert.Equal("Resolved", recovered.Moderation.Decision.Event.Case.Status);
        Assert.Equal(actions == 0 ? 0 : 1, recovered.Moderation.Decision.State.IssuedThrough);
    }

    [Fact]
    public async Task OwnerAppealsExposeCapturedLabelsOnlyThroughSharedProtectedAdministration()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity, remoteEnabled: true);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        await VerifyPolicyAsync(fixture);
        LabelAdministrationCaller administrator = (await fixture.Services.GetRequiredService<ILabelAdministrationStore>()
            .AuthenticateLocalAsync("uid:0", token)).Result!;
        AdministrationDispatcher dispatcher = fixture.Services.GetRequiredService<AdministrationDispatcher>();
        AdministrationResponse issued = await dispatcher.DispatchAsync(
            administrator,
            new(Method: "issueLabel", OperationId: "manual", Reason: "Case-independent labeling.", Target: s_reporter.Value, Value: "spam"),
            token);
        Assert.True(issued.Succeeded, issued.Message);
        const string body = """
            {"reasonType":"com.atproto.moderation.defs#reasonAppeal","reason":"Review this label.",
             "subject":{"$type":"com.atproto.admin.defs#repoRef","did":"did:plc:reporter"}}
            """;
        using HttpRequestMessage report = ReportRequest(key, fixture.Clock.GetUtcNow(), body);
        using HttpResponseMessage accepted = await fixture.Client.SendAsync(report, token);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        using JsonDocument publicOutput = JsonDocument.Parse(await accepted.Content.ReadAsByteArrayAsync(token));
        Assert.False(publicOutput.RootElement.TryGetProperty("challenges", out _));
        AdministrationResponse local = await dispatcher.DispatchAsync(administrator, new(Method: "getAppeals"), token);
        Assert.True(local.Succeeded, local.Message);
        ModerationAppealView appeal = Assert.Single(local.Moderation!.Appeals!);
        Assert.Single(appeal.Challenges);
        foreach (string method in new[] { "getAppeal", "getAppeals", "getAppealReports" })
        {
            using HttpRequestMessage inspect = AdministrativeRequest(
                key: key,
                now: fixture.Clock.GetUtcNow(),
                method: method,
                command: new(Moderation: new(AppealId: appeal.Id, CaseId: appeal.CaseId)));
            using HttpResponseMessage inspected = await fixture.Client.SendAsync(inspect, token);
            Assert.Equal(HttpStatusCode.OK, inspected.StatusCode);
            using JsonDocument output = JsonDocument.Parse(await inspected.Content.ReadAsByteArrayAsync(token));
            JsonElement moderation = output.RootElement.GetProperty("moderation");
            if (method == "getAppealReports")
            {
                Assert.Equal(1, moderation.GetProperty("reportIds").GetArrayLength());
            }

            else
            {
                Assert.Equal(1, moderation.GetProperty("appeals")[0].GetProperty("challenges")[0].GetProperty("sequence").GetInt64());
            }
        }

        LabelModerationCase moderationCase = (await fixture.Services.GetRequiredService<ILabelModerationStore>()
            .GetCaseAsync(administrator, appeal.CaseId, token)).Result!;
        using HttpRequestMessage decide = AdministrativeRequest(
            key: key,
            now: fixture.Clock.GetUtcNow(),
            method: "decideCase",
            command: new(
                OperationId: "appeal-review",
                Reason: "Explicit review without automatic corrections.",
                Moderation: new(
                    CaseId: moderationCase.Id,
                    ExpectedRevision: moderationCase.Revision,
                    PolicyVersion: "v1",
                    Actions: [],
                    AppealIds: [appeal.Id],
                    AppealOutcome: LabelAppealStatus.Upheld)));
        using HttpResponseMessage decided = await fixture.Client.SendAsync(decide, token);
        Assert.True(
            decided.StatusCode == HttpStatusCode.OK,
            await decided.Content.ReadAsStringAsync(token));
        AdministrationResponse retained = await dispatcher.DispatchAsync(
            administrator, new(Method: "getAppeal", Moderation: new(AppealId: appeal.Id)), token);
        Assert.Equal("Upheld", Assert.Single(retained.Moderation!.Appeals!).Status);
        Assert.Equal(1, (await fixture.Store.GetStateAsync(token)).IssuedThrough);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public async Task OzoneLabelAppealCapturesSelectedLabelWithOrWithoutCid(bool legacy, bool pinned, bool strongReference)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        const string declaration = """
            {"$type":"app.bsky.labeler.service","createdAt":"2026-01-01T00:00:00Z",
             "policies":{"labelValues":["spam","beansonista"],"labelValueDefinitions":[]},"subjectTypes":["account","record"],
             "reasonTypes":["com.atproto.moderation.defs#reasonOther"]}
            """;
        DeclarationHandler declarationHandler = new(key.ExportPublicKeyMultibase()) { Declaration = declaration };
        using HttpClient identity = new(declarationHandler);
        await using TestServerBuilder fixture = await CreateAsync(
            key: key,
            identity: identity,
            declarationJson: declaration,
            remoteEnabled: true);
        await fixture.Clock.PolicyVerificationRegistrations.Reader.ReadAsync(token);
        await VerifyPolicyAsync(fixture);
        LabelAdministrationCaller administrator = (await fixture.Services.GetRequiredService<ILabelAdministrationStore>()
            .AuthenticateLocalAsync("uid:0", token)).Result!;
        AdministrationDispatcher dispatcher = fixture.Services.GetRequiredService<AdministrationDispatcher>();
        const string recordUri = "at://did:plc:reporter/app.bsky.feed.post/3loqo3h6jbb2g";
        // Finish the startup review batch before creating the case so background PDS reads cannot affect this assertion.
        await fixture.Clock.DeletedPostReviewRegistrations.Reader.ReadAsync(token);
        AdministrationResponse issued = await dispatcher.DispatchAsync(
            administrator,
            new(
                Method: "issueLabel",
                OperationId: "ozone-record-label",
                Reason: "Ozone compatibility test.",
                Target: recordUri,
                Value: "beansonista",
                Cid: pinned ? Cid : null),
            token);
        Assert.True(issued.Succeeded, issued.Message);
        AdministrationResponse otherIssued = await dispatcher.DispatchAsync(
            administrator,
            new(
                Method: "issueLabel",
                OperationId: "ozone-record-other-label",
                Reason: "Ozone compatibility test.",
                Target: recordUri,
                Value: "spam",
                Cid: Cid),
            token);
        Assert.True(otherIssued.Succeeded, otherIssued.Message);
        int recordReads = declarationHandler.SubjectRecordReads;

        string body = strongReference
            ? $$"""
                {"action":{"$type":"tools.ozone.inbox.appealActionedSubject#labelRef","val":"beansonista"},
                 "subject":{"$type":"com.atproto.repo.strongRef","uri":"{{recordUri}}","cid":"{{Cid}}"},
                 "reason":"Test"}
                """
            : """
                {"action":{"$type":"tools.ozone.inbox.appealActionedSubject#labelRef","val":"beansonista"},
                 "subject":{"$type":"com.atproto.admin.defs#repoRef","did":"at://did:plc:reporter/app.bsky.feed.post/3loqo3h6jbb2g"},
                 "reason":"Test"}
                """;
        using HttpRequestMessage request = new(HttpMethod.Post, "/xrpc/tools.ozone.inbox.appealActionedSubject")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        AdministrationTests.AddTrustedProxyHeaders(request);
        request.Headers.Authorization = new("Bearer", AdministrationTests.Token(
            key: key,
            now: fixture.Clock.GetUtcNow(),
            audience: TestServerBuilder.s_issuer.Value + (legacy ? string.Empty : "#atproto_labeler"),
            method: "tools.ozone.inbox.appealActionedSubject",
            actor: s_reporter.Value));
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument output = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        JsonElement appealSubject = output.RootElement.GetProperty("subject");
        Assert.Equal(TestServerBuilder.s_issuer.Value, output.RootElement.GetProperty("src").GetString());
        Assert.Equal(recordReads + (strongReference ? 0 : 1), declarationHandler.SubjectRecordReads);
        if (strongReference)
        {
            Assert.Equal("com.atproto.repo.strongRef", appealSubject.GetProperty("$type").GetString());
            Assert.Equal(recordUri, appealSubject.GetProperty("uri").GetString());
            Assert.Equal(Cid, appealSubject.GetProperty("cid").GetString());
        }
        else
        {
            Assert.Equal("com.atproto.admin.defs#repoRef", appealSubject.GetProperty("$type").GetString());
            Assert.Equal(recordUri, appealSubject.GetProperty("did").GetString());
            Assert.False(appealSubject.TryGetProperty("cid", out _));
        }
        Assert.Equal("beansonista", output.RootElement.GetProperty("enforcement").GetProperty("labels")[0].GetString());
        Assert.Equal("pending", output.RootElement.GetProperty("appeal").GetProperty("state").GetString());

        AdministrationResponse listed = await dispatcher.DispatchAsync(administrator, new(Method: "getAppeals"), token);
        Assert.True(listed.Succeeded, listed.Message);
        ModerationAppealView appeal = Assert.Single(listed.Moderation!.Appeals!);
        Assert.Equal("Pending", appeal.Status);
        Assert.Equal(recordUri, appeal.Subject.Uri);
        Assert.Equal(strongReference ? Cid : null, appeal.Subject.Cid);
        ILabelReportStore reports = fixture.Services.GetRequiredService<ILabelReportStore>();
        LabelModerationReport saved = Assert.Single((await reports.GetReportsAsync(
            administrator,
            cancellationToken: token)).Result!);
        Assert.Equal(strongReference ? new Cid(Cid) : null, saved.Submission.Subject.Cid);
        Assert.Equal(new AtUri(recordUri), saved.Submission.Subject.RecordUri);
        ModerationChallengeView challenge = Assert.Single(appeal.Challenges);
        Assert.Equal("beansonista", challenge.Label.GetProperty("val").GetString());
        if (pinned)
        {
            Assert.Equal(Cid, challenge.Label.GetProperty("cid").GetString());
        }
        else
        {
            Assert.False(challenge.Label.TryGetProperty("cid", out _));
        }
    }

    [Theory]
    [InlineData(LabelAppealStatus.Upheld, true)]
    [InlineData(LabelAppealStatus.Superseded, true)]
    [InlineData(LabelAppealStatus.Withdrawn, true)]
    [InlineData(LabelAppealStatus.Withdrawn, false)]
    [InlineData(LabelAppealStatus.Replaced, false)]
    public async Task MismatchedAppealActionsReturnAuditedInvalidRequestsInsteadOfExceptions(LabelAppealStatus outcome, bool issue)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity, remoteEnabled: true);
        LabelAdministrationCaller administrator = (await fixture.Services.GetRequiredService<ILabelAdministrationStore>()
            .AuthenticateLocalAsync("uid:0", token)).Result!;
        AdministrationDispatcher dispatcher = fixture.Services.GetRequiredService<AdministrationDispatcher>();
        AdministrationCommand command = new(
            Method: "decideCase",
            OperationId: "invalid-appeal",
            Reason: "Reject incompatible appeal intent.",
            Moderation: new(
                CaseId: 1,
                ExpectedRevision: 1,
                PolicyVersion: "v1",
                Actions: issue ? [new(LabelOperationKind.Issue, "spam")] : [],
                AppealIds: [1],
                AppealOutcome: outcome));
        AdministrationResponse local = await dispatcher.DispatchAsync(administrator, command, token);
        Assert.False(local.Succeeded);
        Assert.Equal("InvalidRequest", local.Error);
        Assert.Contains("Your label choices do not match the appeal outcome.", local.Message, StringComparison.Ordinal);
        using HttpRequestMessage request = AdministrativeRequest(
            key: key,
            now: fixture.Clock.GetUtcNow(),
            method: "decideCase",
            command: command);
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using JsonDocument output = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        Assert.Equal("InvalidRequest", output.RootElement.GetProperty("error").GetString());
        Assert.Equal(0, (await fixture.Store.GetStateAsync(token)).IssuedThrough);
        IReadOnlyList<LabelAdministrationReceipt> audit = (await fixture.Services.GetRequiredService<ILabelAdministrationStore>()
            .GetAdministrationAuditAsync(administrator, cancellationToken: token)).Result!;
        Assert.Equal(2, audit.Count(entry => !entry.Succeeded &&
            entry.Reason.Contains("InvalidRequest", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("getPolicyVersion")]
    [InlineData("getPolicyVersions")]
    [InlineData("getPolicyHistory")]
    [InlineData("getPolicyOperation")]
    public async Task RetainedPolicyInspectionUsesProtectedPostBodies(string method)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity, remoteEnabled: true);
        Assert.True((await fixture.Services.GetRequiredService<LabelPolicyService>().GetVerifiedStateAsync(cancellationToken: token)).Succeeded);
        using HttpRequestMessage request = AdministrativeRequest(
            key: key,
            now: fixture.Clock.GetUtcNow(),
            method: method,
            command: new(OperationId: "publish", Moderation: new(PolicyVersion: "v1")));
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument output = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token));
        JsonElement moderation = output.RootElement.GetProperty("moderation");
        switch (method)
        {
            case "getPolicyVersion":
                Assert.Equal("v1", moderation.GetProperty("definition").GetProperty("version").GetString());
                break;
            case "getPolicyVersions":
                Assert.Equal(1, moderation.GetProperty("definitions").GetArrayLength());
                break;
            case "getPolicyHistory":
                Assert.Equal(3, moderation.GetProperty("policyHistory").GetArrayLength());
                break;
            default:
                Assert.Equal("Publishing", moderation.GetProperty("policyHistory")[0].GetProperty("state").GetProperty("phase").GetString());
                break;
        }
    }

    [Fact]
    public async Task WorkflowCursorCannotBeReusedWithChangedHttpsFilters()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new DeclarationHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key: key, identity: identity, remoteEnabled: true);
        LabelAdministrationCaller caller = (await fixture.Services.GetRequiredService<ILabelAdministrationStore>().AuthenticateLocalAsync("uid:0", token)).Result!;
        ILabelModerationStore cases = fixture.Services.GetRequiredService<ILabelModerationStore>();
        for (int index = 0; index < 2; index++)
        {
            string suffix = index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            Assert.True((await cases.ChangeCaseAsync(
                caller,
                new(
                    operationId: "open-" + suffix, subject: LabelReportSubject.Account(new("did:plc:subject" + suffix)),
                    action: LabelCaseAction.Open, reason: "Independent review."),
                token)).Succeeded);
        }

        using HttpRequestMessage first = AdministrativeRequest(
            key: key, now: fixture.Clock.GetUtcNow(), method: "getCaseQueue",
            command: new(Limit: 1, Moderation: new(Queue: LabelCaseWorkflow.All)));
        using HttpResponseMessage page = await fixture.Client.SendAsync(first, token);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        using JsonDocument output = JsonDocument.Parse(await page.Content.ReadAsByteArrayAsync(token));
        string cursor = output.RootElement.GetProperty("moderation").GetProperty("cursor").GetString()!;
        using HttpRequestMessage changed = AdministrativeRequest(
            key: key, now: fixture.Clock.GetUtcNow(), method: "getCaseQueue",
            command: new(Limit: 1, Moderation: new(Queue: LabelCaseWorkflow.Open, Cursor: cursor)));
        using HttpResponseMessage rejected = await fixture.Client.SendAsync(changed, token);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        using JsonDocument error = JsonDocument.Parse(await rejected.Content.ReadAsByteArrayAsync(token));
        Assert.Equal("InvalidCursor", error.RootElement.GetProperty("error").GetString());
    }
}

public abstract partial class ModerationTestBase
{
    /// <summary>Builds a method-bound authenticated request without placing confidential filters in URLs.</summary>
    private protected static HttpRequestMessage AdministrativeRequest(
        LabelSigningKey key,
        DateTimeOffset now,
        string method,
        AdministrationCommand command)
    {
        HttpRequestMessage request = new(HttpMethod.Post, "/xrpc/dev.idunno.labeler.admin." + method)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(command, AdministrationJsonContext.Default.AdministrationCommand),
                Encoding.UTF8,
                "application/json")
        };
        AdministrationTests.AddTrustedProxyHeaders(request);
        request.Headers.Authorization = new("Bearer", AdministrationTests.Token(
            key: key, now: now, method: "dev.idunno.labeler.admin." + method));
        return request;
    }

    /// <summary>Builds an explicitly enabled reporter host with a retained publication intent but no standing PDS credentials.</summary>
    private protected static async Task<TestServerBuilder> CreateAsync(
        LabelSigningKey key,
        HttpClient identity,
        LabelerModerationOptions? options = null,
        bool remoteEnabled = false,
        string declarationJson = Declaration,
        bool xenonUi = false,
        bool ozone = false,
        IDidHandleResolver? handles = null,
        DeclarationHandler? publicationLookup = null,
        bool controlDatabaseTime = false)
    {
        TestServerBuilder fixture = await TestServerBuilder.CreateAsync(
            configureAdministration: services =>
            {
                services.AddLogging(builder => builder.AddFakeLogging());
                services.AddLabelerModeration(issuer: TestServerBuilder.s_issuer, httpClient: identity, options: options);
                services.AddLabelerAdministration(new(TestServerBuilder.s_issuer, "labeler_admin"), key, identity);
                if (handles is not null)
                {
                    services.AddSingleton(handles);
                }
                if (publicationLookup is not null)
                {
                    services.PostConfigure<Microsoft.Extensions.Http.HttpClientFactoryOptions>(
                        "Xenon.PublicPreviews",
                        settings => settings.HttpMessageHandlerBuilderActions.Add(builder => builder.PrimaryHandler = publicationLookup));
                }
                if (ozone)
                {
                    services.Configure<LabelerAdministrationOptions>(settings =>
                    {
                        settings.RemoteMode = RemoteAdministrationMode.Enabled;
                    });
                }
            },
            initialize: async store =>
            {
                ILabelAdministrationStore team = (ILabelAdministrationStore)store;
                Assert.True((await team.BootstrapAsync(s_administrator, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
                LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result!;
                ILabelPolicyStore policies = (ILabelPolicyStore)store;
                using JsonDocument declaration = JsonDocument.Parse(declarationJson);
                LabelPolicyDefinition draft = new(
                    version: "v1", declaration: declaration.RootElement, allowAccounts: true, allowRecords: true, rules: "Review reports.");
                Assert.True((await policies.SavePolicyAsync(
                    administrator, "draft", draft, "Reviewed policy.", TestContext.Current.CancellationToken)).Succeeded);
                LabelPolicyState state = (await policies.ReadPolicyStateAsync(TestContext.Current.CancellationToken))!;
                Assert.True((await policies.BeginPolicyPublicationAsync(
                    caller: administrator, operationId: "publish", version: "v1", expectedRevision: state.Revision,
                    previousCid: null, reason: "Publish declaration.", cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
            },
            remoteAdministrationEnabled: remoteEnabled,
            moderation: true,
            xenonUi: xenonUi,
            ozoneAdministration: ozone,
            controlDatabaseTime: ozone || controlDatabaseTime);
        return fixture;
    }

    /// <summary>Completes the retained publication intent before exercising an actionable report path.</summary>
    private protected static async Task VerifyPolicyAsync(TestServerBuilder fixture)
    {
        LabelServiceResult<LabelPolicyState> result = await fixture.Services.GetRequiredService<LabelPolicyService>()
            .GetVerifiedStateAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded, result.Error?.Message);
    }

    /// <summary>Creates an exact-method reporter assertion over the test account's repository key.</summary>
    protected static HttpRequestMessage ReportRequest(LabelSigningKey key, DateTimeOffset now, string body = Report, bool legacy = false)
    {
        HttpRequestMessage request = new(HttpMethod.Post, "/xrpc/com.atproto.moderation.createReport")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        AdministrationTests.AddTrustedProxyHeaders(request);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AdministrationTests.Token(
            key: key, now: now, audience: TestServerBuilder.s_issuer.Value + (legacy ? string.Empty : "#atproto_labeler"),
            method: "com.atproto.moderation.createReport", actor: s_reporter.Value));
        return request;
    }

    /// <summary>Supplies a deterministic labeler identity lookup for publication rendering.</summary>
    private protected sealed class PublicationHandles(Handle handle) : IDidHandleResolver
    {
        /// <inheritdoc/>
        public ValueTask<Handle> ResolveHandleAsync(Did did, CancellationToken cancellationToken = default)
        {
            return ValueTask.FromResult(did == TestServerBuilder.s_issuer ? handle : Handle.Invalid);
        }

        /// <inheritdoc/>
        public bool TryGetCachedHandle(Did did, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Handle? cachedHandle)
        {
            cachedHandle = did == TestServerBuilder.s_issuer ? handle : Handle.Invalid;
            return true;
        }

        /// <inheritdoc/>
        public void Invalidate(Did did)
        {
        }
    }

    /// <summary>Serves exact DID documents, declaration records, and the record used by the Ozone appeal test.</summary>
    private protected sealed class DeclarationHandler(string publicKey) : HttpMessageHandler
    {
        internal string Declaration { get; set; } = ModerationTests.Declaration;
        internal int DeclarationReads { get; private set; }
        /// <summary>Gets or sets the result of the declaration lookup, independently of fixture verification.</summary>
        internal HttpStatusCode DeclarationStatus { get; set; } = HttpStatusCode.OK;
        internal int SubjectRecordReads { get; private set; }
        internal int PostVersionReads { get; private set; }
        /// <summary>Gets or sets the prior post CID exposed by the fake AppView history.</summary>
        internal string? HistoricalPostCid { get; set; }
        /// <summary>Gets or sets whether the AppView returns a malformed post-version entry.</summary>
        internal bool MalformedPostVersionResponse { get; set; }
        /// <summary>Gets or sets whether the AppView returns a valid history envelope with invalid post values.</summary>
        internal bool InvalidPostVersionRecord { get; set; }
        /// <summary>Gets or sets whether the reported record is authoritatively absent.</summary>
        internal bool MissingSubjectRecord { get; set; }
        /// <summary>Gets or sets the independently controlled reported-record response.</summary>
        internal HttpStatusCode SubjectRecordStatus { get; set; } = HttpStatusCode.OK;
        /// <summary>Gets or sets the current record version returned by the PDS.</summary>
        internal string SubjectRecordCid { get; set; } = Cid;
        /// <summary>Gets or sets whether the PDS returns an inconsistent record identity.</summary>
        internal bool InconsistentSubjectRecord { get; set; }
        /// <summary>Gets or sets whether independent repository resolution has no PDS service.</summary>
        internal bool MissingSubjectPds { get; set; }
        internal bool BlockDeclarationReads { get; set; }
        internal TaskCompletionSource DeclarationRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        /// <summary>Gets or sets whether account resolution pauses after the case policy revision has been captured.</summary>
        internal bool BlockSubjectResolution { get; set; }
        internal TaskCompletionSource SubjectRequested { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource ReleaseSubject { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <inheritdoc/>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri uri = request.RequestUri!;
            string json;
            if (uri.Host == "plc.directory")
            {
                string did = Uri.UnescapeDataString(uri.AbsolutePath.Trim('/'));
                if (did == "did:plc:subject" && BlockSubjectResolution)
                {
                    SubjectRequested.TrySetResult();
                    await ReleaseSubject.Task.WaitAsync(cancellationToken);
                }
                json = $$"""
                    {"id":"{{did}}","verificationMethod":[
                    {"id":"{{did}}#atproto","type":"Multikey","controller":"{{did}}","publicKeyMultibase":"{{publicKey}}"}],
                    "service":[{"id":"#atproto_pds","type":"AtprotoPersonalDataServer","serviceEndpoint":"https://pds.example"}]}
                    """;
                if (did == s_reporter.Value && MissingSubjectPds)
                {
                    json = json.Replace(
                        "\"serviceEndpoint\":\"https://pds.example\"",
                        "\"serviceEndpoint\":\"ftp://pds.example\"",
                        StringComparison.Ordinal);
                }
            }
            else if (uri.Host == "public.api.bsky.app" &&
                uri.AbsolutePath == "/xrpc/app.bsky.feed.getPostVersions")
            {
                PostVersionReads++;
                if (MalformedPostVersionResponse)
                {
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            """{"uri":"at://did:plc:reporter/app.bsky.feed.post/3loqo3h6jbb2g","versions":[{}]}""",
                            Encoding.UTF8,
                            "application/json")
                    };
                }

                if (InvalidPostVersionRecord)
                {
                    string invalidText = new('x', 301);
                    return new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(
                            $$"""{"uri":"at://did:plc:reporter/app.bsky.feed.post/3loqo3h6jbb2g","versions":[{"uri":"at://did:plc:reporter/app.bsky.feed.post/3loqo3h6jbb2g","cid":"{{HistoricalPostCid}}","record":{"$type":"app.bsky.feed.post","text":"{{invalidText}}","createdAt":"2026-01-02T03:04:05.000Z"},"indexedAt":"2026-01-02T03:04:06.000Z"}]}""",
                            Encoding.UTF8,
                            "application/json")
                    };
                }

                if (HistoricalPostCid is null)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest)
                    {
                        Content = new StringContent("""{"error":"NotFound"}""", Encoding.UTF8, "application/json")
                    };
                }

                const string postUri = "at://did:plc:reporter/app.bsky.feed.post/3loqo3h6jbb2g";
                json = $$"""
                    {
                      "uri":"{{postUri}}",
                      "versions":[
                        {
                          "uri":"{{postUri}}",
                          "cid":"{{HistoricalPostCid}}",
                          "author":{"did":"did:plc:reporter","handle":"reporter.example"},
                          "record":{"$type":"app.bsky.feed.post","text":"Reported text before editing","createdAt":"2026-01-02T03:04:05.000+01:00"},
                          "indexedAt":"2026-01-02T03:04:06.000Z"
                        },
                        {
                          "uri":"{{postUri}}",
                          "cid":"{{SubjectRecordCid}}",
                          "author":{"did":"did:plc:reporter","handle":"reporter.example"},
                          "record":{"$type":"app.bsky.feed.post","text":"Current text after editing","createdAt":"2026-01-02T03:04:05.000Z"},
                          "indexedAt":"2026-01-02T03:04:06.000Z",
                          "editedAt":"2026-01-02T03:05:06.000Z"
                        }
                      ]
                    }
                    """;
            }
            else if (uri.Host == "pds.example" &&
                uri.AbsolutePath == "/xrpc/com.atproto.repo.getRecord" &&
                uri.Query.Contains("collection=app.bsky.feed.post", StringComparison.Ordinal))
            {
                SubjectRecordReads++;
                Assert.Contains("rkey=3loqo3h6jbb2g", uri.Query, StringComparison.Ordinal);
                if (MissingSubjectRecord)
                {
                    return new HttpResponseMessage(HttpStatusCode.BadRequest)
                    {
                        Content = new StringContent("""{"error":"RecordNotFound","message":"The record is deleted."}""", Encoding.UTF8, "application/json")
                    };
                }
                if (SubjectRecordStatus != HttpStatusCode.OK)
                {
                    return new HttpResponseMessage(SubjectRecordStatus)
                    {
                        Content = new StringContent("""{"error":"InternalServerError"}""", Encoding.UTF8, "application/json")
                    };
                }
                string recordUri = InconsistentSubjectRecord
                    ? "at://did:plc:other/app.bsky.feed.post/3loqo3h6jbb2g"
                    : "at://did:plc:reporter/app.bsky.feed.post/3loqo3h6jbb2g";
                json = $$$"""{"uri":"{{{recordUri}}}","cid":"{{{SubjectRecordCid}}}","value":{"$type":"app.bsky.feed.post","text":"Test"}}""";
            }
            else if (uri.Host == "pds.example" && uri.AbsolutePath == "/xrpc/com.atproto.repo.getRecord")
            {
                DeclarationReads++;
                Assert.Contains("collection=app.bsky.labeler.service", uri.Query, StringComparison.Ordinal);
                Assert.Contains("rkey=self", uri.Query, StringComparison.OrdinalIgnoreCase);
                if (DeclarationStatus != HttpStatusCode.OK)
                {
                    return new HttpResponseMessage(DeclarationStatus)
                    {
                        Content = new StringContent(
                            DeclarationStatus == HttpStatusCode.BadRequest ? """{"error":"RecordNotFound"}""" : """{"error":"InternalServerError"}""",
                            Encoding.UTF8,
                            "application/json")
                    };
                }
                if (BlockDeclarationReads)
                {
                    DeclarationRequested.TrySetResult();
                    await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
                }

                json = $$"""{"uri":"at://{{TestServerBuilder.s_issuer}}/app.bsky.labeler.service/self","cid":"{{Cid}}","value":{{Declaration}}}""";
            }
            else
            {
                throw new InvalidOperationException("The test must never fetch reported subjects.");
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }
}
