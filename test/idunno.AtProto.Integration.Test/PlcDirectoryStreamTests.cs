// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;

using idunno.AtProto.Plc;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Time.Testing;

using static idunno.AtProto.Integration.Test.AtProtoFirehoseTests;

namespace idunno.AtProto.Integration.Test;

[ExcludeFromCodeCoverage]
public class PlcDirectoryStreamTests
{
    private const string TestDid = "did:plc:s65vh7xdp6j2a57ziegg4cml";
    private const string TestCid = "bafyreievkmqtuparlg5rsmefiboovltjjwafl42vxih4ygtl3u4ozjo46u";
    private const string Operation = $$$"""{"type":"plc_tombstone","prev":"{{{TestCid}}}","sig":"signature","future":{"value":true}}""";

    [Theory]
    [InlineData(null, "")]
    [InlineData(0L, "?cursor=0")]
    [InlineData(9007199254740992L, "?cursor=9007199254740992")]
    public async Task StreamDecodesFragmentedOperationsWithAnOptionalExclusiveCursor(long? cursor, string query)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        long sequence = (cursor ?? 0L) + 1;
        using TestFirehoseServer server = new();
        server.Start(async (socket, _, token) =>
        {
            byte[] message = Message(sequence);
            await socket.SendAsync(message.AsMemory(0, 29), WebSocketMessageType.Text, false, token);
            await socket.SendAsync(message.AsMemory(29), WebSocketMessageType.Text, true, token);
            await socket.SendAsync(Message(sequence + 2).AsMemory(), WebSocketMessageType.Text, true, token);
        });

        PlcDirectoryStream stream = CreateStream(server);
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cursor,
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(timeout.Token);

        Assert.True(await reader.MoveNextAsync());
        DirectoryOperation first = reader.Current;
        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(sequence + 2, reader.Current.Sequence);
        Assert.Equal(sequence, first.Sequence);
        Assert.Equal(new Did(TestDid), first.Did);
        Assert.Equal(TestCid, first.Cid.ToString());
        Assert.Equal(new DateTimeOffset(2026, 12, 20, 21, 31, 24, TimeSpan.Zero), first.CreatedAt);
        Tombstone tombstone = Assert.IsType<Tombstone>(first.Operation);
        Assert.Equal(TestCid, tombstone.Prev.ToString());
        Assert.Equal("signature", tombstone.Signature);
        Assert.Equal(Operation, tombstone.RawJson);
        TestFirehoseServer.Connection request = Assert.Single(server.Connections);
        Assert.Equal("/export/stream", request.Path);
        Assert.Equal(query, request.Query);
    }

    [Fact]
    public async Task StreamConnectsToLocalWsEndpointThroughCallerProvidedHttpClient()
    {
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        using TestFirehoseServer server = new();
        server.Start(async (socket, _, token) =>
            await socket.SendAsync(Message(41).AsMemory(), WebSocketMessageType.Text, true, token));
        using HttpClient httpClient = new(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectCallback = ConnectToTestServerAsync
        });
        PlcDirectoryStream stream = new(
            httpClient,
            endpoint: new Uri(server.Uri, "/export/stream"));
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cursor: 40,
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(watchdog.Token);

        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(41, reader.Current.Sequence);
    }

    [Fact]
    public async Task StreamConnectsToLocalWsEndpointThroughCallerProvidedHttpClientFactory()
    {
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        using TestFirehoseServer server = new();
        server.Start(async (socket, _, token) =>
            await socket.SendAsync(Message(41).AsMemory(), WebSocketMessageType.Text, true, token));
        using ServiceProvider services = new ServiceCollection()
            .AddHttpClient(Agent.HttpClientName)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectCallback = ConnectToTestServerAsync
            })
            .Services
            .BuildServiceProvider();
        IHttpClientFactory httpClientFactory = services.GetRequiredService<IHttpClientFactory>();
        PlcDirectoryStream stream = new(
            httpClientFactory,
            endpoint: new Uri(server.Uri, "/export/stream"));
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cursor: 40,
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(watchdog.Token);

        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(41, reader.Current.Sequence);
    }

    [Fact]
    public void DefaultProtectedTransportRejectsWsEndpoint()
    {
        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => new PlcDirectoryStream(new Uri("ws://localhost/export/stream")));

        Assert.Equal("endpoint", exception.ParamName);
    }

    [Fact]
    public async Task StreamReconnectsFromLastDeliveredSequenceAndResetsAttemptLimit()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        TimeSpan delay = TimeSpan.FromSeconds(1);
        TimerTrackingTimeProvider clock = new(delay);
        using TestFirehoseServer server = new();
        server.Start(async (socket, connection, token) =>
        {
            await socket.SendAsync(Message(40 + connection).AsMemory(), WebSocketMessageType.Text, true, token);
            await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "ConsumerTooSlow", token);
        });

        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        PlcDirectoryStream stream = CreateStream(server, clock, meterFactory);
        using MetricCollector<long> reconnects = Collect<long>(meterFactory, "total.reconnects");
        using MetricCollector<double> interarrival = Collect<double>(meterFactory, "message.interarrival.duration");
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cursor: 40,
            maximumReconnectAttempts: 1,
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(timeout.Token);

        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(41, reader.Current.Sequence);
        for (long expected = 42; expected <= 43; expected++)
        {
            Task<bool> next = reader.MoveNextAsync().AsTask();
            await clock.WaitForTimerAsync(timeout.Token);
            Assert.Equal(expected - 42, reconnects.GetMeasurementSnapshot().Sum(measurement => measurement.Value));
            clock.Advance(delay);
            Assert.True(await next);
            Assert.Equal(expected, reader.Current.Sequence);
        }

        Assert.Equal(["?cursor=40", "?cursor=41", "?cursor=42"], server.Connections.Select(connection => connection.Query));
        Assert.Equal(2, reconnects.GetMeasurementSnapshot().Sum(measurement => measurement.Value));
        Assert.Empty(interarrival.GetMeasurementSnapshot());
    }

    [Fact]
    public async Task StreamStopsAfterExhaustingPositiveReconnectBudgetWithoutYieldingOperations()
    {
        TimeSpan reconnectDelay = TimeSpan.FromSeconds(1);
        TimerTrackingTimeProvider clock = new(reconnectDelay);
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        using TestFirehoseServer server = new();
        server.Start(async (socket, _, token) =>
            await socket.CloseAsync(WebSocketCloseStatus.PolicyViolation, "ConsumerTooSlow", token));

        PlcDirectoryStream stream = CreateStream(server, clock);
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cursor: 40,
            maximumReconnectAttempts: 1,
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(watchdog.Token);
        Task<bool> next = reader.MoveNextAsync().AsTask();

        await clock.WaitForTimerAsync(watchdog.Token);
        clock.Advance(reconnectDelay);

        PlcDirectoryStreamConnectionException exception = await Assert.ThrowsAsync<PlcDirectoryStreamConnectionException>(
            () => next.WaitAsync(watchdog.Token));

        Assert.Equal("ConsumerTooSlow", exception.CloseReason);
        Assert.Equal(["?cursor=40", "?cursor=40"], server.Connections.Select(connection => connection.Query));
    }

    [Fact]
    public async Task StreamReconnectsAfterReceiveTimeoutFromLastSequence()
    {
        TimeSpan receiveTimeout = TimeSpan.FromSeconds(10);
        TimeSpan reconnectDelay = TimeSpan.FromSeconds(1);
        TimerTrackingTimeProvider clock = new(receiveTimeout, reconnectDelay);
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        TaskCompletionSource firstConnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using TestFirehoseServer server = new();
        server.Start(async (socket, connection, token) =>
        {
            if (connection == 1)
            {
                firstConnected.SetResult();
                return;
            }

            await socket.SendAsync(Message(41).AsMemory(), WebSocketMessageType.Text, true, token);
        });

        PlcDirectoryStream stream = CreateStream(
            server,
            clock,
            options: new PlcDirectoryStreamOptions
            {
                ReceiveTimeout = receiveTimeout,
                TcpKeepAliveEnabled = false
            });
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cursor: 40,
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(watchdog.Token);
        Task<bool> next = reader.MoveNextAsync().AsTask();

        await firstConnected.Task.WaitAsync(watchdog.Token);
        await clock.WaitForTimerAsync(watchdog.Token);
        clock.Advance(receiveTimeout);
        await clock.WaitForTimerAsync(watchdog.Token);
        clock.Advance(reconnectDelay);

        Assert.True(await next.WaitAsync(watchdog.Token));
        Assert.Equal(41, reader.Current.Sequence);
        Assert.Equal(["?cursor=40", "?cursor=40"], server.Connections.Select(connection => connection.Query));
    }

    [Fact]
    public async Task ReceiveTimeoutWithoutCursorDoesNotReconnectAtLiveTip()
    {
        TimeSpan receiveTimeout = TimeSpan.FromSeconds(10);
        TimerTrackingTimeProvider clock = new(receiveTimeout);
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using TestFirehoseServer server = new();
        server.Start((_, _, _) =>
        {
            connected.SetResult();
            return Task.CompletedTask;
        });

        PlcDirectoryStream stream = CreateStream(
            server,
            clock,
            options: new PlcDirectoryStreamOptions
            {
                ReceiveTimeout = receiveTimeout,
                TcpKeepAliveEnabled = false
            });
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(watchdog.Token);
        Task<bool> next = reader.MoveNextAsync().AsTask();

        await connected.Task.WaitAsync(watchdog.Token);
        await clock.WaitForTimerAsync(watchdog.Token);
        clock.Advance(receiveTimeout);

        PlcDirectoryStreamConnectionException exception =
            await Assert.ThrowsAsync<PlcDirectoryStreamConnectionException>(() => next.WaitAsync(watchdog.Token));
        Assert.IsType<TimeoutException>(exception.InnerException);
        Assert.Single(server.Connections);
    }

    [Fact]
    public async Task CallerCancellationIsNotConvertedToAReceiveTimeout()
    {
        TimeSpan receiveTimeout = TimeSpan.FromSeconds(10);
        TimerTrackingTimeProvider clock = new(receiveTimeout);
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        using CancellationTokenSource cancellation = new();
        TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using TestFirehoseServer server = new();
        server.Start((_, _, _) =>
        {
            connected.SetResult();
            return Task.CompletedTask;
        });

        PlcDirectoryStream stream = CreateStream(
            server,
            clock,
            options: new PlcDirectoryStreamOptions
            {
                ReceiveTimeout = receiveTimeout,
                TcpKeepAliveEnabled = false
            });
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cancellationToken: cancellation.Token).GetAsyncEnumerator(watchdog.Token);
        Task<bool> next = reader.MoveNextAsync().AsTask();

        await connected.Task.WaitAsync(watchdog.Token);
        await clock.WaitForTimerAsync(watchdog.Token);
        await cancellation.CancelAsync();
        clock.Advance(receiveTimeout);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(watchdog.Token));
    }

    [Fact]
    public async Task StreamAppliesTcpKeepAliveOptionsToEachConnectedSocket()
    {
        using CancellationTokenSource watchdog = new(TimeSpan.FromSeconds(30));
        Socket? connectedSocket = null;
        using TestFirehoseServer server = new();
        server.Start(async (socket, _, token) =>
            await socket.SendAsync(Message(41).AsMemory(), WebSocketMessageType.Text, true, token));
        PlcDirectoryStreamOptions options = new()
        {
            TcpKeepAliveTime = TimeSpan.FromMinutes(3),
            TcpKeepAliveInterval = TimeSpan.FromSeconds(17),
            TcpKeepAliveRetryCount = 7
        };
        PlcDirectoryStream stream = CreateStream(
            server,
            options: options,
            createHandler: () => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectCallback = async (context, cancellationToken) =>
                {
                    Stream networkStream = await ConnectToTestServerAsync(context, cancellationToken);
                    connectedSocket = Assert.IsType<NetworkStream>(networkStream).Socket;
                    return networkStream;
                }
            });
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cursor: 40,
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(watchdog.Token);

        Assert.True(await reader.MoveNextAsync());

        Socket socket = Assert.IsType<Socket>(connectedSocket);
        Assert.Equal(1, socket.GetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive));
        Assert.Equal(180, socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime));
        Assert.Equal(17, socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval));
        Assert.Equal(7, socket.GetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount));
    }

    [Fact]
    public async Task StreamRecordsOperationsAndBalancesConnectionMetricsOnProtocolError()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        FakeTimeProvider clock = new(new DateTimeOffset(2026, 12, 20, 0, 0, 0, TimeSpan.Zero));
        using TestFirehoseServer server = new();
        server.Start(async (socket, _, token) =>
        {
            await socket.SendAsync(Message(41).AsMemory(), WebSocketMessageType.Text, true, token);
            await socket.SendAsync(Message(42, """{"type":"future_operation"}""").AsMemory(), WebSocketMessageType.Text, true, token);
            await socket.SendAsync(Message(42).AsMemory(), WebSocketMessageType.Text, true, token);
        });

        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        PlcDirectoryStream stream = CreateStream(server, clock, meterFactory);
        using MetricCollector<long> messages = Collect<long>(meterFactory, "total.messages");
        using MetricCollector<long> operations = Collect<long>(meterFactory, "total.operations_parsed");
        using MetricCollector<long> unknown = Collect<long>(meterFactory, "total.unknown_operations");
        using MetricCollector<long> protocolErrors = Collect<long>(meterFactory, "total.protocol_errors");
        using MetricCollector<long> opened = Collect<long>(meterFactory, "total.connections_opened");
        using MetricCollector<long> closed = Collect<long>(meterFactory, "total.connections_closed");
        using MetricCollector<long> active = Collect<long>(meterFactory, "connections.active");
        using MetricCollector<double> duration = Collect<double>(meterFactory, "connection.duration");
        using MetricCollector<double> interarrival = Collect<double>(meterFactory, "message.interarrival.duration");
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cursor: 40,
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(timeout.Token);

        Assert.True(await reader.MoveNextAsync());
        Assert.Equal(1, Assert.Single(active.GetMeasurementSnapshot()).Value);
        Assert.Empty(closed.GetMeasurementSnapshot());
        clock.Advance(TimeSpan.FromSeconds(2));
        Assert.True(await reader.MoveNextAsync());
        Assert.IsType<UnknownOperation>(reader.Current.Operation);
        clock.Advance(TimeSpan.FromSeconds(3));
        await Assert.ThrowsAsync<InvalidDataException>(() => reader.MoveNextAsync().AsTask());

        Assert.Equal(3, messages.GetMeasurementSnapshot().Sum(measurement => measurement.Value));
        Assert.Equal(2, operations.GetMeasurementSnapshot().Sum(measurement => measurement.Value));
        Assert.Equal(1, Assert.Single(unknown.GetMeasurementSnapshot()).Value);
        Assert.Equal(1, Assert.Single(protocolErrors.GetMeasurementSnapshot()).Value);
        Assert.Equal(1, Assert.Single(opened.GetMeasurementSnapshot()).Value);
        Assert.Equal(1, Assert.Single(closed.GetMeasurementSnapshot()).Value);
        Assert.Equal([1L, -1L], active.GetMeasurementSnapshot().Select(measurement => measurement.Value));
        Assert.Equal(5, Assert.Single(duration.GetMeasurementSnapshot()).Value);
        Assert.Equal([2.0, 3.0], interarrival.GetMeasurementSnapshot().Select(measurement => measurement.Value));
        Assert.All(active.GetMeasurementSnapshot(), measurement =>
            Assert.Equal(server.Uri.GetLeftPart(UriPartial.Authority), measurement.Tags["server"]));
    }

    [Fact]
    public async Task RefusedUpgradeDoesNotCountAsAnOpenedOrClosedConnection()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        using TestFirehoseServer server = new() { RefuseWith = _ => (HttpStatusCode.ServiceUnavailable, null, "unavailable") };
        server.Start((_, _, _) => Task.CompletedTask);
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        PlcDirectoryStream stream = CreateStream(server, meterFactory: meterFactory);
        using MetricCollector<long> failed = Collect<long>(meterFactory, "total.connections_failed");
        using MetricCollector<long> opened = Collect<long>(meterFactory, "total.connections_opened");
        using MetricCollector<long> closed = Collect<long>(meterFactory, "total.connections_closed");
        using MetricCollector<long> active = Collect<long>(meterFactory, "connections.active");
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(timeout.Token);

        await Assert.ThrowsAsync<PlcDirectoryStreamConnectionException>(() => reader.MoveNextAsync().AsTask());

        Assert.Equal(1, Assert.Single(failed.GetMeasurementSnapshot()).Value);
        Assert.Empty(opened.GetMeasurementSnapshot());
        Assert.Empty(closed.GetMeasurementSnapshot());
        Assert.Empty(active.GetMeasurementSnapshot());
    }

    [Theory]
    [InlineData("FutureCursor", 1L, 5)]
    [InlineData("OutdatedCursor", 1L, 5)]
    [InlineData("ConsumerTooSlow", null, 5)]
    [InlineData("ConsumerTooSlow", 1L, 0)]
    public async Task StreamPreservesTerminalCloseReason(string reason, long? cursor, int attempts)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        TaskCompletionSource<WebSocketMessageType> acknowledgement = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using TestFirehoseServer server = new();
        server.Start(async (socket, _, token) =>
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, reason, token);
            ValueWebSocketReceiveResult result = await socket.ReceiveAsync(new byte[1].AsMemory(), token);
            acknowledgement.SetResult(result.MessageType);
        });

        PlcDirectoryStream stream = CreateStream(server);
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            cursor,
            attempts,
            TestContext.Current.CancellationToken).GetAsyncEnumerator(timeout.Token);

        PlcDirectoryStreamConnectionException failure = await Assert.ThrowsAsync<PlcDirectoryStreamConnectionException>(() => reader.MoveNextAsync().AsTask());
        Assert.Equal(reason, failure.CloseReason);
        Assert.Equal(WebSocketCloseStatus.PolicyViolation, failure.CloseStatus);
        Assert.Equal(WebSocketMessageType.Close, await acknowledgement.Task.WaitAsync(timeout.Token));
        Assert.Single(server.Connections);
    }

    [Theory]
    [InlineData("equal")]
    [InlineData("binary")]
    [InlineData("missing sequence")]
    [InlineData("string sequence")]
    [InlineData("multiple objects")]
    [InlineData("oversized")]
    public async Task StreamRejectsInvalidMessagesWithoutReconnecting(string invalid)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        using TestFirehoseServer server = new();
        server.Start(async (socket, _, token) =>
        {
            byte[] message = invalid switch
            {
                "equal" => Message(40),
                "missing sequence" => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Message(41)).Replace(",\"seq\":41", string.Empty, StringComparison.Ordinal)),
                "string sequence" => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Message(41)).Replace("\"seq\":41", "\"seq\":\"41\"", StringComparison.Ordinal)),
                "multiple objects" => [.. Message(41), (byte)'\n', .. Message(42)],
                "oversized" => new byte[WebSocketExtensions.DefaultMaxMessageSize + 1],
                _ => Message(41)
            };
            await socket.SendAsync(
                message.AsMemory(),
                invalid == "binary" ? WebSocketMessageType.Binary : WebSocketMessageType.Text,
                true,
                token);
        });

        PlcDirectoryStream stream = CreateStream(server);
        await using IAsyncEnumerator<DirectoryOperation> reader = stream.StreamAsync(
            40,
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(timeout.Token);

        await Assert.ThrowsAsync<InvalidDataException>(() => reader.MoveNextAsync().AsTask());
        Assert.Single(server.Connections);
    }

    [Fact]
    public async Task CancellationInterruptsAWaitingRead()
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(timeout.Token);
        TaskCompletionSource connected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using TestFirehoseServer server = new();
        server.Start((_, _, _) =>
        {
            connected.SetResult();
            return Task.CompletedTask;
        });

        await using IAsyncEnumerator<DirectoryOperation> reader = CreateStream(server).StreamAsync(cancellationToken: cancellation.Token).GetAsyncEnumerator(timeout.Token);
        Task<bool> next = reader.MoveNextAsync().AsTask();
        await connected.Task.WaitAsync(timeout.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next);
    }

    /// <summary>Creates a stream with a loopback-capable handler for the WebSocket server under test.</summary>
    /// <param name="server">The loopback WebSocket server.</param>
    /// <param name="clock">The clock used for timeouts and reconnect delays.</param>
    /// <param name="meterFactory">The factory used to create test metrics.</param>
    /// <param name="options">The stream options to apply.</param>
    /// <param name="createHandler">An optional handler factory used to observe the test connection.</param>
    /// <returns>A stream connected to the test server.</returns>
    private static PlcDirectoryStream CreateStream(
        TestFirehoseServer server,
        TimeProvider? clock = null,
        IMeterFactory? meterFactory = null,
        PlcDirectoryStreamOptions? options = null,
        Func<HttpMessageHandler>? createHandler = null) =>
        new(
            endpoint: new Uri(server.Uri, "/export/stream"),
            createHandler: createHandler ?? (() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                ConnectCallback = ConnectToTestServerAsync
            }),
            timeProvider: clock ?? TimeProvider.System,
            meterFactory: meterFactory,
            options: options);

    /// <summary>Connects a test HTTP handler to the loopback WebSocket server.</summary>
    /// <param name="context">The connection endpoint supplied by the HTTP handler.</param>
    /// <param name="cancellationToken">A token that cancels the connection attempt.</param>
    /// <returns>The connected network stream.</returns>
    private static async ValueTask<Stream> ConnectToTestServerAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        // The listener's localhost binding can use IPv4 or IPv6.
        Socket socket = new(SocketType.Stream, ProtocolType.Tcp);
        bool returnSocket = false;
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, cancellationToken).ConfigureAwait(false);
            returnSocket = true;
            return new NetworkStream(socket, ownsSocket: true);
        }
        finally
        {
            if (!returnSocket)
            {
                socket.Dispose();
            }
        }
    }

    /// <summary>Collects a PLC stream instrument from the factory scoped to this test.</summary>
    private static MetricCollector<T> Collect<T>(IMeterFactory factory, string instrument) where T : struct =>
        new(factory, "idunno.AtProto.DirectoryStream", $"idunno.atproto.directorystream.{instrument}");

    /// <summary>Creates a complete wire message with a caller-provided sequence number and operation.</summary>
    private static byte[] Message(long sequence, string operation = Operation) => Encoding.UTF8.GetBytes(string.Create(
        CultureInfo.InvariantCulture,
        $$"""{"type":"sequenced_op","did":"{{TestDid}}","cid":"{{TestCid}}","createdAt":"2026-12-20T21:31:24.000Z","operation":{{operation}},"seq":{{sequence}}}"""));

    /// <summary>Reads the first operation the test server sends.</summary>
    private static async Task<PlcOperation> ReadSingleOperationAsync(string operation)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(30));
        using TestFirehoseServer server = new();
        server.Start(async (socket, _, token) =>
            await socket.SendAsync(Message(1, operation).AsMemory(), WebSocketMessageType.Text, true, token));

        await using IAsyncEnumerator<DirectoryOperation> reader = CreateStream(server).StreamAsync(
            cancellationToken: TestContext.Current.CancellationToken).GetAsyncEnumerator(timeout.Token);
        Assert.True(await reader.MoveNextAsync());
        return reader.Current.Operation;
    }

    [Theory]
    [InlineData(null)]
    [InlineData(TestCid)]
    public async Task StreamDecodesUpdateOperations(string? prev)
    {
        string prevJson = prev is null ? "null" : $"\"{prev}\"";
        string json = $$$"""{"type":"plc_operation","rotationKeys":["did:key:zRotation"],"verificationMethods":{"atproto":"did:key:zSigning"},"alsoKnownAs":["at://alice.test"],"services":{"atproto_pds":{"type":"AtprotoPersonalDataServer","endpoint":"https://pds.test"}},"prev":{{{prevJson}}},"sig":"signature","extra":1}""";

        Update update = Assert.IsType<Update>(await ReadSingleOperationAsync(json));

        Assert.Equal(["did:key:zRotation"], update.RotationKeys);
        Assert.Equal("did:key:zSigning", update.VerificationMethods["atproto"]);
        Assert.Equal(["at://alice.test"], update.AlsoKnownAs);
        Assert.Equal("AtprotoPersonalDataServer", update.Services["atproto_pds"].Type);
        Assert.Equal("https://pds.test", update.Services["atproto_pds"].Endpoint);
        Assert.Equal(prev, update.Prev?.ToString());
        Assert.Equal("signature", update.Signature);
        Assert.Equal(json, update.RawJson);
    }

#pragma warning disable CS0618 // The test covers decoding deprecated legacy operations retained in the PLC registry.
    [Fact]
    public async Task StreamDecodesLegacyCreateOperations()
    {
        const string json = """{"type":"create","signingKey":"did:key:zSigning","recoveryKey":"did:key:zRecovery","handle":"alice.test","service":"https://pds.test","prev":null,"sig":"signature"}""";

        Create create = Assert.IsType<Create>(await ReadSingleOperationAsync(json));

        Assert.Equal("did:key:zSigning", create.SigningKey);
        Assert.Equal("did:key:zRecovery", create.RecoveryKey);
        Assert.Equal("alice.test", create.Handle);
        Assert.Equal("https://pds.test", create.Service);
        Assert.Equal("signature", create.Signature);
        Assert.Equal(json, create.RawJson);
    }
#pragma warning restore CS0618

    [Theory]
    [InlineData("""{"type":"plc_future","value":1}""", "plc_future")]
    [InlineData("""{"value":1}""", null)]
    [InlineData("""{"type":7}""", null)]
    public async Task StreamPreservesUnrecognizedOperations(string json, string? type)
    {
        UnknownOperation unknown = Assert.IsType<UnknownOperation>(await ReadSingleOperationAsync(json));

        Assert.Equal(type, unknown.Type);
        Assert.Equal(json, unknown.RawJson);
    }

    [Theory]
    [InlineData("""{"type":"plc_tombstone","sig":"signature"}""")]
    [InlineData("""{"type":"plc_tombstone","prev":"not-a-cid","sig":"signature"}""")]
    [InlineData("""{"type":"plc_operation","rotationKeys":[],"verificationMethods":{},"alsoKnownAs":[],"services":{},"prev":null}""")]
    [InlineData("""{"type":"plc_operation","rotationKeys":[],"verificationMethods":{},"alsoKnownAs":[],"services":{"pds":{"type":"x"}},"prev":null,"sig":"s"}""")]
    [InlineData("""{"type":"plc_operation","rotationKeys":"key","verificationMethods":{},"alsoKnownAs":[],"services":{},"prev":null,"sig":"s"}""")]
    [InlineData("""{"type":"plc_operation","rotationKeys":[null],"verificationMethods":{},"alsoKnownAs":[],"services":{},"prev":null,"sig":"s"}""")]
    [InlineData("""{"type":"plc_operation","rotationKeys":[],"verificationMethods":{"atproto":null},"alsoKnownAs":[],"services":{},"prev":null,"sig":"s"}""")]
    [InlineData("""{"type":"plc_operation","rotationKeys":[],"verificationMethods":{},"alsoKnownAs":[null],"services":{},"prev":null,"sig":"s"}""")]
    [InlineData("""{"type":"plc_operation","rotationKeys":[],"verificationMethods":{},"alsoKnownAs":[],"services":{},"sig":"s"}""")]
    [InlineData("""{"type":"create","signingKey":"did:key:zSigning","prev":null,"sig":"signature"}""")]
    [InlineData("""{"type":"create","signingKey":"did:key:zSigning","recoveryKey":"did:key:zRecovery","handle":"alice.test","service":"https://pds.test","sig":"signature"}""")]
    [InlineData($$$"""{"type":"create","signingKey":"did:key:zSigning","recoveryKey":"did:key:zRecovery","handle":"alice.test","service":"https://pds.test","prev":"{{{TestCid}}}","sig":"signature"}""")]
    public async Task StreamRejectsMalformedRecognizedOperations(string json) =>
        await Assert.ThrowsAsync<InvalidDataException>(() => ReadSingleOperationAsync(json));
}
