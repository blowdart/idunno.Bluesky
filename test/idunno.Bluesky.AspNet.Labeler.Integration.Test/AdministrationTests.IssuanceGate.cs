// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

using idunno.AtProto;
using idunno.AtProto.Labels;
using idunno.Bluesky.Labeler;
using idunno.Bluesky.Labeler.Administration;
using idunno.Bluesky.Labeler.Issuance;
using idunno.Bluesky.Labeler.Signing;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace idunno.Bluesky.AspNet.Labeler.Integration.Test;

public partial class AdministrationTests
{
    private const string IssuanceStatusMethod = "dev.idunno.labeler.issuance.getIssuanceStatus";

    [Fact]
    public async Task StreamStartRequiresTheRepeatedNumberAndReportsTheNewBoundaries()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateAsync(key, identity);
        ILabelAdministrationStore team = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await team.BootstrapAsync(s_actor, "uid:0", "bootstrap", token)).Succeeded);
        LabelAdministrationCaller caller = (await team.AuthenticateLocalAsync("uid:0", token)).Result!;
        AdministrationDispatcher dispatcher = fixture.Services.GetRequiredService<AdministrationDispatcher>();
        AdministrationCommand command = new(
            Method: "setStreamStart",
            OperationId: "replace-lost-database",
            Reason: "The previous database published through 900.",
            FirstSequence: 1000);

        AdministrationResponse unconfirmed = await dispatcher.DispatchAsync(caller, command, token);
        Assert.Equal("InvalidRequest", unconfirmed.Error);
        AdministrationResponse mismatched = await dispatcher.DispatchAsync(caller, command with { Confirmation = "100" }, token);
        Assert.Equal("InvalidRequest", mismatched.Error);
        Assert.Equal(0, (await fixture.Store.GetStateAsync(token)).IssuedThrough);

        AdministrationResponse started = await dispatcher.DispatchAsync(caller, command with { Confirmation = "1000" }, token);
        Assert.True(started.Succeeded, started.Message);
        Assert.Equal((999, 999, 999), (started.State!.IssuedThrough, started.State.PublishedThrough, started.State.ReplayFloor));

        AdministrationResponse issued = await dispatcher.DispatchAsync(
            caller: caller,
            command: new(Method: "issueLabel", OperationId: "first-label", Target: s_actor.Value, Value: "spam", Reason: "First label after the move."),
            token: token);
        Assert.True(issued.Succeeded, issued.Message);
        Assert.Equal(1000, issued.Sequence);

        AdministrationResponse late = await dispatcher.DispatchAsync(
            caller,
            command with { OperationId = "too-late", FirstSequence = 5000, Confirmation = "5000" },
            token);
        Assert.Equal(nameof(LabelServiceErrorCode.InvalidStreamStart), late.Error);
        Assert.Equal((int)HttpStatusCode.BadRequest, LabelerAdministrationExtensions.ResponseStatus(late));
    }

    [Theory]
    [InlineData(RemoteAdministrationMode.Disabled, RemoteAdministrationMode.Enabled, false, true)]
    [InlineData(RemoteAdministrationMode.Enabled, RemoteAdministrationMode.Disabled, true, false)]
    [InlineData(RemoteAdministrationMode.Enabled, null, true, true)]
    [InlineData(RemoteAdministrationMode.Disabled, null, false, false)]
    public async Task IssuanceModeGatesOnlyIssuanceAndOtherwiseFollowsRemoteMode(
        RemoteAdministrationMode remoteMode,
        RemoteAdministrationMode? issuanceMode,
        bool administrationAvailable,
        bool issuanceAvailable)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateGateFixtureAsync(key, identity, options =>
        {
            options.RemoteMode = remoteMode;
            options.IssuanceMode = issuanceMode;
        });
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);

        using HttpResponseMessage administration = await GetTeamAsync(fixture, Token(key, now));
        Assert.Equal(administrationAvailable ? HttpStatusCode.OK : HttpStatusCode.NotFound, administration.StatusCode);

        using HttpRequestMessage issuanceRequest = IssuanceStatusRequest(key, now);
        AddTrustedProxyHeaders(issuanceRequest);
        using HttpResponseMessage issuance = await fixture.Client.SendAsync(issuanceRequest, TestContext.Current.CancellationToken);
        Assert.Equal(issuanceAvailable ? HttpStatusCode.OK : HttpStatusCode.NotFound, issuance.StatusCode);
        if (!issuanceAvailable)
        {
            Assert.Empty(await issuance.Content.ReadAsByteArrayAsync(TestContext.Current.CancellationToken));
        }
    }

    [Fact]
    public async Task WebUiControlledIssuanceFollowsTheOwnerSwitchWhileAdministrationStaysDisabled()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateGateFixtureAsync(key, identity, options =>
        {
            options.RemoteMode = RemoteAdministrationMode.Disabled;
            options.IssuanceMode = RemoteAdministrationMode.WebUiControlled;
        });
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);
        ILabelAdministrationStore store = fixture.Services.GetRequiredService<ILabelAdministrationStore>();

        using HttpRequestMessage initialRequest = IssuanceStatusRequest(key, now);
        AddTrustedProxyHeaders(initialRequest);
        using HttpResponseMessage initiallyDisabled = await fixture.Client.SendAsync(initialRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, initiallyDisabled.StatusCode);

        LabelAdministrationCaller owner = (await store.AuthenticateLocalAsync("uid:0", TestContext.Current.CancellationToken)).Result!;
        LabelServiceResult<LabelAdministrationReceipt> enable = await store.SetRemoteAdministrationEnabledAsync(
            caller: owner,
            operationId: "owner-enable",
            enabled: true,
            reason: "Enable bot issuance for integration testing.",
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(enable.Succeeded, enable.Error?.Message);

        using HttpRequestMessage enabledRequest = IssuanceStatusRequest(key, now.AddSeconds(1));
        AddTrustedProxyHeaders(enabledRequest);
        using HttpResponseMessage enabled = await fixture.Client.SendAsync(enabledRequest, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);

        using HttpResponseMessage administration = await GetTeamAsync(fixture, Token(key, now.AddSeconds(2)));
        Assert.Equal(HttpStatusCode.NotFound, administration.StatusCode);
    }

    [Fact]
    public async Task WebUiControlledIssuanceAdmitsIssuersOnceTheOwnerSwitchIsOn()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateGateFixtureAsync(key, identity, options =>
        {
            options.RemoteMode = RemoteAdministrationMode.Disabled;
            options.IssuanceMode = RemoteAdministrationMode.WebUiControlled;
        });
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);
        ILabelAdministrationStore store = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        LabelAdministrationCaller owner = (await store.AuthenticateLocalAsync("uid:0", token)).Result!;
        Did bot = new("did:plc:issuer-bot");
        Assert.True((await new LabelTeamService(store, identity).EnrollAsync(
            caller: owner,
            member: bot,
            role: LabelTeamRole.Issuer,
            operationId: "issuer-enrollment",
            reason: "Enroll a label bot.",
            cancellationToken: token)).Succeeded);
        Assert.True((await store.SetRemoteAdministrationEnabledAsync(
            caller: owner,
            operationId: "owner-enable",
            enabled: true,
            reason: "Enable bot issuance.",
            cancellationToken: token)).Succeeded);

        using HttpRequestMessage request = IssuanceStatusRequest(key, now, actor: bot.Value);
        AddTrustedProxyHeaders(request);
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, token);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(token));
        Assert.Equal("issuer", body.RootElement.GetProperty("role").GetString());
    }

    [Theory]
    [InlineData("10.110.0.7", false, true)]
    [InlineData("::ffff:10.110.0.7", false, true)]
    [InlineData("10.120.0.7", false, false)]
    [InlineData("10.110.0.7", true, false)]
    public async Task PlainHttpIssuanceRequiresADirectRequestFromAConfiguredNetwork(
        string peer,
        bool forwarded,
        bool accepted)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateGateFixtureAsync(key, identity, options =>
        {
            options.RemoteMode = RemoteAdministrationMode.Enabled;
            options.PlainHttpIssuanceNetworks.Add("10.110.0.0/20");
        });
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);

        using HttpRequestMessage request = IssuanceStatusRequest(key, now);
        request.Headers.TryAddWithoutValidation("X-Test-Remote-IP", peer);
        if (forwarded)
        {
            request.Headers.TryAddWithoutValidation("X-Forwarded-For", "10.110.0.8");
        }

        using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
        if (accepted)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }
        else
        {
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            Assert.Equal("Forbidden", body.RootElement.GetProperty("error").GetString());
            Assert.Equal("HTTPS is required.", body.RootElement.GetProperty("message").GetString());
        }
    }

    [Fact]
    public async Task PlainHttpIssuanceNetworksNeverExemptAdministration()
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        await using TestServerBuilder fixture = await CreateGateFixtureAsync(key, identity, options =>
        {
            options.RemoteMode = RemoteAdministrationMode.Enabled;
            options.PlainHttpIssuanceNetworks.Add("10.110.0.0/20");
        });
        DateTimeOffset now = await DatabaseNowAsync(fixture);
        fixture.Clock.SetUtcNow(now);

        using HttpRequestMessage request = new(HttpMethod.Get, "http://localhost/xrpc/dev.idunno.labeler.admin.getTeam");
        request.Headers.TryAddWithoutValidation("X-Test-Remote-IP", "10.110.0.7");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", Token(key, now));
        using HttpResponseMessage response = await fixture.Client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal("HttpsRequired", body.RootElement.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("10.110.0.7")]
    [InlineData("private-network")]
    public async Task PlainHttpIssuanceNetworksMustUseCidrNotation(string network)
    {
        using LabelSigningKey key = LabelSigningKey.Generate(LabelSigningCurve.P256);
        using HttpClient identity = new(new IdentityHandler(key.ExportPublicKeyMultibase()));
        OptionsValidationException exception = await Assert.ThrowsAsync<OptionsValidationException>(async () =>
        {
            await using TestServerBuilder fixture = await CreateGateFixtureAsync(key, identity, options =>
            {
                options.RemoteMode = RemoteAdministrationMode.Enabled;
                options.PlainHttpIssuanceNetworks.Add(network);
            });
        });
        Assert.Contains("PlainHttpIssuanceNetworks", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>Creates a fixture with a bootstrapped administrator whose remote gates are set only by the supplied options.</summary>
    private static async Task<TestServerBuilder> CreateGateFixtureAsync(
        LabelSigningKey key,
        HttpClient identity,
        Action<LabelerAdministrationOptions> configure)
    {
        TestServerBuilder fixture = await TestServerBuilder.CreateAsync(
            configureAdministration: services =>
            {
                services.Configure(configure);
                services.AddSingleton<ILabelIssuancePolicyProvider, Policy>();
                services.AddLabelerAdministration(s_audience, key, identity);
            },
            remoteAdministrationEnabled: null);
        ILabelAdministrationStore store = fixture.Services.GetRequiredService<ILabelAdministrationStore>();
        Assert.True((await store.BootstrapAsync(s_actor, "uid:0", "bootstrap", TestContext.Current.CancellationToken)).Succeeded);
        return fixture;
    }

    /// <summary>Creates an unencrypted issuance status request with an issuance-audience service token.</summary>
    private static HttpRequestMessage IssuanceStatusRequest(LabelSigningKey key, DateTimeOffset now, string? actor = null)
    {
        HttpRequestMessage request = new(HttpMethod.Get, "http://localhost/xrpc/" + IssuanceStatusMethod);
        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            Token(
                key,
                now,
                audience: new AtProtoServiceReference(TestServerBuilder.s_issuer, Audience.Issuance).ToString(),
                method: IssuanceStatusMethod,
                actor: actor ?? s_actor.Value));
        return request;
    }
}
