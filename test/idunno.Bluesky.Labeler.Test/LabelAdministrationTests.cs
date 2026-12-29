// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Data.Common;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;
using idunno.Bluesky.Labeler.Maintenance;
using idunno.Bluesky.Labeler.Storage;

using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Time.Testing;

namespace idunno.Bluesky.Labeler.Test;

/// <summary>
/// Shared helpers for the <see cref="LabelAdministration"/> test classes.
/// </summary>
public abstract class LabelAdministrationTestBase
{

    private protected static readonly Did s_administrator = new("did:plc:administrator");

    private protected static readonly Did s_member = new("did:plc:member");


    /// <summary>Checks provider metadata for an expiry-leading cleanup index, including the indexed column.</summary>
    private protected static async Task AssertTokenExpiryIndexAsync(StoreFixture fixture)
    {
        await using DbConnection connection = fixture.Connection();
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = fixture.Engine switch
        {
            "mysql" => "SELECT column_name FROM information_schema.statistics WHERE table_schema=DATABASE() AND table_name='label_admin_tokens' AND index_name='label_admin_token_expiry' AND seq_in_index=1",
            "postgresql" => "SELECT pg_get_indexdef(indexrelid,1,true) FROM pg_index WHERE indexrelid='label_admin_token_expiry'::regclass",
            _ => "SELECT name FROM pragma_index_info('label_admin_token_expiry') WHERE seqno=0"
        };
        Assert.Equal("expires_ms", await command.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }


    /// <summary>Reads the same authoritative clock as persisted credential fencing.</summary>
    private protected static async Task<DateTimeOffset> DatabaseNowAsync(StoreFixture fixture)
    {
        await using DbConnection connection = fixture.Connection();
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = fixture.Engine switch
        {
            "mysql" => "SELECT CAST(UNIX_TIMESTAMP(CURRENT_TIMESTAMP(3))*1000 AS SIGNED)",
            "postgresql" => "SELECT CAST(EXTRACT(EPOCH FROM clock_timestamp())*1000 AS BIGINT)",
            _ => "SELECT CAST((julianday('now') - 2440587.5)*86400000 AS INTEGER)"
        };
        return DateTimeOffset.FromUnixTimeMilliseconds(Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken)));
    }


    /// <summary>Creates a fresh short-lived assertion for one method and issuer.</summary>
    private protected static string ServiceToken(LabelSigningKey key, DateTimeOffset now, AtProtoServiceReference audience)
    {
        string header = Encode(Encoding.UTF8.GetBytes("""{"typ":"JWT","alg":"ES256"}"""));
        string payload = $$"""
            {"iss":"{{s_member}}","aud":"{{audience}}","lxm":"dev.idunno.labeler.admin.getTeam",
            "iat":{{now.ToUnixTimeSeconds()}},"exp":{{now.AddSeconds(60).ToUnixTimeSeconds()}},"jti":"{{Guid.NewGuid():N}}"}
            """;
        string input = header + "." + Encode(Encoding.UTF8.GetBytes(payload));
        using ECDsa signer = ECDsa.Create();
        signer.ImportPkcs8PrivateKey(key.ExportPkcs8PrivateKey(), out _);
        return input + "." + Encode(signer.SignData(Encoding.ASCII.GetBytes(input), HashAlgorithmName.SHA256));
    }


    /// <summary>Produces a JWT segment.</summary>
    private protected static string Encode(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');


    /// <summary>Serves a verified test member, with an intentional mismatch for enrollment regression.</summary>
    private protected sealed class ServiceIdentityHandler(string multikey) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string json = $$"""
                {"id":"{{s_member}}","verificationMethod":[{"id":"{{s_member}}#atproto","type":"Multikey",
                "controller":"{{s_member}}","publicKeyMultibase":"{{multikey}}"}]}
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
        }
    }


    /// <summary>Establishes the explicit root delegation used by provider conformance cases.</summary>
    private protected static async Task<LabelAdministrationCaller> BootstrapAsync(ILabelAdministrationStore store)
    {
        Assert.True((await store.BootstrapAsync(s_administrator, "uid:0", "bootstrap")).Succeeded);
        return (await store.AuthenticateLocalAsync("uid:0")).Result!;
    }


    /// <summary>Enters a member through the trusted provider seam and explicitly delegates a second OS identity.</summary>
    private protected static async Task EnrollAndBindAsync(
        ILabelAdministrationStore store,
        LabelAdministrationCaller administrator,
        LabelTeamRole role)
    {
        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.Enroll, "enroll", role))).Succeeded);
        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.BindLocal, "bind", credential: "uid:1"))).Succeeded);
    }


    /// <summary>Creates a stable member-targeted change for one isolated fixture.</summary>
    private protected static LabelTeamChange Change(
        LabelTeamAction action,
        string operation,
        LabelTeamRole role = LabelTeamRole.Viewer,
        string? credential = null) =>
        new(operationId: operation, action: action, target: s_member, reason: "Provider conformance.", role: role, credential: credential);

    /// <summary>Signals the phase after authorization but before the provider's commit fence.</summary>
    private protected sealed class BlockingPolicy : ILabelIssuancePolicyProvider
    {
        internal TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<LabelServiceResult<LabelIssuancePolicy>> GetPolicyAsync(CancellationToken cancellationToken = default)
        {
            Entered.SetResult();
            await Release.Task.WaitAsync(cancellationToken);
            return LabelServiceResult<LabelIssuancePolicy>.Success(new(
                version: "policy", declaredValues: ["spam"], allowAccounts: true, allowRecords: true));
        }
    }
}

/// <summary>
/// Engine-parameterised tests; one derived class per engine lets xUnit run the engines in parallel.
/// </summary>
public abstract class LabelAdministrationTests : LabelAdministrationTestBase
{
    /// <summary>
    /// Gets the storage engine exercised by the inherited tests.
    /// </summary>
    protected abstract string Engine { get; }

    [Fact]
    public async Task BoundaryDenialRetentionIsIssuerWideAtomicAndPreservesOtherAuditHistory()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(Engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller owner = await BootstrapAsync(store);
        LabelAdministrationReceipt maintenance = (await store.AuditMaintenanceAsync(
            caller: owner,
            operationId: "retained-maintenance",
            reason: "Preserve operation-specific failure evidence.",
            phase: LabelMaintenanceAuditPhase.Failed,
            cancellationToken: token)).Result!;
        ILabelTableStore tables = (ILabelTableStore)fixture.Store;
        LabelTableQuery query = new(LabelTableKind.Audit, Sort: LabelTableSort.Number, Ascending: true);
        LabelAdministrationReceipt export = (await tables.BeginAuditExportAsync(owner, query, token)).Result!;
        List<LabelAdministrationReceipt> denials = [];
        for (int index = 0; index < 256; index++)
        {
            LabelServiceResult<LabelAdministrationReceipt> denied = await store.RecordAdministrationDenialAsync(
                reason: $"Bounded category {index}.",
                caller: index % 2 == 0 ? owner : null,
                cancellationToken: token);
            Assert.True(denied.Succeeded, denied.Error?.Message);
            Assert.False(denied.Result.Succeeded);
            denials.Add(denied.Result);
        }

        fixture.SetCommitHooks(beforeCommit: async (connection, transaction, cancellationToken) =>
        {
            await using DbCommand command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = "SELECT * FROM deliberately_missing_denial_test_table";
            await command.ExecuteNonQueryAsync(cancellationToken);
        });
        try
        {
            Assert.False((await store.RecordAdministrationDenialAsync("Roll back append and pruning.", cancellationToken: token)).Succeeded);
        }
        finally
        {
            fixture.SetCommitHooks();
        }
        Assert.True((await tables.ReadAuditExportPageAsync(
            owner, query with { AuditThroughSequence = export.Sequence - 1 }, token)).Succeeded);

        await fixture.ExecuteAsync("DROP TABLE label_boundary_denials");
        await fixture.ExecuteAsync("DROP TABLE label_schema_migrations");
        ILabelStore restartedStore = fixture.NewStore();
        await restartedStore.InitializeAsync(StoreFixture.s_issuer, token);
        ILabelAdministrationStore restarted = (ILabelAdministrationStore)restartedStore;
        await Task.WhenAll(Enumerable.Range(0, 20).Select(async index =>
        {
            ILabelAdministrationStore writer = index % 2 == 0 ? store : restarted;
            Assert.True((await writer.RecordAdministrationDenialAsync(
                $"Additional category {index}.", cancellationToken: token)).Succeeded);
        }));
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new ServiceIdentityHandler(key.ExportPublicKeyMultibase()));
        FakeTimeProvider authenticationClock = new(await DatabaseNowAsync(fixture));
        AtProtoServiceReference audience = new(StoreFixture.s_issuer, "labeler_admin");
        ServiceAuthenticationResult nonmember = await ServiceAuthentication.VerifyAsync(
            token: ServiceToken(key, authenticationClock.GetUtcNow(), audience),
            audience: audience,
            method: "dev.idunno.labeler.admin.getTeam",
            httpClient: identity,
            timeProvider: authenticationClock,
            cancellationToken: token);
        for (int index = 0; index < 12; index++)
        {
            Assert.False((await restarted.AuthenticateServiceAsync(nonmember, token)).Succeeded);
        }
        IReadOnlyList<LabelAdministrationReceipt> retained = (await restarted.GetAdministrationAuditAsync(
            caller: owner,
            limit: 1000,
            cancellationToken: token)).Result!;
        LabelAdministrationReceipt[] boundary = [.. retained.Where(entry => entry.Action is "invocation-denied" or "authenticate")];
        Assert.Equal(256, boundary.Length);
        Assert.Equal(12, boundary.Count(entry => entry.Action == "authenticate"));
        Assert.Equal(denials.Skip(32), boundary.Where(entry => entry.Sequence <= denials[^1].Sequence));
        Assert.Contains(retained, entry => entry.Action == "bootstrap" && entry.Succeeded);
        Assert.Contains(maintenance, retained);
        Assert.True((await restarted.GetTeamAsync(owner, token)).Succeeded);
        Assert.True((await restarted.BootstrapAsync(s_administrator, "uid:0", "bootstrap", token)).Succeeded);

        await using DbConnection inspection = fixture.Connection();
        await inspection.OpenAsync(token);
        await using DbCommand count = inspection.CreateCommand();
        count.CommandText = "SELECT COUNT(*) FROM label_audit_queries";
        Assert.Equal(retained.Count, Convert.ToInt32(await count.ExecuteScalarAsync(token)));
        LabelServiceResult<IReadOnlyList<LabelAdministrationReceipt>> stale = await tables.ReadAuditExportPageAsync(
            owner, query with { AuditThroughSequence = export.Sequence - 1 }, token);
        Assert.False(stale.Succeeded);
        Assert.Equal(LabelServiceErrorCode.StaleDecision, stale.Error!.Code);
        LabelAdministrationReceipt fresh = (await tables.BeginAuditExportAsync(owner, query, token)).Result!;
        Assert.True((await tables.ReadAuditExportPageAsync(
            owner, query with { AuditThroughSequence = fresh.Sequence - 1 }, token)).Succeeded);
    }

    [Fact]
    public async Task OwnerProtectionIncludesLocalBindingsAndSurvivesRestart()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller owner = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, owner, LabelTeamRole.Administrator);
        LabelAdministrationCaller administrator = (await store.AuthenticateLocalAsync("uid:1", token)).Result!;
        ILabelAdministrationStore restarted = (ILabelAdministrationStore)fixture.NewStore();
        foreach (LabelTeamAction action in new[]
        {
            LabelTeamAction.Remove, LabelTeamAction.Suspend, LabelTeamAction.SetRole,
            LabelTeamAction.Reinstate, LabelTeamAction.BindLocal, LabelTeamAction.RevokeLocal
        })
        {
            LabelServiceResult<LabelAdministrationReceipt> result = await restarted.ChangeTeamAsync(
                caller: administrator,
                change: new(
                    operationId: $"protect-owner-{action}",
                    action: action,
                    target: s_administrator,
                    reason: "Reject an attempt to alter the owner.",
                    role: LabelTeamRole.Administrator,
                    credential: action == LabelTeamAction.BindLocal ? "uid:2" :
                        action == LabelTeamAction.RevokeLocal ? "uid:0" : null),
                cancellationToken: token);
            Assert.False(result.Succeeded);
        }

        Assert.False((await restarted.ChangeTeamAsync(
            caller: administrator,
            change: Change(LabelTeamAction.BindLocal, "replace-owner-binding", credential: "uid:0"),
            cancellationToken: token)).Succeeded);
        Assert.False((await restarted.AuthenticateLocalAsync("uid:2", token)).Succeeded);
        Assert.Equal(s_administrator, (await restarted.AuthenticateLocalAsync("uid:0", token)).Result!.Actor);
        Assert.True((await restarted.AuthorizeAsync(owner, LabelAdministrationPermission.ManageTeam, "Owner remains authorized.", token)).Succeeded);
        foreach (LabelAdministrationCaller caller in new[] { owner, administrator })
        {
            foreach (LabelTeamAction action in new[] { LabelTeamAction.Remove, LabelTeamAction.Suspend, LabelTeamAction.SetRole })
            {
                Assert.False((await restarted.ChangeTeamAsync(
                    caller: caller,
                    change: new(
                        operationId: $"protect-owner-{caller.Actor}-{action}",
                        action: action,
                        target: s_administrator,
                        reason: "Ownership must be transferred before losing administrator access.",
                        role: LabelTeamRole.Moderator),
                    cancellationToken: token)).Succeeded);
            }
        }

        IReadOnlyList<LabelTeamMember> members = (await restarted.GetTeamAsync(owner, token)).Result!;
        Assert.True(Assert.Single(members, member => member.Did == s_administrator) is
            { Active: true, Removed: false, Role: LabelTeamRole.Administrator });
        IReadOnlyList<LabelAdministrationReceipt> audit = (await restarted.GetAdministrationAuditAsync(owner, limit: 16, cancellationToken: token)).Result!;
        Assert.Contains(audit, receipt => receipt.OperationId == "replace-owner-binding" && !receipt.Succeeded);
    }


    [Fact]
    public async Task OwnershipTransferMovesProtectionAndRemoteControlWithoutReplayingTheTransfer()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller owner = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, owner, LabelTeamRole.Administrator);
        LabelAdministrationCaller administrator = (await store.AuthenticateLocalAsync("uid:1", token)).Result!;
        LabelTeamChange transfer = Change(LabelTeamAction.TransferOwnership, "transfer-owner");
        Assert.False((await store.ChangeTeamAsync(administrator, transfer, token)).Succeeded);
        LabelServiceResult<LabelAdministrationReceipt> result = await store.ChangeTeamAsync(owner, transfer, token);
        Assert.True(result.Succeeded, result.Error?.Message);
        ILabelAdministrationStore restarted = (ILabelAdministrationStore)fixture.NewStore();
        Assert.False((await restarted.GetRemoteAdministrationStatusAsync(owner, token)).Result!.IsOwner);
        Assert.True((await restarted.GetRemoteAdministrationStatusAsync(administrator, token)).Result!.IsOwner);
        Assert.Equal(result.Result, (await restarted.ChangeTeamAsync(owner, transfer, token)).Result);
        Assert.False((await restarted.GetRemoteAdministrationStatusAsync(owner, token)).Result!.IsOwner);
        Assert.False((await restarted.SetRemoteAdministrationEnabledAsync(
            caller: owner,
            operationId: "former-owner-remote",
            enabled: true,
            reason: "Former ownership must not retain control.",
            cancellationToken: token)).Succeeded);
        Assert.True((await restarted.SetRemoteAdministrationEnabledAsync(
            caller: administrator,
            operationId: "new-owner-remote",
            enabled: true,
            reason: "New ownership controls remote access.",
            cancellationToken: token)).Succeeded);
        Assert.False((await restarted.ChangeTeamAsync(owner, Change(LabelTeamAction.Remove, "remove-new-owner"), token)).Succeeded);
        LabelTeamChange transferBack = new(
            operationId: "transfer-back",
            action: LabelTeamAction.TransferOwnership,
            target: s_administrator,
            reason: "Return ownership explicitly.");
        Assert.True((await restarted.ChangeTeamAsync(administrator, transferBack, token)).Succeeded);
        Assert.Equal(result.Result, (await restarted.ChangeTeamAsync(owner, transfer, token)).Result);
        Assert.True((await restarted.GetRemoteAdministrationStatusAsync(owner, token)).Result!.IsOwner);
        Assert.False((await restarted.GetRemoteAdministrationStatusAsync(administrator, token)).Result!.IsOwner);
        Assert.True((await restarted.ChangeTeamAsync(owner, Change(LabelTeamAction.Remove, "remove-former-owner"), token)).Succeeded);
        IReadOnlyList<LabelAdministrationReceipt> audit = (await restarted.GetAdministrationAuditAsync(owner, limit: 16, cancellationToken: token)).Result!;
        Assert.Single(audit, receipt => receipt.OperationId == transfer.OperationId && receipt.Succeeded);
    }


    [Fact]
    public async Task ConcurrentOwnershipTransfersHaveExactlyOneWinner()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore first = (ILabelAdministrationStore)fixture.Store;
        ILabelAdministrationStore second = (ILabelAdministrationStore)fixture.NewStore();
        LabelAdministrationCaller owner = await BootstrapAsync(first);
        await EnrollAndBindAsync(first, owner, LabelTeamRole.Administrator);
        Did third = new("did:plc:third-administrator");
        Assert.True((await first.ChangeTeamAsync(
            caller: owner,
            change: new(
                operationId: "enroll-third",
                action: LabelTeamAction.Enroll,
                target: third,
                reason: "Enroll a competing ownership target.",
                role: LabelTeamRole.Administrator),
            cancellationToken: token)).Succeeded);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<LabelServiceResult<LabelAdministrationReceipt>> TransferAsync(ILabelAdministrationStore store, Did target)
        {
            await release.Task.WaitAsync(token);
            return await store.ChangeTeamAsync(
                caller: owner,
                change: new(
                    operationId: $"transfer-{target}",
                    action: LabelTeamAction.TransferOwnership,
                    target: target,
                    reason: "Only one concurrent transfer may win."),
                cancellationToken: token);
        }

        Task<LabelServiceResult<LabelAdministrationReceipt>> one = TransferAsync(first, s_member);
        Task<LabelServiceResult<LabelAdministrationReceipt>> two = TransferAsync(second, third);
        release.SetResult();
        LabelServiceResult<LabelAdministrationReceipt>[] results = await Task.WhenAll(one, two);
        Assert.Single(results, result => result.Succeeded);
        Assert.False((await first.GetRemoteAdministrationStatusAsync(owner, token)).Result!.IsOwner);
        foreach (Did target in new[] { s_member, third })
        {
            LabelAdministrationCaller candidate = (await first.AuthenticateBrowserAsync(target, token)).Result!;
            Assert.Equal(target == (results[0].Succeeded ? s_member : third),
                (await first.GetRemoteAdministrationStatusAsync(candidate, token)).Result!.IsOwner);
        }
    }


    [Fact]
    public async Task TeamReadsDoNotAppendAuditButRevokedAccessIsStillAudited()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        Assert.True((await store.BootstrapAsync(s_administrator, "uid:0", "bootstrap", token)).Succeeded);
        LabelAdministrationCaller owner = (await store.AuthenticateLocalAsync("uid:0", token)).Result!;
        Assert.True((await store.ChangeTeamAsync(
            caller: owner,
            change: new(
                operationId: "enroll",
                action: LabelTeamAction.Enroll,
                target: s_member,
                reason: "Enroll a reader.",
                role: LabelTeamRole.Viewer),
            cancellationToken: token)).Succeeded);
        LabelAdministrationCaller member = (await store.AuthenticateBrowserAsync(s_member, token)).Result!;
        IReadOnlyList<LabelAdministrationReceipt> before = (await store.GetAdministrationAuditAsync(owner, cancellationToken: token)).Result!;
        for (int index = 0; index < 5; index++)
        {
            Assert.True((await store.GetTeamAsync(owner, token)).Succeeded);
            Assert.True((await store.GetTeamAsync(member, token)).Succeeded);
        }
        Assert.Equal(before, (await store.GetAdministrationAuditAsync(owner, cancellationToken: token)).Result!);
        Assert.True((await store.ChangeTeamAsync(
            caller: owner,
            change: new(
                operationId: "suspend",
                action: LabelTeamAction.Suspend,
                target: s_member,
                reason: "Revoke reader access."),
            cancellationToken: token)).Succeeded);
        ILabelAdministrationStore restarted = (ILabelAdministrationStore)fixture.NewStore();
        Assert.False((await restarted.GetTeamAsync(member, token)).Succeeded);
        IReadOnlyList<LabelAdministrationReceipt> after = (await restarted.GetAdministrationAuditAsync(owner, cancellationToken: token)).Result!;
        LabelAdministrationReceipt denial = Assert.Single(after, entry => entry.Action == "team-read");
        Assert.False(denial.Succeeded);
        Assert.Equal(s_member, denial.Actor);
        Assert.Contains(after, entry => entry.OperationId == "suspend" && entry.Succeeded);
    }


    [Fact]
    public async Task AuditTimesUseDatabaseClockSurviveRetriesAndRetainUnknownLegacyTimes()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine, databaseClock: clock);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationReceipt original = (await store.BootstrapAsync(s_administrator, "uid:0", "timestamp-bootstrap", token)).Result!;
        Assert.Equal(clock.GetUtcNow(), original.CreatedAt);
        clock.Advance(TimeSpan.FromHours(1));
        ILabelAdministrationStore restarted = (ILabelAdministrationStore)fixture.NewStore();
        LabelAdministrationReceipt retry = (await restarted.BootstrapAsync(s_administrator, "uid:0", "timestamp-bootstrap", token)).Result!;
        Assert.Equal(original, retry);
        LabelAdministrationCaller caller = (await restarted.AuthenticateLocalAsync("uid:0", token)).Result!;
        LabelAdministrationReceipt denial = (await restarted.RecordAdministrationDenialAsync("Test denied event timestamp.", caller, token)).Result!;
        Assert.Equal(clock.GetUtcNow(), denial.CreatedAt);
        IReadOnlyList<LabelAdministrationReceipt> audit = (await restarted.GetAdministrationAuditAsync(caller, cancellationToken: token)).Result!;
        Assert.Equal(original.CreatedAt, Assert.Single(audit, item => item.Sequence == original.Sequence).CreatedAt);
        Assert.Equal(denial.CreatedAt, Assert.Single(audit, item => item.Sequence == denial.Sequence).CreatedAt);

        string legacy = Convert.ToHexString(Encoding.UTF8.GetBytes(
            """{"Sequence":1,"OperationId":"legacy","Actor":null,"LocalIdentity":null,"Action":"legacy","Reason":"Historical event without timestamp.","Succeeded":true}"""));
        string payload = engine == "postgresql" ? $"decode('{legacy}','hex')" : $"X'{legacy}'";
        await fixture.ExecuteAsync($"UPDATE label_admin_audit SET payload={payload} WHERE seq=1");
        await fixture.ExecuteAsync("DELETE FROM label_audit_queries WHERE seq=1");
        await fixture.Store.InitializeAsync(StoreFixture.s_issuer, token);
        audit = (await restarted.GetAdministrationAuditAsync(caller, cancellationToken: token)).Result!;
        Assert.Null(Assert.Single(audit, item => item.Sequence == 1).CreatedAt);
        LabelTableQuery dated = new(
            Kind: LabelTableKind.Audit,
            Sort: LabelTableSort.Received,
            AuditFrom: original.CreatedAt,
            AuditTo: denial.CreatedAt);
        LabelServiceResult<LabelTablePage> legacyFiltered = await ((ILabelTableStore)fixture.NewStore()).ReadTableAsync(caller, dated, token);
        Assert.True(legacyFiltered.Succeeded, legacyFiltered.Error?.Message + legacyFiltered.Error?.Exception);
        Assert.Equal(1, legacyFiltered.Result.Total);
        Assert.Equal(denial.Sequence, Assert.Single(legacyFiltered.Result.Audit!).Sequence);
    }


    [Fact]
    public async Task AuditFiltersCountAndPageTheSameInclusiveDatabaseTimeRange()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        DateTimeOffset start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        FakeTimeProvider clock = new(start.AddMilliseconds(123));
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine, databaseClock: clock);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        List<LabelAdministrationReceipt> denials = [];
        for (int index = 0; index < 35; index++)
        {
            clock.Advance(TimeSpan.FromMinutes(1));
            LabelServiceResult<LabelAdministrationReceipt> result = await store.RecordAdministrationDenialAsync(
                reason: "Test audit filter event.",
                caller: index % 2 == 0 ? administrator : null,
                cancellationToken: token);
            Assert.True(result.Succeeded, result.Error?.Message);
            denials.Add(result.Result);
        }

        DateTimeOffset first = denials[0].CreatedAt!.Value;
        DateTimeOffset last = denials[^1].CreatedAt!.Value;
        LabelTableQuery defaults = new(LabelTableKind.Audit, Sort: LabelTableSort.Received, Ascending: true);
        foreach ((LabelTableQuery query, long total) in new (LabelTableQuery, long)[]
        {
            (defaults, 36),
            (defaults with { AuditSucceeded = true }, 1),
            (defaults with { AuditSucceeded = false }, 35),
            (defaults with { AuditActor = s_administrator.Value }, 19),
            (defaults with { AuditActor = "uid:0" }, 0),
            (defaults with { AuditActor = "missing' OR 1=1 --" }, 0),
            (defaults with { AuditFrom = first, AuditTo = last }, 35),
            (defaults with { AuditFrom = first.AddTicks(1), AuditTo = last.AddTicks(-1) }, 33),
            (defaults with { AuditFrom = first, AuditTo = first }, 1),
            (defaults with { AuditFrom = first.ToOffset(TimeSpan.FromHours(-8)), AuditTo = first }, 1),
            (defaults with { AuditFrom = last }, 1),
            (defaults with { AuditTo = first }, 2),
            (defaults with { AuditFrom = last.AddMilliseconds(1) }, 0)
        })
        {
            LabelServiceResult<LabelTablePage> result = await ((ILabelTableStore)fixture.NewStore()).ReadTableAsync(administrator, query, token);
            Assert.True(result.Succeeded, result.Error?.Message + result.Error?.Exception);
            Assert.Equal(total, result.Result.Total);
            Assert.Equal(Math.Min(total, LabelTableQuery.PageSize), result.Result.Audit!.Count);
        }

        LabelTableQuery combined = defaults with
        {
            AuditActor = s_administrator.Value,
            AuditSucceeded = false,
            AuditFrom = first,
            AuditTo = last
        };
        ILabelTableStore tables = (ILabelTableStore)fixture.Store;
        LabelTablePage pageOne = (await tables.ReadTableAsync(administrator, combined, token)).Result!;
        LabelTablePage pageTwo = (await tables.ReadTableAsync(administrator, combined with { Page = 99 }, token)).Result!;
        Assert.Equal(18, pageOne.Total);
        Assert.Equal(18, pageTwo.Total);
        Assert.Equal(2, pageTwo.Page);
        Assert.Equal(denials.Where((_, index) => index % 2 == 0).Select(item => item.Sequence),
            pageOne.Audit!.Concat(pageTwo.Audit!).Select(item => item.Sequence));
        Assert.Throws<ArgumentException>(() => (combined with { AuditTo = first.AddDays(-1) }).Validate());

        LabelServiceResult<LabelAdministrationReceipt> started = await tables.BeginAuditExportAsync(administrator, defaults, token);
        Assert.True(started.Succeeded, started.Error?.Message + started.Error?.Exception);
        Assert.Equal("audit-export-started", started.Result.Action);
        Assert.Equal(administrator.Actor, started.Result.Actor);
        Assert.Equal(clock.GetUtcNow(), started.Result.CreatedAt);
        long cutoff = started.Result.Sequence - 1;
        await store.RecordAdministrationDenialAsync("Concurrent event after export cutoff.", administrator, token);
        List<long> exported = [];
        long cursor = 0;
        while (true)
        {
            LabelServiceResult<IReadOnlyList<LabelAdministrationReceipt>> result = await tables.ReadAuditExportPageAsync(
                caller: administrator,
                query: defaults with { Sort = LabelTableSort.Number, AuditAfterSequence = cursor, AuditThroughSequence = cutoff },
                cancellationToken: token);
            Assert.True(result.Succeeded, result.Error?.Message + result.Error?.Exception);
            IReadOnlyList<LabelAdministrationReceipt> entries = result.Result;
            if (entries.Count == 0)
            {
                break;
            }

            exported.AddRange(entries.Select(entry => entry.Sequence));
            cursor = entries[^1].Sequence;
        }

        Assert.Equal(Enumerable.Range(1, 36).Select(value => (long)value), exported);
        await EnrollAndBindAsync(store, administrator, LabelTeamRole.Viewer);
        LabelAdministrationCaller member = (await store.AuthenticateLocalAsync("uid:1", token)).Result!;
        Assert.True((await tables.BeginAuditExportAsync(member, defaults, token)).Succeeded);
        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.Suspend, "suspend-exporter"), token)).Succeeded);
        Assert.False((await tables.ReadTableAsync(member, defaults, token)).Succeeded);
        Assert.False((await tables.ReadAuditExportPageAsync(member, defaults with { AuditThroughSequence = cutoff }, token)).Succeeded);
        Assert.False((await tables.BeginAuditExportAsync(member, defaults, token)).Succeeded);
    }


    [Fact]
    public async Task RevocationFencesPreviouslyAuthorizedMaintenanceMutations()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore administration = (ILabelAdministrationStore)fixture.Store;
        ILabelMaintenanceStore maintenance = (ILabelMaintenanceStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(administration);
        await EnrollAndBindAsync(administration, administrator, LabelTeamRole.Administrator);
        LabelAdministrationCaller member = (await administration.AuthenticateLocalAsync("uid:1", token)).Result!;
        Assert.True((await administration.AuthorizeAsync(
            member, LabelAdministrationPermission.Maintain, "Maintenance authorization.", token)).Succeeded);
        await maintenance.RegisterHostAsync(Guid.NewGuid(), token);
        Assert.True((await administration.ChangeTeamAsync(
            administrator, Change(LabelTeamAction.Suspend, "revoke-maintenance"), token)).Succeeded);
        using LabelSigningKey replacement = LabelSigningKey.Generate(LabelSigningCurve.P256);
        await Assert.ThrowsAsync<InvalidOperationException>(() => maintenance.BeginRotationAsync(
            operationId: "revoked-rotation",
            previousKeyId: "active",
            replacementKeyId: "replacement",
            replacementPublicKey: replacement.ExportPublicKeyMultibase(),
            caller: member,
            cancellationToken: token));
        LabelStoreState state = await fixture.Store.GetStateAsync(token);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Store.BeginRetirementAsync(
            state.Revision, member, token));
        Assert.False((await maintenance.GetMaintenanceStateAsync(token)).IsActive);
        Assert.Equal(state, await fixture.Store.GetStateAsync(token));
    }


    [Fact]
    public async Task BootstrapIsPermanentIdempotentAndSurvivesRestart()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelServiceResult<LabelAdministrationReceipt> first = await store.BootstrapAsync(s_administrator, "uid:0", "bootstrap", TestContext.Current.CancellationToken);
        Assert.True(first.Succeeded, first.Error?.Message);
        Assert.Equal(first.Result, (await store.BootstrapAsync(s_administrator, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Result);
        Assert.False((await store.BootstrapAsync(s_member, "uid:1", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        ILabelAdministrationStore restarted = (ILabelAdministrationStore)fixture.NewStore();
        LabelServiceResult<LabelAdministrationReceipt> repeatedSetup = await restarted.BootstrapAsync(s_member, "uid:1", "other-bootstrap", TestContext.Current.CancellationToken);
        Assert.False(repeatedSetup.Succeeded);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, repeatedSetup.Error.Code);
        Assert.Equal("Initial setup has already been completed and cannot be repeated.", repeatedSetup.Error.Message);
        LabelServiceResult<LabelAdministrationCaller> unlinked = await restarted.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken);
        Assert.False(unlinked.Succeeded);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, unlinked.Error.Code);
        Assert.Equal("This operating-system account is not linked to an active team member.", unlinked.Error.Message);
        LabelAdministrationCaller caller = (await restarted.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result!;
        Assert.Equal(s_administrator, caller.Actor);
        Assert.Equal("uid:0", caller.LocalIdentity);
        LabelTeamMember member = Assert.Single((await restarted.GetTeamAsync(caller, TestContext.Current.CancellationToken)).Result!);
        Assert.Equal(LabelTeamRole.Administrator, member.Role);
    }

    [Fact]
    public async Task BootstrapWithDifferentIssuingAccountAddsIssuerAtomically()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;

        LabelServiceResult<LabelAdministrationReceipt> first = await store.BootstrapWithIssuingAccountAsync(
            administrator: s_administrator,
            issuingAccount: s_member,
            localIdentity: "uid:0",
            operationId: "bootstrap-with-issuer",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(first.Succeeded, first.Error?.Message);
        Assert.Equal(first.Result, (await store.BootstrapWithIssuingAccountAsync(
            administrator: s_administrator,
            issuingAccount: s_member,
            localIdentity: "uid:0",
            operationId: "bootstrap-with-issuer",
            cancellationToken: TestContext.Current.CancellationToken)).Result);

        LabelAdministrationCaller caller = (await store.AuthenticateLocalAsync(
            "uid:0",
            TestContext.Current.CancellationToken)).Result!;
        IReadOnlyList<LabelTeamMember> members = (await store.GetTeamAsync(
            caller,
            TestContext.Current.CancellationToken)).Result!;

        Assert.Equal(2, members.Count);
        Assert.Contains(members, member => member.Did == s_administrator && member.Role == LabelTeamRole.Administrator);
        Assert.Contains(members, member => member.Did == s_member && member.Role == LabelTeamRole.Issuer);
    }


    [Fact]
    public async Task BrowserCallerEvidenceUsesDatabaseTimeAndExpiresAfterTenMinutes()
    {
        string engine = Engine;
        FakeTimeProvider databaseClock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine, databaseClock: databaseClock);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        await BootstrapAsync(store);

        LabelServiceResult<LabelAdministrationCaller> authenticated = await store.AuthenticateBrowserAsync(
            s_administrator,
            TestContext.Current.CancellationToken);
        Assert.True(authenticated.Succeeded, authenticated.Error?.Message);
        Assert.Equal(databaseClock.GetUtcNow().AddMinutes(10), authenticated.Result!.ExpiresAt);
        Assert.True((await store.GetTeamAsync(authenticated.Result, TestContext.Current.CancellationToken)).Succeeded);

        databaseClock.Advance(TimeSpan.FromMinutes(10));

        Assert.False((await store.GetTeamAsync(authenticated.Result, TestContext.Current.CancellationToken)).Succeeded);
    }


    [Fact]
    public async Task BrowserCallerEvidenceIsRejectedAfterMemberSuspension()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, administrator, LabelTeamRole.Viewer);
        LabelAdministrationCaller browser = (await store.AuthenticateBrowserAsync(
            s_member,
            TestContext.Current.CancellationToken)).Result!;
        Assert.True((await store.GetTeamAsync(browser, TestContext.Current.CancellationToken)).Succeeded);

        Assert.True((await store.ChangeTeamAsync(
            administrator,
            Change(LabelTeamAction.Suspend, "suspend-browser-member"),
            TestContext.Current.CancellationToken)).Succeeded);

        Assert.False((await store.GetTeamAsync(browser, TestContext.Current.CancellationToken)).Succeeded);
        Assert.False((await store.AuthenticateBrowserAsync(
            s_member,
            TestContext.Current.CancellationToken)).Succeeded);
    }


    [Fact]
    public async Task RemoteAdministrationSwitchIsDurableAuditedAndBootstrapOwnerOnly()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller owner = await BootstrapAsync(store);
        LabelRemoteAdministrationStatus initial = (await store.GetRemoteAdministrationStatusAsync(owner, token)).Result!;
        Assert.False(initial.Enabled);
        Assert.True(initial.IsOwner);

        await EnrollAndBindAsync(store, owner, LabelTeamRole.Administrator);
        LabelAdministrationCaller administrator = (await store.AuthenticateLocalAsync("uid:1", token)).Result!;
        LabelRemoteAdministrationStatus administratorStatus =
            (await store.GetRemoteAdministrationStatusAsync(administrator, token)).Result!;
        Assert.False(administratorStatus.IsOwner);
        Assert.False((await store.SetRemoteAdministrationEnabledAsync(
            caller: administrator,
            operationId: "non-owner-enable",
            enabled: true,
            reason: "A non-owner must not control remote administration.",
            cancellationToken: token)).Succeeded);

        LabelServiceResult<LabelAdministrationReceipt> enabled = await store.SetRemoteAdministrationEnabledAsync(
            caller: owner,
            operationId: "owner-enable",
            enabled: true,
            reason: "Enable remote access for a controlled maintenance window.",
            cancellationToken: token);
        Assert.True(enabled.Succeeded, enabled.Error?.Message);
        Assert.Equal(enabled.Result, (await store.SetRemoteAdministrationEnabledAsync(
            caller: owner,
            operationId: "owner-enable",
            enabled: true,
            reason: "Enable remote access for a controlled maintenance window.",
            cancellationToken: token)).Result);

        ILabelAdministrationStore restarted = (ILabelAdministrationStore)fixture.NewStore();
        LabelAdministrationCaller currentOwner = (await restarted.AuthenticateLocalAsync("uid:0", token)).Result!;
        LabelRemoteAdministrationStatus afterRestart =
            (await restarted.GetRemoteAdministrationStatusAsync(currentOwner, token)).Result!;
        Assert.True(afterRestart.Enabled);
        Assert.True(afterRestart.IsOwner);

        IReadOnlyList<LabelAdministrationReceipt> audit =
            (await restarted.GetAdministrationAuditAsync(currentOwner, cancellationToken: token)).Result!;
        Assert.Contains(audit, receipt =>
            receipt.Action == "remote-administration-enable" &&
            receipt.Actor == s_member &&
            !receipt.Succeeded);
        Assert.Contains(audit, receipt =>
            receipt.Action == "remote-administration-enabled" &&
            receipt.OperationId == "owner-enable" &&
            receipt.Actor == s_administrator &&
            receipt.Succeeded);
    }


    [Theory]
    [InlineData(0)]
    [InlineData(101)]
    public async Task LegacyOwnerRecoveryFindsSuccessfulBootstrapAfterEarlierDenials(int denials)
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        for (int index = 0; index < denials; index++)
        {
            Assert.True((await store.RecordAdministrationDenialAsync(
                reason: "Pre-bootstrap authentication denial.",
                cancellationToken: token)).Succeeded);
        }
        LabelAdministrationCaller owner = await BootstrapAsync(store);
        Assert.False((await store.BootstrapAsync(s_member, "uid:1", "failed-bootstrap", token)).Succeeded);
        await EnrollAndBindAsync(store, owner, LabelTeamRole.Administrator);
        await using (DbConnection connection = fixture.Connection())
        {
            await connection.OpenAsync(token);
            await using DbCommand read = connection.CreateCommand();
            read.CommandText = "SELECT payload FROM label_team WHERE id=1";
            byte[] payload = (byte[])(await read.ExecuteScalarAsync(token))!;
            using JsonDocument document = JsonDocument.Parse(payload);
            using MemoryStream legacy = new();
            using (Utf8JsonWriter writer = new(legacy))
            {
                writer.WriteStartObject();
                foreach (JsonProperty property in document.RootElement.EnumerateObject())
                {
                    if (property.Name != "OwnerDid")
                    {
                        property.WriteTo(writer);
                    }
                }
                writer.WriteEndObject();
            }
            await using DbCommand update = connection.CreateCommand();
            update.CommandText = "UPDATE label_team SET payload=@payload WHERE id=1";
            DbParameter parameter = update.CreateParameter();
            parameter.ParameterName = "@payload";
            parameter.Value = legacy.ToArray();
            update.Parameters.Add(parameter);
            await update.ExecuteNonQueryAsync(token);
        }
        ILabelAdministrationStore restarted = (ILabelAdministrationStore)fixture.NewStore();
        LabelAdministrationCaller administrator = (await restarted.AuthenticateLocalAsync("uid:1", token)).Result!;
        Assert.False((await restarted.ChangeTeamAsync(
            caller: administrator,
            change: new(
                operationId: "protect-legacy-owner",
                action: LabelTeamAction.Remove,
                target: s_administrator,
                reason: "Protect a legacy owner before any owner-status read."),
            cancellationToken: token)).Succeeded);
        Assert.False((await restarted.GetRemoteAdministrationStatusAsync(administrator, token)).Result!.IsOwner);
        LabelAdministrationCaller recovered = (await restarted.AuthenticateLocalAsync("uid:0", token)).Result!;
        Assert.True((await restarted.GetRemoteAdministrationStatusAsync(recovered, token)).Result!.IsOwner);
        Assert.True((await restarted.SetRemoteAdministrationEnabledAsync(
            caller: recovered,
            operationId: "recovered-owner-enable",
            enabled: true,
            reason: "Verify recovered bootstrap owner authority.",
            cancellationToken: token)).Succeeded);
        ILabelAdministrationStore again = (ILabelAdministrationStore)fixture.NewStore();
        LabelAdministrationCaller persisted = (await again.AuthenticateLocalAsync("uid:0", token)).Result!;
        Assert.True((await again.GetRemoteAdministrationStatusAsync(persisted, token)).Result!.Enabled);
    }


    [Theory]
    [InlineData(LabelTeamAction.Remove)]
    [InlineData(LabelTeamAction.Suspend)]
    [InlineData(LabelTeamAction.SetRole)]
    public async Task LastAdministratorIsProtectedAcrossConcurrentConnections(LabelTeamAction action)
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore first = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(first);
        LabelServiceResult<LabelAdministrationReceipt> protectedAdministrator = await first.ChangeTeamAsync(
            caller: administrator,
            change: new(
                operationId: "last-admin",
                action: action,
                target: s_administrator,
                reason: "Cannot remove final administrator."),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(protectedAdministrator.Succeeded);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, protectedAdministrator.Error.Code);
        Assert.Equal("The labeler owner cannot be removed, suspended or demoted. Transfer ownership first.", protectedAdministrator.Error.Message);
        await EnrollAndBindAsync(first, administrator, LabelTeamRole.Administrator);
        ILabelAdministrationStore second = (ILabelAdministrationStore)fixture.NewStore();
        LabelAdministrationCaller member = (await second.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken)).Result!;
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<LabelServiceResult<LabelAdministrationReceipt>> LoseFirstAsync()
        {
            return RunAsync(first, administrator, s_member, "remove-second");
        }

        Task<LabelServiceResult<LabelAdministrationReceipt>> LoseSecondAsync()
        {
            return RunAsync(second, member, s_administrator, "remove-first");
        }

        async Task<LabelServiceResult<LabelAdministrationReceipt>> RunAsync(
            ILabelAdministrationStore store,
            LabelAdministrationCaller actor,
            Did target,
            string operation)
        {
            await release.Task;
            return await store.ChangeTeamAsync(actor, new(
                operationId: operation, action: action, target: target, reason: "Concurrent administrator change."));
        }

        Task<LabelServiceResult<LabelAdministrationReceipt>> firstChange = LoseFirstAsync();
        Task<LabelServiceResult<LabelAdministrationReceipt>> secondChange = LoseSecondAsync();
        release.SetResult();
        LabelServiceResult<LabelAdministrationReceipt>[] results = await Task.WhenAll(firstChange, secondChange);
        Assert.Single(results, result => result.Succeeded);
        LabelAdministrationCaller survivor = (await first.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result
            ?? (await first.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken)).Result!;
        IReadOnlyList<LabelTeamMember> team = (await first.GetTeamAsync(survivor, TestContext.Current.CancellationToken)).Result!;
        Assert.Single(team, entry => entry is { Active: true, Removed: false, Role: LabelTeamRole.Administrator });
    }


    [Fact]
    public async Task RevocationWinsAgainstAnAlreadyAuthorizedInFlightDecision()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, administrator, LabelTeamRole.Moderator);
        LabelAdministrationCaller member = (await store.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken)).Result!;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        BlockingPolicy policy = new();
        LabelIssuanceService service = new(
            issuer: StoreFixture.s_issuer, signingKey: key, store: fixture.Store,
            authorizer: new LabelTeamAuthorizer(store, member), policyProvider: policy, httpClient: http);
        Task<LabelServiceResult<LabelOperationReceipt>> pending = service.ExecuteAsync(LabelOperationRequest.Issue(
            operationId: "revoked-label", target: LabelTarget.Account(new Did(TargetResolutionHandler.SubjectDid)),
            value: "spam", context: new(member.Actor, "Authorized before suspension.")), TestContext.Current.CancellationToken);
        await policy.Entered.Task.WaitAsync(TestContext.Current.CancellationToken);
        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.Suspend, "suspend"), TestContext.Current.CancellationToken)).Succeeded);
        policy.Release.SetResult();
        LabelServiceResult<LabelOperationReceipt> result = await pending;
        Assert.False(result.Succeeded);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, result.Error!.Code);
        Assert.Equal(0, (await fixture.Store.GetStateAsync(TestContext.Current.CancellationToken)).IssuedThrough);
        Assert.False((await fixture.Store.GetOperationAsync("revoked-label", TestContext.Current.CancellationToken)).Succeeded);
    }


    [Fact]
    public async Task RevokedAndReplacedLocalBindingsCannotReviveOldEvidence()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, administrator, LabelTeamRole.Moderator);
        LabelAdministrationCaller old = (await store.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken)).Result!;
        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.RevokeLocal, "revoke", credential: "uid:1"), TestContext.Current.CancellationToken)).Succeeded);
        Assert.False((await store.AuthorizeAsync(old, LabelAdministrationPermission.Moderate, "Revoked binding.", TestContext.Current.CancellationToken)).Succeeded);
        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.BindLocal, "rebind", credential: "uid:1"), TestContext.Current.CancellationToken)).Succeeded);
        Assert.False((await store.AuthorizeAsync(old, LabelAdministrationPermission.Moderate, "Replaced binding.", TestContext.Current.CancellationToken)).Succeeded);
        LabelAdministrationCaller current = (await store.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken)).Result!;
        Assert.True((await store.AuthorizeAsync(current, LabelAdministrationPermission.Moderate, "New binding.", TestContext.Current.CancellationToken)).Succeeded);
    }


    [Fact]
    public async Task ServiceReplayAndExpiryUseDurableProviderState()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, administrator, LabelTeamRole.Moderator);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new ServiceIdentityHandler(key.ExportPublicKeyMultibase()));
        FakeTimeProvider clock = new(await DatabaseNowAsync(fixture));
        AtProtoServiceReference audience = new(StoreFixture.s_issuer, "labeler_admin");
        const string method = "dev.idunno.labeler.admin.getTeam";
        ServiceAuthenticationResult first = await ServiceAuthentication.VerifyAsync(
            token: ServiceToken(key, clock.GetUtcNow(), audience), audience: audience, method: method,
            httpClient: identity, timeProvider: clock, cancellationToken: TestContext.Current.CancellationToken);
        LabelAdministrationCaller caller = (await store.AuthenticateServiceAsync(first, TestContext.Current.CancellationToken)).Result!;
        Assert.True((await store.AuthorizeAsync(caller, LabelAdministrationPermission.Moderate, "Current token.", TestContext.Current.CancellationToken)).Succeeded);
        ILabelAdministrationStore restarted = (ILabelAdministrationStore)fixture.NewStore();
        Assert.False((await restarted.AuthenticateServiceAsync(first, TestContext.Current.CancellationToken)).Succeeded);
        ServiceAuthenticationResult second = await ServiceAuthentication.VerifyAsync(
            token: ServiceToken(key, clock.GetUtcNow(), audience), audience: audience, method: method,
            httpClient: identity, timeProvider: clock, cancellationToken: TestContext.Current.CancellationToken);
        LabelAdministrationCaller next = (await restarted.AuthenticateServiceAsync(second, TestContext.Current.CancellationToken)).Result!;
        await fixture.ExecuteAsync("UPDATE label_admin_tokens SET expires_ms=0");
        Assert.False((await store.AuthorizeAsync(next, LabelAdministrationPermission.Inspect, "Database-expired token.", TestContext.Current.CancellationToken)).Succeeded);
        AtProtoServiceReference wrong = new(new Did("did:plc:other-issuer"), "labeler_admin");
        ServiceAuthenticationResult otherIssuer = await ServiceAuthentication.VerifyAsync(
            token: ServiceToken(key, clock.GetUtcNow(), wrong), audience: wrong, method: method,
            httpClient: identity, timeProvider: clock, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False((await store.AuthenticateServiceAsync(otherIssuer, TestContext.Current.CancellationToken)).Succeeded);
    }


    [Fact]
    public async Task EnrollmentRequiresTheResolvedDidDocumentToMatch()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new ServiceIdentityHandler(key.ExportPublicKeyMultibase()));
        LabelTeamService service = new(store, identity);
        LabelServiceResult<LabelAdministrationReceipt> result = await service.EnrollAsync(
            caller: administrator, member: s_member, role: LabelTeamRole.Moderator,
            operationId: "verified-enrollment", reason: "Verify the resolved account.", cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Succeeded, result.Error?.Message);
        LabelServiceResult<LabelAdministrationReceipt> mismatch = await service.EnrollAsync(
            caller: administrator, member: new Did("did:plc:mismatched"), role: LabelTeamRole.Administrator,
            operationId: "mismatch", reason: "Reject a mismatched DID document.", cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(mismatch.Succeeded);
        Assert.Equal(2, (await store.GetTeamAsync(administrator, TestContext.Current.CancellationToken)).Result!.Count);
    }


    [Fact]
    public async Task ConcurrentBootstrapHasExactlyOneWinner()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore first = (ILabelAdministrationStore)fixture.Store;
        ILabelAdministrationStore second = (ILabelAdministrationStore)fixture.NewStore();
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<LabelServiceResult<LabelAdministrationReceipt>> BootstrapAsync(
            ILabelAdministrationStore store,
            Did actor,
            string localIdentity,
            string operationId)
        {
            await release.Task;
            return await store.BootstrapAsync(
                administrator: actor, localIdentity: localIdentity, operationId: operationId,
                cancellationToken: TestContext.Current.CancellationToken);
        }

        Task<LabelServiceResult<LabelAdministrationReceipt>> one = BootstrapAsync(first, s_administrator, "uid:0", "first-bootstrap");
        Task<LabelServiceResult<LabelAdministrationReceipt>> two = BootstrapAsync(second, s_member, "uid:1", "second-bootstrap");
        release.SetResult();
        LabelServiceResult<LabelAdministrationReceipt>[] results = await Task.WhenAll(one, two);
        Assert.Single(results, result => result.Succeeded);
        LabelAdministrationReceipt winner = Assert.Single(results, result => result.Succeeded).Result!;
        LabelAdministrationCaller caller = (await first.AuthenticateLocalAsync(
            winner.LocalIdentity!, TestContext.Current.CancellationToken)).Result!;
        Assert.Single((await first.GetTeamAsync(caller, TestContext.Current.CancellationToken)).Result!);
    }


    [Fact]
    public async Task IssuerChangesOnlyIssuerDecisionsAndInspectsOnlyItsOwnReceipts()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await using StoreFixture fixture = await StoreFixture.CreateAsync(Engine, databaseClock: clock);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, administrator, LabelTeamRole.Issuer);
        LabelAdministrationCaller issuer = (await store.AuthenticateLocalAsync("uid:1", token)).Result!;

        Assert.True((await store.AuthorizeAsync(issuer, LabelAdministrationPermission.Issue, "Issue.", token)).Succeeded);
        Assert.False((await store.AuthorizeAsync(issuer, LabelAdministrationPermission.Inspect, "Inspect.", token)).Succeeded);
        Assert.False((await store.AuthorizeAsync(issuer, LabelAdministrationPermission.Moderate, "Moderate.", token)).Succeeded);
        Assert.False((await store.GetTeamAsync(issuer, token)).Succeeded);
        Assert.Equal(LabelTeamRole.Issuer, (await ((ILabelTableStore)store).ReadCallerRoleAsync(issuer, token)).Result!.Role);

        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        TestLabelIssuancePolicyProvider policy = new(new("policy", ["spam", "abuse"], true, true));
        LabelIssuanceService Service(LabelAdministrationCaller caller) => new(
            issuer: StoreFixture.s_issuer,
            signingKey: key,
            store: fixture.Store,
            authorizer: new LabelTeamAuthorizer(store, caller),
            policyProvider: policy,
            httpClient: http,
            timeProvider: clock);
        LabelTarget subject = LabelTarget.Account(new Did(TargetResolutionHandler.SubjectDid));
        async Task<LabelServiceResult<LabelOperationReceipt>> RunAsync(
            LabelAdministrationCaller caller,
            string operationId,
            string value,
            bool negate = false,
            DateTimeOffset? expiresAt = null)
        {
            LabelOperationContext context = new(caller.Actor, "Issuer boundary.");
            return await Service(caller).ExecuteAsync(
                negate
                    ? LabelOperationRequest.Negate(operationId: operationId, target: subject, value: value, context: context)
                    : LabelOperationRequest.Issue(operationId: operationId, target: subject, value: value, context: context, expiresAt: expiresAt),
                token);
        }

        LabelServiceResult<LabelOperationReceipt> issued = await RunAsync(issuer, "issuer-issue", "spam");
        Assert.True(issued.Succeeded, issued.Error?.Message);
        LabelServiceResult<LabelOperationReceipt> negated = await RunAsync(issuer, "issuer-negate", "spam", negate: true);
        Assert.True(negated.Succeeded, negated.Error?.Message);
        Assert.True(negated.Result!.Changed);
        Assert.True((await RunAsync(issuer, "issuer-reissue", "spam")).Succeeded);

        Assert.True((await RunAsync(administrator, "moderator-negate", "spam", negate: true)).Succeeded);
        LabelServiceResult<LabelOperationReceipt> reissue = await RunAsync(issuer, "issuer-over-negation", "spam");
        Assert.False(reissue.Succeeded);
        Assert.Equal(LabelServiceErrorCode.ModeratorDecision, reissue.Error!.Code);

        Assert.True((await RunAsync(administrator, "moderator-issue", "abuse", expiresAt: clock.GetUtcNow().AddHours(1))).Succeeded);
        LabelServiceResult<LabelOperationReceipt> denied = await RunAsync(issuer, "issuer-negate-moderator", "abuse", negate: true);
        Assert.False(denied.Succeeded);
        Assert.Equal(LabelServiceErrorCode.ModeratorDecision, denied.Error!.Code);
        Assert.False((await fixture.Store.GetOperationAsync("issuer-negate-moderator", token)).Succeeded);
        Assert.Contains(
            (await store.GetAdministrationAuditAsync(administrator, cancellationToken: token)).Result!,
            entry => entry is { OperationId: "issuer-negate-moderator", Action: "issuer-decision-denied", Succeeded: false });

        AtUri post = new($"at://{TargetResolutionHandler.SubjectDid}/app.bsky.feed.post/3n5e7ruosmk2j");
        Assert.True((await Service(administrator).ExecuteAsync(
            LabelOperationRequest.Issue(
                operationId: "moderator-record",
                target: LabelTarget.Record(post, new Cid(TargetResolutionHandler.RecordCid)),
                value: "abuse",
                context: new(administrator.Actor, "Moderator record decision.")),
            token)).Succeeded);
        LabelServiceResult<LabelOperationReceipt> deniedRecord = await Service(issuer).ExecuteAsync(
            LabelOperationRequest.Negate(
                operationId: "issuer-negate-record",
                target: LabelTarget.Record(post),
                value: "abuse",
                context: new(issuer.Actor, "Issuer boundary.")),
            token);
        Assert.False(deniedRecord.Succeeded);
        Assert.Equal(LabelServiceErrorCode.ModeratorDecision, deniedRecord.Error!.Code);

        LabelTablePage targetAudit = (await ((ILabelTableStore)store).ReadTableAsync(
            administrator,
            new(LabelTableKind.Audit, Sort: LabelTableSort.Number, AuditTarget: TargetResolutionHandler.SubjectDid, AuditIncludeRecords: true),
            token)).Result!;
        LabelAdministrationReceipt accountDenial = Assert.Single(
            targetAudit.Audit!, entry => entry is { OperationId: "issuer-negate-moderator", Action: "issuer-decision-denied" });
        Assert.Equal(TargetResolutionHandler.SubjectDid, accountDenial.Target);
        Assert.Equal("abuse", accountDenial.LabelValue);
        LabelAdministrationReceipt recordDenial = Assert.Single(
            targetAudit.Audit!, entry => entry is { OperationId: "issuer-negate-record", Action: "issuer-decision-denied" });
        Assert.Equal(post.ToString(), recordDenial.Target);
        Assert.Equal("abuse", recordDenial.LabelValue);

        clock.Advance(TimeSpan.FromHours(2));
        Assert.True((await RunAsync(issuer, "issuer-after-expiry", "abuse")).Succeeded);

        LabelOperationContext recovery = new(issuer.Actor, "Recover a receipt.");
        LabelServiceResult<LabelOperationReceipt> own = await Service(issuer).GetOperationAsync("issuer-issue", recovery, token);
        Assert.True(own.Succeeded, own.Error?.Message);
        Assert.Equal("issuer-issue", own.Result!.Request.OperationId);
        LabelServiceResult<LabelOperationReceipt> other = await Service(issuer).GetOperationAsync("moderator-negate", recovery, token);
        Assert.False(other.Succeeded);
        Assert.Equal(LabelServiceErrorCode.OperationNotFound, other.Error!.Code);
        Assert.False((await Service(issuer).GetPublicationStateAsync(recovery, token)).Succeeded);
        Assert.True((await Service(administrator).GetOperationAsync(
            "issuer-issue", new(administrator.Actor, "Inspect a receipt."), token)).Succeeded);
    }


    [Fact]
    public async Task SuccessfulAndNoOpDecisionsCarryOsAndOperationAuditAndRecoveryRequiresLiveAuthority()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, administrator, LabelTeamRole.Moderator);
        LabelAdministrationCaller member = (await store.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken)).Result!;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = new(
            issuer: StoreFixture.s_issuer,
            signingKey: key,
            store: fixture.Store,
            authorizer: new LabelTeamAuthorizer(store, member),
            policyProvider: new TestLabelIssuancePolicyProvider(new("policy", ["spam"], true, true)),
            httpClient: http);
        foreach (string operation in new[] { "first-label", "no-op-label" })
        {
            LabelServiceResult<LabelOperationReceipt> result = await service.ExecuteAsync(
                LabelOperationRequest.Issue(
                    operationId: operation, target: LabelTarget.Account(new Did(TargetResolutionHandler.SubjectDid)),
                    value: "spam", context: new(member.Actor, "Audited decision.")), TestContext.Current.CancellationToken);
            Assert.True(result.Succeeded, result.Error?.Message);
            Assert.Equal(operation == "first-label", result.Result!.Changed);
        }

        IReadOnlyList<LabelAdministrationReceipt> audit = (await store.GetAdministrationAuditAsync(
            administrator, cancellationToken: TestContext.Current.CancellationToken)).Result!;
        foreach (string operation in new[] { "first-label", "no-op-label" })
        {
            LabelAdministrationReceipt receipt = Assert.Single(audit, entry => entry.OperationId == operation && entry.Action == "Issue");
            Assert.True(receipt.Succeeded);
            Assert.Equal(s_member, receipt.Actor);
            Assert.Equal("uid:1", receipt.LocalIdentity);
        }

        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.Suspend, "suspend"), TestContext.Current.CancellationToken)).Succeeded);
        LabelServiceResult<LabelOperationReceipt> recovered = await service.GetOperationAsync(
            operationId: "first-label", context: new(member.Actor, "Recovery after suspension."),
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(recovered.Succeeded);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, recovered.Error!.Code);
    }


    [Fact]
    public async Task AuditFiltersTeamChangesByMemberWithoutReportingLabelOutcomes()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(Engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        LabelTeamChange enrollment = Change(LabelTeamAction.Enroll, "enroll");
        LabelAdministrationReceipt enrolled = (await store.ChangeTeamAsync(administrator, enrollment, token)).Result!;
        Assert.Equal(s_member.Value, enrolled.Target);
        ILabelAdministrationStore reopened = (ILabelAdministrationStore)fixture.NewStore();
        Assert.Equal(enrolled, (await reopened.ChangeTeamAsync(administrator, enrollment, token)).Result);
        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.BindLocal, "bind", credential: "uid:1"), token)).Succeeded);

        LabelAdministrationCaller member = (await store.AuthenticateLocalAsync("uid:1", token)).Result!;
        Assert.False((await store.ChangeTeamAsync(member, Change(LabelTeamAction.SetRole, "denied", LabelTeamRole.Administrator), token)).Succeeded);
        LabelTeamNotificationEmailChange email = new(
            operationId: "notification-email",
            target: s_member,
            notificationEmail: "alerts@example.com",
            reason: "Configure policy alerts.");
        Assert.False((await store.SetTeamNotificationEmailAsync(administrator, email, token)).Succeeded);
        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.SetRole, "promote", LabelTeamRole.Administrator), token)).Succeeded);
        Assert.True((await store.SetTeamNotificationEmailAsync(administrator, email, token)).Succeeded);

        ILabelTableStore tables = (ILabelTableStore)reopened;
        LabelTableQuery query = new(LabelTableKind.Audit, Sort: LabelTableSort.Number, Ascending: true, AuditTarget: s_member.Value);
        LabelTablePage page = (await tables.ReadTableAsync(administrator, query, token)).Result!;
        (string, bool)[] expected =
            [("enroll", true), ("bind", true), ("denied", false), ("notification-email", false), ("promote", true), ("notification-email", true)];
        Assert.Equal(expected, page.Audit!.Select(entry => (entry.OperationId, entry.Succeeded)));
        Assert.All(page.Audit!, entry =>
        {
            Assert.Equal(s_member.Value, entry.Target);
            Assert.False(entry.TargetRequested);
            Assert.Null(entry.Changed);
            Assert.Null(entry.LabelValue);
        });
        Assert.Equal(0, (await tables.ReadTableAsync(administrator, query with { AuditUnchanged = true }, token)).Result!.Total);
    }

    [Fact]
    public async Task PermissionChecksAndDecisionsRecordTheOperationThatMadeThemWhenTheCallerIsReused()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, administrator, LabelTeamRole.Moderator);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        Did account = new(TargetResolutionHandler.SubjectDid);
        LabelAdministrationCaller caller = (await store.AuthenticateLocalAsync("uid:1", token)).Result!;
        LabelIssuanceService service = new(
            issuer: StoreFixture.s_issuer,
            signingKey: key,
            store: fixture.Store,
            authorizer: new LabelTeamAuthorizer(store, caller),
            policyProvider: new TestLabelIssuancePolicyProvider(new("policy", ["spam"], true, true)),
            httpClient: http);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            LabelServiceResult<LabelOperationReceipt> result = await service.ExecuteAsync(
                LabelOperationRequest.Issue("reused", LabelTarget.Account(account), "spam", new(caller.Actor, "Account label.")),
                token);
            Assert.True(result.Succeeded, result.Error?.Message);
        }

        LabelAdministrationReceipt[] audit = [.. (await store.GetAdministrationAuditAsync(administrator, cancellationToken: token)).Result!
            .Where(entry => entry.OperationId == "reused")];
        Assert.All(audit, entry => Assert.NotNull(entry.Invocation));
        string[] attempts = [.. audit.Select(entry => entry.Invocation!).Distinct()];
        Assert.Equal(2, attempts.Length);
        LabelAdministrationReceipt decision = Assert.Single(audit, entry => entry.Action == "Issue");
        Assert.Contains(decision.Invocation, attempts);
        foreach (string attempt in attempts)
        {
            LabelAdministrationReceipt[] checks = [.. audit.Where(entry => entry.Action == "IssueCheck" && entry.Invocation == attempt)];
            Assert.Contains(checks, check => check.Target is null);
            Assert.Contains(checks, check => check.Target == account.Value);
        }

        Assert.Null(LabelAuditInvocation.Current);
    }

    [Fact]
    public async Task AuditRecordsDecisionTargetsAndWhetherALabelWasCreated()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, administrator, LabelTeamRole.Moderator);
        LabelAdministrationCaller member = (await store.AuthenticateLocalAsync("uid:1", token)).Result!;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient http = new(new TargetResolutionHandler());
        LabelIssuanceService service = new(
            issuer: StoreFixture.s_issuer,
            signingKey: key,
            store: fixture.Store,
            authorizer: new LabelTeamAuthorizer(store, member),
            policyProvider: new TestLabelIssuancePolicyProvider(new("policy", ["spam"], true, true)),
            httpClient: http);
        Did account = new(TargetResolutionHandler.SubjectDid);
        AtUri post = new($"at://{TargetResolutionHandler.SubjectDid}/app.bsky.feed.post/3n5e7ruosmk2j");
        AtUri otherPost = new($"at://{TargetResolutionHandler.SubjectDid}/app.bsky.feed.post/other");
        Cid cid = new(TargetResolutionHandler.RecordCid);
        Dictionary<string, LabelOperationReceipt> receipts = [];
        foreach ((string operation, LabelOperationRequest request) in new (string, LabelOperationRequest)[]
        {
            ("account", LabelOperationRequest.Issue("account", LabelTarget.Account(account), "spam", new(member.Actor, "Account label."))),
            ("account-again", LabelOperationRequest.Issue("account-again", LabelTarget.Account(account), "spam", new(member.Actor, "Matching account label."))),
            ("post", LabelOperationRequest.Issue("post", LabelTarget.Record(post, cid), "spam", new(member.Actor, "Pinned post label."))),
            ("withdraw-nothing", LabelOperationRequest.Negate("withdraw-nothing", LabelTarget.Record(otherPost), "spam", new(member.Actor, "Nothing to withdraw.")))
        })
        {
            LabelServiceResult<LabelOperationReceipt> result = await service.ExecuteAsync(request, token);
            Assert.True(result.Succeeded, result.Error?.Message);
            receipts[operation] = result.Result!;
        }

        long accountSequence = receipts["account"].Label!.Sequence;
        Assert.False(receipts["account-again"].Changed);

        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.Suspend, "suspend"), token)).Succeeded);
        Assert.False((await service.ExecuteAsync(
            LabelOperationRequest.Issue("denied", LabelTarget.Account(account), "spam", new(member.Actor, "Denied after suspension.")),
            token)).Succeeded);
        const string deniedHandle = "denied-subject.example";
        Assert.False((await service.ExecuteAsync(
            LabelOperationRequest.Issue("denied-handle", LabelTarget.Account(new Handle(deniedHandle)), "spam", new(member.Actor, "Denied handle.")),
            token)).Succeeded);

        IReadOnlyList<LabelAdministrationReceipt> audit = (await store.GetAdministrationAuditAsync(
            administrator, cancellationToken: token)).Result!;
        LabelAdministrationReceipt Decision(string operation) =>
            Assert.Single(audit, entry => entry.OperationId == operation && entry.Action is "Issue" or "Negate");

        LabelAdministrationReceipt created = Decision("account");
        Assert.Equal((account.Value, (string?)null, "spam", (bool?)true, (long?)accountSequence),
            (created.Target, created.TargetCid, created.LabelValue, created.Changed, created.LabelSequence));
        LabelAdministrationReceipt matched = Decision("account-again");
        Assert.Equal((account.Value, (bool?)false, (long?)accountSequence),
            (matched.Target, matched.Changed, matched.LabelSequence));
        LabelAdministrationReceipt pinned = Decision("post");
        Assert.Equal((post.ToString(), cid.ToString(), (bool?)true, (long?)receipts["post"].Label!.Sequence),
            (pinned.Target, pinned.TargetCid, pinned.Changed, pinned.LabelSequence));
        Assert.NotEqual(accountSequence, pinned.LabelSequence);
        LabelAdministrationReceipt nothing = Decision("withdraw-nothing");
        Assert.Equal(("Negate", otherPost.ToString(), (bool?)false, (long?)null),
            (nothing.Action, nothing.Target, nothing.Changed, nothing.LabelSequence));
        LabelAdministrationReceipt denied = Assert.Single(audit, entry => !entry.Succeeded && entry.Target == account.Value);
        Assert.Equal(("IssueCheck", account.Value, true, "spam", (bool?)null),
            (denied.Action, denied.Target, denied.TargetRequested, denied.LabelValue, denied.Changed));
        LabelAdministrationReceipt deniedByHandle = Assert.Single(audit, entry => !entry.Succeeded && entry.Target == deniedHandle);
        Assert.True(deniedByHandle.TargetRequested);
        long[] Checks(string operation)
        {
            LabelAdministrationReceipt[] checks = [.. audit.Where(
                entry => entry.Succeeded && entry.Action == "IssueCheck" && entry.OperationId == operation && entry.Target is not null)];
            Assert.NotEmpty(checks);
            Assert.All(checks, check => Assert.Equal(("spam", false, (bool?)null, (long?)null),
                (check.LabelValue, check.TargetRequested, check.Changed, check.LabelSequence)));
            return [.. checks.Select(check => check.Sequence)];
        }

        LabelAdministrationReceipt admission = Assert.Single(
            audit,
            entry => entry.Succeeded && entry.Action == "IssueCheck" && entry.OperationId == "account" && entry.Target is null);
        long accountCheck = Assert.Single(Checks("account"));
        Assert.Equal(account.Value, audit.Single(entry => entry.Sequence == accountCheck).Target);
        Assert.Equal(2, Checks("withdraw-nothing").Length);

        ILabelTableStore tables = (ILabelTableStore)fixture.NewStore();
        LabelTableQuery defaults = new(LabelTableKind.Audit, Sort: LabelTableSort.Number, Ascending: true);
        long[] accountEvents = [.. Checks("account"), created.Sequence, .. Checks("account-again"), matched.Sequence, denied.Sequence];
        long[] postEvents = [.. Checks("post"), pinned.Sequence];
        foreach ((LabelTableQuery query, long[] expected) in new (LabelTableQuery, long[])[]
        {
            (defaults with { AuditTarget = account.Value }, accountEvents),
            (defaults with { AuditTarget = account.Value, AuditIncludeRecords = true },
                [.. accountEvents.Concat(postEvents).Concat(Checks("withdraw-nothing")).Append(nothing.Sequence).Order()]),
            (defaults with { AuditTarget = post.ToString() }, postEvents),
            (defaults with { AuditTarget = post.ToString(), AuditIncludeRecords = true }, postEvents),
            (defaults with { AuditTarget = "did:plc:unknown' OR 1=1 --", AuditIncludeRecords = true }, []),
            (defaults with { AuditUnchanged = true }, [matched.Sequence]),
            (defaults with { AuditUnchanged = true, AuditTarget = post.ToString() }, []),
            (defaults with { AuditRequestedTarget = deniedHandle }, [deniedByHandle.Sequence]),
            (defaults with { AuditRequestedTarget = account.Value }, [denied.Sequence]),
            (defaults with { AuditTarget = account.Value, AuditRequestedTarget = deniedHandle },
                [.. accountEvents.Append(deniedByHandle.Sequence).Order()]),
            (defaults with { AuditOperation = "account" }, [admission.Sequence, accountCheck, created.Sequence]),
            (defaults with { AuditOperation = "account " }, []),
            (defaults with { AuditOperation = "account' OR 1=1 --" }, [])
        })
        {
            LabelServiceResult<LabelTablePage> result = await tables.ReadTableAsync(administrator, query, token);
            Assert.True(result.Succeeded, result.Error?.Message + result.Error?.Exception);
            Assert.Equal(expected.Length, result.Result.Total);
            Assert.Equal(expected, result.Result.Audit!.Select(entry => entry.Sequence));
        }

        Assert.Throws<ArgumentException>(() => (defaults with { AuditIncludeRecords = true }).Validate());
        Assert.Throws<ArgumentException>(() => (defaults with { AuditUnchanged = true, AuditSucceeded = true }).Validate());

        ILabelAuditTargetStore targets = (ILabelAuditTargetStore)fixture.NewStore();
        LabelAuditTarget target = Assert.Single((await targets.ReadAuditTargetsAsync(administrator, matched.Sequence, 0, 10, token)).Result!);
        Assert.Equal(new LabelAuditTarget(account.Value, account.Value, null, "spam", accountSequence, false) { Ordinal = 1, EventAction = "Issue" }, target);
        LabelAuditTarget checkTarget = Assert.Single((await targets.ReadAuditTargetsAsync(administrator, accountCheck, 0, 10, token)).Result!);
        Assert.Equal(("IssueCheck", true), (checkTarget.EventAction, checkTarget.EventSucceeded));
        Assert.Equal(post.Authority.ToString(),
            Assert.Single((await targets.ReadAuditTargetsAsync(administrator, pinned.Sequence, 0, 10, token)).Result!).Repository);
        Assert.Empty((await targets.ReadAuditTargetsAsync(administrator, matched.Sequence, 1, 10, token)).Result!);
        LabelAuditTarget deniedTarget = Assert.Single((await targets.ReadAuditTargetsAsync(administrator, denied.Sequence, 0, 10, token)).Result!);
        Assert.False(deniedTarget.EventSucceeded);
        Assert.Throws<ArgumentException>(() => (defaults with { AuditRequestedTarget = string.Empty }).Validate());
        LabelServiceResult<IReadOnlyList<LabelAuditTarget>> missing = await targets.ReadAuditTargetsAsync(administrator, 100_000, 0, 10, token);
        Assert.Equal(LabelServiceErrorCode.OperationNotFound, missing.Error!.Code);
        Assert.False((await targets.ReadAuditTargetsAsync(member, matched.Sequence, 0, 10, token)).Succeeded);
    }


    [Fact]
    public async Task MaintenanceAuditDistinguishesIntentAndResultWithoutGrantingExecution()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, administrator, LabelTeamRole.Moderator);
        LabelAdministrationCaller member = (await store.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken)).Result!;
        Assert.False((await store.AuditMaintenanceAsync(
            caller: member, operationId: "maintenance", reason: "Moderator cannot perform maintenance.",
            cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        foreach (LabelMaintenanceAuditPhase phase in Enum.GetValues<LabelMaintenanceAuditPhase>())
        {
            LabelServiceResult<LabelAdministrationReceipt> result = await store.AuditMaintenanceAsync(
                caller: administrator, operationId: "maintenance", reason: "Coordinator observation.", phase: phase,
                cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result.Succeeded);
            Assert.Equal("maintenance-" + phase, result.Result!.Action);
            Assert.Equal(phase != LabelMaintenanceAuditPhase.Failed, result.Result.Succeeded);
        }

        Assert.Equal(0, (await fixture.Store.GetStateAsync(TestContext.Current.CancellationToken)).IssuedThrough);
    }


    [Fact]
    public async Task StreamStartMovesOnlyForwardOnAnUnusedStreamAndAudits()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        using MetricCollector<long> issued = new(fixture.MeterFactory, LabelPersistenceMetrics.MeterName, "idunno.bluesky.labeler.sequence.issued");
        using MetricCollector<long> published = new(fixture.MeterFactory, LabelPersistenceMetrics.MeterName, "idunno.bluesky.labeler.sequence.published");
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller owner = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, owner, LabelTeamRole.Moderator);
        LabelAdministrationCaller moderator = (await store.AuthenticateLocalAsync("uid:1", token)).Result!;

        LabelServiceResult<LabelAdministrationReceipt> denied = await store.SetStreamStartAsync(
            caller: moderator,
            operationId: "moderator-start",
            firstSequence: 1000,
            reason: "A moderator must not move the stream.",
            cancellationToken: token);
        Assert.Equal(LabelServiceErrorCode.Unauthorized, denied.Error?.Code);

        LabelServiceResult<LabelAdministrationReceipt> started = await store.SetStreamStartAsync(
            caller: owner,
            operationId: "start-1000",
            firstSequence: 1000,
            reason: "Replacing a lost database.",
            cancellationToken: token);
        Assert.True(started.Succeeded, started.Error?.Message);
        Assert.Equal(started.Result, (await store.SetStreamStartAsync(
            caller: owner,
            operationId: "start-1000",
            firstSequence: 1000,
            reason: "Replacing a lost database.",
            cancellationToken: token)).Result);
        LabelStoreState state = await fixture.Store.GetStateAsync(token);
        Assert.Equal((999, 999, 999), (state.IssuedThrough, state.PublishedThrough, state.ReplayFloor));

        foreach (long rejected in new long[] { 500, 1000 })
        {
            LabelServiceResult<LabelAdministrationReceipt> backwards = await store.SetStreamStartAsync(
                caller: owner,
                operationId: "backwards-" + rejected,
                firstSequence: rejected,
                reason: "The start can only move forward.",
                cancellationToken: token);
            Assert.Equal(LabelServiceErrorCode.InvalidStreamStart, backwards.Error?.Code);
        }

        Assert.True((await store.SetStreamStartAsync(
            caller: owner,
            operationId: "start-2000",
            firstSequence: 2000,
            reason: "Correcting the start before the first label.",
            cancellationToken: token)).Succeeded);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => store.SetStreamStartAsync(
            caller: owner,
            operationId: "start-too-high",
            firstSequence: ILabelAdministrationStore.MaximumStreamStart + 1,
            reason: "Beyond the supported start.",
            cancellationToken: token));

        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        SignedLabelSnapshot signed = new(key.CreateLabel(
            source: StoreFixture.s_issuer, uri: "did:plc:subject", value: "spam",
            creationTimestamp: new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)));
        LabelAppendReceipt appended = await fixture.Store.AppendAsync("first-label", [signed], cancellationToken: token);
        Assert.Equal(2000, appended.FirstSequence);
        await fixture.Store.PublishAsync(cancellationToken: token);
        Assert.Equal(LabelServiceErrorCode.InvalidStreamStart, (await store.SetStreamStartAsync(
            caller: owner,
            operationId: "start-after-label",
            firstSequence: 5000,
            reason: "Too late once a label exists.",
            cancellationToken: token)).Error?.Code);

        _ = await fixture.Store.GetStateAsync(token);
        issued.RecordObservableInstruments();
        published.RecordObservableInstruments();
        Assert.Equal(2000, issued.LastMeasurement?.Value);
        Assert.Equal(2000, published.LastMeasurement?.Value);

        IReadOnlyList<LabelAdministrationReceipt> audit = (await store.GetAdministrationAuditAsync(owner, cancellationToken: token)).Result!;
        Assert.Contains(audit, receipt => receipt is { Action: "stream-start", OperationId: "start-2000", Succeeded: true });
        Assert.Contains(audit, receipt => receipt is { Action: "stream-start", OperationId: "moderator-start", Succeeded: false });
    }

    [Fact]
    public async Task StreamStartIsRefusedDuringSigningKeyMaintenance()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller owner = await BootstrapAsync(store);
        ILabelMaintenanceStore maintenance = (ILabelMaintenanceStore)fixture.Store;
        await maintenance.RegisterHostAsync(Guid.NewGuid(), token);
        await maintenance.BeginRotationAsync(
            operationId: "rotation",
            previousKeyId: "active",
            replacementKeyId: "replacement",
            replacementPublicKey: "zreplacement",
            cancellationToken: token);

        LabelServiceResult<LabelAdministrationReceipt> refused = await store.SetStreamStartAsync(
            caller: owner,
            operationId: "start-during-maintenance",
            firstSequence: 1000,
            reason: "Replacing a lost database.",
            cancellationToken: token);
        Assert.Equal(LabelServiceErrorCode.InvalidStreamStart, refused.Error?.Code);
        Assert.Equal(0, (await fixture.Store.GetStateAsync(token)).IssuedThrough);
    }


    [Fact]
    public async Task UpgradesVersionThreeWithoutChangingSignedHistory()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        SignedLabelSnapshot signed = new(key.CreateLabel(
            source: StoreFixture.s_issuer, uri: "did:plc:subject", value: "spam",
            creationTimestamp: new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)));
        await fixture.Store.AppendAsync("before-upgrade", [signed], cancellationToken: TestContext.Current.CancellationToken);
        await fixture.Store.PublishAsync(cancellationToken: TestContext.Current.CancellationToken);
        LabelStoreState before = await fixture.Store.GetStateAsync(TestContext.Current.CancellationToken);
        await fixture.ExecuteAsync("""
            DROP TABLE label_audit_views;
            DROP TABLE label_audit_targets;
            DROP TABLE label_audit_queries;
            DROP TABLE label_admin_tokens;
            DROP TABLE label_admin_receipts;
            DROP TABLE label_boundary_denials;
            DROP TABLE label_schema_migrations;
            DROP TABLE label_admin_audit;
            DROP TABLE label_team;
            UPDATE label_schema SET version=3;
            """);
        ILabelStore reopened = fixture.NewStore();
        await reopened.InitializeAsync(StoreFixture.s_issuer, TestContext.Current.CancellationToken);
        Assert.Equal(before, await reopened.GetStateAsync(TestContext.Current.CancellationToken));
        StoredLabel restored = Assert.Single((await reopened.ReplayAsync(
            streamId: before.StreamId, after: 0, through: before.IssuedThrough,
            cancellationToken: TestContext.Current.CancellationToken)).Labels);
        Assert.Equal(signed.GetJsonBytes(), restored.SignedLabel.GetJsonBytes());
        Assert.True((await ((ILabelAdministrationStore)reopened).BootstrapAsync(
            administrator: s_administrator, localIdentity: "uid:0", operationId: "after-upgrade",
            cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
    }


    [Fact]
    public async Task VersionNineteenUpgradeAddsAuditTargetsWithoutBackfillingExistingEvents()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        long before = Assert.Single((await store.GetAdministrationAuditAsync(administrator, cancellationToken: token)).Result!).Sequence;
        await fixture.ExecuteAsync("""
            DROP TABLE label_audit_targets;
            UPDATE label_schema SET version=19;
            """);
        ILabelStore reopened = fixture.NewStore();
        await reopened.InitializeAsync(StoreFixture.s_issuer, token);
        LabelAdministrationReceipt legacy = Assert.Single((await ((ILabelAdministrationStore)reopened).GetAdministrationAuditAsync(
            administrator, cancellationToken: token)).Result!);
        Assert.Equal(before, legacy.Sequence);
        Assert.Equal(((string?)null, (bool?)null, (int?)null), (legacy.Target, legacy.Changed, legacy.TargetCount));
        Assert.Empty((await ((ILabelAuditTargetStore)reopened).ReadAuditTargetsAsync(administrator, before, 0, 10, token)).Result!);
        await using DbConnection connection = fixture.Connection();
        await connection.OpenAsync(token);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT version FROM label_schema";
        Assert.Equal(21L, Convert.ToInt64(await command.ExecuteScalarAsync(token)));
    }


    [Fact]
    public async Task VersionTwentyUpgradeAddsIssuerEntries()
    {
        string engine = Engine;
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        await fixture.ExecuteAsync("""
            DROP TABLE label_issuer_entries;
            UPDATE label_schema SET version=20;
            """);
        ILabelStore reopened = fixture.NewStore();
        await reopened.InitializeAsync(StoreFixture.s_issuer, token);
        await using DbConnection connection = fixture.Connection();
        await connection.OpenAsync(token);
        await using DbCommand command = connection.CreateCommand();
        command.CommandText = "SELECT COUNT(*) FROM label_issuer_entries";
        Assert.Equal(0L, Convert.ToInt64(await command.ExecuteScalarAsync(token)));
        command.CommandText = "SELECT version FROM label_schema";
        Assert.Equal(21L, Convert.ToInt64(await command.ExecuteScalarAsync(token)));
    }


    [Theory]
    [InlineData(LabelAdministrationPermission.Inspect, "Inspect")]
    [InlineData(LabelAdministrationPermission.Moderate, "Moderate")]
    [InlineData(LabelAdministrationPermission.ManageTeam, "ManageTeam")]
    public async Task LegacyPermissionCheckNamesAreReadAsCheckNamesWithoutRewritingTheEvent(
        LabelAdministrationPermission permission,
        string legacyAction)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(Engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        Assert.True((await store.AuthorizeAsync(administrator, permission, "Legacy check.", token)).Succeeded);
        string current = legacyAction + "Check";
        long sequence = Assert.Single(
            (await store.GetAdministrationAuditAsync(administrator, cancellationToken: token)).Result!,
            entry => entry.Action == current).Sequence;
        await using DbConnection connection = fixture.Connection();
        await connection.OpenAsync(token);
        await using (DbCommand update = connection.CreateCommand())
        {
            await using DbCommand read = connection.CreateCommand();
            read.CommandText = $"SELECT payload FROM label_admin_audit WHERE seq={sequence}";
            string json = Encoding.UTF8.GetString((byte[])(await read.ExecuteScalarAsync(token))!);
            update.CommandText = $"UPDATE label_admin_audit SET payload=@payload WHERE seq={sequence}";
            DbParameter parameter = update.CreateParameter();
            parameter.ParameterName = "@payload";
            parameter.Value = Encoding.UTF8.GetBytes(json.Replace($"\"{current}\"", $"\"{legacyAction}\"", StringComparison.Ordinal));
            update.Parameters.Add(parameter);
            await update.ExecuteNonQueryAsync(token);
        }

        LabelAdministrationReceipt legacy = Assert.Single(
            (await store.GetAdministrationAuditAsync(administrator, cancellationToken: token)).Result!,
            entry => entry.Sequence == sequence);
        Assert.Equal(current, legacy.Action);
        await using DbCommand stored = connection.CreateCommand();
        stored.CommandText = $"SELECT payload FROM label_admin_audit WHERE seq={sequence}";
        Assert.Contains($"\"{legacyAction}\"", Encoding.UTF8.GetString((byte[])(await stored.ExecuteScalarAsync(token))!), StringComparison.Ordinal);
    }


    [Fact]
    public async Task TokenExpiryIndexIsInstalledAndRepairedOnReinitialization()
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        await AssertTokenExpiryIndexAsync(fixture);
        await fixture.ExecuteAsync(engine switch
        {
            "mysql" => "DROP INDEX label_admin_token_expiry ON label_admin_tokens",
            _ => "DROP INDEX label_admin_token_expiry"
        });
        ILabelStore reopened = fixture.NewStore();
        await reopened.InitializeAsync(StoreFixture.s_issuer, TestContext.Current.CancellationToken);
        await AssertTokenExpiryIndexAsync(fixture);
        await reopened.InitializeAsync(StoreFixture.s_issuer, TestContext.Current.CancellationToken);
        await AssertTokenExpiryIndexAsync(fixture);
    }


    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task AuditTraversalTerminatesWithoutGeneratingEntriesAndStillAuditsDenials(int limit)
    {
        string engine = Engine;
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, administrator, LabelTeamRole.Viewer);
        LabelAdministrationCaller member = (await store.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken)).Result!;
        Assert.True((await store.ChangeTeamAsync(
            administrator, Change(LabelTeamAction.Suspend, "suspend"), TestContext.Current.CancellationToken)).Succeeded);
        Assert.False((await store.GetAdministrationAuditAsync(
            member, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        IReadOnlyList<LabelAdministrationReceipt> initial = (await store.GetAdministrationAuditAsync(
            administrator, cancellationToken: TestContext.Current.CancellationToken)).Result!;
        Assert.Contains(initial, receipt => !receipt.Succeeded && receipt.Action == "audit-read" && receipt.Actor == s_member);
        List<LabelAdministrationReceipt> traversal = [];
        long after = 0;
        bool reachedEnd = false;
        for (int pageNumber = 0; pageNumber <= initial.Count; pageNumber++)
        {
            LabelServiceResult<IReadOnlyList<LabelAdministrationReceipt>> page = await store.GetAdministrationAuditAsync(
                caller: administrator, afterSequence: after, limit: limit, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(page.Succeeded);
            if (page.Result.Count == 0)
            {
                reachedEnd = true;
                break;
            }

            traversal.AddRange(page.Result);
            after = page.Result[^1].Sequence;
        }

        Assert.True(reachedEnd);
        Assert.Equal(initial, traversal);
        Assert.Empty((await store.GetAdministrationAuditAsync(
            caller: administrator, afterSequence: after, limit: limit, cancellationToken: TestContext.Current.CancellationToken)).Result!);
        Assert.Equal(initial, (await store.GetAdministrationAuditAsync(
            administrator, cancellationToken: TestContext.Current.CancellationToken)).Result!);
    }
}

/// <summary>
/// Runs <see cref="LabelAdministrationTests"/> against sqlite.
/// </summary>
public sealed class LabelAdministrationSqliteTests : LabelAdministrationTests
{
    /// <inheritdoc />
    protected override string Engine => "sqlite";
}

/// <summary>
/// Runs <see cref="LabelAdministrationTests"/> against postgresql.
/// </summary>
public sealed class LabelAdministrationPostgreSqlTests : LabelAdministrationTests
{
    /// <inheritdoc />
    protected override string Engine => "postgresql";
}

/// <summary>
/// Runs <see cref="LabelAdministrationTests"/> against mysql.
/// </summary>
public sealed class LabelAdministrationMySqlTests : LabelAdministrationTests
{
    /// <inheritdoc />
    protected override string Engine => "mysql";
}

/// <summary>
/// Tests of <see cref="LabelAdministrationTestBase"/> that are independent of, or enumerate every, storage engine.
/// </summary>
public sealed class LabelAdministrationOtherTests : LabelAdministrationTestBase
{

    [Theory]
    [InlineData(LabelTeamRole.Viewer, false, false)]
    [InlineData(LabelTeamRole.Moderator, false, false)]
    [InlineData(LabelTeamRole.Administrator, true, false)]
    [InlineData(LabelTeamRole.Administrator, false, true)]
    public async Task OwnershipTransferRejectsIneligibleTargets(LabelTeamRole role, bool suspended, bool removed)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync("sqlite");
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller owner = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, owner, role);
        if (suspended || removed)
        {
            Assert.True((await store.ChangeTeamAsync(
                caller: owner,
                change: Change(removed ? LabelTeamAction.Remove : LabelTeamAction.Suspend, "make-ineligible"),
                cancellationToken: token)).Succeeded);
        }

        foreach (Did target in new[] { s_member, s_administrator, new Did("did:plc:unknown") })
        {
            Assert.False((await store.ChangeTeamAsync(
                caller: owner,
                change: new(
                    operationId: $"invalid-owner-{target}",
                    action: LabelTeamAction.TransferOwnership,
                    target: target,
                    reason: "Reject an ineligible ownership target."),
                cancellationToken: token)).Succeeded);
        }
        Assert.True((await store.GetRemoteAdministrationStatusAsync(owner, token)).Result!.IsOwner);
    }


    [Theory]
    [InlineData(LabelTeamAction.Remove)]
    [InlineData(LabelTeamAction.Suspend)]
    [InlineData(LabelTeamAction.SetRole)]
    public async Task OwnershipTransferAndTargetRevocationCannotBothSucceed(LabelTeamAction action)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using StoreFixture fixture = await StoreFixture.CreateAsync("sqlite");
        ILabelAdministrationStore first = (ILabelAdministrationStore)fixture.Store;
        ILabelAdministrationStore second = (ILabelAdministrationStore)fixture.NewStore();
        LabelAdministrationCaller owner = await BootstrapAsync(first);
        await EnrollAndBindAsync(first, owner, LabelTeamRole.Administrator);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task<LabelServiceResult<LabelAdministrationReceipt>> ChangeAsync(ILabelAdministrationStore store, LabelTeamAction requested)
        {
            await release.Task.WaitAsync(token);
            return await store.ChangeTeamAsync(
                caller: owner,
                change: Change(requested, $"race-{requested}"),
                cancellationToken: token);
        }

        Task<LabelServiceResult<LabelAdministrationReceipt>> transfer = ChangeAsync(first, LabelTeamAction.TransferOwnership);
        Task<LabelServiceResult<LabelAdministrationReceipt>> revoke = ChangeAsync(second, action);
        release.SetResult();
        LabelServiceResult<LabelAdministrationReceipt>[] results = await Task.WhenAll(transfer, revoke);
        Assert.Single(results, result => result.Succeeded);
        Assert.Equal(!results[0].Succeeded, (await first.GetRemoteAdministrationStatusAsync(owner, token)).Result!.IsOwner);
        LabelTeamMember member = Assert.Single((await first.GetTeamAsync(owner, token)).Result!, entry => entry.Did == s_member);
        Assert.Equal(results[0].Succeeded, member is { Active: true, Removed: false, Role: LabelTeamRole.Administrator });
    }


    [Theory]
    [InlineData("sqlite", LabelTeamRole.Viewer, LabelAdministrationPermission.Inspect, true)]
    [InlineData("sqlite", LabelTeamRole.Viewer, LabelAdministrationPermission.Moderate, false)]
    [InlineData("sqlite", LabelTeamRole.Moderator, LabelAdministrationPermission.Moderate, true)]
    [InlineData("sqlite", LabelTeamRole.Moderator, LabelAdministrationPermission.ManageTeam, false)]
    [InlineData("sqlite", LabelTeamRole.Administrator, LabelAdministrationPermission.Maintain, true)]
    [InlineData("postgresql", LabelTeamRole.Viewer, LabelAdministrationPermission.Moderate, false)]
    [InlineData("postgresql", LabelTeamRole.Moderator, LabelAdministrationPermission.Moderate, true)]
    [InlineData("mysql", LabelTeamRole.Viewer, LabelAdministrationPermission.Moderate, false)]
    [InlineData("mysql", LabelTeamRole.Administrator, LabelAdministrationPermission.Maintain, true)]
    public async Task RolesAreLiveAndDenialsAreAudited(
        string engine,
        LabelTeamRole role,
        LabelAdministrationPermission permission,
        bool allowed)
    {
        await using StoreFixture fixture = await StoreFixture.CreateAsync(engine);
        ILabelAdministrationStore store = (ILabelAdministrationStore)fixture.Store;
        LabelAdministrationCaller administrator = await BootstrapAsync(store);
        await EnrollAndBindAsync(store, administrator, role);
        LabelAdministrationCaller member = (await store.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken)).Result!;
        Assert.Equal(allowed, (await store.AuthorizeAsync(member, permission, "Test permission.", TestContext.Current.CancellationToken)).Succeeded);
        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.Suspend, "suspend"), TestContext.Current.CancellationToken)).Succeeded);
        Assert.False((await store.AuthorizeAsync(member, LabelAdministrationPermission.Inspect, "Revoked invocation.", TestContext.Current.CancellationToken)).Succeeded);
        Assert.False((await store.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken)).Succeeded);
        Assert.True((await store.ChangeTeamAsync(administrator, Change(LabelTeamAction.Reinstate, "reinstate"), TestContext.Current.CancellationToken)).Succeeded);
        Assert.False((await store.AuthenticateLocalAsync("uid:1", TestContext.Current.CancellationToken)).Succeeded);
        Assert.False((await store.AuthorizeAsync(member, LabelAdministrationPermission.Inspect, "Old invocation.", TestContext.Current.CancellationToken)).Succeeded);
        IReadOnlyList<LabelAdministrationReceipt> audit = (await store.GetAdministrationAuditAsync(administrator, cancellationToken: TestContext.Current.CancellationToken)).Result!;
        Assert.Contains(audit, receipt => !receipt.Succeeded && receipt.Actor == s_member && receipt.LocalIdentity == "uid:1");
    }
}

