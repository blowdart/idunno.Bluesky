// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

#pragma warning disable CS0618 // The shared callback retains its legacy base event type.

using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Reflection;
using System.Text;

using idunno.AtProto.Jetstream;
using idunno.AtProto.Jetstream.Archive;
using idunno.AtProto.Jetstream.Events;

using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.Metrics.Testing;
using Microsoft.Extensions.Logging;

using ZstdSharp;

namespace idunno.AtProto.Integration.Test;

[ExcludeFromCodeCoverage]
public class AtProtoJetstreamV2Tests
{
    private const string TestDid = "did:plc:g6ylltenitt4tp27bpwalh7b";
    private const string SubProtocol = "xrpc.v1.json";

    private static string IdentityEvent(long sequence) =>
        $$$"""
        {"$type":"message","payload":{"$type":"network.bsky.jetstream.subscribeEvents#identity","did":"{{{TestDid}}}","seq":{{{sequence}}},"time":"2026-09-26T00:19:35Z","identity":{"did":"{{{TestDid}}}","seq":1,"time":"2026-09-26T00:19:35Z"} } }
        """;

    [Fact]
    public async Task LiveStreamReconnectsFromLastYieldedSequenceWithoutDuplicates()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, connection, token) =>
        {
            if (connection == 1)
            {
                await SendText(socket, IdentityEvent(41), token);
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, token);
            }
            else
            {
                await SendText(socket, IdentityEvent(41), token);
                await SendText(socket, IdentityEvent(42), token);
            }
        });

        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri, options: new JetstreamOptions { UseCompression = false });
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(cursor: 40, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(41, stream.Current.Sequence);
        Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(42, stream.Current.Sequence);
        Assert.Equal(2, server.Connections.Count);
        Assert.Contains("cursor=40", server.Connections.First().Query, StringComparison.Ordinal);
        Assert.Contains("cursor=41", server.Connections.Last().Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LiveStreamExcludesEventHandlersConnectionsAndOtherEnumerators()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        TaskCompletionSource secondConnection = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, connection, token) =>
        {
            if (connection == 2)
            {
                secondConnection.TrySetResult();
            }

            await SendText(socket, IdentityEvent(41), token);
        });
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri, options: new JetstreamOptions { UseCompression = false });
        static void handler(object? sender, RecordReceivedEventArgs args) { }
        jetstream.RecordReceived += handler;
        await using (IAsyncEnumerator<JetstreamEvent> refused = jetstream.StreamAsync(cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => refused.MoveNextAsync().AsTask());
        }

        jetstream.RecordReceived -= handler;
        await using (IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken))
        {
            Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
            Assert.Throws<InvalidOperationException>(() => jetstream.RecordReceived += handler);
            await Assert.ThrowsAsync<InvalidOperationException>(() => jetstream.ConnectAsync(cancellationToken));
            await using IAsyncEnumerator<JetstreamEvent> second = jetstream.StreamAsync(cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
            await Assert.ThrowsAsync<InvalidOperationException>(() => second.MoveNextAsync().AsTask());
        }

        jetstream.RecordReceived += handler;
        await jetstream.ConnectAsync(cancellationToken);
        await secondConnection.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Equal(2, server.Connections.Count);
        await jetstream.CloseAsync(cancellationToken: cancellationToken);
    }

    [Fact]
    public async Task LiveStreamWaitsForParsersFromClosedEventConnection()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        PausedTaskScheduler scheduler = new();
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, connection, token) =>
        {
            await SendText(socket, IdentityEvent(connection == 1 ? 41 : 42), token);
        });

        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions
            {
                UseCompression = false,
                MaximumConcurrentMessageParsers = 1,
                TaskFactory = new TaskFactory(scheduler)
            });
        static void handler(object? sender, RecordReceivedEventArgs args) { }
        jetstream.RecordReceived += handler;
        await jetstream.ConnectAsync(cancellationToken);
        await scheduler.Scheduled.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        await jetstream.CloseAsync(cancellationToken: cancellationToken);
        jetstream.RecordReceived -= handler;

        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(
            cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Task<bool> next = stream.MoveNextAsync().AsTask();
        try
        {
            Assert.Equal(0, GetField<SemaphoreSlim>(jetstream, "_parserDrainSemaphore").CurrentCount);
            Assert.False(next.IsCompleted);
            Assert.Single(server.Connections);
        }
        finally
        {
            scheduler.RunPending();
        }

        Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(42, stream.Current.Sequence);
        Assert.Equal(2, server.Connections.Count);
    }

    [Fact]
    public async Task LiveStreamDoesNotDiscardAnExpiredCursor()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var server = new TestJetstreamServer
        {
            RefuseWith = (_, _) => (HttpStatusCode.BadRequest, """{"error":"CursorTooOld"}""")
        };
        await server.Start((_, _, _) => Task.CompletedTask);
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri, options: new JetstreamOptions { UseCompression = false });
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(cursor: 1, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        JetstreamConnectionException error = await Assert.ThrowsAsync<JetstreamConnectionException>(
            () => stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal("CursorTooOld", error.ErrorDetail?.Error);
        Assert.Empty(server.Connections);
    }

    [Fact]
    public async Task LiveStreamPropagatesOutdatedCursorNotice()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var server = new TestJetstreamServer();
        await server.Start((socket, _, token) => SendText(socket,
            """{"$type":"message","payload":{"$type":"network.bsky.jetstream.subscribeEvents#info","name":"OutdatedCursor"}}""",
            token));
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri, options: new JetstreamOptions { UseCompression = false });
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(
            cursor: 1, maximumReconnectAttempts: 1, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);

        InvalidDataException error = await Assert.ThrowsAsync<InvalidDataException>(
            () => stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Contains("outside the server's retained events", error.Message, StringComparison.Ordinal);
        Assert.Single(server.Connections);
    }

    [Fact]
    public async Task LiveStreamRetriesTransientUpgradeFailure()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var server = new TestJetstreamServer
        {
            RefuseWith = (_, attempt) => attempt == 1
                ? (HttpStatusCode.ServiceUnavailable, """{"error":"Unavailable"}""") : null
        };
        await server.Start((socket, _, token) => SendText(socket, IdentityEvent(42), token));
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri, options: new JetstreamOptions { UseCompression = false });
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(cursor: 41, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(42, stream.Current.Sequence);
        Assert.Contains("cursor=41", Assert.Single(server.Connections).Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task LiveStreamReportsAutomaticReconnectionIsDisabledWhenLimitIsZero()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var server = new TestJetstreamServer();
        await server.Start((socket, _, token) => socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, token));
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri, options: new JetstreamOptions { UseCompression = false });
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(
            cursor: 41, cancellationToken: cancellationToken, maximumReconnectAttempts: 0).GetAsyncEnumerator(cancellationToken);

        IOException error = await Assert.ThrowsAsync<IOException>(
            () => stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal("The live Jetstream disconnected. SDK-managed automatic reconnection is disabled.", error.Message);
        Assert.Null(error.InnerException);
        Assert.Single(server.Connections);
    }

    [Theory]
    [InlineData(1, false, "error")]
    [InlineData(3, false, "error")]
    [InlineData(null, false, "error")]
    [InlineData(2, true, "error")]
    [InlineData(2, true, "close")]
    [InlineData(2, true, "abort")]
    public async Task LiveStreamBackpressureDrainsInOrderAndOnlyReconnectsForGenuineInterruptions(int? configuredCapacity, bool reconnect, string interruption)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        int capacity = configuredCapacity ?? 1024;
        TaskCompletionSource burst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource disconnect = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TimerTrackingTimeProvider timeProvider = new(TimeSpan.FromSeconds(1));
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        long lastProduced = 41 + capacity + 3;
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory factory = services.GetRequiredService<IMeterFactory>();
        using MetricCollector<long> queued = new(factory, JetstreamMetrics.MeterName, "idunno.atproto.jetstream.stream.queue.count");
        using MetricCollector<long> capacities = new(factory, JetstreamMetrics.MeterName, "idunno.atproto.jetstream.stream.buffer.capacity");
        using MetricCollector<long> waits = new(factory, JetstreamMetrics.MeterName, "idunno.atproto.jetstream.total.stream.capacity_waits");
        using MetricCollector<double> durations = new(factory, JetstreamMetrics.MeterName, "idunno.atproto.jetstream.stream.capacity_wait.duration");
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, connection, token) =>
        {
            if (connection == 1)
            {
                await SendText(socket, IdentityEvent(41), token);
                await burst.Task.WaitAsync(token);
                for (long sequence = 42; sequence <= lastProduced; sequence++)
                {
                    await SendText(socket, IdentityEvent(sequence), token);
                }

                await disconnect.Task.WaitAsync(token);
            }
            else
            {
                await SendText(socket, IdentityEvent(lastProduced), token);
                await SendText(socket, IdentityEvent(lastProduced + 1), token);
                return;
            }

            switch (interruption)
            {
                case "error":
                    await SendText(socket, """{"$type":"error","error":"GenuineInterruption","message":"interrupted"}""", token);
                    break;
                case "close":
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, token);
                    break;
                case "abort":
                    socket.Abort();
                    break;
            }
        });
        JetstreamOptions options = new() { UseCompression = false, MeterFactory = factory, TimeProvider = timeProvider };
        if (configuredCapacity is int configured)
        {
            options = options with { StreamBufferCapacity = configured };
        }

        await using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri, options: options);
        jetstream.StreamCapacityWaiting = () => waiting.TrySetResult();
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(
            cursor: 40, maximumReconnectAttempts: reconnect ? 1 : 0, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(41, stream.Current.Sequence);

        burst.SetResult();
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Equal(capacity, queued.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(capacity, capacities.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(1, waits.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(42 + capacity, jetstream.LastSequence);
        Assert.Single(server.Connections);
        timeProvider.Advance(TimeSpan.FromSeconds(2));
        for (long sequence = 42; sequence <= lastProduced; sequence++)
        {
            Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
            Assert.Equal(sequence, stream.Current.Sequence);
        }

        disconnect.SetResult();
        if (reconnect)
        {
            Task<bool> next = stream.MoveNextAsync().AsTask();
            await timeProvider.WaitForTimerAsync(cancellationToken);
            Assert.Equal(0, capacities.GetMeasurementSnapshot().Sum(m => m.Value));
            Assert.Equal(0, queued.GetMeasurementSnapshot().Sum(m => m.Value));
            timeProvider.Advance(TimeSpan.FromSeconds(1));
            Assert.True(await next.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
            Assert.Equal(lastProduced + 1, stream.Current.Sequence);
            Assert.Equal(2, server.Connections.Count);
            Assert.Contains($"cursor={lastProduced}", server.Connections.Last().Query, StringComparison.Ordinal);
        }
        else
        {
            IOException error = await Assert.ThrowsAsync<IOException>(
                () => stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
            Assert.Equal("The live Jetstream disconnected. SDK-managed automatic reconnection is disabled.", error.Message);
            IOException cause = Assert.IsType<IOException>(error.InnerException);
            Assert.Contains("GenuineInterruption", cause.Message, StringComparison.Ordinal);
            Assert.Contains("cursor=40", Assert.Single(server.Connections).Query, StringComparison.Ordinal);
        }

        await stream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Equal(0, capacities.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(0, queued.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(waits.GetMeasurementSnapshot().Sum(m => m.Value), durations.GetMeasurementSnapshot().Count);
        Assert.Equal(2, durations.GetMeasurementSnapshot()[0].Value);
    }

    [Theory]
    [InlineData("cancellation")]
    [InlineData("enumerator")]
    [InlineData("async-disposal")]
    [InlineData("sync-disposal")]
    [InlineData("concurrent-disposal")]
    [InlineData("close")]
    public async Task LiveStreamReleasesAProducerWaitingForCapacity(string exit)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs));
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        TaskCompletionSource burst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, _, token) =>
        {
            await SendText(socket, IdentityEvent(41), token);
            await burst.Task.WaitAsync(token);
            for (long sequence = 42; sequence <= 50; sequence++)
            {
                await SendText(socket, IdentityEvent(sequence), token);
            }
        });
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory factory = services.GetRequiredService<IMeterFactory>();
        using MetricCollector<long> queued = new(factory, JetstreamMetrics.MeterName, "idunno.atproto.jetstream.stream.queue.count");
        using MetricCollector<long> capacities = new(factory, JetstreamMetrics.MeterName, "idunno.atproto.jetstream.stream.buffer.capacity");
        using MetricCollector<double> durations = new(factory, JetstreamMetrics.MeterName, "idunno.atproto.jetstream.stream.capacity_wait.duration");
        await using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions { UseCompression = false, StreamBufferCapacity = 1, MeterFactory = factory, LoggerFactory = loggerFactory });
        jetstream.StreamCapacityWaiting = () => waiting.TrySetResult();
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(
            maximumReconnectAttempts: 0, cancellationToken: cancellation.Token).GetAsyncEnumerator(cancellation.Token);
        Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        burst.SetResult();
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        Task receiveLoop = GetField<Task>(jetstream, "_receiveLoopTask");
        Assert.False(receiveLoop.IsCompleted);
        Assert.Equal(43, jetstream.LastSequence);

        switch (exit)
        {
            case "cancellation":
                await cancellation.CancelAsync();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
                break;
            case "enumerator":
                await stream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
                break;
            case "async-disposal":
                await jetstream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
                break;
            case "sync-disposal":
                jetstream.Dispose();
                break;
            case "concurrent-disposal":
                await Task.WhenAll(jetstream.DisposeAsync().AsTask(), stream.DisposeAsync().AsTask())
                    .WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
                break;
            case "close":
                await jetstream.CloseAsync(cancellationToken: cancellationToken).WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
                await receiveLoop.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
                Assert.Equal(1, queued.GetMeasurementSnapshot().Sum(m => m.Value));
                Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
                Assert.Equal(42, stream.Current.Sequence);
                IOException error = await Assert.ThrowsAsync<IOException>(
                    () => stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
                Assert.Equal("The live Jetstream disconnected. SDK-managed automatic reconnection is disabled.", error.Message);
                Assert.Null(error.InnerException);
                break;
        }

        await receiveLoop.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        await stream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Equal(0, capacities.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(0, queued.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Single(durations.GetMeasurementSnapshot());
        Assert.Single(server.Connections);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LiveStreamPreservesVirtualRecordNotificationsAndCallbackFailureDiagnostics(bool throwFromCallback)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        TaskCompletionSource burst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource waiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs));
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, _, serverToken) =>
        {
            await SendText(socket, IdentityEvent(41), serverToken);
            await burst.Task.WaitAsync(serverToken);
            for (long sequence = 42; sequence <= 45; sequence++)
            {
                await SendText(socket, IdentityEvent(sequence), serverToken);
            }
        });
        await using var jetstream = new ObservedRecordJetstream(server.Uri,
            new JetstreamOptions { UseCompression = false, StreamBufferCapacity = 1, LoggerFactory = loggerFactory },
            throwFromCallback ? 42 : null);
        jetstream.StreamCapacityWaiting = () => waiting.TrySetResult();
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(
            maximumReconnectAttempts: 0, cancellationToken: token).GetAsyncEnumerator(token);
        Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), token));
        Assert.Equal(41, stream.Current.Sequence);
#pragma warning disable IDE0305 // Retain ConcurrentQueue's atomic snapshot operation.
        Assert.Equal([41L], jetstream.Records.ToArray());
#pragma warning restore IDE0305
        burst.SetResult();
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
        for (long sequence = 42; sequence <= 45; sequence++)
        {
            if (throwFromCallback && sequence == 42)
            {
                continue;
            }

            Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), token));
            Assert.Equal(sequence, stream.Current.Sequence);
        }

        await stream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), token);
#pragma warning disable IDE0305 // Retain ConcurrentQueue's atomic snapshot operation.
        Assert.Equal([41L, 42L, 43L, 44L, 45L], jetstream.Records.ToArray());
#pragma warning restore IDE0305
        if (throwFromCallback)
        {
            RecordedLogEntry handler = Assert.Single(logs.Entries, entry => entry.EventId == 28);
            Assert.Same(jetstream.CallbackError, handler.Exception);
            RecordedLogEntry background = Assert.Single(logs.Entries, entry => entry.EventId == 900);
            Assert.Same(jetstream.CallbackError, background.Exception);
            Assert.DoesNotContain(logs.Entries, entry => entry.Message.Contains("parsing", StringComparison.OrdinalIgnoreCase) && entry.Level >= LogLevel.Error);
        }
        else
        {
            Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
        }
    }

    [Theory]
    [InlineData("enumerator", false)]
    [InlineData("async-disposal", false)]
    [InlineData("enumerator", true)]
    [InlineData("async-disposal", true)]
    public async Task LiveStreamDisposalFinishesTheBoundedCloseWithAnIdleReceivePending(string exit, bool holdCloseResponse)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        TaskCompletionSource<Task> receiving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TimeSpan closeTimeout = TimeSpan.FromSeconds(3);
        TimerTrackingTimeProvider timeProvider = new(closeTimeout);
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs));
        using var server = new TestJetstreamServer { HoldCloseResponse = holdCloseResponse };
        await server.Start((socket, _, serverToken) => SendText(socket, IdentityEvent(41), serverToken));
        await using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions
            {
                UseCompression = false,
                LoggerFactory = loggerFactory,
                CloseTimeout = closeTimeout,
                TimeProvider = timeProvider
            });
        jetstream.ReceiveWaiting = receive =>
        {
            if (jetstream.LastSequence == 41 && !receive.IsCompleted)
            {
                receiving.TrySetResult(receive);
            }
        };
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(
            maximumReconnectAttempts: 0, cancellationToken: token).GetAsyncEnumerator(token);
        Assert.True(await stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), token));
        Task receive = await receiving.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
        Task receiveLoop = GetField<Task>(jetstream, "_receiveLoopTask");
        Assert.False(receive.IsCompleted);
        Task cleanup = exit == "enumerator" ? stream.DisposeAsync().AsTask() : jetstream.DisposeAsync().AsTask();
        await server.CloseReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
        if (holdCloseResponse)
        {
            await timeProvider.WaitForTimerAsync(token);
            Assert.False(cleanup.IsCompleted);
            timeProvider.Advance(closeTimeout);
        }

        await cleanup.WaitAsync(TimeSpan.FromSeconds(30), token);
        await receiveLoop.WaitAsync(TimeSpan.FromSeconds(30), token);
        Assert.Equal(!holdCloseResponse, jetstream.DisconnectedGracefully);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level >= LogLevel.Error);
        Assert.Single(server.Connections);
    }

    [Fact]
    public async Task LiveStreamDisposalCancelsAnInFlightConnectionAttempt()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        TaskCompletionSource connecting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new TestJetstreamServer
        {
            BeforeUpgrade = _ =>
            {
                connecting.TrySetResult();
                return release.Task.WaitAsync(token);
            }
        };
        await server.Start((_, _, _) => Task.CompletedTask);
        await using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions { UseCompression = false });
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(
            maximumReconnectAttempts: 0, cancellationToken: token).GetAsyncEnumerator(token);
        Task<bool> next = stream.MoveNextAsync().AsTask();
        try
        {
            await connecting.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            await jetstream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), token);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(TimeSpan.FromSeconds(30), token));
        }
        finally
        {
            release.TrySetResult();
        }
    }

    [Fact]
    public async Task LiveStreamCapacitiesAreIndependentAndMetricsSumQueuesWithTheSameServerTag()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        TaskCompletionSource burst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource firstWaiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondWaiting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, _, serverToken) =>
        {
            await SendText(socket, IdentityEvent(41), serverToken);
            await burst.Task.WaitAsync(serverToken);
            for (long sequence = 42; sequence <= 50; sequence++)
            {
                await SendText(socket, IdentityEvent(sequence), serverToken);
            }
        });
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory factory = services.GetRequiredService<IMeterFactory>();
        using MetricCollector<long> queued = new(factory, JetstreamMetrics.MeterName, "idunno.atproto.jetstream.stream.queue.count");
        using MetricCollector<long> capacities = new(factory, JetstreamMetrics.MeterName, "idunno.atproto.jetstream.stream.buffer.capacity");
        using MetricCollector<long> waits = new(factory, JetstreamMetrics.MeterName, "idunno.atproto.jetstream.total.stream.capacity_waits");
        JetstreamOptions options = new() { UseCompression = false, StreamBufferCapacity = 1, MeterFactory = factory };
        await using var first = new AtProtoJetstream(httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri, options: options);
        await using var second = new AtProtoJetstream(httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: options with { StreamBufferCapacity = 3 });
        first.StreamCapacityWaiting = () => firstWaiting.TrySetResult();
        second.StreamCapacityWaiting = () => secondWaiting.TrySetResult();
        await using IAsyncEnumerator<JetstreamEvent> firstStream = first.StreamAsync(maximumReconnectAttempts: 0, cancellationToken: token).GetAsyncEnumerator(token);
        await using IAsyncEnumerator<JetstreamEvent> secondStream = second.StreamAsync(maximumReconnectAttempts: 0, cancellationToken: token).GetAsyncEnumerator(token);
        Assert.True(await firstStream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), token));
        Assert.True(await secondStream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), token));
        burst.SetResult();
        await Task.WhenAll(firstWaiting.Task, secondWaiting.Task).WaitAsync(TimeSpan.FromSeconds(30), token);
        Assert.Equal(43, first.LastSequence);
        Assert.Equal(45, second.LastSequence);
        Assert.Equal(4, queued.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(4, capacities.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(2, waits.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.All(capacities.GetMeasurementSnapshot(), measurement => Assert.Equal(server.Uri.GetLeftPart(UriPartial.Authority), measurement.Tags["server"]));

        await firstStream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), token);
        Assert.Equal(3, queued.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(3, capacities.GetMeasurementSnapshot().Sum(m => m.Value));
        for (long sequence = 42; sequence <= 50; sequence++)
        {
            Assert.True(await secondStream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), token));
            Assert.Equal(sequence, secondStream.Current.Sequence);
        }

        await secondStream.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), token);
        Assert.Equal(0, queued.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(0, capacities.GetMeasurementSnapshot().Sum(m => m.Value));
        Assert.Equal(2, server.Connections.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LiveStreamRetryExhaustionOnlyRetainsTheFinalAttemptsCause(bool finalAttemptFaults)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        TimerTrackingTimeProvider timeProvider = new(TimeSpan.FromSeconds(1));
        timeProvider.SetUtcNow(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, connection, token) =>
        {
            if (connection == 1 || finalAttemptFaults)
            {
                string error = connection == 1 ? "FirstAttempt" : "FinalAttempt";
                await SendText(socket, $$$"""{"$type":"error","error":"{{{error}}}","message":"interrupted"}""", token);
            }
            else
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, token);
            }
        });
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions { UseCompression = false, TimeProvider = timeProvider });
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(
            cursor: 41, maximumReconnectAttempts: 1, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Task<bool> next = stream.MoveNextAsync().AsTask();
        await timeProvider.WaitForTimerAsync(cancellationToken);
        timeProvider.Advance(TimeSpan.FromSeconds(1));

        IOException error = await Assert.ThrowsAsync<IOException>(
            () => next.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal("The live Jetstream disconnected after the SDK exhausted its 1 reconnection attempts.", error.Message);
        if (finalAttemptFaults)
        {
            IOException cause = Assert.IsType<IOException>(error.InnerException);
            Assert.Contains("The live Jetstream reported an error:", cause.Message, StringComparison.Ordinal);
            Assert.Contains("FinalAttempt", cause.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("FirstAttempt", cause.Message, StringComparison.Ordinal);
        }
        else
        {
            Assert.Null(error.InnerException);
        }

        Assert.Equal(2, server.Connections.Count);
        Assert.All(server.Connections, connection => Assert.Contains("cursor=41", connection.Query, StringComparison.Ordinal));
    }

    [Fact]
    public async Task LiveStreamStopsAfterFiveTransientReconnectAttempts()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        int attempts = 0;
        using var server = new TestJetstreamServer
        {
            RefuseWith = (_, _) =>
            {
                Interlocked.Increment(ref attempts);
                return (HttpStatusCode.ServiceUnavailable, """{"error":"Unavailable"}""");
            }
        };
        await server.Start((_, _, _) => Task.CompletedTask);
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri, options: new JetstreamOptions { UseCompression = false });
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(
            cursor: 41, cancellationToken: cancellationToken, maximumReconnectAttempts: 5).GetAsyncEnumerator(cancellationToken);

        IOException error = await Assert.ThrowsAsync<IOException>(
            () => stream.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal("The live Jetstream disconnected after the SDK exhausted its 5 reconnection attempts.", error.Message);
        Assert.Null(error.InnerException);
        Assert.Equal(12, attempts); // The rejected WebSocket upgrade and its error-detail request each count once.
        Assert.Throws<ArgumentOutOfRangeException>(() => jetstream.StreamAsync(
            cursor: null, maximumReconnectAttempts: -1, cancellationToken: cancellationToken));
    }

    [Fact]
    public async Task LiveStreamRejectsExistingEventDrivenConnection()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var server = new TestJetstreamServer();
        await server.Start((_, _, _) => Task.CompletedTask);
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri, options: new JetstreamOptions { UseCompression = false });
        await jetstream.ConnectAsync(cancellationToken);
        await using IAsyncEnumerator<JetstreamEvent> stream = jetstream.StreamAsync(cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => stream.MoveNextAsync().AsTask());
        await jetstream.CloseAsync(cancellationToken: cancellationToken);
    }

    [Fact]
    public async Task ReplayHandsOffFromPinnedArchiveTipWithoutRepeatingItsCursor()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var server = new TestJetstreamServer
        {
            ArchiveRequest = context => TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                Encoding.UTF8.GetBytes(
                    """{"plannedThroughSeq":40,"sealedTipSeq":40,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""))
        };
        await server.Start(async (socket, _, serverCancellationToken) =>
        {
            await SendText(socket, IdentityEvent(40), serverCancellationToken);
            await SendText(socket, IdentityEvent(41), serverCancellationToken);
        });

        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(),
            uri: server.Uri,
            options: new JetstreamOptions { ApiKey = "test-key", UseCompression = false });
        await using IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(
            new SnapshotRequest { AfterSeq = 0 }, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(41, replay.Current.Sequence);
        Assert.Contains("cursor=40", Assert.Single(server.Connections).Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplayReplansWhenLiveCursorExpires(bool duringUpgrade)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        int plans = 0;
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Debug));
        using var server = new TestJetstreamServer
        {
            RefuseWith = (_, attempt) => duringUpgrade && attempt == 1
                ? (HttpStatusCode.BadRequest, """{"error":"CursorTooOld"}""") : null,
            ArchiveRequest = context => TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                Encoding.UTF8.GetBytes(Interlocked.Increment(ref plans) == 1
                    ? """{"plannedThroughSeq":40,"sealedTipSeq":40,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""
                    : """{"plannedThroughSeq":50,"sealedTipSeq":50,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""))
        };
        await server.Start(async (socket, connection, token) =>
        {
            if (!duringUpgrade && connection == 1)
            {
                await SendText(socket,
                    """{"$type":"message","payload":{"$type":"network.bsky.jetstream.subscribeEvents#info","name":"OutdatedCursor"}}""",
                    token);
            }
            else
            {
                await SendText(socket, IdentityEvent(51), token);
            }
        });
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions { ApiKey = "test-key", UseCompression = false, LoggerFactory = loggerFactory });
        await using IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(
            new SnapshotRequest { AfterSeq = 0 }, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);

        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(51, replay.Current.Sequence);
        Assert.Equal(2, plans);
        Assert.Equal(duringUpgrade ? 1 : 2, server.Connections.Count);
        if (!duringUpgrade)
        {
            Assert.Contains("cursor=40", server.Connections.First().Query, StringComparison.Ordinal);
        }

        Assert.Contains("cursor=50", server.Connections.Last().Query, StringComparison.Ordinal);
        Assert.Contains(logs.Entries, entry => entry.EventId == 44 &&
            entry.Message.Contains("Expired cursor; archive fallback", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReplayKeepsOriginalFiltersAfterCallerMutatesLists()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        List<Did> dids = [new(TestDid)];
        List<CollectionSelector> collections = [new("app.bsky.feed.post")];
        List<JetStreamEventKind> kinds = [JetStreamEventKind.Commit, JetStreamEventKind.Identity];
        SnapshotRequest request = new() { Dids = dids, Collections = collections, Kinds = kinds };
        using var server = new TestJetstreamServer
        {
            ArchiveRequest = context =>
            {
                Assert.Equal("POST", context.Request.HttpMethod);
                using StreamReader reader = new(context.Request.InputStream);
                string body = reader.ReadToEnd();
                Assert.Contains(TestDid, body, StringComparison.Ordinal);
                Assert.Contains("app.bsky.feed.post", body, StringComparison.Ordinal);
                Assert.DoesNotContain("app.bsky.feed.like", body, StringComparison.Ordinal);
                return TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                    Encoding.UTF8.GetBytes(
                        """{"plannedThroughSeq":40,"sealedTipSeq":40,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""));
            }
        };
        await server.Start(async (socket, _, token) =>
        {
            await SendText(socket, IdentityEvent(41), token);
            await SendText(socket, IdentityEvent(42), token);
        });
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions { ApiKey = "test-key", UseCompression = false });
        string fingerprint = request.Fingerprint(server.Uri);
        SnapshotCheckpoint? saved = null;
        IAsyncEnumerable<JetstreamEvent> events = jetstream.ReplayAsync(
            request, onCheckpoint: progress => saved = progress, cancellationToken: cancellationToken);
        dids[0] = new Did("did:plc:aaaaaaaaaaaaaaaaaaaaaaaa");
        collections[0] = new CollectionSelector("app.bsky.feed.like");
        kinds.Clear();

        await using IAsyncEnumerator<JetstreamEvent> replay = events.GetAsyncEnumerator(cancellationToken);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(41, replay.Current.Sequence);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(42, replay.Current.Sequence);
        Assert.Equal(fingerprint, saved?.RequestFingerprint);
        Assert.Contains(TestDid, Uri.UnescapeDataString(Assert.Single(server.Connections).Query), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReplayReconnectsFromLastDeliveredSequenceAfterLiveDisconnect()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var server = new TestJetstreamServer
        {
            ArchiveRequest = context => TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                Encoding.UTF8.GetBytes(
                    """{"plannedThroughSeq":40,"sealedTipSeq":40,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""))
        };
        await server.Start(async (socket, connectionNumber, serverCancellationToken) =>
        {
            await SendText(socket, IdentityEvent(connectionNumber == 1 ? 41 : 42), serverCancellationToken);
            if (connectionNumber == 1)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, serverCancellationToken);
            }
        });
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(),
            uri: server.Uri,
            options: new JetstreamOptions { ApiKey = "test-key", UseCompression = false });
        SnapshotCheckpoint? checkpoint = null;
        await using IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(
            new SnapshotRequest { AfterSeq = 0 }, onCheckpoint: progress => checkpoint = progress,
            cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(41, replay.Current.Sequence);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(42, replay.Current.Sequence);
        Assert.Equal(41, checkpoint?.LiveAfterSeq);
        Assert.Equal(2, server.Connections.Count);
        Assert.Contains("cursor=41", server.Connections.Last().Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReplayResumesFromLiveCheckpointWithoutReplanningTheArchive()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var server = new TestJetstreamServer
        {
            ArchiveRequest = _ => throw new InvalidOperationException("Live checkpoints must not replan.")
        };
        await server.Start(async (socket, _, serverCancellationToken) =>
        {
            await SendText(socket, IdentityEvent(41), serverCancellationToken);
            await SendText(socket, IdentityEvent(42), serverCancellationToken);
        });
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(),
            uri: server.Uri,
            options: new JetstreamOptions { ApiKey = "test-key", UseCompression = false });
        await using IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(
            new SnapshotRequest { AfterSeq = 0 },
            new SnapshotCheckpoint
            {
                PlanAfterSeq = 0,
                SealedTipSeq = 40,
                LiveAfterSeq = 41,
                RequestFingerprint = new SnapshotRequest { AfterSeq = 0 }.Fingerprint(server.Uri)
            },
            cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(42, replay.Current.Sequence);
        Assert.Contains("cursor=41", Assert.Single(server.Connections).Query, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(4)]
    [InlineData(2048)]
    public async Task ReplayOverflowDrainsBufferedEventsAndReconnectsWithoutSkippingSequences(int? configuredCapacity)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        int capacity = configuredCapacity ?? 1024;
        long lastBuffered = 41 + capacity;
        long lastEvent = lastBuffered + 1;
        TaskCompletionSource burst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Debug));
        using var server = new TestJetstreamServer
        {
            ArchiveRequest = context => TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                Encoding.UTF8.GetBytes(
                    """{"plannedThroughSeq":40,"sealedTipSeq":40,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""))
        };
        await server.Start(async (socket, connection, token) =>
        {
            if (connection == 1)
            {
                await SendText(socket, IdentityEvent(41), token);
                await burst.Task.WaitAsync(token);
            }

            for (long sequence = connection == 1 ? 42 : lastBuffered; sequence <= lastEvent; sequence++)
            {
                await SendText(socket, IdentityEvent(sequence), token);
            }
        });
        JetstreamOptions options = new() { ApiKey = "test-key", UseCompression = false, LoggerFactory = loggerFactory };
        if (configuredCapacity is int configured)
        {
            options = options with { ReplayLiveBufferCapacity = configured };
        }

        await using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri, options: options);
        SnapshotRequest request = new() { AfterSeq = 0 };
        SnapshotCheckpoint? checkpoint = null;
        await using IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(
            request, onCheckpoint: progress => checkpoint = progress,
            cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(41, replay.Current.Sequence);
        Assert.Null(checkpoint?.LiveAfterSeq);

        // Stop consuming until the bounded channel has actually overflowed, rather than relying on a timing delay.
        burst.SetResult();
        await logs.WaitForEntryAsync(entry => entry.EventId == 42 &&
            entry.Message.Contains("Buffer overflow", StringComparison.Ordinal), cancellationToken);

        for (long sequence = 42; sequence <= lastEvent; sequence++)
        {
            Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
            Assert.Equal(sequence, replay.Current.Sequence);
            Assert.Equal(sequence - 1, checkpoint?.LiveAfterSeq);
            Assert.Equal(40, checkpoint?.SealedTipSeq);
            Assert.Equal(request.Fingerprint(server.Uri), checkpoint?.RequestFingerprint);
            Assert.Equal(0, checkpoint?.PlanAfterSeq);
            Assert.Null(checkpoint?.ReplayAfterSeq);
            Assert.Null(checkpoint?.SegmentName);
            Assert.Null(checkpoint?.SegmentChecksum);
            Assert.Equal(0, checkpoint?.NextBlockIndex);
            Assert.Equal(0, checkpoint?.NextByteOffset);
        }

        Assert.Equal(2, server.Connections.Count);
        Assert.Contains($"cursor={lastBuffered}", server.Connections.Last().Query, StringComparison.Ordinal);
        RecordedLogEntry overflow = Assert.Single(logs.Entries, entry => entry.EventId == 42);
        Assert.Contains("Buffer overflow", overflow.Message, StringComparison.Ordinal);
        Assert.Contains($"buffered events {capacity}, capacity {capacity}", overflow.Message, StringComparison.Ordinal);
        Assert.Contains($"last received sequence {lastEvent}", overflow.Message, StringComparison.Ordinal);
        Assert.IsType<IOException>(overflow.Exception);
        Assert.DoesNotContain("test-key", overflow.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level == LogLevel.Error);
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(3, false)]
    [InlineData(3, true)]
    public async Task ReplayCapacityBoundaryAndFullBufferCleanupWaitForPendingParsers(int capacity, bool cancel)
    {
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        CancellationToken token = cancellation.Token;
        PausedTaskScheduler scheduler = new();
        TaskCompletionSource burst = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Debug));
        using var server = new TestJetstreamServer
        {
            ArchiveRequest = context => TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                Encoding.UTF8.GetBytes(
                    """{"plannedThroughSeq":40,"sealedTipSeq":40,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""))
        };
        await server.Start(async (socket, _, serverToken) =>
        {
            await SendText(socket, IdentityEvent(41), serverToken);
            await burst.Task.WaitAsync(serverToken);
            for (long sequence = 42; sequence <= 43 + capacity; sequence++)
            {
                await SendText(socket, IdentityEvent(sequence), serverToken);
            }
        });
        JetstreamOptions options = new()
        {
            ApiKey = "test-key",
            UseCompression = false,
            LoggerFactory = loggerFactory,
            ReplayLiveBufferCapacity = capacity,
            TaskFactory = new TaskFactory(scheduler)
        };
        await using var jetstream = new AtProtoJetstream(new LocalHttpClientFactory(), uri: server.Uri, options: options);
        SnapshotCheckpoint? checkpoint = null;
        IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(new SnapshotRequest(),
            onCheckpoint: progress => checkpoint = progress, cancellationToken: token).GetAsyncEnumerator(token);
        Task<bool> first = replay.MoveNextAsync().AsTask();
        try
        {
            await scheduler.Scheduled.WaitAsync(TimeSpan.FromSeconds(30), token);
            scheduler.RunNext();
            Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(30), token));
            Assert.Equal(41, replay.Current.Sequence);
            burst.SetResult();

            for (int index = 0; index < capacity; index++)
            {
                await scheduler.WaitForPendingAsync(token);
                scheduler.RunNext();
            }

            // Scheduling the next parser proves the preceding parser released its single slot.
            await scheduler.WaitForPendingAsync(token);
            Assert.DoesNotContain(logs.Entries, entry => entry.EventId == 42);
            Assert.Null(checkpoint?.LiveAfterSeq);

            options = options with { ReplayLiveBufferCapacity = capacity + 1 };
            Assert.Equal(capacity + 1, options.ReplayLiveBufferCapacity);
            Assert.Equal(capacity, jetstream.Options.ReplayLiveBufferCapacity);
            scheduler.RunNext();
            await logs.WaitForEntryAsync(entry => entry.EventId == 42, token);
            RecordedLogEntry overflow = Assert.Single(logs.Entries, entry => entry.EventId == 42);
            Assert.Contains("Buffer overflow", overflow.Message, StringComparison.Ordinal);
            Assert.Contains($"buffered events {capacity}, capacity {capacity}", overflow.Message, StringComparison.Ordinal);
            Assert.Contains($"last received sequence {42 + capacity}", overflow.Message, StringComparison.Ordinal);

            await scheduler.WaitForPendingAsync(token);
            if (cancel)
            {
                await cancellation.CancelAsync();
            }

            Task cleanup = replay.DisposeAsync().AsTask();
            await logs.WaitForEntryAsync(entry => entry.EventId == 45, TestContext.Current.CancellationToken);
            Assert.False(cleanup.IsCompleted);
            scheduler.RunPending();
            await cleanup.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            Assert.Null(checkpoint?.LiveAfterSeq);
            Assert.Single(server.Connections);
            Assert.DoesNotContain(logs.Entries, entry => entry.Level == LogLevel.Error);
        }
        finally
        {
            await cancellation.CancelAsync();
            scheduler.RunPending();
            try
            {
                await first.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }

            await replay.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemoteCloseDrainsTheLastScheduledParserBeforeReplayReconnects(bool abort)
    {
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        CancellationToken cancellationToken = cancellation.Token;
        PausedTaskScheduler scheduler = new();
        TaskCompletionSource disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Debug));
        using var server = new TestJetstreamServer
        {
            ArchiveRequest = context => TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                Encoding.UTF8.GetBytes(
                    """{"plannedThroughSeq":40,"sealedTipSeq":40,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""))
        };
        await server.Start(async (socket, connection, token) =>
        {
            await SendText(socket, IdentityEvent(41), token);
            if (connection == 1)
            {
                await scheduler.Scheduled.WaitAsync(token);
                if (abort)
                {
                    socket.Abort();
                }
                else
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Remote close", token);
                }

                disconnected.TrySetResult();
            }
            else
            {
                await SendText(socket, IdentityEvent(42), token);
            }
        });
        await using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions
            {
                ApiKey = "test-key",
                UseCompression = false,
                LoggerFactory = loggerFactory,
                TaskFactory = new TaskFactory(scheduler)
            });
        IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(
            new SnapshotRequest(), cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Task<bool> first = replay.MoveNextAsync().AsTask();
        Task<bool> pending = first;
        try
        {
            await disconnected.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            if (abort)
            {
                await logs.WaitForEntryAsync(entry => entry.EventId == 3, cancellationToken);
            }

            scheduler.RunPending();
            await scheduler.RunUntilCompletedAsync(first, cancellationToken);

            Assert.True(await first.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
            Assert.Equal(41, replay.Current.Sequence);
            int bufferedEventConnectionCount = server.Connections.Count;
            pending = replay.MoveNextAsync().AsTask();
            await server.WaitForConnectionsAsync(2, cancellationToken);
            await scheduler.RunUntilCompletedAsync(pending, cancellationToken);

            Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
            Assert.Equal(42, replay.Current.Sequence);
            Assert.Equal(1, bufferedEventConnectionCount);
            Assert.Contains("cursor=41", server.Connections.Last().Query, StringComparison.Ordinal);
            Assert.Contains(logs.Entries, entry => entry.EventId == 42 &&
                entry.Message.Contains(abort ? "Transport" : "Remote close", StringComparison.Ordinal));
        }
        finally
        {
            await cancellation.CancelAsync();
            scheduler.RunPending();
            try
            {
                await pending.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
                // Cancellation must finish the pending read before the enumerator can be disposed.
            }

            await replay.DisposeAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReplayReportsQueuedServerErrorInsteadOfTheFollowingDisconnect(bool abort)
    {
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        CancellationToken token = cancellation.Token;
        PausedTaskScheduler scheduler = new();
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Debug));
        using var server = new TestJetstreamServer
        {
            ArchiveRequest = context => TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                Encoding.UTF8.GetBytes(
                    """{"plannedThroughSeq":40,"sealedTipSeq":40,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""))
        };
        await server.Start(async (socket, connection, serverToken) =>
        {
            if (connection == 1)
            {
                await SendText(socket, """{"$type":"error","error":"ConsumerTooSlow","message":"too slow"}""", serverToken);
                await scheduler.Scheduled.WaitAsync(serverToken);
                if (abort)
                {
                    socket.Abort();
                }
                else
                {
                    await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "Server error", serverToken);
                }
            }
            else
            {
                await SendText(socket, IdentityEvent(41), serverToken);
            }
        });
        await using var jetstream = new AtProtoJetstream(httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions
            {
                ApiKey = "test-key",
                UseCompression = false,
                LoggerFactory = loggerFactory,
                TaskFactory = new TaskFactory(scheduler)
            });
        IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(new SnapshotRequest(),
            cancellationToken: token).GetAsyncEnumerator(token);
        Task<bool> pending = replay.MoveNextAsync().AsTask();
        try
        {
            await logs.WaitForEntryAsync(entry => entry.EventId == 5 &&
                entry.Message.Contains(abort ? "Aborted" : "Closed", StringComparison.Ordinal), token);
            scheduler.RunPending();
            await server.WaitForConnectionsAsync(2, token);
            await scheduler.WaitForPendingAsync(token);
            scheduler.RunPending();
            Assert.True(await pending.WaitAsync(TimeSpan.FromSeconds(30), token));
            Assert.Equal(41, replay.Current.Sequence);
            RecordedLogEntry ended = Assert.Single(logs.Entries, entry => entry.EventId == 42);
            Assert.Contains("Server error", ended.Message, StringComparison.Ordinal);
            Assert.Contains("too slow", Assert.IsType<IOException>(ended.Exception).Message, StringComparison.Ordinal);
            RecordedLogEntry recovery = Assert.Single(logs.Entries, entry => entry.EventId == 44);
            Assert.Contains("too slow", Assert.IsType<IOException>(recovery.Exception).Message, StringComparison.Ordinal);
        }
        finally
        {
            await cancellation.CancelAsync();
            scheduler.RunPending();
            try
            {
                await pending.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
            }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            {
            }

            await replay.DisposeAsync();
        }
    }

    [Theory]
    [InlineData("Closed")]
    [InlineData("Disposed")]
    [InlineData("Cancelled")]
    public async Task CloseReplyRechecksTheSocketAfterWaitingForTheSendSlot(string cleanup)
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using CancellationTokenSource connectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        TaskCompletionSource close = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Debug));
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, _, token) =>
        {
            await close.Task.WaitAsync(token);
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Remote close", token);
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        });
        using var jetstream = new AtProtoJetstream(uri: server.Uri,
            options: new JetstreamOptions { UseCompression = false, LoggerFactory = loggerFactory });
        using var httpClient = new HttpClient();
        await jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: connectionCancellation.Token);
        ClientWebSocket client = GetField<ClientWebSocket>(jetstream, "_client");
        SemaphoreSlim send = GetField<SemaphoreSlim>(jetstream, "_sendSemaphore");
        Task receiver = GetField<Task>(jetstream, "_receiveLoopTask");
        TaskCompletionSource<Task> replying = new(TaskCreationOptions.RunContinuationsAsynchronously);
        jetstream.CloseReplyWaiting = wait => replying.TrySetResult(wait);
        await send.WaitAsync(cancellationToken);
        try
        {
            close.SetResult();
            Task sendWait = await replying.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            Assert.False(sendWait.IsCompleted);
            Assert.Equal(WebSocketState.CloseReceived, client.State);
            // Force the competing cleanup to win while ReceiveLoop is waiting to reply.
            if (cleanup == "Disposed")
            {
                jetstream.Dispose();
            }
            else if (cleanup == "Closed")
            {
                await client.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Concurrent close", cancellationToken);
                Assert.Equal(WebSocketState.Closed, client.State);
            }
            else
            {
                await connectionCancellation.CancelAsync();
            }
        }
        finally
        {
            send.Release();
        }

        await receiver.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        await jetstream.DisposeAsync();
        Assert.DoesNotContain(logs.Entries, entry => entry.Level == LogLevel.Error);
        Assert.DoesNotContain(logs.Entries, entry => entry.Exception is ObjectDisposedException or WebSocketException);
    }

    [Fact]
    public async Task ReplayCancellationDuringCleanupStillFinishesTheBoundedClose()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using CancellationTokenSource replayCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Debug));
        using var server = new TestJetstreamServer
        {
            HoldCloseResponse = true,
            ArchiveRequest = context => TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                Encoding.UTF8.GetBytes(
                    """{"plannedThroughSeq":40,"sealedTipSeq":40,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""))
        };
        await server.Start((socket, _, token) => SendText(socket, IdentityEvent(41), token));
        await using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions
            {
                ApiKey = "test-key",
                UseCompression = false,
                LoggerFactory = loggerFactory,
                CloseTimeout = TimeSpan.FromSeconds(1)
            });
        SnapshotCheckpoint? checkpoint = null;
        IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(
            new SnapshotRequest(), onCheckpoint: progress => checkpoint = progress,
            cancellationToken: replayCancellation.Token).GetAsyncEnumerator(replayCancellation.Token);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(41, replay.Current.Sequence);
        Task cleanup = replay.DisposeAsync().AsTask();
        await server.CloseReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        await replayCancellation.CancelAsync();
        await cleanup.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Assert.Null(checkpoint?.LiveAfterSeq);
        Assert.Single(server.Connections);
        Assert.Contains(logs.Entries, entry => entry.EventId == 25);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level == LogLevel.Error);
    }

    [Fact]
    public async Task AsyncDisposalDoesNotAllowANewConnectionToKeepTheReceiveLoopAlive()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs).SetMinimumLevel(LogLevel.Debug));
        using var server = new TestJetstreamServer { HoldCloseResponse = true };
        await server.Start((_, _, _) => Task.CompletedTask);
        await using var jetstream = new AtProtoJetstream(uri: server.Uri,
            options: new JetstreamOptions
            {
                UseCompression = false,
                CloseTimeout = TimeSpan.FromSeconds(1),
                LoggerFactory = loggerFactory
            });
        using var httpClient = new HttpClient();
        await jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: cancellationToken);
        Task disposal = jetstream.DisposeAsync().AsTask();
        await server.CloseReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        await Assert.ThrowsAsync<ObjectDisposedException>(() =>
            jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: cancellationToken));
        await disposal.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Single(server.Connections);
        Assert.True(GetField<Task>(jetstream, "_receiveLoopTask").IsCompleted);
        Assert.Contains(logs.Entries, entry => entry.EventId == 25);
        Assert.DoesNotContain(logs.Entries, entry => entry.Level == LogLevel.Error);
    }

    [Fact]
    public async Task ReplayResumesFallbackArchiveWithOriginalRequestIdentity()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        int plans = 0;
        using var server = new TestJetstreamServer
        {
            ArchiveRequest = context =>
            {
                Interlocked.Increment(ref plans);
                return TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                    Encoding.UTF8.GetBytes(
                        """{"plannedThroughSeq":50,"sealedTipSeq":50,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""));
            }
        };
        await server.Start(async (socket, _, token) =>
        {
            await SendText(socket, IdentityEvent(51), token);
            await SendText(socket, IdentityEvent(52), token);
        });
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions { ApiKey = "test-key", UseCompression = false });
        SnapshotRequest original = new() { AfterSeq = 0, BeforeSeq = 40 };
        SnapshotCheckpoint checkpoint = new()
        {
            PlanAfterSeq = 25,
            SealedTipSeq = 50,
            ReplayAfterSeq = 25,
            RequestFingerprint = original.Fingerprint(server.Uri)
        };
        SnapshotCheckpoint? saved = null;
        await using IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(
            original, checkpoint, progress => saved = progress,
            cancellationToken).GetAsyncEnumerator(cancellationToken);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(51, replay.Current.Sequence);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(1, plans);
        Assert.Equal(original.Fingerprint(server.Uri), saved?.RequestFingerprint);
        Assert.Equal(25, saved?.ReplayAfterSeq);
        Assert.Equal(51, saved?.LiveAfterSeq);
        Assert.Contains("cursor=50", Assert.Single(server.Connections).Query, StringComparison.Ordinal);
        SnapshotCheckpoint liveCheckpoint = Assert.IsType<SnapshotCheckpoint>(saved);
        Assert.Throws<ArgumentException>(() => jetstream.ReplayAsync(
            original, liveCheckpoint with { ReplayAfterSeq = null }, cancellationToken: cancellationToken));
        await using IAsyncEnumerator<JetstreamEvent> resumed = jetstream.ReplayAsync(
            original, liveCheckpoint, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Assert.True(await resumed.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(52, resumed.Current.Sequence);
        Assert.Equal(1, plans);
        Assert.Contains("cursor=51", server.Connections.Last().Query, StringComparison.Ordinal);
        Assert.Throws<ArgumentException>(() => jetstream.ReplayAsync(
            original with { BeforeSeq = 41 }, checkpoint, cancellationToken: cancellationToken));
    }

    [Fact]
    public async Task ReplayRetriesTransientUpgradeFailure()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var server = new TestJetstreamServer
        {
            ArchiveRequest = context => TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                Encoding.UTF8.GetBytes(
                    """{"plannedThroughSeq":40,"sealedTipSeq":40,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}""")),
            RefuseWith = (_, attempt) => attempt == 1
                ? (HttpStatusCode.ServiceUnavailable, """{"error":"Unavailable"}""") : null
        };
        await server.Start((socket, _, token) => SendText(socket, IdentityEvent(41), token));
        using var jetstream = new AtProtoJetstream(
            httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions { ApiKey = "test-key", UseCompression = false });
        await using IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(
            new SnapshotRequest { AfterSeq = 0 }, cancellationToken: cancellationToken).GetAsyncEnumerator(cancellationToken);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), cancellationToken));
        Assert.Equal(41, replay.Current.Sequence);
        Assert.Single(server.Connections);
    }

    [Fact]
    public async Task AnUncompressedV2EventIsDelivered()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using var server = new TestJetstreamServer();

        await server.Start(async (webSocket, connectionNumber, serverCancellationToken) =>
        {
            await SendText(webSocket, IdentityEvent(12), serverCancellationToken);
        });

        TaskCompletionSource<AtJetstreamEvent> recordReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using var jetstream = new AtProtoJetstream(
            uri: server.Uri,
            options: new JetstreamOptions { UseCompression = false });

        jetstream.KindFilter = [JetStreamEventKind.Identity];
        jetstream.RecordReceived += (sender, e) => recordReceived.TrySetResult(e.ParsedEvent);

        using var httpClient = new HttpClient();

        await jetstream.ConnectAsync(uri: server.Uri, cursor: 3, httpClient: httpClient, cancellationToken: cancellationToken);

        AtJetstreamEvent received = await recordReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        JetstreamIdentityEvent identityEvent = Assert.IsType<JetstreamIdentityEvent>(received);
        Assert.Equal(12, identityEvent.Sequence);
        Assert.Equal(12, jetstream.LastSequence);

        TestJetstreamServer.Connection connection = Assert.Single(server.Connections);
        Assert.Equal("/xrpc/network.bsky.jetstream.subscribeEvents", connection.Path);
        Assert.Equal(SubProtocol, connection.SubProtocol);
        Assert.Contains("kinds=identity", connection.Query, StringComparison.Ordinal);
        Assert.Contains("cursor=3", connection.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("compress", connection.Query, StringComparison.Ordinal);
        Assert.DoesNotContain("zstdDictionary", connection.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ACompressedV2EventIsDecompressedWithTheDictionaryTheServerServes()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        byte[] dictionary = new JetstreamOptions().Dictionary!;
        uint dictionaryId = BitConverter.ToUInt32(dictionary, 4);

        using var server = new TestJetstreamServer { Dictionary = dictionary };

        await server.Start(async (webSocket, connectionNumber, serverCancellationToken) =>
        {
            using var compressor = new Compressor();
            compressor.LoadDictionary(dictionary);

            await webSocket.SendAsync(
                compressor.Wrap(Encoding.UTF8.GetBytes(IdentityEvent(7))).ToArray(),
                WebSocketMessageType.Binary,
                endOfMessage: true,
                serverCancellationToken);
        });

        TaskCompletionSource<AtJetstreamEvent> recordReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using var jetstream = new AtProtoJetstream(uri: server.Uri);

        jetstream.RecordReceived += (sender, e) => recordReceived.TrySetResult(e.ParsedEvent);

        using var httpClient = new HttpClient();

        await jetstream.ConnectAsync(uri: server.Uri, cursor: null, httpClient: httpClient, cancellationToken: cancellationToken);

        AtJetstreamEvent received = await recordReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Assert.Equal(7, received.Sequence);

        TestJetstreamServer.Connection connection = Assert.Single(server.Connections);
        Assert.Contains(string.Create(CultureInfo.InvariantCulture, $"zstdDictionary={dictionaryId}"), connection.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ARefusedConnectionThrowsWithTheServersError()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using var server = new TestJetstreamServer
        {
            RefuseWith = (_, _) => (HttpStatusCode.BadRequest, """{"error":"CursorTooOld","message":"cursor 1 below lookback floor"}""")
        };

        await server.Start((webSocket, connectionNumber, serverCancellationToken) => Task.CompletedTask);

        using var jetstream = new AtProtoJetstream(
            uri: server.Uri,
            options: new JetstreamOptions { UseCompression = false });

        using var httpClient = new HttpClient();

        JetstreamConnectionException exception = await Assert.ThrowsAsync<JetstreamConnectionException>(
            () => jetstream.ConnectAsync(uri: server.Uri, cursor: 1, httpClient: httpClient, cancellationToken: cancellationToken));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.NotNull(exception.ErrorDetail);
        Assert.Equal("CursorTooOld", exception.ErrorDetail.Error);
        Assert.Equal("cursor 1 below lookback floor", exception.ErrorDetail.Message);
        Assert.False(jetstream.IsConnected);
    }

    [Fact]
    public async Task AnOutdatedDictionaryIsDownloadedAgainAndTheConnectionRetried()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        byte[] dictionary = new JetstreamOptions().Dictionary!;

        using var server = new TestJetstreamServer
        {
            Dictionary = dictionary,
            RefuseWith = (_, upgradeAttempt) => upgradeAttempt == 1
                ? (HttpStatusCode.BadRequest, """{"error":"UnknownZstdDictionary","message":"current dictionary id is 1"}""")
                : null
        };

        await server.Start((webSocket, connectionNumber, serverCancellationToken) => Task.CompletedTask);

        using var jetstream = new AtProtoJetstream(uri: server.Uri);

        using var httpClient = new HttpClient();

        await jetstream.ConnectAsync(uri: server.Uri, cursor: null, httpClient: httpClient, cancellationToken: cancellationToken);

        Assert.True(jetstream.IsConnected);
        Assert.Equal(2, server.DictionaryRequests);
    }

    [Fact]
    public async Task AReplacedReceiveLoopRemovesLateMessageMetricState()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        TaskCompletionSource sendMessage = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource measurementStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource messageDelivered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource replacementOpened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<WebSocketState> stateChanges = new();
        using ManualResetEventSlim releaseMeasurement = new(false);
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, connectionNumber, token) =>
        {
            if (connectionNumber == 1)
            {
                await sendMessage.Task.WaitAsync(token);
                await SendText(socket, IdentityEvent(100), token);
            }
        });
        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meterListener) =>
        {
            if (instrument.Meter.Scope == meterFactory && instrument.Name == "idunno.atproto.jetstream.total.messages")
            {
                meterListener.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((_, _, _, _) =>
        {
            measurementStarted.TrySetResult();
            Assert.True(releaseMeasurement.Wait(TimeSpan.FromSeconds(30), cancellationToken));
        });
        listener.Start();
        using var jetstream = new AtProtoJetstream(uri: server.Uri, options: new JetstreamOptions
        {
            UseCompression = false,
            MeterFactory = meterFactory
        });
        using var closedCollector = new MetricCollector<long>(
            meterFactory, JetstreamMetrics.MeterName, "idunno.atproto.jetstream.total.connections_closed");
        using var httpClient = new HttpClient();
        jetstream.MessageReceived += (_, _) => messageDelivered.TrySetResult();
        await jetstream.ConnectAsync(uri: server.Uri, cursor: null, httpClient: httpClient, cancellationToken: cancellationToken);
        Task originalReceiver = GetField<Task>(jetstream, "_receiveLoopTask");
        jetstream.ConnectionStateChanged += (_, e) =>
        {
            stateChanges.Enqueue(e.State);
            if (e.State == WebSocketState.Open)
            {
                replacementOpened.TrySetResult();
            }
        };

        try
        {
            sendMessage.SetResult();
            await measurementStarted.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
            // Hold the old loop before it stores the message timestamp until replacement has removed its metric state.
            jetstream.DidFilter = [new Did(TestDid)];
            await replacementOpened.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        }
        finally
        {
            releaseMeasurement.Set();
        }

        await messageDelivered.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        JetstreamMetrics metrics = (JetstreamMetrics)typeof(AtProtoJetstream)
            .GetField("_metrics", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(jetstream)!;
        var timestamps = (ConcurrentDictionary<object, long>)typeof(JetstreamMetrics)
            .GetField("_lastMessageTimestamps", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(metrics)!;

        await originalReceiver.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        Assert.Empty(timestamps);
        Assert.Equal(1, closedCollector.GetMeasurementSnapshot().Sum(measurement => measurement.Value));
        Assert.DoesNotContain(WebSocketState.Aborted, stateChanges);
        Assert.DoesNotContain(WebSocketState.Closed, stateChanges);
    }

    [Fact]
    public async Task AbortingAReplacedConnectionDecrementsActiveConnectionMetrics()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using var server = new TestJetstreamServer { HoldCloseResponse = true };
        await server.Start((_, _, _) => Task.CompletedTask);

        using ServiceProvider services = new ServiceCollection().AddMetrics().BuildServiceProvider();
        IMeterFactory meterFactory = services.GetRequiredService<IMeterFactory>();
        using var activeCollector = new MetricCollector<long>(
            meterFactory,
            JetstreamMetrics.MeterName,
            "idunno.atproto.jetstream.connections.active");
        using var closedCollector = new MetricCollector<long>(
            meterFactory,
            JetstreamMetrics.MeterName,
            "idunno.atproto.jetstream.total.connections_closed");
        using CancellationTokenSource connectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var jetstream = new AtProtoJetstream(
            uri: server.Uri,
            options: new JetstreamOptions
            {
                MeterFactory = meterFactory,
                UseCompression = false,
                CloseTimeout = TimeSpan.FromMinutes(1)
            });
        using var httpClient = new HttpClient();

        await jetstream.ConnectAsync(
            uri: server.Uri,
            cursor: null,
            httpClient: httpClient,
            cancellationToken: connectionCancellation.Token);

        Task originalReceiver = GetField<Task>(jetstream, "_receiveLoopTask");
        jetstream.DidFilter = [new Did(TestDid)];

        await server.CloseReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        await connectionCancellation.CancelAsync();

        await originalReceiver.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        SemaphoreSlim connections = GetField<SemaphoreSlim>(jetstream, "_connectSemaphore");
        await connections.WaitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
        connections.Release();

        Assert.Equal(1, closedCollector.GetMeasurementSnapshot().Sum(measurement => measurement.Value));
        Assert.Equal(0, activeCollector.GetMeasurementSnapshot().Sum(measurement => measurement.Value));
    }

    [Fact]
    public async Task ChangingAFilterReconnectsFromTheLastSequenceWithoutRedeliveringIt()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using var server = new TestJetstreamServer();

        await server.Start(async (webSocket, connectionNumber, serverCancellationToken) =>
        {
            if (connectionNumber == 1)
            {
                await SendText(webSocket, IdentityEvent(100), serverCancellationToken);
            }
            else
            {
                // The cursor is inclusive, so the server sends the event the cursor names again.
                await SendText(webSocket, IdentityEvent(100), serverCancellationToken);
                await SendText(webSocket, IdentityEvent(101), serverCancellationToken);
            }
        });

        ConcurrentQueue<long?> sequences = new();
        ConcurrentQueue<WebSocketState> stateChanges = new();
        TaskCompletionSource firstReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource secondReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using var jetstream = new AtProtoJetstream(
            uri: server.Uri,
            options: new JetstreamOptions { UseCompression = false, MaximumConcurrentMessageParsers = 1 });

        jetstream.RecordReceived += (sender, e) =>
        {
            sequences.Enqueue(e.ParsedEvent.Sequence);

            if (e.ParsedEvent.Sequence == 100)
            {
                firstReceived.TrySetResult();
            }
            else if (e.ParsedEvent.Sequence == 101)
            {
                secondReceived.TrySetResult();
            }
        };

        using var httpClient = new HttpClient();

        await jetstream.ConnectAsync(uri: server.Uri, cursor: null, httpClient: httpClient, cancellationToken: cancellationToken);

        await firstReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        jetstream.ConnectionStateChanged += (sender, e) => stateChanges.Enqueue(e.State);

        jetstream.DidFilter = [new Did(TestDid)];

        await secondReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Assert.Equal([100, 101], sequences);
        Assert.True(jetstream.IsConnected);
        Assert.Equal(101, jetstream.LastSequence);

        Assert.Equal(2, server.Connections.Count);
        TestJetstreamServer.Connection reconnection = server.Connections.Last();
        Assert.Contains("cursor=100", reconnection.Query, StringComparison.Ordinal);
        Assert.Contains("dids=did%3aplc%3ag6ylltenitt4tp27bpwalh7b", reconnection.Query, StringComparison.OrdinalIgnoreCase);

        // The replaced connection is not reported as a disconnection, only the connection which replaced it.
        Assert.DoesNotContain(WebSocketState.Aborted, stateChanges);
        Assert.Contains(WebSocketState.Open, stateChanges);
    }

    [Fact]
    public async Task ClosingWhilstAFilterChangeIsReconnectingLeavesTheJetstreamDisconnected()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        byte[] dictionary = new JetstreamOptions().Dictionary!;

        TaskCompletionSource reconnecting = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseReconnection = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using var server = new TestJetstreamServer
        {
            Dictionary = dictionary,
            BeforeUpgrade = async upgradeNumber =>
            {
                // The first upgrade belongs to the initial connection, which must be allowed to complete.
                if (upgradeNumber == 2)
                {
                    reconnecting.TrySetResult();
                    await releaseReconnection.Task;
                }
            }
        };

        await server.Start((webSocket, connectionNumber, serverCancellationToken) => Task.CompletedTask);

        using var jetstream = new AtProtoJetstream(uri: server.Uri);

        using var httpClient = new HttpClient();

        await jetstream.ConnectAsync(uri: server.Uri, cursor: null, httpClient: httpClient, cancellationToken: cancellationToken);

        Assert.True(jetstream.IsConnected);

        TaskCompletionSource replacementOpened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        bool closeRequested = false;

        jetstream.ConnectionStateChanged += (sender, e) =>
        {
            if (closeRequested && e.State == WebSocketState.Open)
            {
                replacementOpened.TrySetResult();
            }
        };

        // Changing a filter reconnects away from the caller, so this leaves a reconnection part way through replacing
        // the socket, held at the upgrade of the replacement it has yet to install.
        jetstream.DidFilter = [new Did(TestDid)];

        await reconnecting.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        closeRequested = true;

        Task close = jetstream.CloseAsync(cancellationToken: cancellationToken);

        // The close cannot complete until the reconnection has finished installing its replacement socket, so releasing
        // it here is what lets the close find that replacement rather than the socket the reconnection replaced.
        releaseReconnection.TrySetResult();

        await close.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        // Waited for so the assertion is made once the reconnection has installed its replacement, rather than before
        // it gets that far, which would pass whether or not the close covered the replacement.
        await replacementOpened.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Assert.False(jetstream.IsConnected);
    }

    [Fact]
    public async Task ConnectingToADifferentServerDiscardsTheSequenceThePreviousServerIssued()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using var firstServer = new TestJetstreamServer();
        using var secondServer = new TestJetstreamServer();

        await firstServer.Start(async (webSocket, connectionNumber, serverCancellationToken) =>
        {
            await SendText(webSocket, IdentityEvent(100), serverCancellationToken);
        });

        await secondServer.Start((webSocket, connectionNumber, serverCancellationToken) => Task.CompletedTask);

        TaskCompletionSource firstReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource reconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using var jetstream = new AtProtoJetstream(
            uri: firstServer.Uri,
            options: new JetstreamOptions { UseCompression = false, MaximumConcurrentMessageParsers = 1 });

        jetstream.RecordReceived += (sender, e) => firstReceived.TrySetResult();

        using var httpClient = new HttpClient();

        await jetstream.ConnectAsync(uri: firstServer.Uri, cursor: null, httpClient: httpClient, cancellationToken: cancellationToken);

        await firstReceived.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Assert.Equal(100, jetstream.LastSequence);

        await jetstream.CloseAsync(cancellationToken: cancellationToken);

        await jetstream.ConnectAsync(uri: secondServer.Uri, cursor: null, httpClient: httpClient, cancellationToken: cancellationToken);

        Assert.Null(jetstream.LastSequence);

        jetstream.ConnectionStateChanged += (sender, e) =>
        {
            if (e.State == WebSocketState.Open)
            {
                reconnected.TrySetResult();
            }
        };

        jetstream.DidFilter = [new Did(TestDid)];

        await reconnected.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        // The reconnection must not resume from a cursor the first server issued, which the second knows nothing about.
        TestJetstreamServer.Connection reconnection = secondServer.Connections.Last();
        Assert.DoesNotContain("cursor=", reconnection.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectingToADifferentServerDownloadsThatServersDictionary()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        byte[] dictionary = new JetstreamOptions().Dictionary!;

        using var firstServer = new TestJetstreamServer { Dictionary = dictionary };
        using var secondServer = new TestJetstreamServer { Dictionary = dictionary };

        static Task Silent(WebSocket webSocket, int connectionNumber, CancellationToken cancellationToken) => Task.CompletedTask;

        await firstServer.Start(Silent);
        await secondServer.Start(Silent);

        using var jetstream = new AtProtoJetstream(uri: firstServer.Uri);

        using var httpClient = new HttpClient();

        await jetstream.ConnectAsync(uri: firstServer.Uri, cursor: null, httpClient: httpClient, cancellationToken: cancellationToken);

        Assert.Equal(1, firstServer.DictionaryRequests);

        await jetstream.CloseAsync(cancellationToken: cancellationToken);

        await jetstream.ConnectAsync(uri: secondServer.Uri, cursor: null, httpClient: httpClient, cancellationToken: cancellationToken);

        // A dictionary ID only means anything to the server which issued it, so the second server must be asked for its own.
        Assert.Equal(1, secondServer.DictionaryRequests);
        Assert.Equal(1, firstServer.DictionaryRequests);
    }

    [Fact]
    public async Task AFilterChangedWhilstConnectingIsAppliedOnceTheConnectionIsOpen()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        byte[] dictionary = new JetstreamOptions().Dictionary!;

        TaskCompletionSource dictionaryRequested = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource releaseDictionary = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource filteredConnection = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using var server = new TestJetstreamServer
        {
            Dictionary = dictionary,
            BeforeDictionary = async () =>
            {
                dictionaryRequested.TrySetResult();
                await releaseDictionary.Task;
            }
        };

        await server.Start((webSocket, connectionNumber, serverCancellationToken) =>
        {
            if (connectionNumber == 2)
            {
                filteredConnection.TrySetResult();
            }

            return Task.CompletedTask;
        });

        using var jetstream = new AtProtoJetstream(uri: server.Uri);

        using var httpClient = new HttpClient();

        Task connect = jetstream.ConnectAsync(uri: server.Uri, cursor: null, httpClient: httpClient, cancellationToken: cancellationToken);

        // The dictionary is fetched after the filters have been copied for the query string but before the web socket
        // is opened, so holding it there changes a filter in the window where the change would otherwise be lost.
        await dictionaryRequested.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        jetstream.DidFilter = [new Did(TestDid)];

        releaseDictionary.TrySetResult();

        await connect.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        await filteredConnection.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        TestJetstreamServer.Connection reconnection = server.Connections.Last();
        Assert.Contains("dids=did%3aplc%3ag6ylltenitt4tp27bpwalh7b", reconnection.Query, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AnErrorFrameIsRaisedAsAFault()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        using var server = new TestJetstreamServer();

        await server.Start(async (webSocket, connectionNumber, serverCancellationToken) =>
        {
            await SendText(webSocket, """{"$type":"error","error":"ConsumerTooSlow","message":"too slow"}""", serverCancellationToken);
        });

        TaskCompletionSource<FaultRaisedEventArgs> faultRaised = new(TaskCreationOptions.RunContinuationsAsynchronously);

        using var jetstream = new AtProtoJetstream(
            uri: server.Uri,
            options: new JetstreamOptions { UseCompression = false });

        jetstream.FaultRaised += (sender, e) => faultRaised.TrySetResult(e);

        using var httpClient = new HttpClient();

        await jetstream.ConnectAsync(uri: server.Uri, cursor: null, httpClient: httpClient, cancellationToken: cancellationToken);

        FaultRaisedEventArgs fault = await faultRaised.Task.WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);

        Assert.Equal("ConsumerTooSlow", fault.Error);
    }

    private static async Task SendText(WebSocket webSocket, string message, CancellationToken cancellationToken)
    {
        await webSocket.SendAsync(
            Encoding.UTF8.GetBytes(message),
            WebSocketMessageType.Text,
            endOfMessage: true,
            cancellationToken);
    }

    private static T GetField<T>(AtProtoJetstream jetstream, string name) where T : class =>
        Assert.IsType<T>(typeof(AtProtoJetstream).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(jetstream), exactMatch: false);

    [Fact]
    public async Task DisposalBeforePostConnectHandoffDoesNotInstallAnotherReceiveTask()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var release = new ManualResetEventSlim();
        TaskCompletionSource announcingOpen = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new TestJetstreamServer();
        await server.Start((_, _, _) => Task.CompletedTask);
        using var jetstream = new AtProtoJetstream(uri: server.Uri,
            options: new JetstreamOptions { UseCompression = false });
        using var httpClient = new HttpClient();
        jetstream.ConnectionStateChanged += (_, args) =>
        {
            if (args.State == WebSocketState.Open)
            {
                announcingOpen.TrySetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(30), token));
            }
        };
        Task originalReceiver = GetField<Task>(jetstream, "_receiveLoopTask");
        SemaphoreSlim parsers = GetField<SemaphoreSlim>(jetstream, "_parseSemaphore");
        await parsers.WaitAsync(token);
        Task connect = Task.Run(() => jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: token), token);
        Task? disposal = null;
        TaskCompletionSource draining = new(TaskCreationOptions.RunContinuationsAsynchronously);
        jetstream.ReceiveLoopsDraining = _ => draining.TrySetResult();
        try
        {
            await announcingOpen.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            disposal = jetstream.DisposeAsync().AsTask();
            await draining.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.Equal(WebSocketState.Closed, jetstream.State);
            Assert.False(disposal.IsCompleted);
            release.Set();
            await connect.WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.Same(originalReceiver, GetField<Task>(jetstream, "_receiveLoopTask"));
        }
        finally
        {
            release.Set();
            parsers.Release();
            if (disposal is not null)
            {
                await disposal.WaitAsync(TimeSpan.FromSeconds(30), token);
            }
        }

        await connect.WaitAsync(TimeSpan.FromSeconds(30), token);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DisposalDrainsQueuedParsersEvenWhenStateHandlersThrow(bool remoteClose)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        PausedTaskScheduler scheduler = new();
        TaskCompletionSource close = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource record = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs));
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, _, serverToken) =>
        {
            await SendText(socket, IdentityEvent(41), serverToken);
            if (remoteClose)
            {
                await close.Task.WaitAsync(serverToken);
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, serverToken);
            }
        });
        await using var jetstream = new AtProtoJetstream(uri: server.Uri, options: new JetstreamOptions
        {
            UseCompression = false,
            TaskFactory = new TaskFactory(scheduler),
            LoggerFactory = loggerFactory
        });
        using var httpClient = new HttpClient();
        jetstream.RecordReceived += (_, _) => record.TrySetResult();
        jetstream.ConnectionStateChanged += (_, args) =>
        {
            if (args.State == WebSocketState.Closed)
            {
                throw new InvalidOperationException("State handler failure");
            }
        };
        await jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: token);
        await scheduler.Scheduled.WaitAsync(TimeSpan.FromSeconds(30), token);
        if (remoteClose)
        {
            close.SetResult();
            Task receiver = GetField<Task>(jetstream, "_receiveLoopTask");
            await Assert.ThrowsAsync<InvalidOperationException>(() => receiver.WaitAsync(TimeSpan.FromSeconds(30), token));
        }

        Task disposal = jetstream.DisposeAsync().AsTask();
        try
        {
            await logs.WaitForEntryAsync(entry => entry.EventId == 2, token);
            Assert.False(disposal.IsCompleted);
        }
        finally
        {
            scheduler.RunPending();
        }

        await disposal.WaitAsync(TimeSpan.FromSeconds(30), token);
        Assert.True(record.Task.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task SameSocketCloseCannotOvertakeCollectedConnectNotifications()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var release = new ManualResetEventSlim();
        TaskCompletionSource announcingNone = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new TestJetstreamServer();
        await server.Start((_, _, _) => Task.CompletedTask);
        using var jetstream = new PausedConnectStateJetstream(server.Uri, announcingNone, release);
        using var httpClient = new HttpClient();
        await jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: token);
        Task initialReceiver = GetField<Task>(jetstream, "_receiveLoopTask");
        await jetstream.CloseAsync(cancellationToken: token);
        await initialReceiver.WaitAsync(TimeSpan.FromSeconds(30), token);
        ConcurrentQueue<WebSocketState> states = new();
        jetstream.ConnectionStateChanged += (_, args) => states.Enqueue(args.State);
        Task connect = Task.Run(() => jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: token), token);
        try
        {
            await announcingNone.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            await jetstream.CloseAsync(cancellationToken: token).WaitAsync(TimeSpan.FromSeconds(30), token);
        }
        finally
        {
            release.Set();
            await connect.WaitAsync(TimeSpan.FromSeconds(30), token);
            await jetstream.DisposeAsync();
        }

        Assert.Equal([WebSocketState.None, WebSocketState.Open, WebSocketState.Closed], states.ToArray());
        Assert.False(jetstream.IsConnected);
    }

    private sealed class PausedConnectStateJetstream(
        Uri uri,
        TaskCompletionSource announcingNone,
        ManualResetEventSlim release) : AtProtoJetstream(uri: uri, options: new JetstreamOptions { UseCompression = false })
    {
        protected override void OnConnectionStateChanged(ConnectionStateChangedEventArgs e)
        {
            if (e.State == WebSocketState.None)
            {
                announcingNone.TrySetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
            }

            base.OnConnectionStateChanged(e);
        }
    }

    [Fact]
    public async Task ReplacementOpenIsNotAnnouncedAheadOfAnInFlightTerminalNotification()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var release = new ManualResetEventSlim();
        TaskCompletionSource closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource sendClose = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, connection, serverToken) =>
        {
            if (connection == 1)
            {
                await sendClose.Task.WaitAsync(serverToken);
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, serverToken);
            }
        });
        using var jetstream = new PausedStateJetstream(server.Uri, closing, release);
        using var httpClient = new HttpClient();
        ConcurrentQueue<WebSocketState> states = new();
        jetstream.ConnectionStateChanged += (_, args) => states.Enqueue(args.State);
        await jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: token);
        sendClose.SetResult();
        Task originalReceiver = GetField<Task>(jetstream, "_receiveLoopTask");
        try
        {
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            await jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: token)
                .WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.True(jetstream.IsConnected);
            Assert.Equal(1, states.Count(state => state == WebSocketState.Open));
        }
        finally
        {
            release.Set();
        }

        await originalReceiver.WaitAsync(TimeSpan.FromSeconds(30), token);
#pragma warning disable IDE0305 // Retain ConcurrentQueue's atomic snapshot operation.
        WebSocketState[] notifications = states.ToArray();
#pragma warning restore IDE0305
        Assert.Equal(WebSocketState.Open, notifications[^1]);
        Assert.DoesNotContain(WebSocketState.Closed, notifications);
        await jetstream.DisposeAsync();
    }

    [Fact]
    public async Task ConcurrentParserDrainsDoNotSplitTheAvailableSlots()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var jetstream = new AtProtoJetstream(options: new JetstreamOptions
        {
            UseCompression = false,
            MaximumConcurrentMessageParsers = 2
        });
        SemaphoreSlim parsers = GetField<SemaphoreSlim>(jetstream, "_parseSemaphore");
        await parsers.WaitAsync(token);
        await parsers.WaitAsync(token);
        TaskCompletionSource slotAcquired = new(TaskCreationOptions.RunContinuationsAsynchronously);
        jetstream.ParserDrainSlotAcquired = () => slotAcquired.TrySetResult();
        Task first = jetstream.DrainMessageParsersAsync(cancellation.Token);
        Task second = jetstream.DrainMessageParsersAsync(cancellation.Token);
        try
        {
            parsers.Release();
            await slotAcquired.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.Equal(0, parsers.CurrentCount);
            parsers.Release();
            await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.Equal(2, parsers.CurrentCount);
        }
        finally
        {
            cancellation.Cancel();
            try
            {
                await Task.WhenAll(first, second);
            }
            catch (OperationCanceledException)
            {
            }
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConcurrentAsyncDisposalSharesOneCleanupOperation(bool fail)
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var jetstream = new PausedDisposalJetstream(release.Task, fail);
        Task first = jetstream.DisposeAsync().AsTask();
        Task second = jetstream.DisposeAsync().AsTask();
        try
        {
            Assert.Same(first, second);
            Assert.Equal(1, jetstream.CleanupCalls);
            Assert.False(first.IsCompleted);
        }
        finally
        {
            release.SetResult();
            if (fail)
            {
                InvalidOperationException firstFailure = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => first.WaitAsync(TimeSpan.FromSeconds(30), token));
                InvalidOperationException secondFailure = await Assert.ThrowsAsync<InvalidOperationException>(
                    () => second.WaitAsync(TimeSpan.FromSeconds(30), token));
                Assert.Same(firstFailure, secondFailure);
            }
            else
            {
                await Task.WhenAll(first, second).WaitAsync(TimeSpan.FromSeconds(30), token);
            }
        }

        Assert.Same(first, jetstream.DisposeAsync().AsTask());
        Assert.Equal(1, jetstream.CleanupCalls);
    }

    [Fact]
    public async Task CancellingAWaitingParserDrainDoesNotBlockOtherDrains()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using CancellationTokenSource cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        using var jetstream = new AtProtoJetstream(options: new JetstreamOptions
        {
            UseCompression = false,
            MaximumConcurrentMessageParsers = 2
        });
        SemaphoreSlim parsers = GetField<SemaphoreSlim>(jetstream, "_parseSemaphore");
        await parsers.WaitAsync(token);
        await parsers.WaitAsync(token);
        Task first = jetstream.DrainMessageParsersAsync(token);
        Task second = jetstream.DrainMessageParsersAsync(cancellation.Token);
        try
        {
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
            Assert.False(first.IsCompleted);
        }
        finally
        {
            parsers.Release(2);
            await first.WaitAsync(TimeSpan.FromSeconds(30), token);
        }

        await jetstream.DrainMessageParsersAsync(token).WaitAsync(TimeSpan.FromSeconds(30), token);
        Assert.Equal(2, parsers.CurrentCount);
    }

    private sealed class PausedDisposalJetstream(Task release, bool fail) : AtProtoJetstream
    {
        internal int CleanupCalls { get; private set; }

        protected override async ValueTask DisposeAsyncCore()
        {
            CleanupCalls++;
            await release;
            if (fail)
            {
                throw new InvalidOperationException("Cleanup failure");
            }

            await base.DisposeAsyncCore();
        }
    }

    [Fact]
    public async Task DisposalWaitsForAReceiveCallbackFromAReplacedConnection()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var release = new ManualResetEventSlim();
        TaskCompletionSource send = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource receiving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, connection, serverToken) =>
        {
            if (connection == 1)
            {
                await send.Task.WaitAsync(serverToken);
                await SendText(socket, IdentityEvent(41), serverToken);
            }
        });
        using var jetstream = new AtProtoJetstream(uri: server.Uri,
            options: new JetstreamOptions { UseCompression = false });
        using var httpClient = new HttpClient();
        jetstream.MessageReceived += (_, _) =>
        {
            receiving.TrySetResult();
            Assert.True(release.Wait(TimeSpan.FromSeconds(30), token));
        };
        await jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: token);
        Task originalReceiver = GetField<Task>(jetstream, "_receiveLoopTask");
        Task? disposal = null;
        TaskCompletionSource<Task> draining = new(TaskCreationOptions.RunContinuationsAsynchronously);
        jetstream.ReceiveLoopsDraining = task => draining.TrySetResult(task);
        try
        {
            send.SetResult();
            await receiving.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            await jetstream.CloseAsync(cancellationToken: token);
            await jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: token);
            Task replacementReceiver = GetField<Task>(jetstream, "_receiveLoopTask");
            Assert.NotSame(originalReceiver, replacementReceiver);
            disposal = jetstream.DisposeAsync().AsTask();
            await replacementReceiver.WaitAsync(TimeSpan.FromSeconds(30), token);
            Task receiveLoops = await draining.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.False(receiveLoops.IsCompleted);
            Assert.False(disposal.IsCompleted);
        }
        finally
        {
            release.Set();
            await originalReceiver.WaitAsync(TimeSpan.FromSeconds(30), token);
            if (disposal is not null)
            {
                await disposal.WaitAsync(TimeSpan.FromSeconds(30), token);
            }
        }
    }

    [Fact]
    public async Task DelayedCallerCloseNotificationDoesNotDescribeTheReplacementConnection()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var releaseMessage = new ManualResetEventSlim();
        using var releaseState = new ManualResetEventSlim();
        TaskCompletionSource send = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource receiving = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource closing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using var server = new TestJetstreamServer();
        await server.Start(async (socket, connection, serverToken) =>
        {
            if (connection == 1)
            {
                await send.Task.WaitAsync(serverToken);
                await SendText(socket, IdentityEvent(41), serverToken);
            }
        });
        using var jetstream = new PausedStateJetstream(server.Uri, closing, releaseState);
        using var httpClient = new HttpClient();
        ConcurrentQueue<WebSocketState> states = new();
        jetstream.ConnectionStateChanged += (_, args) => states.Enqueue(args.State);
        jetstream.MessageReceived += (_, _) =>
        {
            receiving.TrySetResult();
            Assert.True(releaseMessage.Wait(TimeSpan.FromSeconds(30), token));
        };
        await jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: token);
        Task originalReceiver = GetField<Task>(jetstream, "_receiveLoopTask");
        Task? close = null;
        try
        {
            send.SetResult();
            await receiving.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            close = Task.Run(() => jetstream.CloseAsync(cancellationToken: token), token);
            await closing.Task.WaitAsync(TimeSpan.FromSeconds(30), token);
            await jetstream.ConnectAsync(httpClient: httpClient, cancellationToken: token)
                .WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.True(jetstream.IsConnected);
            releaseState.Set();
            await close.WaitAsync(TimeSpan.FromSeconds(30), token);
            Assert.DoesNotContain(WebSocketState.Closed, states);
            Assert.Equal(2, states.Count(state => state == WebSocketState.Open));
            Assert.Equal(WebSocketState.Open, states.Last());
        }
        finally
        {
            releaseState.Set();
            releaseMessage.Set();
            if (close is not null)
            {
                await close.WaitAsync(TimeSpan.FromSeconds(30), token);
            }

            await originalReceiver.WaitAsync(TimeSpan.FromSeconds(30), token);
            await jetstream.DisposeAsync();
        }
    }

    [Fact]
    public async Task ReplayCloseBeforeAnyEventDoesNotReportTheCursorAsReceived()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var logs = new RecordingLoggerProvider();
        using ILoggerFactory loggerFactory = LoggerFactory.Create(builder => builder.AddProvider(logs));
        using var server = new TestJetstreamServer
        {
            ArchiveRequest = context => TestJetstreamServer.Respond(context, HttpStatusCode.OK, "application/json",
                Encoding.UTF8.GetBytes(
                    """{"plannedThroughSeq":40,"sealedTipSeq":40,"segments":[],"stats":{"segmentsExamined":0,"segmentsMatched":0,"blocksMatched":0,"entries":0}}"""))
        };
        await server.Start(async (socket, connection, serverToken) =>
        {
            if (connection == 1)
            {
                await socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "No events", serverToken);
            }
            else
            {
                await SendText(socket, IdentityEvent(41), serverToken);
            }
        });
        await using var jetstream = new AtProtoJetstream(httpClientFactory: new LocalHttpClientFactory(), uri: server.Uri,
            options: new JetstreamOptions { ApiKey = "test-key", UseCompression = false, LoggerFactory = loggerFactory });
        await using IAsyncEnumerator<JetstreamEvent> replay = jetstream.ReplayAsync(new SnapshotRequest(),
            cancellationToken: token).GetAsyncEnumerator(token);
        Assert.True(await replay.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), token));
        RecordedLogEntry ended = Assert.Single(logs.Entries, entry => entry.EventId == 42);
        Assert.Contains("starting cursor 40", ended.Message, StringComparison.Ordinal);
        Assert.Contains("last received sequence (null)", ended.Message, StringComparison.Ordinal);
    }

    private sealed class PausedStateJetstream(
        Uri uri,
        TaskCompletionSource closing,
        ManualResetEventSlim release) : AtProtoJetstream(uri: uri, options: new JetstreamOptions { UseCompression = false })
    {
        protected override void OnConnectionStateChanged(ConnectionStateChangedEventArgs e)
        {
            if (e.State == WebSocketState.Closed)
            {
                closing.TrySetResult();
                Assert.True(release.Wait(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
            }

            base.OnConnectionStateChanged(e);
        }
    }

    private sealed class ObservedRecordJetstream(Uri uri, JetstreamOptions options, long? throwAtSequence) : AtProtoJetstream(
        httpClientFactory: new LocalHttpClientFactory(), uri: uri, options: options)
    {
        internal ConcurrentQueue<long> Records { get; } = new();

        internal InvalidOperationException CallbackError { get; } = new("Record callback failed.");

        protected override void OnRecordReceived(RecordReceivedEventArgs e)
        {
            Records.Enqueue(e.ParsedEvent.Sequence!.Value);
            if (e.ParsedEvent.Sequence == throwAtSequence)
            {
                throw CallbackError;
            }

            base.OnRecordReceived(e);
        }
    }

    private sealed class PausedTaskScheduler : TaskScheduler
    {
        private readonly ConcurrentQueue<Task> _pending = new();
        private readonly TaskCompletionSource _scheduled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly System.Threading.Channels.Channel<bool> _queued = System.Threading.Channels.Channel.CreateUnbounded<bool>();

        internal Task Scheduled => _scheduled.Task;

#pragma warning disable IDE0305 // Debugger enumeration must use ConcurrentQueue's atomic snapshot operation.
        protected override IEnumerable<Task> GetScheduledTasks() => _pending.ToArray();
#pragma warning restore IDE0305

        protected override void QueueTask(Task task)
        {
            _pending.Enqueue(task);
            _scheduled.TrySetResult();
            Assert.True(_queued.Writer.TryWrite(true));
        }

        internal async Task WaitForPendingAsync(CancellationToken cancellationToken)
        {
            using CancellationTokenSource watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            watchdog.CancelAfter(TimeSpan.FromSeconds(30));
            while (_pending.IsEmpty)
            {
                _ = await _queued.Reader.ReadAsync(watchdog.Token);
            }
        }

        internal async Task RunUntilCompletedAsync(Task task, CancellationToken cancellationToken)
        {
            using CancellationTokenSource watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            watchdog.CancelAfter(TimeSpan.FromSeconds(30));
            while (!task.IsCompleted)
            {
                using CancellationTokenSource queuedCancellation = CancellationTokenSource.CreateLinkedTokenSource(watchdog.Token);
                Task queued = WaitForPendingAsync(queuedCancellation.Token);
                await Task.WhenAny(task, queued).WaitAsync(watchdog.Token);
                await queuedCancellation.CancelAsync();
                try
                {
                    await queued;
                }
                catch (OperationCanceledException) when (queuedCancellation.IsCancellationRequested)
                {
                }

                RunPending();
            }
        }

        protected override bool TryExecuteTaskInline(Task task, bool taskWasPreviouslyQueued) => false;

        internal void RunNext()
        {
            Assert.True(_pending.TryDequeue(out Task? task));
            Assert.True(TryExecuteTask(task));
        }

        internal void RunPending()
        {
            while (_pending.TryDequeue(out Task? task))
            {
                TryExecuteTask(task);
            }
        }
    }

    private sealed class LocalHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    /// <summary>
    /// A minimal version 2 jetstream server, which serves a dictionary, can refuse upgrades, and accepts the
    /// subprotocol a client asks for.
    /// </summary>
    private sealed class TestJetstreamServer : IDisposable
    {
        private HttpListener _listener = new();
        private readonly CancellationTokenSource _cancellationTokenSource = new();
        private readonly ConcurrentQueue<Connection> _connections = new();
        private readonly System.Threading.Channels.Channel<bool> _connected = System.Threading.Channels.Channel.CreateUnbounded<bool>();
        private int _connectionCount;
        private int _dictionaryRequests;
        private int _upgradeAttempts;
        private int _upgrades;

        public sealed record Connection(string Path, string Query, string? SubProtocol);

        public Uri Uri { get; private set; } = new("ws://localhost");

        public byte[]? Dictionary { get; init; }

        /// <summary>
        /// Awaited before the dictionary is served, to hold a connection open in the window between the filters being
        /// copied and the web socket being opened.
        /// </summary>
        public Func<Task>? BeforeDictionary { get; init; }

        /// <summary>
        /// Awaited, with the number of the upgrade it is about to accept, before a web socket upgrade is completed, to
        /// hold a connection open in the window where the client has yet to install the socket it is opening.
        /// </summary>
        public Func<int, Task>? BeforeUpgrade { get; init; }

        /// <summary>
        /// Decides, from the query and the number of upgrade attempts made so far, whether to refuse a subscription and
        /// with what status and body. Consulted for both the upgrade and the plain request made afterwards to read why
        /// it was refused.
        /// </summary>
        public Func<string, int, (HttpStatusCode StatusCode, string Body)?>? RefuseWith { get; init; }

        public Func<HttpListenerContext, Task>? ArchiveRequest { get; init; }

        public bool HoldCloseResponse { get; init; }

        public TaskCompletionSource CloseReceived { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyCollection<Connection> Connections => [.. _connections];

        public int DictionaryRequests => _dictionaryRequests;

        internal async Task WaitForConnectionsAsync(int count, CancellationToken cancellationToken)
        {
            using CancellationTokenSource watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            watchdog.CancelAfter(TimeSpan.FromSeconds(30));
            while (_connections.Count < count)
            {
                _ = await _connected.Reader.ReadAsync(watchdog.Token);
            }
        }

        public Task Start(Func<WebSocket, int, CancellationToken, Task> onConnected)
        {
            StartListener();

            _ = Task.Run(async () =>
            {
                try
                {
                    while (!_cancellationTokenSource.IsCancellationRequested)
                    {
                        HttpListenerContext context = await _listener.GetContextAsync();

                        string path = context.Request.Url?.AbsolutePath ?? string.Empty;
                        string query = context.Request.Url?.Query ?? string.Empty;

                        if (string.Equals(path, "/xrpc/network.bsky.jetstream.getZstdDictionary", StringComparison.Ordinal))
                        {
                            Interlocked.Increment(ref _dictionaryRequests);

                            if (BeforeDictionary is not null)
                            {
                                await BeforeDictionary().ConfigureAwait(false);
                            }

                            await Respond(context, HttpStatusCode.OK, "application/octet-stream", Dictionary ?? []);
                            continue;
                        }

                        if (!context.Request.IsWebSocketRequest)
                        {
                            if (ArchiveRequest is not null && path.EndsWith(".planSnapshot", StringComparison.Ordinal))
                            {
                                await ArchiveRequest(context);
                                continue;
                            }

                            (HttpStatusCode StatusCode, string Body)? refusal = RefuseWith?.Invoke(query, Volatile.Read(ref _upgradeAttempts));

                            if (refusal is not null)
                            {
                                await Respond(context, refusal.Value.StatusCode, "application/json", Encoding.UTF8.GetBytes(refusal.Value.Body));
                            }
                            else
                            {
                                await Respond(context, HttpStatusCode.UpgradeRequired, "text/plain", []);
                            }

                            continue;
                        }

                        (HttpStatusCode StatusCode, string Body)? upgradeRefusal = RefuseWith?.Invoke(query, Interlocked.Increment(ref _upgradeAttempts));

                        if (upgradeRefusal is not null)
                        {
                            await Respond(context, upgradeRefusal.Value.StatusCode, "application/json", Encoding.UTF8.GetBytes(upgradeRefusal.Value.Body));
                            continue;
                        }

                        string? subProtocol = context.Request.Headers["Sec-WebSocket-Protocol"];

                        if (BeforeUpgrade is not null)
                        {
                            await BeforeUpgrade(Interlocked.Increment(ref _upgrades)).ConfigureAwait(false);
                        }

                        HttpListenerWebSocketContext webSocketContext = await context.AcceptWebSocketAsync(subProtocol);

                        _connections.Enqueue(new Connection(path, query, webSocketContext.WebSocket.SubProtocol));
                        Assert.True(_connected.Writer.TryWrite(true));

                        int connectionNumber = Interlocked.Increment(ref _connectionCount);

                        _ = Task.Run(async () =>
                        {
                            using (WebSocket webSocket = webSocketContext.WebSocket)
                            {
                                try
                                {
                                    await onConnected(webSocket, connectionNumber, _cancellationTokenSource.Token);

                                    if (webSocket.State == WebSocketState.Aborted)
                                    {
                                        // On Linux with .NET 8/9, aborting the WebSocket alone can leave the
                                        // HttpListener transport open, so the peer never observes the disconnect.
                                        context.Response.Abort();
                                    }

                                    // Read until the client closes and the close answered, as a real server does.
                                    byte[] buffer = new byte[16 * 1024];

                                    while (webSocket.State == WebSocketState.Open && !_cancellationTokenSource.IsCancellationRequested)
                                    {
                                        WebSocketReceiveResult result = await webSocket.ReceiveAsync(buffer, _cancellationTokenSource.Token);

                                        if (result.MessageType == WebSocketMessageType.Close)
                                        {
                                            CloseReceived.TrySetResult();
                                            if (HoldCloseResponse)
                                            {
                                                await Task.Delay(Timeout.InfiniteTimeSpan, _cancellationTokenSource.Token);
                                            }

                                            await webSocket.CloseAsync(WebSocketCloseStatus.NormalClosure, null, _cancellationTokenSource.Token);
                                            break;
                                        }
                                    }
                                }
                                catch (OperationCanceledException)
                                {
                                }
                                catch (WebSocketException)
                                {
                                }
                            }
                        }, _cancellationTokenSource.Token);
                    }
                }
                catch (Exception exception) when (_cancellationTokenSource.IsCancellationRequested && (exception is HttpListenerException or ObjectDisposedException or WebSocketException or OperationCanceledException))
                {
                    // Dispose cancels, then closes the listener, which fails the pending accept.
                }
            }, _cancellationTokenSource.Token);

            return Task.CompletedTask;
        }

        private void StartListener()
        {
            const int maximumAttempts = 20;

            for (int attempt = 1; ; attempt++)
            {
                int port = FreePort();

                // A listener that fails to start disposes itself, so each attempt needs a new one.
                if (attempt > 1)
                {
                    _listener.Close();
                    _listener = new HttpListener();
                }

                _listener.Prefixes.Add(string.Create(CultureInfo.InvariantCulture, $"http://localhost:{port}/"));

                try
                {
                    _listener.Start();
                }
                catch (HttpListenerException) when (attempt < maximumAttempts)
                {
                    continue;
                }

                Uri = new Uri(string.Create(CultureInfo.InvariantCulture, $"ws://localhost:{port}"));

                return;
            }
        }

        internal static async Task Respond(HttpListenerContext context, HttpStatusCode statusCode, string contentType, byte[] body)
        {
            context.Response.StatusCode = (int)statusCode;
            context.Response.ContentType = contentType;
            context.Response.ContentLength64 = body.Length;

            await context.Response.OutputStream.WriteAsync(body);

            context.Response.Close();
        }

        public void Dispose()
        {
            _cancellationTokenSource.Cancel();

            try
            {
                _listener.Abort();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (HttpListenerException)
            {
            }
            catch (SocketException)
            {
            }
            catch (InvalidOperationException)
            {
                // On Linux, Abort() can flush an unanswered response while another thread disposes its stream; the
                // managed listener then throws from between NetworkStream's disposed and CanWrite checks.
            }
            finally
            {
                _cancellationTokenSource.Dispose();
            }
        }

        private static int FreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);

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
