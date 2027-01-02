// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Collections.Concurrent;
using System.Collections.Specialized;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;

using idunno.AtProto.Jetstream.Spaces;
using idunno.AtProto.Space;

using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Time.Testing;

namespace idunno.AtProto.Integration.Test;

[ExcludeFromCodeCoverage]
public class JetstreamSpacesAppClientTests
{
    private const string BrokerSecret = "broker-secret-value";
    private const string SpaceA = "at:space/did:plc:aaaaaaaaaaaaaaaaaaaaaaaa/com.example.board/one";
    private const string SpaceB = "at:space/did:plc:aaaaaaaaaaaaaaaaaaaaaaaa/com.example.board/two";
    private const string SpaceC = "at:space/did:plc:bbbbbbbbbbbbbbbbbbbbbbbb/com.example.board/self";
    private const string RecordInSpace = "at:space/did:plc:aaaaaaaaaaaaaaaaaaaaaaaa/com.example.board/one/did:plc:cccccccccccccccccccccccc/com.example.post/3jzfcijpj2z2a";

    private static readonly TimeSpan s_watchdog = TimeSpan.FromSeconds(30);
    private static readonly DateTimeOffset s_start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("http://127.0.0.1:3002", "ws://127.0.0.1:3002/app")]
    [InlineData("https://sidecar.example/", "wss://sidecar.example/app")]
    [InlineData("ws://localhost:80", "ws://localhost/app")]
    [InlineData("wss://sidecar.example:8443", "wss://sidecar.example:8443/app")]
    public void TheControlEndpointIsTheAppPathOnTheServiceRoot(string service, string expected)
    {
        Assert.Equal(new Uri(expected), JetstreamSpacesAppClient.ToControlUri(new Uri(service)));
    }

    [Theory]
    [InlineData("ftp://127.0.0.1:3002")]
    [InlineData("http://user:pass@127.0.0.1:3002")]
    [InlineData("http://127.0.0.1:3002/app")]
    [InlineData("http://127.0.0.1:3002/?a=b")]
    [InlineData("http://127.0.0.1:3002/#a")]
    public void AnInvalidServiceIsRejected(string service)
    {
        Assert.Throws<ArgumentException>(() => new JetstreamSpacesAppClient(new Uri(service), BrokerSecret, new TestBackend()));
    }

    [Fact]
    public void ARelativeServiceIsRejected()
    {
        Assert.Throws<ArgumentException>(() => new JetstreamSpacesAppClient(new Uri("/app", UriKind.Relative), BrokerSecret, new TestBackend()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("has space")]
    [InlineData("caf\u00e9")]
    public void AnInvalidBrokerSecretIsRejectedWithoutBeingEchoed(string secret)
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(() => new JetstreamSpacesAppClient(new Uri("http://127.0.0.1:3002"), secret, new TestBackend()));

        Assert.Equal("brokerSecret", exception.ParamName);
        if (secret.Trim().Length > 0)
        {
            Assert.DoesNotContain(secret, exception.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ANonPositiveReconnectDelayIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new JetstreamSpacesAppClientOptions { MaximumReconnectDelay = TimeSpan.Zero });
    }

    [Fact]
    public async Task TheCatalogueIsHeldForAMinuteThenReloaded()
    {
        FakeTimeProvider time = new(s_start);
        int loads = 0;
        TestBackend backend = new() { Spaces = _ => { loads++; return [new SpaceAtUri(SpaceA)]; } };
        using JetstreamSpacesCatalogue catalogue = new(backend, time);

        _ = await catalogue.GetPageAsync(10, null, TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(59));
        _ = await catalogue.GetPageAsync(10, null, TestContext.Current.CancellationToken);
        Assert.Equal(1, loads);

        time.Advance(TimeSpan.FromSeconds(1));
        _ = await catalogue.GetPageAsync(10, null, TestContext.Current.CancellationToken);
        Assert.Equal(2, loads);
    }

    [Fact]
    public async Task AFailedLoadIsNotHeld()
    {
        FakeTimeProvider time = new(s_start);
        int loads = 0;
        TestBackend backend = new()
        {
            Spaces = _ => ++loads == 1 ? throw new InvalidOperationException("Storage is down.") : [new SpaceAtUri(SpaceA)]
        };
        using JetstreamSpacesCatalogue catalogue = new(backend, time);

        await Assert.ThrowsAsync<InvalidOperationException>(() => catalogue.GetPageAsync(10, null, TestContext.Current.CancellationToken));
        (JetstreamSpacesCatalogue.PageStatus status, JetstreamSpacesCatalogue.Page? page) =
            await catalogue.GetPageAsync(10, null, TestContext.Current.CancellationToken);

        Assert.Equal(JetstreamSpacesCatalogue.PageStatus.Ok, status);
        Assert.Equal([SpaceA], page!.Spaces);
    }

    [Fact]
    public void TheRevisionDependsOnlyOnMembership()
    {
        JetstreamSpacesCatalogue.Snapshot first = JetstreamSpacesCatalogue.CreateSnapshot([new SpaceAtUri(SpaceB), new SpaceAtUri(SpaceA)], s_start)!;
        JetstreamSpacesCatalogue.Snapshot reordered = JetstreamSpacesCatalogue.CreateSnapshot([new SpaceAtUri(SpaceA), new SpaceAtUri(SpaceB), new SpaceAtUri(SpaceA)], s_start)!;
        JetstreamSpacesCatalogue.Snapshot changed = JetstreamSpacesCatalogue.CreateSnapshot([new SpaceAtUri(SpaceA)], s_start)!;

        Assert.Equal([SpaceA, SpaceB], first.Spaces);
        Assert.Equal(first.Revision, reordered.Revision);
        Assert.NotEqual(first.Revision, changed.Revision);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("cmV2aXNpb246MA")]
    [InlineData("cmV2aXNpb246LTE")]
    [InlineData("cmV2aXNpb24")]
    public void ACursorNotMadeByTheClientIsInvalid(string cursor)
    {
        Assert.Null(JetstreamSpacesCatalogue.DecodeCursor(cursor));
    }

    [Fact]
    public void ACursorRoundTrips()
    {
        Assert.Equal(("revision", 42), JetstreamSpacesCatalogue.DecodeCursor(JetstreamSpacesCatalogue.EncodeCursor("revision", 42)));
    }

    [Fact]
    public async Task TheClientConnectsWithTheBrokerSecretAndSubprotocolAndNoOrigin()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        await using JetstreamSpacesAppClient client = new(sidecar.Root, $"  {BrokerSecret}\n", new TestBackend());
        Task run = client.RunAsync(cancellationToken);

        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);
        FakeSidecar.Upgrade upgrade = Assert.Single(sidecar.Upgrades);

        Assert.Equal("/app", upgrade.Path);
        Assert.Equal($"Bearer {BrokerSecret}", upgrade.Headers["Authorization"]);
        Assert.Equal("jetstreamspaces.app.v1", upgrade.Headers["Sec-WebSocket-Protocol"]);
        Assert.Null(upgrade.Headers["Origin"]);
        Assert.Equal("jetstreamspaces.app.v1", socket.SubProtocol);

        await WaitUntilAsync(() => client.IsConnected, cancellationToken);
    }

    [Fact]
    public async Task RunningTwiceConcurrentlyThrows()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend());
        Task run = client.RunAsync(cancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.RunAsync(cancellationToken));
    }

    [Fact]
    public async Task CancellingRunStopsTheClientAndDisconnects()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend());
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        Task run = client.RunAsync(stop.Token);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);
        await WaitUntilAsync(() => client.IsConnected, cancellationToken);

        await stop.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(s_watchdog, cancellationToken));
        Assert.False(client.IsConnected);
    }

    [Fact]
    public async Task DisposingStopsTheClientAsCancelled()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend());
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);

        await client.DisposeAsync().AsTask().WaitAsync(s_watchdog, cancellationToken);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.WaitAsync(s_watchdog, cancellationToken));
        Assert.True(run.IsCanceled);
        Assert.False(cancellationToken.IsCancellationRequested);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.RunAsync(cancellationToken));
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task ARefusedUpgradeIsCountedAndLoggedWithoutTheSecret(HttpStatusCode statusCode)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new() { RefuseWith = statusCode };
        using FakeLoggerProvider loggerProvider = new();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(loggerProvider).SetMinimumLevel(LogLevel.Trace));
        using MetricCollector<long> failures = new(null, JetstreamSpacesAppMetrics.MeterName, "idunno.atproto.jetstream.spaces.total.connections_failed");
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend(), new JetstreamSpacesAppClientOptions { LoggerFactory = loggerFactory });

        Task run = client.RunAsync(cancellationToken);
        await WaitUntilAsync(() => loggerProvider.Collector.GetSnapshot().Any(r => r.Id.Id == 3), cancellationToken);

        FakeLogRecord refused = loggerProvider.Collector.GetSnapshot().First(r => r.Id.Id == 3);
        Assert.Contains(statusCode.ToString(), refused.Message, StringComparison.Ordinal);
        Assert.False(client.IsConnected);
        Assert.NotEmpty(failures.GetMeasurementSnapshot());
        Assert.DoesNotContain(
            loggerProvider.Collector.GetSnapshot(),
            r => r.Message.Contains(BrokerSecret, StringComparison.Ordinal) || (r.Exception?.ToString().Contains(BrokerSecret, StringComparison.Ordinal) ?? false));
    }

    [Fact]
    public async Task TheClientReconnectsAfterTheConnectionIsLost()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend());
        Task run = client.RunAsync(cancellationToken);

        using (WebSocket first = await sidecar.AcceptAsync(cancellationToken))
        {
            await first.CloseAsync(WebSocketCloseStatus.NormalClosure, null, cancellationToken);
        }

        using WebSocket second = await sidecar.AcceptAsync(cancellationToken);
        Assert.Equal(2, sidecar.Upgrades.Count);
    }

    [Fact]
    public async Task TheCatalogueIsServedSortedUniqueAndPaged()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        TestBackend backend = new() { Spaces = _ => [new SpaceAtUri(SpaceC), new SpaceAtUri(SpaceA), new SpaceAtUri(SpaceB), new SpaceAtUri(SpaceA)] };
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, backend);
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);

        using JsonDocument first = await CallAsync(socket, """{"id":"1","method":"listManagedSpaces","params":{"limit":2}}""", cancellationToken);
        JsonElement firstResult = first.RootElement.GetProperty("result");
        Assert.Equal("1", first.RootElement.GetProperty("id").GetString());
        Assert.Equal([SpaceA, SpaceB], firstResult.GetProperty("spaces").EnumerateArray().Select(s => s.GetString()));
        string cursor = firstResult.GetProperty("cursor").GetString()!;

        using JsonDocument second = await CallAsync(socket, $$$"""{"id":"2","method":"listManagedSpaces","params":{"limit":2,"cursor":"{{{cursor}}}"}}""", cancellationToken);
        JsonElement secondResult = second.RootElement.GetProperty("result");
        Assert.Equal([SpaceC], secondResult.GetProperty("spaces").EnumerateArray().Select(s => s.GetString()));
        Assert.False(secondResult.TryGetProperty("cursor", out _));
        Assert.Equal(firstResult.GetProperty("revision").GetString(), secondResult.GetProperty("revision").GetString());

        using JsonDocument defaults = await CallAsync(socket, """{"id":"3","method":"listManagedSpaces","params":{}}""", cancellationToken);
        Assert.Equal(3, defaults.RootElement.GetProperty("result").GetProperty("spaces").GetArrayLength());
    }

    [Fact]
    public async Task ACursorFromAnotherRevisionIsRefused()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend { Spaces = _ => [new SpaceAtUri(SpaceA), new SpaceAtUri(SpaceB)] });
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);
        string staleCursor = JetstreamSpacesCatalogue.EncodeCursor("another-revision", 1);

        using JsonDocument response = await CallAsync(socket, $$$"""{"id":"1","method":"listManagedSpaces","params":{"cursor":"{{{staleCursor}}}"}}""", cancellationToken);

        Assert.Equal("InvalidRequest", response.RootElement.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("""{"limit":0}""")]
    [InlineData("""{"limit":1001}""")]
    [InlineData("""{"limit":1.5}""")]
    [InlineData("""{"limit":"2"}""")]
    [InlineData("""{"limit":null}""")]
    [InlineData("""{"cursor":null}""")]
    [InlineData("""{"cursor":"garbage"}""")]
    [InlineData("""{"other":1}""")]
    [InlineData("""{"limit":1,"limit":2}""")]
    public async Task InvalidCatalogueParametersAreRefused(string parameters)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend { Spaces = _ => [new SpaceAtUri(SpaceA)] });
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);

        using JsonDocument response = await CallAsync(socket, $$"""{"id":"1","method":"listManagedSpaces","params":{{parameters}}}""", cancellationToken);

        Assert.Equal("InvalidRequest", response.RootElement.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("record")]
    [InlineData("throws")]
    public async Task AnInvalidOrFailingCatalogueIsAnInternalServerError(string failure)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        using MetricCollector<long> requests = new(null, JetstreamSpacesAppMetrics.MeterName, "idunno.atproto.jetstream.spaces.total.requests");
        TestBackend backend = new()
        {
            Spaces = _ => failure == "record" ? [new SpaceAtUri(SpaceA), new SpaceAtUri(RecordInSpace)] : throw new InvalidOperationException("Storage is down.")
        };
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, backend);
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);

        using JsonDocument response = await CallAsync(socket, """{"id":"1","method":"listManagedSpaces","params":{}}""", cancellationToken);

        Assert.Equal("InternalServerError", response.RootElement.GetProperty("error").GetString());
        await WaitUntilAsync(() => requests.GetMeasurementSnapshot().Count > 0, cancellationToken);
        CollectedMeasurement<long> measurement = Assert.Single(requests.GetMeasurementSnapshot());
        Assert.Equal("listManagedSpaces", measurement.Tags["method"]);
        Assert.Equal("InternalServerError", measurement.Tags["result"]);
    }

    [Fact]
    public async Task AnUnknownMethodIsNotFound()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend());
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);

        using JsonDocument response = await CallAsync(socket, """{"id":"1","method":"somethingElse","params":{}}""", cancellationToken);

        Assert.Equal("MethodNotFound", response.RootElement.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("attestation-jwt")]
    public async Task AnAuthorizationResponseCarriesTheDelegation(string? clientAttestation)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        JetstreamSpacesAuthorizationRequest? received = null;
        TestBackend backend = new()
        {
            Authorize = async (request, _) =>
            {
                received = request;
                using SpaceDelegationToken token = CreateToken(request.Space, "delegation-jwt");
                await request.RespondAsync(token, "grant-current", clientAttestation);
                return null;
            }
        };
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, backend);
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);

        using JsonDocument response = await CallAsync(
            socket,
            $$$"""{"id":"1","method":"getAuthorization","params":{"space":"{{{SpaceC}}}","excludeGrantIds":["grant-old"]}}""",
            cancellationToken);

        JsonElement result = response.RootElement.GetProperty("result");
        Assert.Equal(SpaceC, result.GetProperty("space").GetString());
        Assert.Equal("delegation-jwt", result.GetProperty("delegationToken").GetString());
        Assert.Equal("grant-current", result.GetProperty("grantId").GetString());
        Assert.Equal(clientAttestation, result.TryGetProperty("clientAttestation", out JsonElement attestation) ? attestation.GetString() : null);
        Assert.Equal(new SpaceAtUri(SpaceC), received!.Space);
        Assert.Equal(["grant-old"], received.ExcludeGrantIds);
    }

    [Theory]
    [InlineData(JetstreamSpacesAuthorizationRefusal.SpaceNotManaged, "SpaceNotManaged")]
    [InlineData(JetstreamSpacesAuthorizationRefusal.NoEligibleGrant, "NoEligibleGrant")]
    [InlineData(JetstreamSpacesAuthorizationRefusal.InsufficientScope, "InsufficientScope")]
    [InlineData(JetstreamSpacesAuthorizationRefusal.Unavailable, "Unavailable")]
    [InlineData((JetstreamSpacesAuthorizationRefusal)99, "InternalServerError")]
    public async Task ARefusalIsSentAsItsError(JetstreamSpacesAuthorizationRefusal refusal, string expected)
    {
        using JsonDocument response = await AuthorizeAsync(new TestBackend { Authorize = (_, _) => ValueTask.FromResult<JetstreamSpacesAuthorizationRefusal?>(refusal) });

        Assert.Equal(expected, response.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task NeitherRespondingNorRefusingIsAnInternalServerError()
    {
        using JsonDocument response = await AuthorizeAsync(new TestBackend { Authorize = (_, _) => ValueTask.FromResult<JetstreamSpacesAuthorizationRefusal?>(null) });

        Assert.Equal("InternalServerError", response.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task AThrowingBackendIsAnInternalServerError()
    {
        using JsonDocument response = await AuthorizeAsync(new TestBackend { Authorize = (_, _) => throw new InvalidOperationException("OAuth is down.") });

        Assert.Equal("InternalServerError", response.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public async Task ARefusalAfterRespondingIsIgnored()
    {
        TestBackend backend = new()
        {
            Authorize = async (request, _) =>
            {
                using SpaceDelegationToken token = CreateToken(request.Space, "delegation-jwt");
                await request.RespondAsync(token, "grant-current");
                return JetstreamSpacesAuthorizationRefusal.NoEligibleGrant;
            }
        };

        using JsonDocument response = await AuthorizeAsync(backend);

        Assert.Equal("delegation-jwt", response.RootElement.GetProperty("result").GetProperty("delegationToken").GetString());
    }

    [Fact]
    public async Task RespondingTwiceThrows()
    {
        Exception? second = null;
        TestBackend backend = new()
        {
            Authorize = async (request, _) =>
            {
                using SpaceDelegationToken token = CreateToken(request.Space, "delegation-jwt");
                using SpaceDelegationToken another = CreateToken(request.Space, "another-jwt");
                await request.RespondAsync(token, "grant-current");
                second = await Record.ExceptionAsync(() => request.RespondAsync(another, "grant-current"));
                return null;
            }
        };

        using JsonDocument response = await AuthorizeAsync(backend);

        Assert.Equal("delegation-jwt", response.RootElement.GetProperty("result").GetProperty("delegationToken").GetString());
        Assert.IsType<InvalidOperationException>(second);
    }

    [Theory]
    [InlineData("space")]
    [InlineData("grant")]
    [InlineData("attestation")]
    public async Task InvalidResponseArgumentsThrowWithoutConsumingTheDelegation(string invalid)
    {
        Exception? rejected = null;
        TestBackend backend = new()
        {
            Authorize = async (request, _) =>
            {
                using SpaceDelegationToken token = CreateToken(request.Space, "delegation-jwt");
                using SpaceDelegationToken otherSpace = CreateToken(new SpaceAtUri(SpaceA), "other-jwt");
                rejected = await Record.ExceptionAsync(() => invalid switch
                {
                    "space" => request.RespondAsync(otherSpace, "grant-current"),
                    "grant" => request.RespondAsync(token, new string('g', 257)),
                    _ => request.RespondAsync(token, "grant-current", string.Empty)
                });

                await request.RespondAsync(token, "grant-current");
                return null;
            }
        };

        using JsonDocument response = await AuthorizeAsync(backend);

        Assert.IsType<ArgumentException>(rejected);
        Assert.Equal("delegation-jwt", response.RootElement.GetProperty("result").GetProperty("delegationToken").GetString());
    }

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"space":null}""")]
    [InlineData("""{"space":"at://did:plc:aaaaaaaaaaaaaaaaaaaaaaaa/com.example.post/1"}""")]
    [InlineData("""{"space":"RECORD"}""")]
    [InlineData("""{"space":"SPACE","excludeGrantIds":null}""")]
    [InlineData("""{"space":"SPACE","excludeGrantIds":[null]}""")]
    [InlineData("""{"space":"SPACE","excludeGrantIds":[1]}""")]
    [InlineData("""{"space":"SPACE","excludeGrantIds":["1","2","3","4","5","6","7","8","9"]}""")]
    [InlineData("""{"space":"SPACE","excludeGrantIds":[{"a":1,"a":2}]}""")]
    [InlineData("""{"space":"SPACE","other":1}""")]
    [InlineData("""{"space":"SPACE","space":"SPACE"}""")]
    public async Task InvalidAuthorizationParametersAreRefusedWithoutAskingTheBackend(string parameters)
    {
        bool asked = false;
        TestBackend backend = new() { Authorize = (_, _) => { asked = true; return ValueTask.FromResult<JetstreamSpacesAuthorizationRefusal?>(null); } };

        using JsonDocument response = await AuthorizeAsync(backend, parameters.Replace("RECORD", RecordInSpace, StringComparison.Ordinal).Replace("SPACE", SpaceC, StringComparison.Ordinal));

        Assert.Equal("InvalidRequest", response.RootElement.GetProperty("error").GetString());
        Assert.False(asked);
    }

    [Fact]
    public async Task OversizedAuthorizationParametersAreRefused()
    {
        string padding = new(' ', 16 * 1024);

        using JsonDocument response = await AuthorizeAsync(new TestBackend(), $$"""{"space":"{{SpaceC}}"{{padding}}}""");

        Assert.Equal("InvalidRequest", response.RootElement.GetProperty("error").GetString());
    }

    [Theory]
    [InlineData("""not json""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""[]""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":"1","method":"listManagedSpaces","params":{},"extra":1}""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":"1","id":"2","method":"listManagedSpaces","params":{}}""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":"01","method":"listManagedSpaces","params":{}}""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":1,"method":"listManagedSpaces","params":{}}""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":"1","method":"","params":{}}""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":"1","method":"listManagedSpaces"}""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":"1","method":"listManagedSpaces","params":[]}""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":"1","method":"listManagedSpaces","params":{},"result":{}}""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":"1","result":{}}""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":"1","result":[]}""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":"1","error":"NotAnError"}""", WebSocketCloseStatus.ProtocolError)]
    [InlineData("""{"id":"1","error":""}""", WebSocketCloseStatus.ProtocolError)]
    public async Task AProtocolViolationClosesTheConnection(string message, WebSocketCloseStatus expected)
    {
        Assert.Equal(expected, await SendAndReceiveCloseAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text));
    }

    [Fact]
    public async Task InvalidUtf8ClosesTheConnection()
    {
        byte[] message = [.. Encoding.UTF8.GetBytes("{\"id\":\"1\",\"method\":\"x"), 0xFF, .. Encoding.UTF8.GetBytes("\",\"params\":{}}")];

        // The protocol asks for 1002, but the runtime's WebSocket validates text frames itself and closes with 1007 first.
        Assert.Equal(WebSocketCloseStatus.InvalidPayloadData, await SendAndReceiveCloseAsync(message, WebSocketMessageType.Text));
    }

    [Fact]
    public async Task ABinaryMessageClosesTheConnection()
    {
        Assert.Equal(WebSocketCloseStatus.InvalidMessageType, await SendAndReceiveCloseAsync([1, 2, 3], WebSocketMessageType.Binary));
    }

    [Fact]
    public async Task AnOversizedMessageClosesTheConnection()
    {
        Assert.Equal(WebSocketCloseStatus.MessageTooBig, await SendAndReceiveCloseAsync(new byte[(4 * 1024 * 1024) + 1], WebSocketMessageType.Text));
    }

    [Theory]
    [InlineData("1")]
    [InlineData("2")]
    public async Task AReusedOrOutOfOrderRequestIdentifierClosesTheConnection(string secondId)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend());
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);

        using (await CallAsync(socket, """{"id":"3","method":"listManagedSpaces","params":{}}""", cancellationToken))
        {
        }

        await SendAsync(socket, $$$"""{"id":"{{{secondId}}}","method":"listManagedSpaces","params":{}}""", cancellationToken);

        Assert.Equal(WebSocketCloseStatus.ProtocolError, await ReceiveCloseAsync(socket, cancellationToken));
    }

    [Fact]
    public async Task ANotificationIsSentAndItsResultReturned()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        using MetricCollector<long> notifications = new(null, JetstreamSpacesAppMetrics.MeterName, "idunno.atproto.jetstream.spaces.total.notifications");
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend());
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);
        await WaitUntilAsync(() => client.IsConnected, cancellationToken);

        Task<JetstreamSpacesAppError?> first = client.NotifySpaceAvailable(new SpaceAtUri(SpaceC), cancellationToken);
        using (JsonDocument request = await ReceiveJsonAsync(socket, cancellationToken))
        {
            Assert.Equal("1", request.RootElement.GetProperty("id").GetString());
            Assert.Equal("notifySpaceAvailable", request.RootElement.GetProperty("method").GetString());
            Assert.Equal(SpaceC, request.RootElement.GetProperty("params").GetProperty("space").GetString());
            await SendAsync(socket, """{"id":"1","result":{}}""", cancellationToken);
        }

        Assert.Null(await first.WaitAsync(s_watchdog, cancellationToken));

        Task<JetstreamSpacesAppError?> second = client.NotifySpaceAvailable(new SpaceAtUri(SpaceC), cancellationToken);
        using (JsonDocument request = await ReceiveJsonAsync(socket, cancellationToken))
        {
            Assert.Equal("2", request.RootElement.GetProperty("id").GetString());
            await SendAsync(socket, """{"id":"2","error":"Unavailable"}""", cancellationToken);
        }

        Assert.Equal(JetstreamSpacesAppError.Unavailable, await second.WaitAsync(s_watchdog, cancellationToken));

        // A second response for a retired identifier is ignored, and the connection stays open.
        await SendAsync(socket, """{"id":"2","result":{}}""", cancellationToken);
        using JsonDocument stillOpen = await CallAsync(socket, """{"id":"1","method":"somethingElse","params":{}}""", cancellationToken);
        Assert.Equal("MethodNotFound", stillOpen.RootElement.GetProperty("error").GetString());

        Assert.Equal(["success", "Unavailable"], notifications.GetMeasurementSnapshot().Select(m => (string?)m.Tags["result"]));
    }

    [Fact]
    public async Task ANotificationFailsWhenTheConnectionCloses()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend());
        Task run = client.RunAsync(cancellationToken);
        WebSocket socket = await sidecar.AcceptAsync(cancellationToken);
        await WaitUntilAsync(() => client.IsConnected, cancellationToken);

        Task<JetstreamSpacesAppError?> notification = client.NotifySpaceAvailable(new SpaceAtUri(SpaceC), cancellationToken);
        using (JsonDocument request = await ReceiveJsonAsync(socket, cancellationToken))
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, cancellationToken);
        }

        Assert.Equal(JetstreamSpacesAppError.Unavailable, await notification.WaitAsync(s_watchdog, cancellationToken));
        socket.Dispose();
    }

    [Fact]
    public async Task ANotificationIsCancelledWhenTheClientIsDisposed()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend());
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);
        await WaitUntilAsync(() => client.IsConnected, cancellationToken);

        Task<JetstreamSpacesAppError?> notification = client.NotifySpaceAvailable(new SpaceAtUri(SpaceC), cancellationToken);
        using JsonDocument request = await ReceiveJsonAsync(socket, cancellationToken);

        await client.DisposeAsync().AsTask().WaitAsync(s_watchdog, cancellationToken);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => notification.WaitAsync(s_watchdog, cancellationToken));
        Assert.False(cancellationToken.IsCancellationRequested);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => client.NotifySpaceAvailable(new SpaceAtUri(SpaceC), cancellationToken));
    }

    [Fact]
    public async Task ANotificationIsUnavailableWhenDisconnected()
    {
        await using JetstreamSpacesAppClient client = new(new Uri("http://127.0.0.1:1"), BrokerSecret, new TestBackend());

        Assert.Equal(JetstreamSpacesAppError.Unavailable, await client.NotifySpaceAvailable(new SpaceAtUri(SpaceC), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ANotificationForARecordIsRejected()
    {
        await using JetstreamSpacesAppClient client = new(new Uri("http://127.0.0.1:1"), BrokerSecret, new TestBackend());

        await Assert.ThrowsAsync<ArgumentException>(() => client.NotifySpaceAvailable(new SpaceAtUri(RecordInSpace), TestContext.Current.CancellationToken));
    }

    private static async Task<JsonDocument> AuthorizeAsync(TestBackend backend, string? parameters = null)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, backend);
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);

        parameters ??= $$"""{"space":"{{SpaceC}}"}""";
        return await CallAsync(socket, $$"""{"id":"1","method":"getAuthorization","params":{{parameters}}}""", cancellationToken);
    }

    private static async Task<WebSocketCloseStatus?> SendAndReceiveCloseAsync(byte[] message, WebSocketMessageType messageType)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using FakeSidecar sidecar = new();
        await using JetstreamSpacesAppClient client = new(sidecar.Root, BrokerSecret, new TestBackend());
        Task run = client.RunAsync(cancellationToken);
        using WebSocket socket = await sidecar.AcceptAsync(cancellationToken);

        await socket.SendAsync(message, messageType, endOfMessage: true, cancellationToken);

        return await ReceiveCloseAsync(socket, cancellationToken);
    }

    private static SpaceDelegationToken CreateToken(SpaceAtUri space, string token) =>
        new(token, space, new Did("did:plc:aaaaaaaaaaaaaaaaaaaaaaaa"), DateTimeOffset.UtcNow.AddMinutes(5), TimeProvider.System);

    private static async Task<JsonDocument> CallAsync(WebSocket socket, string request, CancellationToken cancellationToken)
    {
        await SendAsync(socket, request, cancellationToken);
        return await ReceiveJsonAsync(socket, cancellationToken);
    }

    private static Task SendAsync(WebSocket socket, string message, CancellationToken cancellationToken) =>
        socket.SendAsync(Encoding.UTF8.GetBytes(message), WebSocketMessageType.Text, endOfMessage: true, cancellationToken);

    private static async Task<JsonDocument> ReceiveJsonAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        using CancellationTokenSource watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        watchdog.CancelAfter(s_watchdog);

        using MemoryStream message = new();
        byte[] buffer = new byte[16 * 1024];
        WebSocketReceiveResult result;
        do
        {
            result = await socket.ReceiveAsync(buffer, watchdog.Token);
            Assert.Equal(WebSocketMessageType.Text, result.MessageType);
            message.Write(buffer, 0, result.Count);
        }
        while (!result.EndOfMessage);

        return JsonDocument.Parse(message.ToArray());
    }

    private static async Task<WebSocketCloseStatus?> ReceiveCloseAsync(WebSocket socket, CancellationToken cancellationToken)
    {
        using CancellationTokenSource watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        watchdog.CancelAfter(s_watchdog);

        byte[] buffer = new byte[16 * 1024];
        while (true)
        {
            WebSocketReceiveResult result = await socket.ReceiveAsync(buffer, watchdog.Token);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                return result.CloseStatus;
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken cancellationToken)
    {
        using CancellationTokenSource watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        watchdog.CancelAfter(s_watchdog);

        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), watchdog.Token);
        }
    }

    private sealed class TestBackend : IJetstreamSpacesAppBackend
    {
        public Func<CancellationToken, IReadOnlyCollection<SpaceAtUri>> Spaces { get; init; } = _ => [];

        public Func<JetstreamSpacesAuthorizationRequest, CancellationToken, ValueTask<JetstreamSpacesAuthorizationRefusal?>> Authorize { get; init; } =
            (_, _) => ValueTask.FromResult<JetstreamSpacesAuthorizationRefusal?>(JetstreamSpacesAuthorizationRefusal.NoEligibleGrant);

        ValueTask<IReadOnlyCollection<SpaceAtUri>> IJetstreamSpacesAppBackend.ListManagedSpaces(CancellationToken cancellationToken) =>
            ValueTask.FromResult(Spaces(cancellationToken));

        ValueTask<JetstreamSpacesAuthorizationRefusal?> IJetstreamSpacesAppBackend.Authorize(JetstreamSpacesAuthorizationRequest request, CancellationToken cancellationToken) =>
            Authorize(request, cancellationToken);
    }

    /// <summary>
    /// A loopback stand-in for the sidecar's private listener, which accepts control connections on <c>/app</c>, or refuses them,
    /// and hands each accepted socket to the test.
    /// </summary>
    private sealed class FakeSidecar : IDisposable
    {
        private readonly HttpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private readonly Channel<WebSocket> _accepted = Channel.CreateUnbounded<WebSocket>();
        private readonly ConcurrentQueue<Upgrade> _upgrades = new();

        public sealed record Upgrade(string Path, NameValueCollection Headers);

        public FakeSidecar()
        {
            for (int attempt = 1; ; attempt++)
            {
                int port = FreePort();
                HttpListener listener = new();
                listener.Prefixes.Add(string.Create(CultureInfo.InvariantCulture, $"http://localhost:{port}/"));

                try
                {
                    listener.Start();
                }
                catch (HttpListenerException) when (attempt < 20)
                {
                    listener.Close();
                    continue;
                }

                _listener = listener;
                Root = new Uri(string.Create(CultureInfo.InvariantCulture, $"http://localhost:{port}"));
                break;
            }

            _ = Task.Run(AcceptLoopAsync);
        }

        public Uri Root { get; }

        public HttpStatusCode? RefuseWith { get; init; }

        public IReadOnlyCollection<Upgrade> Upgrades => [.. _upgrades];

        public async Task<WebSocket> AcceptAsync(CancellationToken cancellationToken) =>
            await _accepted.Reader.ReadAsync(cancellationToken).AsTask().WaitAsync(s_watchdog, cancellationToken);

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Abort();
            _stop.Dispose();
        }

        private async Task AcceptLoopAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                _upgrades.Enqueue(new Upgrade(context.Request.Url!.AbsolutePath, new NameValueCollection(context.Request.Headers)));

                if (RefuseWith is not null || !context.Request.IsWebSocketRequest)
                {
                    context.Response.StatusCode = (int)(RefuseWith ?? HttpStatusCode.UpgradeRequired);
                    context.Response.Close();
                    continue;
                }

                HttpListenerWebSocketContext webSocketContext = await context.AcceptWebSocketAsync("jetstreamspaces.app.v1");
                await _accepted.Writer.WriteAsync(webSocketContext.WebSocket);
            }
        }

        private static int FreePort()
        {
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                return ((IPEndPoint)listener.LocalEndpoint).Port;
            }
            finally
            {
                listener.Stop();
            }
        }
    }
}
