// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace idunno.AtProto.Plc;

/// <summary>Reads sequenced operations from a PLC directory's export WebSocket.</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "The name describes the PLC directory event stream, not a byte stream.")]
public sealed class PlcDirectoryStream
{
    private static readonly Uri s_defaultEndpoint = new("wss://plc.directory/export/stream");

    private readonly Func<HttpMessageHandler> _createHandler;
    private readonly TimeProvider _timeProvider;
    private readonly KeyValuePair<string, object?> _serverTag;
    private readonly PlcDirectoryStreamOptions _options;

    /// <summary>Initializes a new instance of the <see cref="PlcDirectoryStream"/> class.</summary>
    /// <param name="endpoint">An absolute <c>ws</c> or <c>wss</c> endpoint, or <see langword="null"/> to use <c>wss://plc.directory/export/stream</c>.</param>
    /// <param name="meterFactory">The factory used to create the metrics meter, or <see langword="null"/> to use the shared meter.</param>
    /// <param name="options">Options that configure receive timeouts and TCP keep-alive probes.</param>
    /// <exception cref="ArgumentException"><paramref name="endpoint"/> is not a WebSocket endpoint or includes credentials, a query, or a fragment.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An option contains an invalid duration or retry count.</exception>
    public PlcDirectoryStream(Uri? endpoint = null, IMeterFactory? meterFactory = null, PlcDirectoryStreamOptions? options = null)
        : this(
            endpoint: endpoint ?? s_defaultEndpoint,
            createHandler: static () => Agent.CreateHttpMessageHandler(null, null),
            timeProvider: TimeProvider.System,
            meterFactory: meterFactory,
            options: options)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PlcDirectoryStream"/> class with transport and timing supplied by tests.</summary>
    /// <param name="endpoint">The WebSocket endpoint.</param>
    /// <param name="createHandler">A factory for the handler owned by each enumeration.</param>
    /// <param name="timeProvider">The clock used for reconnect delays and duration measurements.</param>
    /// <param name="meterFactory">The factory used to create the metrics meter, if any.</param>
    /// <param name="options">Options that configure receive timeouts and TCP keep-alive probes.</param>
    internal PlcDirectoryStream(
        Uri endpoint,
        Func<HttpMessageHandler> createHandler,
        TimeProvider timeProvider,
        IMeterFactory? meterFactory,
        PlcDirectoryStreamOptions? options = null)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("ws" or "wss") || string.IsNullOrEmpty(endpoint.Host) ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
        {
            throw new ArgumentException("The PLC directory endpoint must be an absolute WebSocket URI without credentials, a query, or a fragment.", nameof(endpoint));
        }

        Endpoint = endpoint;
        _createHandler = createHandler;
        _timeProvider = timeProvider;
        _options = options ?? new PlcDirectoryStreamOptions();
        PlcDirectoryStreamOptions.Validate(_options);
        _serverTag = new KeyValuePair<string, object?>("server", endpoint.GetLeftPart(UriPartial.Authority));
        Metrics = new PlcDirectoryStreamMetrics(meterFactory);
    }

    /// <summary>Gets the WebSocket endpoint used to read operations.</summary>
    /// <value>The endpoint without a cursor query.</value>
    public Uri Endpoint { get; }

    /// <summary>Gets the metrics published by this instance.</summary>
    /// <value>The PLC directory stream metrics.</value>
    public PlcDirectoryStreamMetrics Metrics { get; }

    /// <summary>Streams operations in increasing sequence order.</summary>
    /// <param name="cursor">The last processed sequence from this directory, or <see langword="null"/> to start at the live tip.</param>
    /// <param name="maximumReconnectAttempts">The maximum number of consecutive retries after a disconnect. The default is five; zero disables retries.</param>
    /// <param name="cancellationToken">A token that stops the connection and enumeration.</param>
    /// <returns>An ordered sequence of operations starting strictly after <paramref name="cursor"/> when supplied.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="cursor"/> or <paramref name="maximumReconnectAttempts"/> is negative.</exception>
    /// <exception cref="PlcDirectoryStreamConnectionException">The server rejected the connection, or the stream disconnected and could not resume.</exception>
    /// <exception cref="InvalidDataException">A message was oversized, malformed, or out of sequence.</exception>
    /// <exception cref="OperationCanceledException">The enumeration was canceled.</exception>
    /// <remarks>
    /// <para>Each enumeration owns its own connection. Disposing the enumerator releases it. Persist an operation's
    /// sequence only after processing it; a cursor is meaningful only on the directory that assigned it.</para>
    /// <para>Transport interruptions and <c>ConsumerTooSlow</c> closes can be retried from the last yielded sequence or
    /// the supplied cursor. Without either, reconnecting at the live tip could lose operations, so the stream fails instead.
    /// If the directory reports <c>OutdatedCursor</c>, catch up using its paginated <c>/export</c> endpoint before resuming.</para>
    /// <para>The configured receive timeout applies only while waiting for a complete message. Expiry follows the same
    /// cursor-based recovery rules as other transport interruptions.</para>
    /// <para>A WebSocket upgrade failure ends the enumeration; it is not retried.</para>
    /// </remarks>
    public IAsyncEnumerable<DirectoryOperation> StreamAsync(
        long? cursor = null,
        int maximumReconnectAttempts = 5,
        CancellationToken cancellationToken = default)
    {
        if (cursor is < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(cursor));
        }

        ArgumentOutOfRangeException.ThrowIfNegative(maximumReconnectAttempts);
        return ReadAsync(cursor, maximumReconnectAttempts, cancellationToken);
    }

    /// <summary>Reads one message at a time and resumes eligible interruptions from the most recent cursor.</summary>
    /// <param name="cursor">The last yielded sequence or initial resume cursor.</param>
    /// <param name="maximumReconnectAttempts">The maximum number of consecutive retries.</param>
    /// <param name="cancellationToken">A token that stops the connection and enumeration.</param>
    /// <returns>An ordered sequence of directory operations.</returns>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The socket's using declaration disposes it before retry or when the enumerator is disposed.")]
    private async IAsyncEnumerable<DirectoryOperation> ReadAsync(
        long? cursor,
        int maximumReconnectAttempts,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        HttpMessageHandler handler = _createHandler();
        using HttpMessageInvoker invoker = new(handler, disposeHandler: true);
        if (_options.TcpKeepAliveEnabled)
        {
            ConfigureTcpKeepAlive(handler, _options);
        }

        int attempts = 0;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Uri uri = cursor is long sequence
                ? new UriBuilder(Endpoint) { Query = string.Create(CultureInfo.InvariantCulture, $"cursor={sequence}") }.Uri
                : Endpoint;
            PlcDirectoryStreamConnectionException failure;
            bool retryable = true;
            long? connectionStart = null;

            try
            {
                using ClientWebSocket socket = new();
                if (attempts > 0)
                {
                    Metrics.Reconnections.Add(1, _serverTag);
                }

                try
                {
                    await socket.ConnectAsync(uri, invoker, cancellationToken).ConfigureAwait(false);
                }
                catch (WebSocketException exception)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Metrics.ConnectionFailures.Add(1, _serverTag);
                    throw new PlcDirectoryStreamConnectionException(null, null, exception);
                }

                connectionStart = _timeProvider.GetTimestamp();
                Metrics.ConnectionsOpened.Add(1, _serverTag);
                Metrics.ActiveConnections.Add(1, _serverTag);
                long? lastMessageTimestamp = null;
                while (true)
                {
                    WebSocketReceiveResult result;
                    byte[] message;
                    using (CancellationTokenSource? receiveTimeout = _options.ReceiveTimeout is TimeSpan timeout
                        ? new(timeout, _timeProvider)
                        : null)
                    using (CancellationTokenSource? receiveCancellation = receiveTimeout is not null
                        ? CancellationTokenSource.CreateLinkedTokenSource(receiveTimeout.Token, cancellationToken)
                        : null)
                    {
                        try
                        {
                            (result, message) = await socket.ReceiveNextMessageAsync(
                                4096,
                                cancellationToken: receiveCancellation?.Token ?? cancellationToken).ConfigureAwait(false);
                        }
                        catch (WebSocketMessageAbandonedException exception)
                        {
                            Metrics.ProtocolErrors.Add(1, _serverTag);
                            throw new InvalidDataException("The PLC directory sent an oversized or excessively fragmented message.", exception);
                        }
                        catch (OperationCanceledException exception) when (
                            receiveTimeout?.IsCancellationRequested == true &&
                            !cancellationToken.IsCancellationRequested)
                        {
                            failure = new PlcDirectoryStreamConnectionException(
                                null,
                                null,
                                new TimeoutException("The PLC directory stream did not deliver a complete message before the receive timeout.", exception));
                            break;
                        }
                        catch (WebSocketException exception)
                        {
                            failure = new PlcDirectoryStreamConnectionException(null, null, exception);
                            break;
                        }
                    }

                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        failure = await AcknowledgeCloseAsync(socket, result, cancellationToken).ConfigureAwait(false);
                        retryable = result.CloseStatusDescription == "ConsumerTooSlow" ||
                            (string.IsNullOrEmpty(result.CloseStatusDescription) &&
                                result.CloseStatus is WebSocketCloseStatus.NormalClosure or WebSocketCloseStatus.Empty);
                        break;
                    }

                    long timestamp = _timeProvider.GetTimestamp();
                    Metrics.MessagesReceived.Add(1, _serverTag);
                    if (lastMessageTimestamp is long previousTimestamp)
                    {
                        Metrics.MessageInterarrivalDuration.Record(_timeProvider.GetElapsedTime(previousTimestamp, timestamp).TotalSeconds, _serverTag);
                    }

                    lastMessageTimestamp = timestamp;

                    DirectoryOperation operation;
                    try
                    {
                        if (result.MessageType != WebSocketMessageType.Text)
                        {
                            throw new InvalidDataException("The PLC directory sent a non-text message.");
                        }

                        operation = DecodeOperation(message);
                        if (operation.Sequence <= cursor)
                        {
                            throw new InvalidDataException("The PLC directory sent an operation at or below the current sequence.");
                        }
                    }
                    catch (InvalidDataException)
                    {
                        Metrics.ProtocolErrors.Add(1, _serverTag);
                        throw;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    Metrics.OperationsParsed.Add(1, _serverTag);
                    if (operation.Operation is UnknownOperation)
                    {
                        Metrics.UnknownOperations.Add(1, _serverTag);
                    }

                    cursor = operation.Sequence;
                    attempts = 0;
                    yield return operation;
                }
            }
            finally
            {
                if (connectionStart is long startTimestamp)
                {
                    Metrics.ConnectionsClosed.Add(1, _serverTag);
                    Metrics.ActiveConnections.Add(-1, _serverTag);
                    Metrics.ConnectionDuration.Record(_timeProvider.GetElapsedTime(startTimestamp).TotalSeconds, _serverTag);
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (!retryable || cursor is null || attempts == maximumReconnectAttempts)
            {
                throw failure;
            }

            TimeSpan delay = TimeSpan.FromSeconds(Math.Min(1 << Math.Min(attempts, 6), 60));
            attempts++;
            await Task.Delay(delay, _timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>Applies TCP keep-alive options after the existing protected handler opens each socket.</summary>
    /// <param name="handler">The HTTP handler that owns the protected socket connect callback.</param>
    /// <param name="options">The TCP keep-alive values to apply to each connected socket.</param>
    private static void ConfigureTcpKeepAlive(HttpMessageHandler handler, PlcDirectoryStreamOptions options)
    {
        while (handler is DelegatingHandler delegatingHandler)
        {
            handler = delegatingHandler.InnerHandler ??
                throw new InvalidOperationException("The PLC directory stream HTTP handler has no inner handler.");
        }

        if (handler is not SocketsHttpHandler socketsHandler || socketsHandler.ConnectCallback is not { } connectCallback)
        {
            throw new InvalidOperationException("The PLC directory stream HTTP handler must expose its protected socket connect callback to configure TCP keep-alive.");
        }

        socketsHandler.ConnectCallback = async (context, cancellationToken) =>
        {
            Stream stream = await connectCallback(context, cancellationToken).ConfigureAwait(false);
            bool returnStream = false;
            try
            {
                if (stream is not NetworkStream networkStream)
                {
                    throw new InvalidOperationException("The protected socket connect callback did not return a network stream.");
                }

                Socket socket = networkStream.Socket;
                socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.KeepAlive, true);
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveTime, (int)options.TcpKeepAliveTime.TotalSeconds);
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveInterval, (int)options.TcpKeepAliveInterval.TotalSeconds);
                socket.SetSocketOption(SocketOptionLevel.Tcp, SocketOptionName.TcpKeepAliveRetryCount, options.TcpKeepAliveRetryCount);
                returnStream = true;
                return stream;
            }
            finally
            {
                if (!returnStream)
                {
                    await stream.DisposeAsync().ConfigureAwait(false);
                }
            }
        };
    }

    /// <summary>Acknowledges the peer's close without losing its diagnostics if the acknowledgement cannot be sent.</summary>
    /// <param name="socket">The socket that received the close frame.</param>
    /// <param name="result">The original close frame result.</param>
    /// <param name="cancellationToken">A token that stops the acknowledgement.</param>
    /// <returns>The connection failure carrying the peer's close status and reason.</returns>
    private async Task<PlcDirectoryStreamConnectionException> AcknowledgeCloseAsync(
        ClientWebSocket socket,
        WebSocketReceiveResult result,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(2), _timeProvider);
        using CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
        Exception? acknowledgementFailure = null;
        try
        {
            await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, source.Token).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is WebSocketException ||
            (exception is OperationCanceledException && deadline.IsCancellationRequested && !cancellationToken.IsCancellationRequested))
        {
            acknowledgementFailure = exception;
        }

        return new PlcDirectoryStreamConnectionException(result.CloseStatus, result.CloseStatusDescription, acknowledgementFailure);
    }

    /// <summary>Decodes a PLC operation envelope without validating the signed operation's contents.</summary>
    /// <param name="message">The complete UTF-8 WebSocket message.</param>
    /// <returns>The decoded operation.</returns>
    private static DirectoryOperation DecodeOperation(ReadOnlySpan<byte> message)
    {
        DirectoryOperationMessage? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize(message, SourceGenerationContext.Default.DirectoryOperationMessage);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException("The PLC directory sent malformed operation JSON.", exception);
        }

        if (envelope is not { Type: "sequenced_op", Seq: >= 0, Did: not null, CreatedAt: not null, Operation.ValueKind: JsonValueKind.Object } ||
            !Did.TryParse(envelope.Did, out Did? did) || did.Method != "plc" ||
            !Cid.TryParse(envelope.Cid, out Cid? cid))
        {
            throw new InvalidDataException("The PLC directory sent an invalid sequenced operation.");
        }

        return new DirectoryOperation(
            sequence: envelope.Seq.Value,
            did: did,
            cid: cid,
            createdAt: envelope.CreatedAt.Value,
            operation: PlcOperation.FromJson(envelope.Operation));
    }
}
