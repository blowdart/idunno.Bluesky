// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Security.Claims;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.AtProto.Labels;
using idunno.Bluesky.AspNet.Labeler;
using idunno.Bluesky.AspNet.Labeler.UI;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Moderation;
using idunno.Bluesky.Labeler.Storage;

using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using HostProgram = idunno.Bluesky.Labeler.Host.Program;
using TestProgram = Xenon.TestHost.Program;

namespace idunno.Bluesky.Labeler.Cli.Test;

public partial class XenonTestHostTests
{
    /// <summary>The storage history page size, which bounds each withdrawal batch and equals the maximum target page.</summary>
    private const int HistoryBatchSize = 250;

    [Fact]
    public async Task AuditDownloadIncludesEveryTargetOfFullBatchEvents()
    {
        const int accounts = 251;
        CancellationToken token = TestContext.Current.CancellationToken;
        Func<string, CancellationToken, Task<IReadOnlyList<string>>>? previousDnsTextRecordResolver = AtProtoServer.DnsTextRecordResolver;
        string directory = Path.Combine(Path.GetTempPath(), "xenon_batch_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            AtProtoServer.DnsTextRecordResolver = static (_, _) => Task.FromResult<IReadOnlyList<string>>([]);
            using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
            using HttpClient network = new(new NoNetworkHandler());
            using HttpClient identity = new(new Xenon.TestHost.FixtureHandler(key.ExportPublicKeyMultibase(), network));
            WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                ApplicationName = typeof(TestProgram).Assembly.GetName().Name
            });
            builder.WebHost.UseStaticWebAssets();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0));
            Uri origin = TestProgram.ReadPublicOrigin("https://xenon-test.example");
            TestProgram.AddHostFiltering(builder.Services, origin);
            builder.Services.AddSqliteLabelStorage($"Data Source={Path.Combine(directory, "test.db")};Pooling=False");
            builder.Services.AddLabelerModeration(Xenon.TestHost.FixtureHandler.s_issuer, identity);
            builder.Services.AddLabelerAdministration(new(Xenon.TestHost.FixtureHandler.s_issuer, "labeler_admin"), key, identity);
            HostProgram.AddWebsiteAuthentication(builder.Services, origin);
            builder.Services.AddSingleton<IDidHandleResolver>(serviceProvider => new DidHandleCache(new DidHandleCacheOptions
            {
                HttpClient = identity,
                LoggerFactory = serviceProvider.GetRequiredService<ILoggerFactory>(),
                ResolutionTimeout = TimeSpan.FromSeconds(5)
            }));
            builder.Services.AddLabelerUI();
            await using WebApplication app = builder.Build();
            ILabelStore store = app.Services.GetRequiredService<ILabelStore>();
            await store.InitializeAsync(Xenon.TestHost.FixtureHandler.s_issuer, token);
            ILabelPolicyStore policies = app.Services.GetRequiredService<ILabelPolicyStore>();
            await policies.InitializePolicyAsync(cancellationToken: token);
            LabelAdministrationReceipt setup = Xenon.TestHost.SeedData.Require(await app.Services.BootstrapLocalAdministratorAsync(
                Xenon.TestHost.FixtureHandler.s_reporter, "batch-download-bootstrap", token));
            LabelAdministrationCaller caller = Xenon.TestHost.SeedData.Require(
                await app.Services.GetRequiredService<ILabelAdministrationStore>().AuthenticateLocalAsync(setup.LocalIdentity!, token));
            LabelPolicyState active = await PublishPolicyAsync(
                policies: policies,
                caller: caller,
                version: "batch-v1",
                declarationJson: Xenon.TestHost.FixtureHandler.LegacyDeclaration,
                expectedRevision: (await policies.ReadPolicyStateAsync(token))!.Revision,
                previousCid: null,
                token: token);

            DateTimeOffset now = DateTimeOffset.UtcNow;
            List<(string Target, string? Cid)> expected = [.. Enumerable.Range(0, accounts)
                .Select(index => ($"did:web:bulk-{index:D3}.xenon.invalid", (string?)null))];
            expected.Add(("at://did:web:bulk-000.xenon.invalid/app.bsky.feed.post/3kbatch", Xenon.TestHost.FixtureHandler.Cid));
            await store.AppendAsync(
                operationId: "batch-download-history",
                labels: [.. expected.Select(item => new SignedLabelSnapshot(key.CreateLabel(
                    source: Xenon.TestHost.FixtureHandler.s_issuer,
                    uri: item.Target,
                    value: "spam",
                    creationTimestamp: now,
                    cid: item.Cid is null ? null : new Cid(item.Cid))))],
                cancellationToken: token);
            LabelPolicyState withdrawing = await PublishPolicyAsync(
                policies: policies,
                caller: caller,
                version: "batch-v2",
                declarationJson: """
                    {"$type":"app.bsky.labeler.service","createdAt":"2026-01-01T00:00:00Z","subjectTypes":["account","record"],"policies":{"labelValues":["scam"]}}
                    """,
                expectedRevision: active.Revision,
                previousCid: new Cid(Xenon.TestHost.FixtureHandler.Cid),
                token: token);
            Assert.Equal(LabelPolicyPhase.Withdrawing, withdrawing.Phase);
            AdministrationDispatcher dispatcher = app.Services.GetRequiredService<AdministrationDispatcher>();
            // Each call scans at most one history page, so a few calls cover every live label; later calls wait for publication.
            for (int attempt = 0; attempt < 4; attempt++)
            {
                await dispatcher.AdvancePolicyWithdrawalAsync(token);
            }

            app.Use(async (context, next) =>
            {
                if (context.Request.Headers["X-Test-Authenticated"] == "true")
                {
                    context.User = new ClaimsPrincipal(new ClaimsIdentity(
                        [
                            new Claim(AtProtoClaims.Did, Xenon.TestHost.FixtureHandler.s_reporter.Value),
                            new Claim(idunno.Bluesky.ClaimTypes.Handle, "reporter.xenon.invalid")
                        ],
                        "Test"));
                }

                await next(context);
            });
            TestProgram.ConfigurePipeline(app, origin);
            await app.StartAsync(token);
            Uri address = new(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            using HttpClientHandler clientHandler = new() { AllowAutoRedirect = false };
            using HttpClient client = new(clientHandler) { BaseAddress = address };
            using HttpRequestMessage auditPage = new(HttpMethod.Get, "/Xenon/Audit");
            auditPage.Headers.Add("X-Test-Authenticated", "true");
            using HttpResponseMessage page = await client.SendAsync(auditPage, token);
            string antiforgery = ReadField(await page.Content.ReadAsStringAsync(token), "__RequestVerificationToken");
            using HttpRequestMessage request = new(HttpMethod.Post, "/Xenon/Audit?handler=Download");
            request.Headers.Add("X-Test-Authenticated", "true");
            request.Content = new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = antiforgery });
            using HttpResponseMessage downloaded = await client.SendAsync(request, token);
            string body = await downloaded.Content.ReadAsStringAsync(token);
            Assert.True(downloaded.StatusCode == HttpStatusCode.OK, body);
            await app.StopAsync(token);

            using JsonDocument document = JsonDocument.Parse(body);
            JsonElement[] batches = [.. document.RootElement.EnumerateArray()
                .Where(entry => entry.TryGetProperty("targetCount", out JsonElement count) && count.ValueKind == JsonValueKind.Number)];
            Assert.Equal([HistoryBatchSize, expected.Count - HistoryBatchSize],
                batches.Select(entry => entry.GetProperty("targetCount").GetInt32()));
            List<(string Target, string? Cid)> downloadedTargets = [];
            HashSet<long> labelSequences = [];
            foreach (JsonElement entry in batches)
            {
                JsonElement[] targets = [.. entry.GetProperty("targets").EnumerateArray()];
                Assert.Equal(entry.GetProperty("targetCount").GetInt32(), targets.Length);
                Assert.Equal(Enumerable.Range(1, targets.Length), targets.Select(target => target.GetProperty("ordinal").GetInt32()));
                long first = entry.GetProperty("firstLabelSequence").GetInt64();
                long last = entry.GetProperty("lastLabelSequence").GetInt64();
                foreach (JsonElement target in targets)
                {
                    long sequence = target.GetProperty("labelSequence").GetInt64();
                    Assert.InRange(sequence, first, last);
                    Assert.True(labelSequences.Add(sequence));
                    Assert.Equal("spam", target.GetProperty("value").GetString());
                    Assert.True(target.GetProperty("changed").GetBoolean());
                    Assert.False(target.GetProperty("requested").GetBoolean());
                    Assert.True(target.GetProperty("succeeded").GetBoolean());
                    downloadedTargets.Add((target.GetProperty("target").GetString()!,
                        target.TryGetProperty("cid", out JsonElement cid) && cid.ValueKind == JsonValueKind.String ? cid.GetString() : null));
                }
            }

            Assert.Equal(
                expected.Order(),
                downloadedTargets.Order());
        }
        finally
        {
            AtProtoServer.DnsTextRecordResolver = previousDnsTextRecordResolver;
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>Saves, selects and verifies one policy version, returning the resulting state.</summary>
    private static async Task<LabelPolicyState> PublishPolicyAsync(
        ILabelPolicyStore policies,
        LabelAdministrationCaller caller,
        string version,
        string declarationJson,
        long expectedRevision,
        Cid? previousCid,
        CancellationToken token)
    {
        using JsonDocument declaration = JsonDocument.Parse(declarationJson);
        Xenon.TestHost.SeedData.Require(await policies.SavePolicyAsync(
            caller: caller,
            operationId: version + "-draft",
            policy: new(
                version: version,
                declaration: declaration.RootElement,
                allowAccounts: true,
                allowRecords: true,
                rules: "Fictional local test data."),
            reason: "Exercise batch audit downloads.",
            cancellationToken: token));
        LabelPolicyState publishing = Xenon.TestHost.SeedData.Require(await policies.BeginPolicyPublicationAsync(
            caller: caller,
            operationId: version + "-select",
            version: version,
            expectedRevision: expectedRevision,
            previousCid: previousCid,
            reason: "Exercise batch audit downloads.",
            cancellationToken: token));
        if (publishing.Phase == LabelPolicyPhase.Withdrawing)
        {
            return publishing;
        }

        return Xenon.TestHost.SeedData.Require(await policies.ObservePolicyAsync(
            expectedRevision: publishing.Revision,
            verificationStartedAt: publishing.DatabaseTime,
            observedCid: new(Xenon.TestHost.FixtureHandler.Cid),
            declaration: declaration.RootElement,
            cancellationToken: token));
    }
}
