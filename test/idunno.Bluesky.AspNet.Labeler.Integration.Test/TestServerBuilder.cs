// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Net;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using System.Text.Encodings.Web;
using System.Threading.Channels;

using idunno.AtProto;
using idunno.AtProto.Authentication;
using idunno.Bluesky.Labeler;
using idunno.Bluesky.Labeler.Moderation;
using idunno.Bluesky.Labeler.Signing;
using idunno.Bluesky.Labeler.Storage;

using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace idunno.Bluesky.AspNet.Labeler.Integration.Test;

/// <summary>Owns one initialized SQLite file and an actual mapped host, optionally using loopback Kestrel for SDK sockets.</summary>
/// <param name="database">The existing test-owned database to reopen without taking deletion ownership, or null for a new file.</param>
internal sealed class TestServerBuilder(string? database = null) : IAsyncDisposable
{
    internal static readonly Did s_issuer = new("did:plc:label-issuer");
    private readonly bool _ownsDatabase = database is null;
    private WebApplication _app = null!;
    internal ILabelStore Store => _app.Services.GetRequiredService<ILabelStore>();
    internal IServiceProvider Services => _app.Services;
    internal string DatabasePath { get; } = database ?? Path.Combine(Path.GetTempPath(), "label_host_" + Guid.NewGuid().ToString("N") + ".db");
    internal string? OwnedSocketDirectory { get; set; }
    internal bool RemoteAdministrationEnabled { get; set; }
    internal LabelerHost Host => _app.Services.GetRequiredService<LabelerHost>();
    internal SignalClock Clock { get; } = new();
    /// <summary>Gets the separately controlled database clock for publication-budget tests.</summary>
    internal FakeTimeProvider DatabaseClock { get; } = new(new DateTimeOffset(
        year: 2026,
        month: 1,
        day: 2,
        hour: 3,
        minute: 4,
        second: 5,
        offset: TimeSpan.Zero));
    internal HttpClient Client { get; private set; } = null!;
    internal Uri Address { get; private set; } = null!;
    internal Uri SocketAddress => new UriBuilder(Address) { Scheme = "ws", Path = "/xrpc/com.atproto.label.subscribeLabels" }.Uri;

    /// <summary>Creates the application without hiding schema initialization or publication inside a request.</summary>
    internal static async Task<TestServerBuilder> CreateAsync(
        LabelerHostingOptions? options = null,
        bool network = false,
        Func<ILabelStore, Task>? initialize = null,
        string? database = null,
        bool http2 = false,
        Action<IServiceCollection>? configureAdministration = null,
        bool? remoteAdministrationEnabled = true,
        bool fallbackAuthorizationRequired = false,
        ILabelSigningKeyRing? signingKeyRing = null,
        bool moderation = false,
        bool xenonUi = false,
        bool controlDatabaseTime = false,
        bool ozoneAdministration = false,
        string[]? ozoneAllowedOrigins = null,
        bool captureForwardedHeaders = true,
        Action<IConfigurationBuilder>? configureConfiguration = null)
    {
        TestServerBuilder fixture = new(database);
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        configureConfiguration?.Invoke(builder.Configuration);
        builder.Logging.ClearProviders();
        if (network)
        {
            builder.WebHost.ConfigureKestrel(server => server.Listen(IPAddress.Loopback, 0, listen =>
                listen.Protocols = http2 ? HttpProtocols.Http2 : HttpProtocols.Http1));
        }
        else
        {
            builder.WebHost.UseTestServer();
        }

        builder.Services.AddSingleton<TimeProvider>(fixture.Clock);
        if (signingKeyRing is not null)
        {
            builder.Services.AddSingleton(signingKeyRing);
        }

        builder.Services.AddSqliteLabelStorage($"Data Source={fixture.DatabasePath}");
        builder.Services.AddBlueskyLabeler(s_issuer, options);
        if (remoteAdministrationEnabled is null)
        {
            builder.Services.Configure<LabelerAdministrationOptions>(
                settings => settings.RemoteEnabled = fixture.RemoteAdministrationEnabled);
        }

        if (fallbackAuthorizationRequired)
        {
            builder.Services.AddAuthentication("test")
                .AddScheme<AuthenticationSchemeOptions, RejectingAuthenticationHandler>("test", _ => { });
            builder.Services.AddAuthorizationBuilder()
                .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        }

        configureAdministration?.Invoke(builder.Services);
        if (xenonUi)
        {
            builder.Services.AddAuthentication(XenonTestAuthenticationHandler.SchemeName)
                .AddScheme<AuthenticationSchemeOptions, XenonTestAuthenticationHandler>(
                    XenonTestAuthenticationHandler.SchemeName,
                    _ => { });
            builder.Services.AddAuthorization();
            builder.Services.AddLabelerUI();
        }

        fixture._app = builder.Build();
        if (configureAdministration is not null)
        {
            fixture._app.Use(async (context, next) =>
            {
                if (context.Request.Headers.TryGetValue("X-Test-Remote-IP", out Microsoft.Extensions.Primitives.StringValues address))
                {
                    context.Connection.RemoteIpAddress = IPAddress.Parse(address.ToString());
                }

                await next(context);
            });
        }

        if (xenonUi && captureForwardedHeaders)
        {
            fixture._app.UseLabelerForwardedHeadersDiagnostics();
        }

        if (configureAdministration is not null)
        {
            ForwardedHeadersOptions forwardedOptions = new()
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                RequireHeaderSymmetry = true,
                ForwardLimit = 2
            };
            forwardedOptions.KnownProxies.Clear();
            forwardedOptions.KnownProxies.Add(IPAddress.Loopback);
            forwardedOptions.KnownProxies.Add(IPAddress.IPv6Loopback);
            forwardedOptions.KnownProxies.Add(IPAddress.Parse("192.0.2.1"));
            forwardedOptions.KnownProxies.Add(IPAddress.Parse("192.0.2.2"));
#if NET10_0_OR_GREATER
            forwardedOptions.KnownIPNetworks.Clear();
            forwardedOptions.KnownIPNetworks.Add(System.Net.IPNetwork.Parse("203.0.113.0/24"));
#else
            forwardedOptions.KnownNetworks.Clear();
            forwardedOptions.KnownNetworks.Add(new Microsoft.AspNetCore.HttpOverrides.IPNetwork(IPAddress.Parse("203.0.113.0"), 24));
#endif
            fixture._app.UseForwardedHeaders(forwardedOptions);
        }

        if (fallbackAuthorizationRequired)
        {
            fixture._app.UseAuthentication();
            fixture._app.UseAuthorization();
            fixture._app.MapGet("/test/fallback", () => "fallback");
        }
        else if (xenonUi)
        {
            fixture._app.UseAuthentication();
            fixture._app.UseAuthorization();
        }

        fixture._app.UseWebSockets();
        fixture._app.MapBlueskyLabeler();
        if (moderation)
        {
            fixture._app.MapLabelerModeration();
        }
        if (configureAdministration is not null)
        {
            if (remoteAdministrationEnabled.HasValue)
            {
                fixture._app.MapLabelerAdministration(remoteAdministrationEnabled.Value);
            }
            else
            {
                fixture._app.MapLabelerAdministration();
            }
        }
        if (ozoneAdministration)
        {
            if (ozoneAllowedOrigins is null)
            {
                fixture._app.MapOzoneCompatibility();
            }
            else
            {
                fixture._app.MapOzoneCompatibility(ozoneAllowedOrigins);
            }
        }
        if (xenonUi)
        {
            fixture._app.MapRazorPages();
        }

        if (controlDatabaseTime)
        {
            ((SqliteLabelStore)fixture.Store).DatabaseClock = fixture.DatabaseClock;
        }
        await fixture.Store.InitializeAsync(s_issuer);
        if (moderation)
        {
            await fixture.Services.GetRequiredService<ILabelPolicyStore>().InitializePolicyAsync(
                fixture.Services.GetRequiredService<LabelerModerationOptions>().VerificationFreshness);
        }
        if (initialize is not null)
        {
            await initialize(fixture.Store);
        }
        if (moderation)
        {
            fixture.Clock.SetUtcNow((await fixture.Services.GetRequiredService<ILabelPolicyStore>()
                .ReadPolicyStateAsync(TestContext.Current.CancellationToken))!.DatabaseTime);
        }

        await fixture._app.StartAsync();
        using CancellationTokenSource publicationWatchdog = new(TimeSpan.FromSeconds(30));
        await fixture.Host.InitialPublication.WaitAsync(publicationWatchdog.Token);
        await fixture.Clock.WaitForTimerAsync(options?.PollInterval ?? TimeSpan.FromSeconds(1));
        if (fixture._app.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<PolicyVerificationWorker>().Any())
        {
            // The worker's first pass re-verifies any already verified policy. Wait until it has parked on its interval
            // so a delayed first pass cannot change the policy revision in the middle of a test.
            await fixture.Clock.PolicyVerificationRegistrations.Reader.WaitToReadAsync(publicationWatchdog.Token);
        }

        if (network)
        {
            fixture.Address = new Uri(fixture._app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single());
            fixture.Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { BaseAddress = fixture.Address };
        }
        else
        {
            fixture.Client = fixture._app.GetTestClient();
            fixture.Address = fixture.Client.BaseAddress!;
        }

        return fixture;
    }

    /// <summary>Opens a mapped in-memory socket without a real-time scheduling assumption.</summary>
    internal Task<System.Net.WebSockets.WebSocket> ConnectAsync(string query = "") =>
        _app.GetTestServer().CreateWebSocketClient().ConnectAsync(new Uri(SocketAddress + query), TestContext.Current.CancellationToken);

    /// <summary>Stops publication and active requests without disposing metrics needed for assertions.</summary>
    internal Task StopAsync() => _app.StopAsync();

    /// <summary>Publishes queued fixture history under the production limits without real-time waits.</summary>
    internal async Task PublishAllAsync()
    {
        Assert.Same(DatabaseClock, ((SqliteLabelStore)Store).DatabaseClock);
        CancellationToken token = TestContext.Current.CancellationToken;
        LabelStoreState state = await Store.GetStateAsync(token);
        while (state.PublishedThrough < state.IssuedThrough)
        {
            DatabaseClock.Advance(TimeSpan.FromSeconds(1));
            state = await Store.PublishAsync(cancellationToken: token);
        }
    }

    /// <summary>Creates a separate provider instance sharing only the durable database with the mapped application.</summary>
    internal ServiceProvider OtherProvider()
    {
        ServiceCollection services = new();
        services.AddSqliteLabelStorage($"Data Source={DatabasePath}");
        return services.BuildServiceProvider();
    }

    /// <summary>Simulates an incompatible external schema change without exposing connection details through health output.</summary>
    internal async Task CorruptSchemaAsync()
    {
        await using SqliteConnection connection = new($"Data Source={DatabasePath};Pooling=False");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "UPDATE label_schema SET version=999";
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Moves a test database's retained boundary atomically to exercise readers racing explicit retention.</summary>
    internal async Task PruneAsync(long through)
    {
        await using SqliteConnection connection = new($"Data Source={DatabasePath};Pooling=False");
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        using SqliteTransaction transaction = connection.BeginTransaction();
        await using SqliteCommand command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM label_entries WHERE seq <= @through;
            DELETE FROM label_distribution WHERE seq <= @through;
            UPDATE label_state SET replay_floor=@through WHERE id=1;
            """;
        command.Parameters.AddWithValue("@through", through);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        await transaction.CommitAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>Stops hosted workers and deletes only this fixture's known database files.</summary>
    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        if (_ownsDatabase)
        {
            DeleteOwnedDatabase();
            if (OwnedSocketDirectory is { } directory)
            {
                Directory.Delete(directory);
            }
        }
    }

    /// <summary>Clears and deletes only this fixture's known SQLite database files.</summary>
    private void DeleteOwnedDatabase()
    {
        if (!_ownsDatabase)
        {
            return;
        }

        using SqliteConnection pooledConnection = new($"Data Source={DatabasePath}");
        SqliteConnection.ClearPool(pooledConnection);
        foreach (string suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            File.Delete(DatabasePath + suffix);
        }
    }
}

/// <summary>Rejects browser authentication so fallback-policy tests exercise self-authenticating service routes.</summary>
internal sealed class RejectingAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync() =>
        Task.FromResult(AuthenticateResult.NoResult());
}

/// <summary>Authenticates only explicitly marked test requests as a named Bluesky DID.</summary>
internal sealed class XenonTestAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    internal const string SchemeName = "xenon-test";

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue("X-Test-Did", out Microsoft.Extensions.Primitives.StringValues did))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        ClaimsPrincipal principal = new(new ClaimsIdentity(
            [new Claim(AtProtoClaims.Did, did.ToString())],
            SchemeName));
        AuthenticationTicket ticket = new(principal, SchemeName);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}

/// <summary>Uses official fake time while signaling timer registration before a test advances deadlines.</summary>
internal sealed class SignalClock : TimeProvider
{
    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(
        year: 2026,
        month: 1,
        day: 2,
        hour: 3,
        minute: 4,
        second: 5,
        offset: TimeSpan.Zero));
    internal Channel<TimeSpan> Registrations { get; } = Channel.CreateUnbounded<TimeSpan>();
    /// <summary>Keeps withdrawal phase barriers independent of the host publisher's timer-registration consumer.</summary>
    internal Channel<bool> WithdrawalRegistrations { get; } = Channel.CreateUnbounded<bool>();
    /// <summary>Signals completion of a verification iteration when its next default refresh delay is registered.</summary>
    internal Channel<bool> PolicyVerificationRegistrations { get; } = Channel.CreateUnbounded<bool>();
    /// <summary>Signals completion of a deleted-post review batch before its next delay.</summary>
    internal Channel<bool> DeletedPostReviewRegistrations { get; } = Channel.CreateUnbounded<bool>();
    public override DateTimeOffset GetUtcNow() => _clock.GetUtcNow();
    public override long GetTimestamp() => _clock.GetTimestamp();
    public override long TimestampFrequency => _clock.TimestampFrequency;

    /// <summary>Aligns service-token evaluation with the test database's authoritative expiry clock.</summary>
    internal void SetUtcNow(DateTimeOffset value) => _clock.SetUtcNow(value);

    /// <summary>Publishes a phase signal only after the underlying fake timer exists.</summary>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ITimer timer = _clock.CreateTimer(
            callback: callback,
            state: state,
            dueTime: dueTime,
            period: period);
        Registrations.Writer.TryWrite(dueTime);
        if (dueTime == TimeSpan.FromMinutes(1) && period == Timeout.InfiniteTimeSpan)
        {
            DeletedPostReviewRegistrations.Writer.TryWrite(true);
        }
        if (dueTime == TimeSpan.FromSeconds(5))
        {
            WithdrawalRegistrations.Writer.TryWrite(true);
        }
        if (dueTime == TimeSpan.FromMinutes(5) && period == Timeout.InfiniteTimeSpan)
        {
            PolicyVerificationRegistrations.Writer.TryWrite(true);
        }
        return timer;
    }

    internal void Advance(TimeSpan duration) => _clock.Advance(duration);

    /// <summary>Waits for an actual registered operation timer rather than assuming task scheduling follows fake time.</summary>
    internal async Task WaitForTimerAsync(TimeSpan duration)
    {
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        while (await Registrations.Reader.ReadAsync(watchdog.Token) != duration)
        {
        }
    }
}
