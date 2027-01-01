// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers.Binary;
using System.IO.Pipes;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.Bluesky.Labeler;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;
using idunno.Bluesky.Labeler.Maintenance;
using idunno.Bluesky.Labeler.Signing;
using idunno.Bluesky.Labeler.Storage;

using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace idunno.Bluesky.AspNet.Labeler.Integration.Test;

public partial class AdministrationTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void ExplicitKeylessRegistrationRejectsKeysBeforeOrAfterRegistration(bool before, bool resolveWorker)
    {
        using LabelSigningKey active = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using LabelSigningKey replacement = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(active.ExportPublicKeyMultibase()));
        ServiceCollection services = new();
        services.AddSqliteLabelStorage(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(Path.GetTempPath(), "keyless-registration-" + Guid.NewGuid().ToString("N") + ".db"),
            Pooling = false
        }.ConnectionString);
        services.AddSingleton<ILabelIssuancePolicyProvider, Policy>();
        ILabelSigningKeyRing keys = new LifecycleTests.TestKeyRing(active, replacement);
        if (before)
        {
            services.AddSingleton(keys);
        }
        services.AddKeylessLabelerAdministration(s_audience, identity);
        if (!before)
        {
            services.AddSingleton(keys);
        }
        using ServiceProvider provider = services.BuildServiceProvider();
        InvalidOperationException error = Assert.Throws<InvalidOperationException>(() =>
        {
            if (resolveWorker)
            {
                provider.GetRequiredService<RetirementWorker>();
            }
            else
            {
                provider.GetRequiredService<AdministrationDispatcher>();
            }
        });
        Assert.Contains("keyless", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitKeylessRegistrationResolvesWithoutInstallingKeys()
    {
        using HttpClient identity = new();
        ServiceCollection services = new();
        services.AddSqliteLabelStorage(new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(Path.GetTempPath(), "keyless-registration-" + Guid.NewGuid().ToString("N") + ".db"),
            Pooling = false
        }.ConnectionString);
        services.AddSingleton<ILabelIssuancePolicyProvider, Policy>();
        services.AddKeylessLabelerAdministration(s_audience, identity);
        using ServiceProvider provider = services.BuildServiceProvider();
        Assert.NotNull(provider.GetRequiredService<AdministrationDispatcher>());
        Assert.NotNull(provider.GetRequiredService<RetirementWorker>());
        Assert.Null(provider.GetService<ILabelSigningKeyRing>());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task KeylessReceiptInspectionReauthorizesAfterReadingRetainedReceipt(bool revoked)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        await fixture.Services.GetRequiredService<RetirementWorker>().InitialIteration.WaitAsync(token);
        await fixture.Clock.WithdrawalRegistrations.Reader.ReadAsync(token);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", token)).Succeeded);
        LabelAdministrationCaller caller = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        AdministrationResponse issued = await fixture.Services.GetRequiredService<AdministrationDispatcher>().DispatchAsync(
            caller: caller,
            command: new(Method: "issueLabel", OperationId: "retained", Target: s_actor.Value, Value: "spam", Reason: "Retain a receipt."),
            token: token);
        Assert.True(issued.Succeeded, issued.Message);
        AdministrationDispatcher dispatcher = new(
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
        SqliteLabelStore store = (SqliteLabelStore)fixture.Store;
        int transaction = 0;

        // Count only the request's own commits; background administration work can commit on the same store.
        AsyncLocal<bool> dispatching = new();
        store.AfterCommitAsync = async (_, _) =>
        {
            if (dispatching.Value && ++transaction == 2 && revoked)
            {
                store.AfterCommitAsync = null;
                Assert.True((await team.ChangeTeamAsync(
                    caller: caller,
                    change: new(
                        operationId: "revoke-during-lookup",
                        action: LabelTeamAction.RevokeLocal,
                        target: s_actor,
                        reason: "Revoke after the retained read.",
                        credential: "uid:0"),
                    cancellationToken: token)).Succeeded);
            }
        };
        dispatching.Value = true;
        AdministrationResponse inspected = await dispatcher.DispatchAsync(
            caller, new(Method: "getOperation", OperationId: "retained"), token);
        dispatching.Value = false;
        store.AfterCommitAsync = null;
        Assert.Equal(!revoked, inspected.Succeeded);
        if (revoked)
        {
            Assert.Equal("Unauthorized", inspected.Error);
            Assert.Null(inspected.Sequence);
            Assert.Null(inspected.OperationId);
        }
        else
        {
            Assert.Equal(issued.Sequence, inspected.Sequence);
            Assert.True(transaction >= 3, "Successful lookup must be followed by a fresh authorization.");
        }
    }

    [Theory]
    [InlineData("read", false, false)]
    [InlineData("read", true, false)]
    [InlineData("commit", false, false)]
    [InlineData("commit", true, false)]
    [InlineData("publication", false, false)]
    [InlineData("publication", true, false)]
    [InlineData("publication", true, true)]
    public async Task ManualRetirementFailuresRetainPauseUntilRecoveryEvenAfterRequestCancellation(string failure, bool retryPause, bool cancelRequest)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using CancellationTokenSource requestLifetime = CancellationTokenSource.CreateLinkedTokenSource(token);
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase(), labelPublication: true));
        await using TestServerBuilder fixture = await CreateAsync(
            key: key,
            identity: identity,
            publicEndpoint: new Uri("https://labeler.example"),
            controlDatabaseTime: true);
        RetirementWorker worker = fixture.Services.GetRequiredService<RetirementWorker>();
        await worker.InitialIteration.WaitAsync(token);
        await fixture.Clock.WithdrawalRegistrations.Reader.ReadAsync(token);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", token)).Succeeded);
        LabelAdministrationCaller caller = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        await fixture.Store.AppendAsync("initial-label", [new(key.CreateLabel(
            source: TestServerBuilder.s_issuer,
            uri: "did:plc:subject",
            value: "spam",
            creationTimestamp: fixture.DatabaseClock.GetUtcNow()))], cancellationToken: token);
        await fixture.Store.PublishAsync(cancellationToken: token);
        AdministrationDispatcher dispatcher = fixture.Services.GetRequiredService<AdministrationDispatcher>();
        AdministrationCommand begin = new(
            Method: "beginRetirement",
            OperationId: "start",
            Reason: "Withdraw labels.");
        AdministrationResponse preview = await dispatcher.DispatchAsync(
            caller, begin with { Method = "prepareRetirement", Target = "beginRetirement" }, token);
        Assert.True(preview.Succeeded, preview.Message);
        using JsonDocument previewJson = JsonSerializer.SerializeToDocument(preview, AdministrationJsonContext.Default.AdministrationResponse);
        AdministrationResponse started = await dispatcher.DispatchAsync(
            caller, begin with { Confirmation = previewJson.RootElement.GetProperty("retirement").GetProperty("confirmation").GetString() }, token);
        Assert.True(started.Succeeded, started.Message);
        AdministrationResponse scanned = await dispatcher.DispatchAsync(
            caller, new(Method: "advanceRetirement", Reason: "Scan retained history."), token);
        Assert.True(scanned.Succeeded, scanned.Error + ": " + scanned.Message);
        while (fixture.Clock.Registrations.Reader.TryRead(out _))
        {
        }

        SqliteLabelStore store = (SqliteLabelStore)fixture.Store;
        TaskCompletionSource pauseFailed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        int transaction = 0;
        bool failed = false;
        bool blockedPause = false;

        // Count only the request's own commits; background administration work can commit on the same store.
        AsyncLocal<bool> dispatching = new();
        store.BeforeCommitAsync = (_, _, _) =>
        {
            if (!dispatching.Value)
            {
                return Task.CompletedTask;
            }

            transaction++;
            if (failure == "read" && transaction == 3 || failure == "publication" && transaction == 5)
            {
                failed = true;
                throw new SqliteException("Injected retirement failure.", 10);
            }
            if (failed && retryPause && !blockedPause)
            {
                blockedPause = true;
                pauseFailed.TrySetResult();
                throw new SqliteException("Injected pause persistence failure.", 10);
            }

            return Task.CompletedTask;
        };
        store.AfterCommitAsync = (_, _) =>
        {
            if (dispatching.Value && failure == "commit" && transaction == 4)
            {
                failed = true;
                throw new SqliteException("Injected lost retirement acknowledgement.", 10);
            }

            return Task.CompletedTask;
        };
        dispatching.Value = true;
        Task<AdministrationResponse> attempt = dispatcher.DispatchAsync(
            caller, new(Method: "advanceRetirement", Reason: "Withdraw selected labels."), requestLifetime.Token);
        dispatching.Value = false;
        if (retryPause)
        {
            await pauseFailed.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            await fixture.Clock.WaitForTimerAsync(TimeSpan.FromSeconds(5));
            Assert.False(attempt.IsCompleted);
        }
        if (cancelRequest)
        {
            await requestLifetime.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => attempt);
        }
        else
        {
            if (retryPause)
            {
                fixture.Clock.Advance(TimeSpan.FromSeconds(5));
            }
            AdministrationResponse response = await attempt;
            Assert.False(response.Succeeded);
            Assert.Equal(failure == "commit" ? "OutcomeUnknown" : "StorageUnavailable", response.Error);
        }
        store.BeforeCommitAsync = null;
        store.AfterCommitAsync = null;
        // The next host iteration must persist any request-owned pending pause before reading more work.
        Assert.Null(await worker.AdvanceAsync(token));
        AdministrationResponse paused = await dispatcher.DispatchAsync(caller, new(Method: "getRetirementState"), token);
        Assert.True(paused.Succeeded);
        using JsonDocument pausedJson = JsonSerializer.SerializeToDocument(paused, AdministrationJsonContext.Default.AdministrationResponse);
        JsonElement state = pausedJson.RootElement.GetProperty("retirement");
        Assert.False(state.GetProperty("running").GetBoolean());
        Assert.StartsWith("StorageUnavailable:", state.GetProperty("pauseReason").GetString());
        Assert.Equal(failure == "read" ? 1 : 2, state.GetProperty("issuedThrough").GetInt64());
    }

    [Fact]
    public async Task PublicationInspectionClassifiesStorageFailureAfterSuccessfulAuthorization()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        await fixture.Services.GetRequiredService<RetirementWorker>().InitialIteration.WaitAsync(token);
        await fixture.Clock.WithdrawalRegistrations.Reader.ReadAsync(token);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", token)).Succeeded);
        LabelAdministrationCaller caller = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        SqliteLabelStore store = (SqliteLabelStore)fixture.Store;
        int transaction = 0;
        store.BeforeCommitAsync = (_, _, _) => ++transaction == 2
            ? throw new SqliteException("Injected publication state read failure.", 10)
            : Task.CompletedTask;
        AdministrationResponse response = await fixture.Services.GetRequiredService<AdministrationDispatcher>().DispatchAsync(
            caller, new(Method: "getPublicationState"), token);
        store.BeforeCommitAsync = null;
        Assert.False(response.Succeeded);
        Assert.Equal("StorageUnavailable", response.Error);
        Assert.True(transaction >= 3, "The classified failure must still pass through denial audit.");
    }

    [Fact]
    public void EveryMappedAdministrativeMethodIsDispatchable()
    {
        Assert.All(AdministrationDispatcher.s_getMethods.Concat(AdministrationDispatcher.s_postMethods),
            method => Assert.Contains(method, AdministrationDispatcher.s_methods));
        Assert.Equal(AdministrationDispatcher.s_methods.Length, AdministrationDispatcher.s_methods.Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task RetirementHostStopReachesAuthorizedCommandValidation()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap-host-stop", token)).Succeeded);
        LabelAdministrationCaller caller = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        AdministrationResponse response = await fixture.Services.GetRequiredService<AdministrationDispatcher>().DispatchAsync(
            caller: caller,
            command: new(
                Method: "confirmRetirementHostStopped",
                OperationId: "host-stop",
                Reason: "Confirm an independently stopped process.",
                Attestation: "Verified exact process exit.",
                HostInstanceId: Guid.NewGuid()),
            token: token);
        Assert.False(response.Succeeded);
        Assert.Equal("StaleDecision", response.Error);
    }

    [Theory]
    [InlineData("issueLabel")]
    [InlineData("negateLabel")]
    [InlineData("advanceRetirement")]
    public async Task SigningAdministrationCannotBypassStoppedHostAdmission(string method)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap-admission", token)).Succeeded);
        LabelAdministrationCaller caller = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        await fixture.Services.GetRequiredService<LabelerHost>().StopAsync(token);
        AdministrationResponse response = await fixture.Services.GetRequiredService<AdministrationDispatcher>().DispatchAsync(
            caller: caller,
            command: new(Method: method, Reason: "Check stopped signing admission."),
            token: token);
        Assert.False(response.Succeeded);
        Assert.Equal("MaintenanceActive", response.Error);
        Assert.Equal(0, (await fixture.Store.GetStateAsync(token)).IssuedThrough);
    }

    private static readonly Did s_actor = new("did:plc:administration-actor");
    private static readonly AtProtoServiceReference s_audience = new(TestServerBuilder.s_issuer, "labeler_admin");

    [Theory]
    [InlineData(LabelMaintenancePhase.Draining)]
    [InlineData(LabelMaintenancePhase.AwaitingKeyPublication)]
    [InlineData(LabelMaintenancePhase.Resigning)]
    public async Task PrematureRotationCompletionDoesNotActivateTheReplacement(LabelMaintenancePhase phase)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey original = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using LabelSigningKey replacement = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(original.ExportPublicKeyMultibase()));
        LifecycleTests.TestKeyRing ring = new(original, replacement);
        await using TestServerBuilder fixture = await TestServerBuilder.CreateAsync(
            configureAdministration: services =>
            {
                services.AddSingleton<ILabelIssuancePolicyProvider, Policy>();
                services.AddLabelerAdministration(s_audience, ring, identity);
            });
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", token)).Succeeded);
        LabelAdministrationCaller caller = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        SignedLabelSnapshot signed = new(original.CreateLabel(
            source: TestServerBuilder.s_issuer,
            uri: "did:plc:rotation-subject",
            value: "spam",
            creationTimestamp: fixture.Clock.GetUtcNow()));
        await fixture.Store.AppendAsync("rotation-seed", [signed], cancellationToken: token);
        await fixture.Store.PublishAsync(cancellationToken: token);
        ILabelMaintenanceStore maintenance = fixture.Services.GetRequiredService<ILabelMaintenanceStore>();
        const string operation = "premature-completion";
        await maintenance.BeginRotationAsync(
            operationId: operation,
            previousKeyId: "active",
            replacementKeyId: "replacement",
            replacementPublicKey: replacement.ExportPublicKeyMultibase(),
            cancellationToken: token);
        if (phase != LabelMaintenancePhase.Draining)
        {
            await fixture.StopAsync();
            await maintenance.CaptureRotationBoundaryAsync(operation, cancellationToken: token);
            if (phase == LabelMaintenancePhase.Resigning)
            {
                await maintenance.VerifyRotationKeyPublicationAsync(
                    operation, replacement.ExportPublicKeyMultibase(), cancellationToken: token);
            }
        }

        AdministrationResponse response = await fixture.Services.GetRequiredService<AdministrationDispatcher>().DispatchAsync(
            caller: caller,
            command: new(Method: "completeRotation", OperationId: operation, Reason: "Attempt premature completion."),
            token: token);
        Assert.False(response.Succeeded);
        Assert.Equal("active", ring.ActiveKeyId);
        Assert.Equal(phase, (await maintenance.GetMaintenanceStateAsync(token)).Phase);
    }

    [Theory]
    [InlineData("missing", HttpStatusCode.Unauthorized)]
    [InlineData("oauth", HttpStatusCode.Unauthorized)]
    [InlineData("malformed-unicode", HttpStatusCode.Unauthorized)]
    [InlineData("not-yet-valid", HttpStatusCode.Unauthorized)]
    [InlineData("bare-audience", HttpStatusCode.Unauthorized)]
    [InlineData("wrong-service", HttpStatusCode.Unauthorized)]
    [InlineData("wrong-method", HttpStatusCode.Unauthorized)]
    [InlineData("expired", HttpStatusCode.Unauthorized)]
    [InlineData("fifteen-minute", HttpStatusCode.OK)]
    [InlineData("over-limit", HttpStatusCode.Unauthorized)]
    [InlineData("outsider", HttpStatusCode.Forbidden)]
    [InlineData("member", HttpStatusCode.OK)]
    [InlineData("untrusted-proxy", HttpStatusCode.Forbidden)]
    [InlineData("trusted-proxy", HttpStatusCode.OK)]
    [InlineData("trusted-proxy-chain", HttpStatusCode.OK)]
    [InlineData("spoofed-proxy-chain", HttpStatusCode.Forbidden)]
    public async Task RemoteAuthenticationRequiresExactMethodAudienceAndLiveMembership(string kind, HttpStatusCode expected)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);
        string? token = kind switch
        {
            "missing" => null,
            "oauth" => "pds-oauth-access-token",
            "malformed-unicode" => Base64Url(Encoding.UTF8.GetBytes("""{"typ":"\uD800","alg":"ES256"}"""))
                + "." + Base64Url("{}"u8.ToArray()) + "." + Base64Url(new byte[64]),
            "not-yet-valid" => Token(key, now, notBefore: now.AddSeconds(30)),
            "bare-audience" => Token(key, now, audience: TestServerBuilder.s_issuer.Value),
            "wrong-service" => Token(key, now, audience: TestServerBuilder.s_issuer.Value + "#other"),
            "wrong-method" => Token(key, now, method: "dev.idunno.labeler.admin.getAudit"),
            "expired" => Token(key, now.AddMinutes(-2)),
            "fifteen-minute" => Token(key, now, lifetime: TimeSpan.FromMinutes(15)),
            "over-limit" => Token(key, now, lifetime: TimeSpan.FromMinutes(15).Add(TimeSpan.FromSeconds(1))),
            "outsider" => Token(key, now, actor: "did:plc:outsider"),
            _ => Token(key, now)
        };
        using HttpRequestMessage request = new(HttpMethod.Get, "http://localhost/xrpc/dev.idunno.labeler.admin.getTeam");
        if (kind is not ("untrusted-proxy" or "trusted-proxy" or "trusted-proxy-chain" or "spoofed-proxy-chain"))
        {
            AddTrustedProxyHeaders(request);
        }

        if (kind is "untrusted-proxy" or "trusted-proxy" or "trusted-proxy-chain" or "spoofed-proxy-chain")
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", "198.51.100.10");
            request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
            request.Headers.TryAddWithoutValidation(
                "X-Test-Remote-IP",
                kind switch
                {
                    "trusted-proxy" => "192.0.2.1",
                    "trusted-proxy-chain" => "192.0.2.2",
                    _ => "192.0.2.99"
                });
            if (kind is "trusted-proxy-chain" or "spoofed-proxy-chain")
            {
                request.Headers.Remove("X-Forwarded-For");
                request.Headers.TryAddWithoutValidation(
                    "X-Forwarded-For",
                    kind == "trusted-proxy-chain" ? "198.51.100.10, 192.0.2.1" : "192.0.2.1");
                request.Headers.Remove("X-Forwarded-Proto");
                request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https,http");
            }
        }

        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(expected, response.StatusCode);
        Assert.Equal("no-store", response.Headers.CacheControl!.ToString());
        if (kind is "untrusted-proxy" or "spoofed-proxy-chain")
        {
            Assert.Empty(response.Headers.WwwAuthenticate);
        }

        if (kind == "untrusted-proxy")
        {
            using HttpResponseMessage secure = await GetTeamAsync(fixture, token!);
            Assert.Equal(HttpStatusCode.OK, secure.StatusCode);
        }

        if (kind is "malformed-unicode" or "not-yet-valid")
        {
            LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result!;
            IReadOnlyList<LabelAdministrationReceipt> audit = (await team.GetAdministrationAuditAsync(
                administrator, cancellationToken: TestContext.Current.CancellationToken)).Result!;
            Assert.Contains(audit, receipt => !receipt.Succeeded && receipt.Reason == "Authentication rejected.");
        }

        using HttpResponseMessage publicResponse = await fixture.Client.GetAsync(
            "/xrpc/com.atproto.label.queryLabels?uriPatterns=did:plc:subject", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, publicResponse.StatusCode);
    }

    [Theory]
    [InlineData("account")]
    [InlineData("record")]
    [InlineData("uri-wide")]
    [InlineData("other-version")]
    [InlineData("expired")]
    [InlineData("negated")]
    [InlineData("empty")]
    public async Task TargetLabelChoicesUseStaticPolicyWithoutModeration(string kind)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(
            key: key,
            identity: identity,
            controlDatabaseTime: true);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap-target-choices", token)).Succeeded);
        Assert.Null(await ((idunno.Bluesky.Labeler.Moderation.ILabelPolicyStore)fixture.Store).ReadPolicyStateAsync(token));
        DateTimeOffset now = fixture.DatabaseClock.GetUtcNow();
        fixture.Clock.SetUtcNow(now);
        bool record = kind is "record" or "uri-wide" or "other-version";
        string target = record ? "at://did:plc:subject/app.bsky.feed.post/test" : "did:plc:subject";
        Cid cid = new("bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4");
        Cid otherCid = new("bafyreihw6zqv6pwq3erw5x2rb52tynvb2hmr7e7osetb5w3m6q4h4p5vqm");
        if (kind != "empty")
        {
            await fixture.Store.AppendAsync(
                operationId: "target-choice-label",
                labels: [new(key.CreateLabel(
                    source: TestServerBuilder.s_issuer,
                    uri: target,
                    value: "spam",
                    creationTimestamp: now,
                    cid: record && kind != "uri-wide" ? cid : null,
                    expiresAt: kind == "expired" ? now.AddMinutes(1) : null))],
                cancellationToken: token);
        }
        if (kind == "negated")
        {
            await fixture.Store.AppendAsync(
                operationId: "target-choice-negation",
                labels: [new(key.CreateNegation(
                    source: TestServerBuilder.s_issuer,
                    uri: target,
                    value: "spam",
                    creationTimestamp: now.AddSeconds(1)))],
                cancellationToken: token);
        }
        fixture.DatabaseClock.Advance(TimeSpan.FromMinutes(2));
        const string method = "dev.idunno.labeler.issuance.getAvailableLabels";
        string query = "?reason=Inspect%20target&target=" + Uri.EscapeDataString(target) +
            (record ? "&cid=" + (kind == "other-version" ? otherCid : cid) : "");
        using HttpRequestMessage request = new(HttpMethod.Get, "http://localhost/xrpc/" + method + query);
        AddTrustedProxyHeaders(request);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Token(
                key: key,
                now: now,
                audience: new AtProtoServiceReference(TestServerBuilder.s_issuer, Audience.Issuance).ToString(),
                method: method,
                lifetime: TimeSpan.FromMinutes(5)));
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        Assert.Equal(target, body.RootElement.GetProperty("target").GetString());
        JsonElement choice = Assert.Single(body.RootElement.GetProperty("moderation").GetProperty("labelChoices").EnumerateArray());
        Assert.Equal("spam", choice.GetProperty("value").GetString());
        Assert.Equal(kind is "account" or "record" or "uri-wide", choice.GetProperty("applied").GetBoolean());
        Assert.Equal(kind == "other-version", choice.GetProperty("otherVersion").GetBoolean());
        Assert.Equal(kind == "uri-wide", choice.GetProperty("uriWide").GetBoolean());
        Assert.Equal(kind == "empty" ? 0 : kind == "negated" ? 2 : 1, choice.GetProperty("sequence").GetInt64());
        if (record)
        {
            Assert.Equal(kind == "record" ? 1 : 0, choice.GetProperty("requestedTargetSequence").GetInt64());
        }

        using HttpRequestMessage anonymous = new(HttpMethod.Get, "http://localhost/xrpc/" + method + query);
        AddTrustedProxyHeaders(anonymous);
        using HttpResponseMessage denied = await fixture.Client.SendAsync(anonymous, token);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task TargetLabelChoicesUseOneSnapshotForDisplayedAndRequestedSequence()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(
            key: key,
            identity: identity,
            controlDatabaseTime: true);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap-target-snapshot", token)).Succeeded);
        LabelAdministrationCaller caller = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        DateTimeOffset now = fixture.DatabaseClock.GetUtcNow();
        fixture.Clock.SetUtcNow(now);
        const string target = "at://did:plc:subject/app.bsky.feed.post/snapshot";
        Cid cid = new("bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4");
        await fixture.Store.AppendAsync(
            operationId: "target-snapshot-original",
            labels: [new(key.CreateLabel(
                source: TestServerBuilder.s_issuer,
                uri: target,
                value: "spam",
                creationTimestamp: now,
                cid: cid))],
            cancellationToken: token);

        SqliteLabelStore store = (SqliteLabelStore)fixture.Store;
        int transactions = 0;
        bool replacementWritten = false;

        // Background administration work can commit on the same store while the request runs, so count only the
        // request's own commits; the hook runs in the committing caller's async flow.
        AsyncLocal<bool> dispatching = new();
        store.AfterCommitAsync = async (_, _) =>
        {
            if (dispatching.Value && ++transactions == 4)
            {
                // Replace the label immediately after the manual-label read commits.
                store.AfterCommitAsync = null;
                await fixture.Store.AppendAsync(
                    operationId: "target-snapshot-replacement",
                    labels: [new(key.CreateLabel(
                        source: TestServerBuilder.s_issuer,
                        uri: target,
                        value: "spam",
                        creationTimestamp: now.AddSeconds(1),
                        cid: cid))],
                    cancellationToken: token);
                replacementWritten = true;
            }
        };

        AdministrationResponse response;
        try
        {
            dispatching.Value = true;
            response = await fixture.Services.GetRequiredService<AdministrationDispatcher>().DispatchAsync(
                caller,
                new(
                    Method: "getAvailableLabels",
                    Reason: "Inspect the target snapshot.",
                    Target: target,
                    Cid: cid.ToString()),
                token);
        }
        finally
        {
            store.AfterCommitAsync = null;
        }

        Assert.True(replacementWritten);
        Assert.True(response.Succeeded, response.Message);
        ModerationLabelChoiceView choice = Assert.Single(response.Moderation!.LabelChoices!);
        Assert.Equal(1, choice.Sequence);
        Assert.Equal(1, choice.RequestedTargetSequence);
        LabelDecisionSnapshot latest = (await fixture.Store.ReadDecisionAsync(
            LabelTarget.Record(new AtUri(target), cid),
            "spam",
            token)).Result!;
        Assert.Equal(2, latest.CurrentLabel!.Sequence);
    }

    [Fact]
    public async Task IssuerRoleUsesIssuanceEndpointsOnly()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap-issuer-role", token)).Succeeded);
        LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        Did bot = new("did:plc:issuer-bot");
        Assert.True((await new LabelTeamService(team, identity).EnrollAsync(
            caller: administrator,
            member: bot,
            role: LabelTeamRole.Issuer,
            operationId: "issuer-enrollment",
            reason: "Enroll a label bot.",
            cancellationToken: token)).Succeeded);
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);

        async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(string method, string? json = null, string query = "", string? actor = null)
        {
            using HttpRequestMessage request = new(
                json is null ? HttpMethod.Get : HttpMethod.Post,
                "http://localhost/xrpc/" + method + query);
            if (json is not null)
            {
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            AddTrustedProxyHeaders(request);
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                Token(
                    key,
                    now,
                    audience: method.StartsWith("dev.idunno.labeler.issuance.", StringComparison.Ordinal)
                        ? new AtProtoServiceReference(TestServerBuilder.s_issuer, Audience.Issuance).ToString()
                        : s_audience.ToString(),
                    method: method,
                    actor: actor ?? bot.Value));
            using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
            string text = await response.Content.ReadAsStringAsync(token);
            return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
        }

        (HttpStatusCode status, JsonElement body) = await SendAsync("dev.idunno.labeler.issuance.getIssuanceStatus");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("issuer", body.GetProperty("role").GetString());

        (status, body) = await SendAsync("dev.idunno.labeler.issuance.getAvailableLabels", query: "?target=did:plc:subject");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.NotEmpty(body.GetProperty("moderation").GetProperty("labelChoices").EnumerateArray());

        (status, _) = await SendAsync(
            "dev.idunno.labeler.issuance.issueLabel",
            """{"operationId":"bot-issue","target":"did:plc:subject","value":"spam","reason":"Bot label."}""");
        Assert.Equal(HttpStatusCode.OK, status);
        (status, body) = await SendAsync("dev.idunno.labeler.issuance.getOperationReceipt", query: "?operationId=bot-issue");
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("bot-issue", body.GetProperty("operationId").GetString());

        (status, _) = await SendAsync(
            "dev.idunno.labeler.issuance.negateLabel",
            """{"operationId":"admin-negate","target":"did:plc:subject","value":"spam","reason":"Moderator decision."}""",
            actor: s_actor.Value);
        Assert.Equal(HttpStatusCode.OK, status);
        (status, body) = await SendAsync("dev.idunno.labeler.issuance.getOperationReceipt", query: "?operationId=admin-negate");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("OperationNotFound", body.GetProperty("error").GetString());

        (status, body) = await SendAsync(
            "dev.idunno.labeler.issuance.issueLabel",
            """{"operationId":"bot-override","target":"did:plc:subject","value":"spam","reason":"Undo the moderator."}""");
        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal("ModeratorDecision", body.GetProperty("error").GetString());

        (status, _) = await SendAsync("dev.idunno.labeler.admin.getTeam");
        Assert.Equal(HttpStatusCode.Forbidden, status);
    }

    [Fact]
    public async Task IssuanceAudienceIsLimitedToLabelerAgentEndpoints()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(
            key,
            identity,
            allowedRecordCollections: [new Nsid("app.bsky.feed.post")]);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap-issuance-audience", TestContext.Current.CancellationToken)).Succeeded);
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);
        string issuanceMethod = "dev.idunno.labeler.issuance.issueLabel";
        string adminMethod = "dev.idunno.labeler.admin.getTeam";

        using HttpRequestMessage issuanceRequest = new(HttpMethod.Post, "http://localhost/xrpc/" + issuanceMethod)
        {
            Content = new StringContent(
                """{"operationId":"issuance-audience-operation","target":"did:plc:subject","value":"spam","reason":"Issue through the agent endpoint."}""",
                Encoding.UTF8,
                "application/json")
        };
        AddTrustedProxyHeaders(issuanceRequest);
        issuanceRequest.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Token(
                key,
                now,
                audience: new AtProtoServiceReference(TestServerBuilder.s_issuer, Audience.Issuance).ToString(),
                method: issuanceMethod));
        using HttpResponseMessage issuanceResponse = await fixture.Client.SendAsync(issuanceRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, issuanceResponse.StatusCode);
        using JsonDocument issuanceBody = JsonDocument.Parse(
            await issuanceResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(issuanceBody.RootElement.TryGetProperty("succeeded", out _));
        Assert.Equal("issuance-audience-operation", issuanceBody.RootElement.GetProperty("operationId").GetString());
        Assert.True(issuanceBody.RootElement.GetProperty("changed").GetBoolean());

        string negateMethod = "dev.idunno.labeler.issuance.negateLabel";
        using HttpRequestMessage negateRequest = new(HttpMethod.Post, "http://localhost/xrpc/" + negateMethod)
        {
            Content = new StringContent(
                """{"operationId":"issuance-audience-negation","target":"did:plc:subject","value":"spam","reason":"Negate through the agent endpoint."}""",
                Encoding.UTF8,
                "application/json")
        };
        AddTrustedProxyHeaders(negateRequest);
        negateRequest.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Token(
                key,
                now,
                audience: new AtProtoServiceReference(TestServerBuilder.s_issuer, Audience.Issuance).ToString(),
                method: negateMethod));
        using HttpResponseMessage negateResponse = await fixture.Client.SendAsync(negateRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, negateResponse.StatusCode);
        using JsonDocument negateBody = JsonDocument.Parse(
            await negateResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(negateBody.RootElement.TryGetProperty("succeeded", out _));
        Assert.Equal("issuance-audience-negation", negateBody.RootElement.GetProperty("operationId").GetString());

        string availableLabelsMethod = "dev.idunno.labeler.issuance.getAvailableLabels";
        using HttpRequestMessage availableLabelsRequest = new(
            HttpMethod.Get,
            "http://localhost/xrpc/" + availableLabelsMethod + "?reason=Inspect%20available%20labels.");
        AddTrustedProxyHeaders(availableLabelsRequest);
        availableLabelsRequest.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Token(
                key,
                now,
                audience: new AtProtoServiceReference(TestServerBuilder.s_issuer, Audience.Issuance).ToString(),
                method: availableLabelsMethod));
        using HttpResponseMessage availableLabelsResponse = await fixture.Client.SendAsync(
            availableLabelsRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, availableLabelsResponse.StatusCode);
        using JsonDocument availableLabelsBody = JsonDocument.Parse(
            await availableLabelsResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(availableLabelsBody.RootElement.TryGetProperty("succeeded", out _));
        Assert.NotEmpty(availableLabelsBody.RootElement.GetProperty("moderation").GetProperty("labelChoices").EnumerateArray());

        string issuanceStatusMethod = "dev.idunno.labeler.issuance.getIssuanceStatus";
        using HttpRequestMessage issuanceStatusRequest = new(
            HttpMethod.Get,
            "http://localhost/xrpc/" + issuanceStatusMethod + "?reason=Inspect%20my%20issuance%20status");
        AddTrustedProxyHeaders(issuanceStatusRequest);
        issuanceStatusRequest.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Token(
                key,
                now,
                audience: new AtProtoServiceReference(TestServerBuilder.s_issuer, Audience.Issuance).ToString(),
                method: issuanceStatusMethod));
        using HttpResponseMessage issuanceStatusResponse = await fixture.Client.SendAsync(
            issuanceStatusRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, issuanceStatusResponse.StatusCode);
        using JsonDocument issuanceStatusBody = JsonDocument.Parse(
            await issuanceStatusResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("administrator", issuanceStatusBody.RootElement.GetProperty("role").GetString());
        Assert.True(issuanceStatusBody.RootElement.GetProperty("allowAccounts").GetBoolean());
        Assert.True(issuanceStatusBody.RootElement.GetProperty("allowRecords").GetBoolean());
        Assert.Equal(
            "app.bsky.feed.post",
            Assert.Single(issuanceStatusBody.RootElement.GetProperty("allowedRecordCollections").EnumerateArray()).GetString());

        string receiptMethod = "dev.idunno.labeler.issuance.getOperationReceipt";
        using HttpRequestMessage receiptRequest = new(
            HttpMethod.Get,
            "http://localhost/xrpc/" + receiptMethod + "?operationId=issuance-audience-operation&reason=Recover%20receipt");
        AddTrustedProxyHeaders(receiptRequest);
        receiptRequest.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Token(
                key,
                now,
                audience: new AtProtoServiceReference(TestServerBuilder.s_issuer, Audience.Issuance).ToString(),
                method: receiptMethod));
        using HttpResponseMessage receiptResponse = await fixture.Client.SendAsync(
            receiptRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, receiptResponse.StatusCode);
        using JsonDocument receiptBody = JsonDocument.Parse(
            await receiptResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(receiptBody.RootElement.TryGetProperty("succeeded", out _));
        Assert.Equal(
            "issuance-audience-operation",
            receiptBody.RootElement.GetProperty("operationId").GetString());

        Did viewer = new("did:plc:issuance-viewer");
        LabelAdministrationCaller adminCaller = (await team.AuthenticateLocalAsync(
            "uid:0",
            TestContext.Current.CancellationToken)).Result!;
        Assert.True((await new LabelTeamService(team, identity).EnrollAsync(
            caller: adminCaller,
            member: viewer,
            role: LabelTeamRole.Viewer,
            operationId: "issuance-viewer-enrollment",
            reason: "Set up an issuance viewer.",
            cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        using HttpRequestMessage viewerIssuanceStatusRequest = new(
            HttpMethod.Get,
            "http://localhost/xrpc/" + issuanceStatusMethod);
        AddTrustedProxyHeaders(viewerIssuanceStatusRequest);
        viewerIssuanceStatusRequest.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Token(
                key,
                now,
                audience: new AtProtoServiceReference(TestServerBuilder.s_issuer, Audience.Issuance).ToString(),
                method: issuanceStatusMethod,
                actor: viewer.Value));
        using HttpResponseMessage viewerIssuanceStatusResponse = await fixture.Client.SendAsync(
            viewerIssuanceStatusRequest,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, viewerIssuanceStatusResponse.StatusCode);
        using JsonDocument viewerIssuanceStatusBody = JsonDocument.Parse(
            await viewerIssuanceStatusResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("viewer", viewerIssuanceStatusBody.RootElement.GetProperty("role").GetString());

        using HttpRequestMessage forbiddenIssuance = new(HttpMethod.Post, "http://localhost/xrpc/" + issuanceMethod)
        {
            Content = new StringContent(
                """{"operationId":"forbidden-issuance","target":"did:plc:subject","value":"spam","reason":"Verify issuance authorization."}""",
                Encoding.UTF8,
                "application/json")
        };
        AddTrustedProxyHeaders(forbiddenIssuance);
        forbiddenIssuance.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Token(
                key,
                now,
                audience: new AtProtoServiceReference(TestServerBuilder.s_issuer, Audience.Issuance).ToString(),
                method: issuanceMethod,
                actor: viewer.Value));
        using HttpResponseMessage forbiddenIssuanceResponse = await fixture.Client.SendAsync(
            forbiddenIssuance,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenIssuanceResponse.StatusCode);
        using JsonDocument forbiddenIssuanceBody = JsonDocument.Parse(
            await forbiddenIssuanceResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("Forbidden", forbiddenIssuanceBody.RootElement.GetProperty("error").GetString());
        Assert.False(forbiddenIssuanceBody.RootElement.TryGetProperty("succeeded", out _));

        using HttpRequestMessage unauthenticatedInspection = new(
            HttpMethod.Get,
            "http://localhost/xrpc/dev.idunno.labeler.issuance.getAvailableLabels?reason=Verify%20authentication%20semantics");
        AddTrustedProxyHeaders(unauthenticatedInspection);
        using HttpResponseMessage unauthenticatedInspectionResponse = await fixture.Client.SendAsync(
            unauthenticatedInspection,
            TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthenticatedInspectionResponse.StatusCode);
        using JsonDocument unauthenticatedInspectionBody = JsonDocument.Parse(
            await unauthenticatedInspectionResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("AuthenticationRequired", unauthenticatedInspectionBody.RootElement.GetProperty("error").GetString());
        Assert.False(unauthenticatedInspectionBody.RootElement.TryGetProperty("succeeded", out _));

        using HttpRequestMessage wrongAudience = new(HttpMethod.Post, "http://localhost/xrpc/" + issuanceMethod)
        {
            Content = new StringContent(
                """{"operationId":"wrong-admin-audience","target":"did:plc:subject","value":"spam","reason":"Reject the admin audience."}""",
                Encoding.UTF8,
                "application/json")
        };
        AddTrustedProxyHeaders(wrongAudience);
        wrongAudience.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Token(key, now, audience: s_audience.ToString(), method: issuanceMethod));
        using HttpResponseMessage wrongAudienceResponse = await fixture.Client.SendAsync(wrongAudience, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongAudienceResponse.StatusCode);
        using JsonDocument wrongAudienceBody = JsonDocument.Parse(
            await wrongAudienceResponse.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(wrongAudienceBody.RootElement.TryGetProperty("succeeded", out _));
        Assert.Equal("InvalidToken", wrongAudienceBody.RootElement.GetProperty("error").GetString());
        Assert.True(wrongAudienceBody.RootElement.TryGetProperty("message", out _));

        using HttpRequestMessage wrongEndpoint = new(HttpMethod.Get, "http://localhost/xrpc/" + adminMethod);
        AddTrustedProxyHeaders(wrongEndpoint);
        wrongEndpoint.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Token(
                key,
                now,
                audience: new AtProtoServiceReference(TestServerBuilder.s_issuer, Audience.Issuance).ToString(),
                method: adminMethod));
        using HttpResponseMessage wrongEndpointResponse = await fixture.Client.SendAsync(wrongEndpoint, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, wrongEndpointResponse.StatusCode);
        Assert.Equal(2, (await fixture.Store.GetStateAsync(TestContext.Current.CancellationToken)).IssuedThrough);
    }

    [Fact]
    public async Task ServiceTokenReplayIsDurableAndCoversEquivalentSignatures()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);
        string token = Token(key, now);
        string equivalentSignature = MalleateSignature(token);
        using HttpResponseMessage first = await GetTeamAsync(fixture, equivalentSignature);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        using HttpResponseMessage replay = await GetTeamAsync(fixture, token);
        Assert.Equal(HttpStatusCode.Forbidden, replay.StatusCode);
        using HttpResponseMessage rejectedEquivalentReplay = await GetTeamAsync(fixture, equivalentSignature);
        Assert.Equal(HttpStatusCode.Forbidden, rejectedEquivalentReplay.StatusCode);
        ServiceAuthenticationResult evidence = await ServiceAuthentication.VerifyAsync(
            token: token, audience: s_audience, method: "dev.idunno.labeler.admin.getTeam",
            httpClient: identity, timeProvider: fixture.Clock, cancellationToken: TestContext.Current.CancellationToken);
        using ServiceProvider restarted = fixture.OtherProvider();
        ILabelAdministrationStore other = restarted.GetRequiredService<ILabelAdministrationStore>();
        Assert.False((await other.AuthenticateServiceAsync(evidence, TestContext.Current.CancellationToken)).Succeeded);
    }

    [Theory]
    [InlineData("::ffff:192.0.2.1", HttpStatusCode.OK)]
    [InlineData("203.0.113.10", HttpStatusCode.OK)]
    [InlineData("::ffff:203.0.113.10", HttpStatusCode.OK)]
    [InlineData("::1", HttpStatusCode.OK)]
    [InlineData("::ffff:192.0.2.99", HttpStatusCode.Forbidden)]
    [InlineData("2001:db8::1", HttpStatusCode.Forbidden)]
    public async Task ProxyTrustPreservesIpv6AndRecognizesMappedIpv4(string peer, HttpStatusCode expected)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);
        using HttpRequestMessage request = new(HttpMethod.Get, "http://localhost/xrpc/dev.idunno.labeler.admin.getTeam");
        request.Headers.TryAddWithoutValidation("X-Test-Remote-IP", peer);
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "198.51.100.10");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, now));

        using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(expected, response.StatusCode);
    }

    [Theory]
    [InlineData("?sequence=1", HttpStatusCode.OK)]
    [InlineData("?sequence=1&afterOrdinal=0&limit=250", HttpStatusCode.OK)]
    [InlineData("?sequence=1&afterSequence=0", HttpStatusCode.BadRequest)]
    [InlineData("?sequence=1&limit=251", HttpStatusCode.BadRequest)]
    [InlineData("?sequence=one", HttpStatusCode.BadRequest)]
    public async Task RemoteAuditTargetReadsAcceptOnlyTheirQueryParameters(string query, HttpStatusCode expected)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);
        using HttpRequestMessage request = new(HttpMethod.Get, "http://localhost/xrpc/dev.idunno.labeler.admin.getAuditTargets" + query);
        request.Headers.TryAddWithoutValidation("X-Test-Remote-IP", "::1");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "198.51.100.10");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer", Token(key, now, method: "dev.idunno.labeler.admin.getAuditTargets"));

        using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(expected, response.StatusCode);
        if (expected == HttpStatusCode.OK)
        {
            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal(0, body.RootElement.GetProperty("auditTargets").GetArrayLength());
        }
    }

    [Theory]
    [InlineData("issueLabel", "valid", HttpStatusCode.OK, null)]
    [InlineData("enroll", "valid", HttpStatusCode.OK, null)]
    [InlineData("changeTeam", "valid", HttpStatusCode.OK, null)]
    [InlineData("issueLabel", "viewer", HttpStatusCode.Forbidden, "Unauthorized")]
    [InlineData("issueLabel", "malformed", HttpStatusCode.BadRequest, "InvalidRequest")]
    [InlineData("issueLabel", "oversized", HttpStatusCode.BadRequest, "InvalidRequest")]
    [InlineData("issueLabel", "mismatched", HttpStatusCode.BadRequest, "InvalidRequest")]
    [InlineData("issueLabel", "null", HttpStatusCode.BadRequest, "InvalidRequest")]
    [InlineData("issueLabel", "no-reason", HttpStatusCode.BadRequest, "InvalidRequest")]
    public async Task RemotePostsEnforceAuthorizationAndAuditRejectedBodies(
        string method,
        string kind,
        HttpStatusCode expected,
        string? expectedError)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        LabelAdministrationCaller administrator = (await team.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result!;
        Did viewer = new("did:plc:viewer");
        Assert.True((await new LabelTeamService(team, identity).EnrollAsync(
            caller: administrator, member: viewer, role: LabelTeamRole.Viewer,
            operationId: "setup-viewer", reason: "Set up viewer.", cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);
        string body = method switch
        {
            "enroll" => """{"operationId":"post-operation","target":"did:plc:new-member","role":0,"reason":"Enroll member."}""",
            "changeTeam" => """{"operationId":"post-operation","target":"did:plc:viewer","action":1,"role":1,"reason":"Promote viewer."}""",
            _ => """{"operationId":"post-operation","target":"did:plc:subject","value":"spam","reason":"Issue a label."}"""
        };
        body = kind switch
        {
            "malformed" => "{",
            "oversized" => new string(' ', AdministrationWire.MaximumRequestBytes + 1),
            "mismatched" => """{"method":"enroll","operationId":"post-operation","target":"did:plc:new-member","reason":"Must not dispatch."}""",
            "null" => "null",
            "no-reason" => """{"operationId":"post-operation","target":"did:plc:subject","value":"spam"}""",
            _ => body
        };
        using HttpRequestMessage request = new(HttpMethod.Post, "http://localhost/xrpc/dev.idunno.labeler.admin." + method);
        AddTrustedProxyHeaders(request);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(
            key: key, now: now, method: "dev.idunno.labeler.admin." + method,
            actor: kind == "viewer" ? viewer.Value : s_actor.Value));
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");

        using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(expected, response.StatusCode);
        using JsonDocument result = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(expected == HttpStatusCode.OK, result.RootElement.GetProperty("succeeded").GetBoolean());
        if (expectedError is not null)
        {
            Assert.Equal(expectedError, result.RootElement.GetProperty("error").GetString());
        }

        ILabelStore labels = fixture.Services.GetRequiredService<ILabelStore>();
        LabelStoreState state = await labels.GetStateAsync(TestContext.Current.CancellationToken);
        Assert.Equal(expected == HttpStatusCode.OK && method == "issueLabel" ? 1 : 0, state.IssuedThrough);
        IReadOnlyList<LabelTeamMember> members = (await team.GetTeamAsync(administrator, TestContext.Current.CancellationToken)).Result!;
        Assert.Equal(expected == HttpStatusCode.OK && method == "enroll" ? 3 : 2, members.Count);
        Assert.Equal(expected == HttpStatusCode.OK && method == "changeTeam" ? LabelTeamRole.Moderator : LabelTeamRole.Viewer,
            Assert.Single(members, member => member.Did == viewer).Role);
        IReadOnlyList<LabelAdministrationReceipt> audit = (await team.GetAdministrationAuditAsync(
            administrator, cancellationToken: TestContext.Current.CancellationToken)).Result!;
        if (expected != HttpStatusCode.OK)
        {
            Assert.Contains(audit, receipt => !receipt.Succeeded && receipt.Actor == (kind == "viewer" ? viewer : s_actor));
            Assert.DoesNotContain(audit, receipt => receipt.Succeeded && receipt.OperationId == "post-operation");
        }
        else
        {
            Assert.Contains(audit, receipt => receipt.Succeeded && receipt.Actor == s_actor && receipt.OperationId == "post-operation");
        }
    }

    [Fact]
    public async Task RemoteAdministrationCanBeDisabledWithoutDisablingLocalAdministration()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        string endpoint = LocalEndpoint();
        await using TestServerBuilder fixture = await CreateAsync(
            key, identity, endpoint, remoteAdministrationEnabled: false);
        LabelServiceResult<LabelAdministrationReceipt> bootstrap = await fixture.Services.BootstrapLocalAdministratorAsync(
            s_actor, "bootstrap", TestContext.Current.CancellationToken);
        Assert.True(bootstrap.Succeeded, bootstrap.Error?.Message);

        using HttpResponseMessage remote = await GetTeamAsync(fixture, Token(key, await DatabaseNowAsync(fixture)));
        Assert.Equal(HttpStatusCode.NotFound, remote.StatusCode);

        using JsonDocument local = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, """{"method":"getTeam"}""", TestContext.Current.CancellationToken));
        Assert.True(local.RootElement.GetProperty("succeeded").GetBoolean());
    }

    [Fact]
    public async Task ServiceTokenRoutesBypassHostFallbackPolicyButStillRequireServiceAuthentication()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await TestServerBuilder.CreateAsync(
            configureAdministration: services =>
            {
                services.AddSingleton<ILabelIssuancePolicyProvider, Policy>();
                services.AddLabelerAdministration(s_audience, key, identity);
            },
            fallbackAuthorizationRequired: true);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);

        using HttpResponseMessage fallback = await fixture.Client.GetAsync("/test/fallback", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, fallback.StatusCode);

        using HttpRequestMessage missingRequest = new(HttpMethod.Get, "http://localhost/xrpc/dev.idunno.labeler.admin.getTeam");
        AddTrustedProxyHeaders(missingRequest);
        using HttpResponseMessage missingCredentials = await fixture.Client.SendAsync(
            missingRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, missingCredentials.StatusCode);

        using HttpResponseMessage authorized = await GetTeamAsync(fixture, Token(key, now));
        Assert.Equal(HttpStatusCode.OK, authorized.StatusCode);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(AdministrationWire.MaximumRequestBytes + 1)]
    public async Task InvalidWindowsPipeFrameIsAuditedWithoutStoppingTheListener(int length)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        string endpoint = LocalEndpoint();
        await using TestServerBuilder fixture = await CreateAsync(key, identity, endpoint);
        Assert.True((await fixture.Services.BootstrapLocalAdministratorAsync(
            s_actor, "bootstrap", TestContext.Current.CancellationToken)).Succeeded);

        await using (NamedPipeClientStream malformed = new(
            serverName: ".", pipeName: endpoint, direction: PipeDirection.Out, options: PipeOptions.Asynchronous))
        {
            await malformed.ConnectAsync(TestContext.Current.CancellationToken);
            byte[] invalidLength = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(invalidLength, length);
            await malformed.WriteAsync(invalidLength, TestContext.Current.CancellationToken);
            await malformed.FlushAsync(TestContext.Current.CancellationToken);
        }

        using JsonDocument response = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, """{"method":"getTeam"}""", TestContext.Current.CancellationToken));
        Assert.True(response.RootElement.GetProperty("succeeded").GetBoolean());
        ILabelAdministrationStore store = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller caller = (await store.AuthenticateLocalAsync(
            LabelerLocalAdministration.CurrentIdentity(), TestContext.Current.CancellationToken)).Result!;
        IReadOnlyList<LabelAdministrationReceipt> audit = (await store.GetAdministrationAuditAsync(
            caller, cancellationToken: TestContext.Current.CancellationToken)).Result!;
        Assert.Contains(audit, receipt => !receipt.Succeeded && receipt.Reason == "Malformed local administrative frame.");
    }

    [Theory]
    [InlineData("getPublicationState", null)]
    [InlineData("getPublicationState", "")]
    [InlineData("getPublicationState", "   ")]
    [InlineData("getOperation", null)]
    [InlineData("getOperation", "")]
    [InlineData("getOperation", "   ")]
    public async Task LocalInspectionSuppliesDefaultReasonWithoutChangingMutationRequirements(string method, string? reason)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        string endpoint = LocalEndpoint();
        await using TestServerBuilder fixture = await CreateAsync(key, identity, endpoint);
        Assert.True((await fixture.Services.BootstrapLocalAdministratorAsync(
            s_actor, "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        using JsonDocument issued = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, """{"method":"issueLabel","operationId":"inspection-operation","target":"did:plc:subject","value":"spam","reason":"Issue for inspection."}""",
            TestContext.Current.CancellationToken));
        Assert.True(issued.RootElement.GetProperty("succeeded").GetBoolean());
        string reasonProperty = reason is null ? string.Empty : ",\"reason\":\"" + reason + "\"";
        using JsonDocument response = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, $$"""{"method":"{{method}}","operationId":"inspection-operation"{{reasonProperty}}}""", TestContext.Current.CancellationToken));
        Assert.True(response.RootElement.GetProperty("succeeded").GetBoolean());
        if (method == "getPublicationState")
        {
            JsonElement state = response.RootElement.GetProperty("state");
            Assert.Equal(TestServerBuilder.s_issuer.Value, state.GetProperty("issuer").GetString());
            Assert.NotEqual(Guid.Empty, state.GetProperty("streamId").GetGuid());
            Assert.Equal(1, state.GetProperty("issuedThrough").GetInt64());
            Assert.InRange(state.GetProperty("publishedThrough").GetInt64(), 0, 1);
            Assert.True(state.GetProperty("revision").GetInt64() > 0);
            Assert.Equal(0, state.GetProperty("replayFloor").GetInt64());
            Assert.Equal("Active", state.GetProperty("phase").GetString());
            Assert.Equal(0, state.GetProperty("retirementUpperBound").GetInt64());
            Assert.Equal(0, state.GetProperty("retirementThrough").GetInt64());
            Assert.False(state.TryGetProperty("graceDeadline", out _));
        }

        using JsonDocument mutation = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, """{"method":"issueLabel","operationId":"no-reason","target":"did:plc:subject","value":"spam"}""",
            TestContext.Current.CancellationToken));
        Assert.Equal("InvalidRequest", mutation.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task RemoteAuthenticationHonorsConfiguredServiceTokenLifetime()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(
            key, identity, maximumServiceTokenLifetime: TimeSpan.FromSeconds(30));
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);
        using HttpResponseMessage response = await GetTeamAsync(
            fixture, Token(key, now, lifetime: TimeSpan.FromSeconds(31)));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task RemoteAdministrationCanBeDisabledAndReenabledThroughReloadableOptions()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await TestServerBuilder.CreateAsync(
            configureAdministration: services =>
            {
                services.AddSingleton<ILabelIssuancePolicyProvider, Policy>();
                services.AddLabelerAdministration(s_audience, key, identity);
            },
            remoteAdministrationEnabled: null);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);
        string token = Token(key, now);

        using HttpResponseMessage disabled = await GetTeamAsync(fixture, token);
        Assert.Equal(HttpStatusCode.NotFound, disabled.StatusCode);

        fixture.RemoteAdministrationEnabled = true;
        fixture.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitorCache<LabelerAdministrationOptions>>()
            .TryRemove(Microsoft.Extensions.Options.Options.DefaultName);
        using HttpResponseMessage enabled = await GetTeamAsync(fixture, token);
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);

        fixture.RemoteAdministrationEnabled = false;
        fixture.Services.GetRequiredService<Microsoft.Extensions.Options.IOptionsMonitorCache<LabelerAdministrationOptions>>()
            .TryRemove(Microsoft.Extensions.Options.Options.DefaultName);
        using HttpResponseMessage disabledAgain = await GetTeamAsync(fixture, Token(key, now.AddSeconds(1)));
        Assert.Equal(HttpStatusCode.NotFound, disabledAgain.StatusCode);
    }

    [Theory]
    [InlineData(RemoteAdministrationMode.Disabled)]
    [InlineData((RemoteAdministrationMode)999)]
    public async Task DisabledOrUndefinedModeNeverFallsBackToLegacyEnabled(RemoteAdministrationMode mode)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await TestServerBuilder.CreateAsync(
            configureAdministration: services =>
            {
                services.Configure<LabelerAdministrationOptions>(options =>
                {
                    options.RemoteEnabled = true;
                    options.RemoteMode = mode;
                });
                services.AddSingleton<ILabelIssuancePolicyProvider, Policy>();
                services.AddLabelerAdministration(s_audience, key, identity);
            },
            remoteAdministrationEnabled: null);
        using HttpResponseMessage response = await GetTeamAsync(
            fixture,
            Token(key, fixture.Clock.GetUtcNow()));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task WebUiControlledModeRequiresTheDurableOwnerSwitchAndOverridesLegacyBoolean()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await TestServerBuilder.CreateAsync(
            configureAdministration: services =>
            {
                services.Configure<LabelerAdministrationOptions>(options =>
                {
                    options.RemoteEnabled = true;
                    options.RemoteMode = RemoteAdministrationMode.WebUiControlled;
                });
                services.AddSingleton<ILabelIssuancePolicyProvider, Policy>();
                services.AddLabelerAdministration(s_audience, key, identity);
            },
            remoteAdministrationEnabled: null);
        ILabelAdministrationStore store = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await store.BootstrapAsync(s_actor, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);

        using HttpResponseMessage initiallyDisabled = await GetTeamAsync(fixture, Token(key, now));
        Assert.Equal(HttpStatusCode.NotFound, initiallyDisabled.StatusCode);

        LabelAdministrationCaller owner = (await store.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result!;
        LabelServiceResult<LabelAdministrationReceipt> enable = await store.SetRemoteAdministrationEnabledAsync(
            caller: owner,
            operationId: "owner-enable",
            enabled: true,
            reason: "Enable remote access for integration testing.",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(enable.Succeeded, enable.Error?.Message);

        using HttpResponseMessage enabled = await GetTeamAsync(fixture, Token(key, now.AddSeconds(1)));
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);

        LabelServiceResult<LabelAdministrationReceipt> disable = await store.SetRemoteAdministrationEnabledAsync(
            caller: owner,
            operationId: "owner-disable",
            enabled: false,
            reason: "Disable remote access after integration testing.",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(disable.Succeeded, disable.Error?.Message);
        using HttpResponseMessage disabledAgain = await GetTeamAsync(fixture, Token(key, now.AddSeconds(2)));
        Assert.Equal(HttpStatusCode.NotFound, disabledAgain.StatusCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LocalRetirementAdvancesWithSignedNegationsAndDurableCheckpoints(bool tiedCidTimestamps)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase(), labelPublication: true));
        string endpoint = LocalEndpoint();
        await using TestServerBuilder fixture = await CreateAsync(
            key: key,
            identity: identity,
            endpoint: endpoint,
            publicEndpoint: new Uri("https://labeler.example"),
            controlDatabaseTime: true);
        Assert.True((await fixture.Services.BootstrapLocalAdministratorAsync(
            s_actor, "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        DateTimeOffset now = fixture.DatabaseClock.GetUtcNow();
        fixture.Clock.SetUtcNow(now);
        ILabelStore store = fixture.Services.GetRequiredService<ILabelStore>();
        await store.AppendAsync(
            operationId: "retirement-seed",
            labels:
            [
                new SignedLabelSnapshot(key.CreateLabel(
                    source: TestServerBuilder.s_issuer,
                    uri: "did:plc:retirement-subject",
                    value: "spam",
                    creationTimestamp: now.AddMinutes(-3))),
                new SignedLabelSnapshot(key.CreateLabel(
                    source: TestServerBuilder.s_issuer,
                    uri: "at://did:plc:retirement-subject/app.bsky.feed.post/post",
                    value: "spam",
                    creationTimestamp: now.AddMinutes(-2),
                    cid: new("bafyreievgu2ty7qbiaaom5zhmkznsnajuzideek3lo7e65dwqlrvrxnmo4"))),
                new SignedLabelSnapshot(key.CreateLabel(
                    source: TestServerBuilder.s_issuer,
                    uri: "at://did:plc:retirement-subject/app.bsky.feed.post/post",
                    value: "spam",
                    creationTimestamp: now.AddMinutes(tiedCidTimestamps ? -2 : -1),
                    cid: new("bafyreihw6zqv6pwq3erw5x2rb52tynvb2hmr7e7osetb5w3m6q4h4p5vqm")))
            ],
            cancellationToken: TestContext.Current.CancellationToken);
        await store.PublishAsync(cancellationToken: TestContext.Current.CancellationToken);

        using JsonDocument preview = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint,
            """{"method":"prepareRetirement","target":"beginRetirement","operationId":"retirement-begin","reason":"Close issuance."}""",
            TestContext.Current.CancellationToken));
        Assert.True(preview.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.Equal(LabelerLifecyclePhase.Active, (await store.GetStateAsync(TestContext.Current.CancellationToken)).Phase);
        string challenge = preview.RootElement.GetProperty("retirement").GetProperty("confirmation").GetString()!;
        using JsonDocument started = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint,
            $$"""{"method":"beginRetirement","operationId":"retirement-begin","reason":"Close issuance.","confirmation":"{{challenge}}"}""",
            TestContext.Current.CancellationToken));
        Assert.True(started.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.Equal("Retiring", started.RootElement.GetProperty("state").GetProperty("phase").GetString());
        const string resumeCommand = """{"method":"resumeRetirement","operationId":"retirement-resume","reason":"Recover retirement."}""";
        using JsonDocument resumed = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint,
            resumeCommand,
            TestContext.Current.CancellationToken));
        Assert.True(resumed.RootElement.GetProperty("succeeded").GetBoolean());

        LabelStoreState state = await store.GetStateAsync(TestContext.Current.CancellationToken);
        for (int step = 0; step < 8 && (state.Phase != LabelerLifecyclePhase.Distributing || state.PublishedThrough != state.IssuedThrough); step++)
        {
            fixture.DatabaseClock.Advance(TimeSpan.FromSeconds(1));
            using JsonDocument advanced = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
                endpoint,
                $$"""{"method":"advanceRetirement","operationId":"retirement-advance-{{step}}","reason":"Negate retained active labels."}""",
                TestContext.Current.CancellationToken));
            Assert.True(advanced.RootElement.GetProperty("succeeded").GetBoolean());
            state = await store.GetStateAsync(TestContext.Current.CancellationToken);
        }
        Assert.Equal(LabelerLifecyclePhase.Distributing, state.Phase);
        Assert.Equal(3, state.RetirementThrough);
        Assert.Equal(6, state.IssuedThrough);
        Assert.Equal(6, state.PublishedThrough);
        using JsonDocument recoveredResume = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint,
            resumeCommand,
            TestContext.Current.CancellationToken));
        Assert.True(recoveredResume.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.Equal(
            resumed.RootElement.GetProperty("retirement").GetProperty("generation").GetInt64(),
            recoveredResume.RootElement.GetProperty("retirement").GetProperty("generation").GetInt64());

        LabelPage page = await store.ReplayAsync(
            streamId: state.StreamId,
            after: 0,
            through: 6,
            limit: 10,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(6, page.Labels.Count);
        StoredLabel[] negations = [.. page.Labels.Where(label => label.SignedLabel.Label.IsNegationLabel)];
        Assert.Equal(3, negations.Length);
        Assert.Contains(negations, label => label.SignedLabel.Label.Uri == "did:plc:retirement-subject");
        Assert.Equal(2, negations.Count(label => label.SignedLabel.Label.Uri.StartsWith("at://", StringComparison.Ordinal)));
        Assert.Equal(2, negations.Where(label => label.SignedLabel.Label.Uri.StartsWith("at://", StringComparison.Ordinal))
            .Select(label => label.SignedLabel.Label.Cid).Distinct().Count());
    }

    [Theory]
    [InlineData("""{"method":"changeTeam","reason":null}""", "InvalidRequest")]
    [InlineData("""{"method":"changeTeam","actor":"did:plc:spoofed"}""", "InvalidRequest")]
    [InlineData("""{"method":"getTeam","target":null}""", "InvalidRequest")]
    [InlineData("""{"method":"unknownMethod"}""", "InvalidRequest")]
    [InlineData("""{"method":"getAudit","limit":17}""", "InvalidRequest")]
    [InlineData("""{"method":"issueLabel","operationId":"invalid-uri","target":"at://did:plc:subject/app.bsky.feed.post/key?x=y","value":"spam","reason":"Reject malformed record URI."}""", "InvalidRequest")]
    [InlineData("""{"method":"issueLabel","operationId":"rejected-policy","target":"did:plc:administration-actor","value":"unavailable","reason":"Reject an undeclared value."}""", "ValueNotDeclared")]
    public async Task LocalChannelAuditsRejectedInvocationsWithoutStoppingTheHost(string command, string expectedError)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        string endpoint = LocalEndpoint();
        await using TestServerBuilder fixture = await CreateAsync(key, identity, endpoint);
        LabelServiceResult<LabelAdministrationReceipt> bootstrap = await fixture.Services.BootstrapLocalAdministratorAsync(
            s_actor, "bootstrap", TestContext.Current.CancellationToken);
        Assert.True(bootstrap.Succeeded);
        using JsonDocument invalid = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, command, TestContext.Current.CancellationToken));
        Assert.False(invalid.RootElement.GetProperty("succeeded").GetBoolean());
        Assert.Equal(expectedError, invalid.RootElement.GetProperty("error").GetString());
        using JsonDocument valid = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, """{"method":"getTeam"}""", TestContext.Current.CancellationToken));
        Assert.True(valid.RootElement.GetProperty("succeeded").GetBoolean());
        ILabelAdministrationStore store = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller caller = (await store.AuthenticateLocalAsync(
            bootstrap.Result!.LocalIdentity!, TestContext.Current.CancellationToken)).Result!;
        IReadOnlyList<LabelAdministrationReceipt> audit = (await store.GetAdministrationAuditAsync(
            caller, cancellationToken: TestContext.Current.CancellationToken)).Result!;
        Assert.Contains(audit, receipt => !receipt.Succeeded && receipt.Actor == s_actor &&
            receipt.LocalIdentity == bootstrap.Result.LocalIdentity);
    }

    [Fact]
    public async Task LocalChannelRequiresExplicitOsDelegationAndHonorsRevocation()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        string endpoint = LocalEndpoint();
        await using TestServerBuilder fixture = await CreateAsync(key, identity, endpoint);
        using JsonDocument denied = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, """{"method":"getTeam"}""", TestContext.Current.CancellationToken));
        Assert.False(denied.RootElement.GetProperty("succeeded").GetBoolean());
        LabelServiceResult<LabelAdministrationReceipt> bootstrap = await fixture.Services.BootstrapLocalAdministratorAsync(
            s_actor, "bootstrap", TestContext.Current.CancellationToken);
        Assert.True(bootstrap.Succeeded, bootstrap.Error?.Message);
        string osIdentity = bootstrap.Result!.LocalIdentity!;
        Assert.StartsWith(OperatingSystem.IsWindows() ? "sid:" : "uid:", osIdentity, StringComparison.Ordinal);
        using JsonDocument allowed = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, """{"method":"getTeam"}""", TestContext.Current.CancellationToken));
        Assert.True(allowed.RootElement.GetProperty("succeeded").GetBoolean());
        if (OperatingSystem.IsWindows())
        {
            using NamedPipeClientStream pipe = new(
                serverName: ".", pipeName: endpoint, direction: PipeDirection.InOut,
                options: PipeOptions.Asynchronous, impersonationLevel: TokenImpersonationLevel.Identification);
            await pipe.ConnectAsync(TestContext.Current.CancellationToken);
            PipeSecurity security = pipe.GetAccessControl();
            Assert.True(security.AreAccessRulesProtected);
            using WindowsIdentity current = WindowsIdentity.GetCurrent();
            Assert.Equal(current.User, security.GetOwner(typeof(SecurityIdentifier)));
            PipeAccessRule[] rules = [.. security.GetAccessRules(
                includeExplicit: true, includeInherited: true, targetType: typeof(SecurityIdentifier)).Cast<PipeAccessRule>()];
            Assert.Contains(rules, rule => OperatingSystem.IsWindows() && rule.AccessControlType == AccessControlType.Deny &&
                rule.IdentityReference.Equals(new SecurityIdentifier(WellKnownSidType.NetworkSid, null)));
            Assert.Single(rules, rule => OperatingSystem.IsWindows() && rule.AccessControlType == AccessControlType.Allow && rule.IdentityReference.Equals(current.User));
        }

        ILabelAdministrationStore store = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller caller = (await store.AuthenticateLocalAsync(osIdentity, TestContext.Current.CancellationToken)).Result!;
        IReadOnlyList<LabelAdministrationReceipt> audit = (await store.GetAdministrationAuditAsync(
            caller, cancellationToken: TestContext.Current.CancellationToken)).Result!;
        Assert.Contains(audit, receipt => !receipt.Succeeded && receipt.Actor is null && receipt.LocalIdentity == osIdentity);
        Assert.True((await store.ChangeTeamAsync(caller, new(
            operationId: "revoke-local", action: LabelTeamAction.RevokeLocal, target: s_actor,
            reason: "Remove OS delegation.", credential: osIdentity), TestContext.Current.CancellationToken)).Succeeded);
        using JsonDocument revoked = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, """{"method":"getTeam"}""", TestContext.Current.CancellationToken));
        Assert.False(revoked.RootElement.GetProperty("succeeded").GetBoolean());
        if (OperatingSystem.IsLinux())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(endpoint));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
                File.GetUnixFileMode(Path.GetDirectoryName(endpoint)!));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RejectedLocalPeerConsumesFrameBeforeReplyingWithoutParsingIt(bool revoked)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        ILabelAdministrationStore store = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await store.BootstrapAsync(s_actor, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        LabelAdministrationCaller administrator = (await store.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result!;
        if (revoked)
        {
            foreach (LabelTeamAction action in new[] { LabelTeamAction.BindLocal, LabelTeamAction.RevokeLocal })
            {
                Assert.True((await store.ChangeTeamAsync(
                    caller: administrator,
                    change: new(
                        operationId: action.ToString(), action: action, target: s_actor,
                        reason: "Configure revoked peer.", credential: "uid:42"),
                    cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
            }
        }

        using MemoryStream frame = new();
        await LabelerLocalAdministration.WriteFrameAsync(frame, "{"u8.ToArray(), TestContext.Current.CancellationToken);
        await using ReadBeforeReplyStream stream = new(frame.ToArray());
        using LocalAdministrationHost host = new(
            endpoint: "unused",
            dispatcher: fixture.Services.GetRequiredService<AdministrationDispatcher>(),
            store: store,
            logger: NullLogger<LocalAdministrationHost>.Instance);
        await host.ProcessAsync(stream, "uid:42", TestContext.Current.CancellationToken);
        Assert.Equal(stream.Length, stream.Position);
        stream.Response.Position = 0;
        byte[] response = await LabelerLocalAdministration.ReadFrameAsync(
            stream.Response, AdministrationWire.MaximumResponseBytes, TestContext.Current.CancellationToken);
        using JsonDocument denied = JsonDocument.Parse(response);
        Assert.Equal("Unauthorized", denied.RootElement.GetProperty("error").GetString());
        IReadOnlyList<LabelAdministrationReceipt> audit = (await store.GetAdministrationAuditAsync(
            administrator, cancellationToken: TestContext.Current.CancellationToken)).Result!;
        Assert.Contains(audit, receipt => !receipt.Succeeded && receipt.LocalIdentity == "uid:42");
        Assert.DoesNotContain(audit, receipt => receipt.Reason == "Malformed local administrative invocation.");
    }

    [Fact]
    public async Task AuditReportsLabelTargetsAndWhetherIssuanceCreatedALabel()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        string endpoint = LocalEndpoint();
        await using TestServerBuilder fixture = await CreateAsync(key, identity, endpoint);
        Assert.True((await fixture.Services.BootstrapLocalAdministratorAsync(s_actor, "bootstrap", token)).Succeeded);
        long? created = null;
        foreach (string operation in new[] { "created", "matched" })
        {
            using JsonDocument issued = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
                endpoint, $$"""{"method":"issueLabel","operationId":"{{operation}}","target":"did:plc:subject","value":"spam","reason":"Audit target."}""",
                token));
            Assert.True(issued.RootElement.GetProperty("succeeded").GetBoolean());
            created ??= issued.RootElement.GetProperty("sequence").GetInt64();
        }

        Dictionary<string, JsonElement> decisions = [];
        long after = 0;
        while (true)
        {
            using JsonDocument page = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
                endpoint, $$"""{"method":"getAudit","afterSequence":{{after}},"limit":16}""", token));
            JsonElement entries = page.RootElement.GetProperty("audit");
            if (entries.GetArrayLength() == 0)
            {
                break;
            }

            foreach (JsonElement entry in entries.EnumerateArray())
            {
                if (entry.GetProperty("action").GetString() == "Issue")
                {
                    decisions[entry.GetProperty("operationId").GetString()!] = entry.Clone();
                }

                after = entry.GetProperty("sequence").GetInt64();
            }
        }

        JsonElement first = decisions["created"];
        JsonElement second = decisions["matched"];
        Assert.Equal(("did:plc:subject", "spam", true, created), (
            first.GetProperty("target").GetString(),
            first.GetProperty("labelValue").GetString(),
            first.GetProperty("changed").GetBoolean(),
            (long?)first.GetProperty("labelSequence").GetInt64()));
        Assert.Equal((false, created), (second.GetProperty("changed").GetBoolean(), (long?)second.GetProperty("labelSequence").GetInt64()));
        Assert.False(second.TryGetProperty("targetCid", out _));
        Assert.False(second.TryGetProperty("targetRequested", out _));
        Assert.False(second.TryGetProperty("targetCount", out _));

        long matchedSequence = second.GetProperty("sequence").GetInt64();
        using JsonDocument targets = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, $$"""{"method":"getAuditTargets","auditSequence":{{matchedSequence}}}""", token));
        Assert.True(targets.RootElement.GetProperty("succeeded").GetBoolean());
        JsonElement target = Assert.Single(targets.RootElement.GetProperty("auditTargets").EnumerateArray());
        Assert.Equal((1, "did:plc:subject", "did:plc:subject", "spam", created, false, false), (
            target.GetProperty("ordinal").GetInt32(),
            target.GetProperty("target").GetString(),
            target.GetProperty("repository").GetString(),
            target.GetProperty("value").GetString(),
            (long?)target.GetProperty("labelSequence").GetInt64(),
            target.GetProperty("changed").GetBoolean(),
            target.GetProperty("requested").GetBoolean()));

        foreach ((string command, string error) in new[]
        {
            ("""{"method":"getAuditTargets"}""", "InvalidRequest"),
            ($$"""{"method":"getAuditTargets","auditSequence":{{matchedSequence}},"limit":251}""", "InvalidRequest"),
            ($$"""{"method":"getAuditTargets","auditSequence":{{matchedSequence}},"afterOrdinal":-1}""", "InvalidRequest"),
            ("""{"method":"getAuditTargets","auditSequence":999999}""", "OperationNotFound")
        })
        {
            using JsonDocument rejected = JsonDocument.Parse(await LabelerLocalAdministration.SendLocalCommandAsync(endpoint, command, token));
            Assert.Equal(error, rejected.RootElement.GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task AuditPageWithMaximumEscapedReasonsFitsLocalFrameLimit()
    {
        const int maximumAuditPageSize = 16;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        string endpoint = LocalEndpoint();
        await using TestServerBuilder fixture = await CreateAsync(key, identity, endpoint);
        LabelServiceResult<LabelAdministrationReceipt> bootstrap = await fixture.Services.BootstrapLocalAdministratorAsync(
            s_actor, "bootstrap", TestContext.Current.CancellationToken);
        Assert.True(bootstrap.Succeeded, bootstrap.Error?.Message);

        ILabelAdministrationStore store = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        string reason = new('\u0001', 4096);
        for (int index = 0; index < maximumAuditPageSize; index++)
        {
            Assert.True((await store.RecordAdministrationDenialAsync(
                reason, cancellationToken: TestContext.Current.CancellationToken)).Succeeded);
        }

        string command = $$"""{"method":"getAudit","afterSequence":{{bootstrap.Result!.Sequence}},"limit":16}""";
        string wireResponse = await LabelerLocalAdministration.SendLocalCommandAsync(
            endpoint, command, TestContext.Current.CancellationToken);
        Assert.True(Encoding.UTF8.GetByteCount(wireResponse) < 1024 * 1024);
        using JsonDocument response = JsonDocument.Parse(wireResponse);
        JsonElement audit = response.RootElement.GetProperty("audit");
        Assert.Equal(maximumAuditPageSize, audit.GetArrayLength());
        Assert.All(audit.EnumerateArray(), entry =>
            Assert.Equal(4096, entry.GetProperty("reason").GetString()!.Length));
    }

    [Theory]
    [InlineData("/run/labeler/../admin.sock")]
    [InlineData("/run/labeler/./admin.sock")]
    [InlineData("/run//labeler/admin.sock")]
    [InlineData("//run/labeler/admin.sock")]
    [InlineData("/run/labeler/admin.sock/")]
    [InlineData("admin.sock")]
    public void LinuxSocketEndpointsRejectNoncanonicalPaths(string endpoint)
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        ArgumentException error = Assert.Throws<ArgumentException>(() => LabelerLocalAdministration.ValidateEndpoint(endpoint));
        Assert.Equal(nameof(endpoint), error.ParamName);
    }

    [Fact]
    public void LinuxSocketDirectoriesRejectSymlinksPermissiveModesAndReplaceableAncestors()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        string parent = Path.Combine(Path.GetTempPath(), "labeler-permissions-" + Guid.NewGuid().ToString("N"));
        string directory = Path.Combine(parent, "private");
        string link = Path.Combine(parent, "link");
        UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        Directory.CreateDirectory(directory, privateMode);
        File.SetUnixFileMode(parent, privateMode);
        try
        {
            LocalPeer.VerifyDirectory(directory);
            File.SetUnixFileMode(directory, privateMode | UnixFileMode.OtherRead);
            Assert.Throws<UnauthorizedAccessException>(() => LocalPeer.VerifyDirectory(directory));
            File.SetUnixFileMode(directory, privateMode);
            Directory.CreateSymbolicLink(link, parent);
            Assert.Throws<UnauthorizedAccessException>(() => LocalPeer.VerifyDirectory(link));
            string socket = Path.Combine(directory, "admin.sock");
            LabelerLocalAdministration.ValidateEndpoint(socket);
            string ambiguousSocket = Path.Combine(link, "..", "admin.sock");
            Assert.Equal(Path.Combine(parent, "admin.sock"), Path.GetFullPath(ambiguousSocket));
            LocalPeer.VerifyDirectory(Path.GetDirectoryName(Path.GetFullPath(ambiguousSocket))!);
            Assert.Throws<ArgumentException>(() => LabelerLocalAdministration.ValidateEndpoint(ambiguousSocket));
            ServiceCollection services = new();
            Assert.Throws<ArgumentException>(() => services.AddLabelerLocalAdministration(ambiguousSocket));
            Assert.Empty(services);
            File.SetUnixFileMode(parent, privateMode | UnixFileMode.GroupWrite);
            Assert.Throws<UnauthorizedAccessException>(() => LocalPeer.VerifyDirectory(directory));
        }
        finally
        {
            File.SetUnixFileMode(parent, privateMode);
            File.Delete(link);
            Directory.Delete(directory);
            Directory.Delete(parent);
        }
    }

    [Fact]
    public void LinuxLocalAdministrationRemovesOnlyAStaleOwnedSocket()
    {
        if (!OperatingSystem.IsLinux())
        {
            return;
        }

        UnixFileMode privateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
        string directory = Path.Combine(Path.GetTempPath(), "labeler-stale-socket-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory, privateMode);
        File.SetUnixFileMode(directory, privateMode);
        string endpoint = Path.Combine(directory, "admin.sock");
        try
        {
            using (Socket staleListener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified))
            {
                string boundEndpoint = Path.Combine(directory, "bound.sock");
                staleListener.Bind(new UnixDomainSocketEndPoint(boundEndpoint));
                // Disposal unlinks the bound path; moving it preserves a disconnected socket inode.
                File.Move(boundEndpoint, endpoint);
                File.SetUnixFileMode(endpoint, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            Assert.True(Path.Exists(endpoint));

            LocalPeer.VerifyDirectory(directory);
            LocalPeer.RemoveStaleSocket(endpoint);
            Assert.False(Path.Exists(endpoint));

            using Socket activeListener = new(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            activeListener.Bind(new UnixDomainSocketEndPoint(endpoint));
            File.SetUnixFileMode(endpoint, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            activeListener.Listen(1);

            Assert.Throws<IOException>(() => LocalPeer.RemoveStaleSocket(endpoint));
            Assert.True(Path.Exists(endpoint));
        }
        finally
        {
            if (Path.Exists(endpoint))
            {
                File.Delete(endpoint);
            }
            Directory.Delete(directory);
        }
    }

    /// <summary>Creates an opt-in administrative host without changing public-distribution defaults.</summary>
    private static async Task<TestServerBuilder> CreateAsync(
        LabelSigningKey key,
        HttpClient identity,
        string? endpoint = null,
        TimeSpan? maximumServiceTokenLifetime = null,
        bool remoteAdministrationEnabled = true,
        Uri? publicEndpoint = null,
        bool controlDatabaseTime = false,
        IReadOnlyCollection<Nsid>? allowedRecordCollections = null)
    {
        TestServerBuilder fixture = await TestServerBuilder.CreateAsync(
            options: publicEndpoint is null ? null : new() { PublicEndpoint = publicEndpoint },
            configureAdministration: services =>
            {
                services.AddSingleton<ILabelIssuancePolicyProvider>(new Policy(allowedRecordCollections));
                services.AddLabelerAdministration(s_audience, key, identity, maximumServiceTokenLifetime);
                if (endpoint is not null)
                {
                    services.AddLabelerLocalAdministration(endpoint);
                }
            },
            remoteAdministrationEnabled: remoteAdministrationEnabled,
            controlDatabaseTime: controlDatabaseTime);
        fixture.OwnedSocketDirectory = endpoint is not null && OperatingSystem.IsLinux() ? Path.GetDirectoryName(endpoint) : null;
        return fixture;
    }

    /// <summary>Uses the database's own clock to control persisted service-token deadlines.</summary>
    private static async Task<DateTimeOffset> DatabaseNowAsync(TestServerBuilder fixture)
    {
        using SqliteConnection connection = new($"Data Source={fixture.DatabasePath};Pooling=False");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT CAST((julianday('now') - 2440587.5)*86400000 AS INTEGER)";
        return DateTimeOffset.FromUnixTimeMilliseconds((long)(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken))!);
    }

    /// <summary>Returns a task-owned OS endpoint, with Linux directory cleanup after host disposal.</summary>
    private static string LocalEndpoint() => OperatingSystem.IsWindows()
        ? "labeler-admin-" + Guid.NewGuid().ToString("N")
        : Path.Combine(Path.GetTempPath(), "labeler-admin-" + Guid.NewGuid().ToString("N"), "admin.sock");

    /// <summary>Sends a method-bound service JWT to the HTTPS adapter.</summary>
    private static async Task<HttpResponseMessage> GetTeamAsync(TestServerBuilder fixture, string token)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "http://localhost/xrpc/dev.idunno.labeler.admin.getTeam");
        AddTrustedProxyHeaders(request);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    /// <summary>Marks a test request as arriving through the fixture's configured trusted proxy.</summary>
    internal static void AddTrustedProxyHeaders(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("X-Test-Remote-IP", "192.0.2.1");
        request.Headers.TryAddWithoutValidation("X-Forwarded-For", "198.51.100.10");
        request.Headers.TryAddWithoutValidation("X-Forwarded-Proto", "https");
    }

    /// <summary>Signs short-lived account service assertions using the test account's repository key.</summary>
    internal static string Token(
        LabelSigningKey key,
        DateTimeOffset now,
        string? audience = null,
        string method = "dev.idunno.labeler.admin.getTeam",
        string? actor = null,
        TimeSpan? lifetime = null,
        DateTimeOffset? notBefore = null)
    {
        string algorithm = key.Curve == LabelSigningCurve.P256 ? "ES256" : "ES256K";
        string header = Base64Url(Encoding.UTF8.GetBytes($$"""{"typ":"JWT","alg":"{{algorithm}}"}"""));
        string payload = $$"""
            {"iss":"{{actor ?? s_actor.Value}}","aud":"{{audience ?? s_audience.ToString()}}",
             "lxm":"{{method}}","iat":{{now.ToUnixTimeSeconds()}},"exp":{{(now + (lifetime ?? TimeSpan.FromSeconds(60))).ToUnixTimeSeconds()}},
             "jti":"{{Guid.NewGuid():N}}"}
            """;
        if (notBefore is { } earliest)
        {
            payload = payload.TrimEnd().TrimEnd('}') + ",\"nbf\":"
                + earliest.ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
        }

        string signingInput = header + "." + Base64Url(Encoding.UTF8.GetBytes(payload));
        using ECDsa signer = ECDsa.Create();
        signer.ImportPkcs8PrivateKey(key.ExportPkcs8PrivateKey(), out _);
        return signingInput + "." + Base64Url(signer.SignData(Encoding.ASCII.GetBytes(signingInput), HashAlgorithmName.SHA256));
    }

    /// <summary>Encodes JWT segments without padding.</summary>
    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>Changes the ECDSA S value to its equivalent curve-order complement.</summary>
    private static string MalleateSignature(string token)
    {
        string[] parts = token.Split('.');
        byte[] signature = Convert.FromBase64String(parts[2].Replace('-', '+').Replace('_', '/').PadRight((parts[2].Length + 3) / 4 * 4, '='));
        byte[] order = Convert.FromHexString("FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551");
        byte[] s = signature.AsSpan(32, 32).ToArray();
        byte[] malleatedS = new byte[s.Length];
        int borrow = 0;
        for (int index = s.Length - 1; index >= 0; index--)
        {
            int digit = order[index] - s[index] - borrow;
            borrow = digit < 0 ? 1 : 0;
            malleatedS[index] = (byte)(digit < 0 ? digit + 256 : digit);
        }

        if (borrow != 0)
        {
            throw new InvalidOperationException("The test signature is outside the P-256 curve order.");
        }

        byte[] malleated = [.. signature.AsSpan(0, 32), .. malleatedS];
        return string.Join('.', parts[0], parts[1], Base64Url(malleated));
    }

    /// <summary>Serves matching account DID documents without external identity services.</summary>
    private sealed class IdentityHandler(string multikey, bool labelPublication = false) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string actor = request.RequestUri!.AbsolutePath.Trim('/');
            string document = $$"""
                {"id":"{{actor}}","verificationMethod":[{"id":"{{actor}}#atproto","type":"Multikey",
                "controller":"{{actor}}","publicKeyMultibase":"{{multikey}}"}]}
                """;
            if (labelPublication)
            {
                document = $$"""
                    {"id":"{{actor}}","verificationMethod":[
                    {"id":"{{actor}}#atproto","type":"Multikey","controller":"{{actor}}","publicKeyMultibase":"{{multikey}}"},
                    {"id":"{{actor}}#atproto_label","type":"Multikey","controller":"{{actor}}","publicKeyMultibase":"{{multikey}}"}],
                    "service":[{"id":"{{actor}}#atproto_labeler","type":"AtprotoLabeler","serviceEndpoint":"https://labeler.example"}]}
                    """;
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(document, Encoding.UTF8, "application/json")
            });
        }
    }

    /// <summary>Rejects responses written before the entire client frame has been consumed, without scheduling races.</summary>
    private sealed class ReadBeforeReplyStream(byte[] frame) : MemoryStream(frame, writable: false)
    {
        internal MemoryStream Response { get; } = new();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Assert.Equal(Length, Position);
            return Response.WriteAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Response.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    /// <summary>Provides the deliberately small policy used by adapter boundary tests.</summary>
    private sealed class Policy(IReadOnlyCollection<Nsid>? allowedRecordCollections = null) : ILabelIssuancePolicyProvider
    {
        public Task<LabelServiceResult<LabelIssuancePolicy>> GetPolicyAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult(LabelServiceResult<LabelIssuancePolicy>.Success(
                new("policy", ["spam"], true, true, allowedRecordCollections)));
    }
}
