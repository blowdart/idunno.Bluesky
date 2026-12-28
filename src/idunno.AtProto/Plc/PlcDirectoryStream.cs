// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Runtime.CompilerServices;
using System.Text.Json;

using Microsoft.Extensions.DependencyInjection;

namespace idunno.AtProto.Plc;

/// <summary>Reads sequenced operations from a PLC directory's export WebSocket.</summary>
[SuppressMessage("Naming", "CA1711:Identifiers should not have incorrect suffix", Justification = "The name describes the PLC directory event stream, not a byte stream.")]
public sealed class PlcDirectoryStream
{
    private static readonly Uri s_defaultEndpoint = new("wss://plc.directory/export/stream");

    private readonly Func<HttpMessageHandler> _createHandler;
    private readonly IHttpClientFactory? _httpClientFactory;
    private readonly HttpClient? _httpClient;
    private readonly TimeProvider _timeProvider;
    private readonly KeyValuePair<string, object?> _serverTag;
    private readonly PlcDirectoryStreamOptions _options;

    /// <summary>Initializes a new instance of the <see cref="PlcDirectoryStream"/> class.</summary>
    /// <param name="endpoint">An absolute <c>wss</c> endpoint, or <see langword="null"/> to use <c>wss://plc.directory/export/stream</c>.</param>
    /// <param name="meterFactory">The factory used to create the metrics meter, or <see langword="null"/> to use the shared meter.</param>
    /// <param name="options">Options that configure receive timeouts and TCP keep-alive probes.</param>
    /// <exception cref="ArgumentException"><paramref name="endpoint"/> is not an absolute <c>wss</c> endpoint or includes credentials, a query, or a fragment.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An option contains an invalid duration or retry count.</exception>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overloaded to allow an application to supply its own IHttpClientFactory or HttpClient.")]
    public PlcDirectoryStream(Uri? endpoint = null, IMeterFactory? meterFactory = null, PlcDirectoryStreamOptions? options = null)
        : this(
            endpoint: endpoint ?? s_defaultEndpoint,
            httpClientFactory: null,
            httpClient: null,
            createHandler: null,
            timeProvider: TimeProvider.System,
            meterFactory: meterFactory,
            options: options)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PlcDirectoryStream"/> class which connects through clients created by the specified factory.</summary>
    /// <param name="httpClientFactory">The factory used to create <see cref="HttpClient"/> instances for WebSocket upgrades.</param>
    /// <param name="endpoint">An absolute <c>ws</c> or <c>wss</c> endpoint, or <see langword="null"/> to use the default endpoint.</param>
    /// <param name="meterFactory">The factory used to create the metrics meter, or <see langword="null"/> to use the shared meter.</param>
    /// <param name="options">Options that configure receive timeouts and TCP keep-alive probes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpClientFactory"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="endpoint"/> is not an absolute WebSocket endpoint or includes credentials, a query, or a fragment.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An option contains an invalid duration or retry count.</exception>
    /// <remarks>
    /// <para>The factory's clients are used as configured. Register them with <see cref="ServiceCollectionExtensions.AddAtProtoHttpClient(IServiceCollection)"/>
    /// to retain the SDK's SSRF protections. That protected handler permits <c>wss</c>, but rejects <c>ws</c>, loopback, link-local, and private network addresses.</para>
    /// <para>Warning: without those protections, a stream endpoint can direct the process to loopback, link-local, or private network addresses,
    /// including cloud metadata services. Disable automatic redirects on custom handlers: the redirected request may already have reached its target
    /// before the stream rejects the redirect.</para>
    /// <para>The stream's TCP keep-alive options apply only to its default protected transport. Configure keep-alive on custom handlers yourself.</para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overloaded to allow an application to supply its own IHttpClientFactory.")]
    public PlcDirectoryStream(
        IHttpClientFactory httpClientFactory,
        Uri? endpoint = null,
        IMeterFactory? meterFactory = null,
        PlcDirectoryStreamOptions? options = null) : this(
            endpoint: endpoint ?? s_defaultEndpoint,
            httpClientFactory: httpClientFactory ?? throw new ArgumentNullException(nameof(httpClientFactory)),
            httpClient: null,
            createHandler: null,
            timeProvider: TimeProvider.System,
            meterFactory: meterFactory,
            options: options)
    {
    }

    /// <summary>Initializes a new instance of the <see cref="PlcDirectoryStream"/> class which connects through the specified <see cref="HttpClient"/>.</summary>
    /// <param name="httpClient">The client used to make WebSocket upgrade requests.</param>
    /// <param name="endpoint">An absolute <c>ws</c> or <c>wss</c> endpoint, or <see langword="null"/> to use the default endpoint.</param>
    /// <param name="meterFactory">The factory used to create the metrics meter, or <see langword="null"/> to use the shared meter.</param>
    /// <param name="options">Options that configure receive timeouts and TCP keep-alive probes.</param>
    /// <exception cref="ArgumentNullException"><paramref name="httpClient"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException"><paramref name="endpoint"/> is not an absolute WebSocket endpoint or includes credentials, a query, or a fragment.</exception>
    /// <exception cref="ArgumentOutOfRangeException">An option contains an invalid duration or retry count.</exception>
    /// <remarks>
    /// <para>The stream does not dispose <paramref name="httpClient"/>. It belongs to the caller, who must keep it alive while the stream is used.</para>
    /// <para>Warning: the client is used as configured and does not automatically have the SSRF protections the stream applies by default.
    /// Without them, a stream endpoint can direct the process to loopback, link-local, or private network addresses, including cloud metadata services.</para>
    /// <para>Warning: disable automatic redirects on the handler used to create <paramref name="httpClient"/>. A redirected request may already have reached
    /// its target before the stream detects and rejects the redirect.</para>
    /// <para>A custom client can allow <c>ws</c> and loopback endpoints for local testing. Its handler remains responsible for restricting destinations
    /// and configuring TCP keep-alive; the stream's TCP keep-alive options apply only to the default protected transport.</para>
    /// </remarks>
    [SuppressMessage("ApiDesign", "RS0026:Do not add multiple public overloads with optional parameters", Justification = "Overloaded to allow an application to supply its own HttpClient.")]
    public PlcDirectoryStream(
        HttpClient httpClient,
        Uri? endpoint = null,
        IMeterFactory? meterFactory = null,
        PlcDirectoryStreamOptions? options = null) : this(
            endpoint: endpoint ?? s_defaultEndpoint,
            httpClientFactory: null,
            httpClient: httpClient ?? throw new ArgumentNullException(nameof(httpClient)),
            createHandler: null,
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
        PlcDirectoryStreamOptions? options = null) : this(
            endpoint,
            httpClientFactory: null,
            httpClient: null,
            createHandler,
            timeProvider,
            meterFactory,
            options)
    {
    }

    private PlcDirectoryStream(
        Uri endpoint,
        IHttpClientFactory? httpClientFactory,
        HttpClient? httpClient,
        Func<HttpMessageHandler>? createHandler,
        TimeProvider timeProvider,
        IMeterFactory? meterFactory,
        PlcDirectoryStreamOptions? options)
    {
        if (!endpoint.IsAbsoluteUri || endpoint.Scheme is not ("ws" or "wss") || string.IsNullOrEmpty(endpoint.Host) ||
            endpoint.UserInfo.Length != 0 || endpoint.Query.Length != 0 || endpoint.Fragment.Length != 0)
        {
            throw new ArgumentException("The PLC directory endpoint must be an absolute WebSocket URI without credentials, a query, or a fragment.", nameof(endpoint));
        }

        if (httpClientFactory is null && httpClient is null && createHandler is null && endpoint.Scheme != "wss")
        {
            throw new ArgumentException("The default protected transport requires a secure wss endpoint. Supply a configured HttpClient to use ws.", nameof(endpoint));
        }

        Endpoint = endpoint;
        _httpClientFactory = httpClientFactory;
        _httpClient = httpClient;
        _createHandler = createHandler ?? (() => Agent.CreateHttpMessageHandler(null, null));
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
        using HttpMessageInvoker invoker = CreateInvoker(out HttpMessageHandler? handler);
        if (_options.TcpKeepAliveEnabled && handler is not null)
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

    /// <summary>Creates an invoker for this enumeration and owns any factory-created client.</summary>
    /// <param name="handler">When using the default transport, receives its handler so TCP keep-alive can be configured.</param>
    /// <returns>An invoker which sends upgrade requests and rejects redirects.</returns>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The returned invoker disposes the owned inner invoker when the enumeration ends.")]
    private RedirectRejectingInvoker CreateInvoker(out HttpMessageHandler? handler)
    {
        handler = null;
        HttpMessageInvoker inner;
        bool disposeInner = false;
        HttpClient? ownedClient = null;

        if (_httpClient is not null)
        {
            inner = _httpClient;
        }
        else if (_httpClientFactory is not null)
        {
            HttpClient client = _httpClientFactory.CreateClient(Agent.HttpClientName);
            inner = client;
            ownedClient = client;
        }
        else
        {
            handler = _createHandler();
            inner = new HttpMessageInvoker(handler, disposeHandler: true);
            disposeInner = true;
        }

        return new RedirectRejectingInvoker(inner, disposeInner, ownedClient);
    }

    /// <summary>Owns the redirect guard and disposes any transport resources created for an enumeration.</summary>
    /// <param name="inner">The invoker which sends upgrade requests.</param>
    /// <param name="disposeInner"><see langword="true"/> when the inner invoker is owned by this wrapper.</param>
    /// <param name="ownedClient">A factory-created client to dispose with this invoker, if any.</param>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The base HttpMessageInvoker owns the redirect handler, which disposes the owned transport.")]
    private sealed class RedirectRejectingInvoker(
        HttpMessageInvoker inner,
        bool disposeInner,
        HttpClient? ownedClient) : HttpMessageInvoker(
            new RedirectRejectingHandler(inner, disposeInner, ownedClient),
            disposeHandler: true)
    {
    }

    /// <summary>Sends upgrade requests through an invoker and refuses a response from a redirected URI.</summary>
    /// <param name="inner">The invoker which sends the request.</param>
    /// <param name="disposeInner"><see langword="true"/> when this handler owns the inner invoker.</param>
    /// <param name="ownedClient">A factory-created client to dispose with the handler, if any.</param>
    private sealed class RedirectRejectingHandler(
        HttpMessageInvoker inner,
        bool disposeInner,
        HttpClient? ownedClient) : HttpMessageHandler
    {
        /// <summary>Sends a request and rejects a response whose final URI changed.</summary>
        /// <param name="request">The request to send.</param>
        /// <param name="cancellationToken">A token that cancels the request.</param>
        /// <returns>The response when it came from the requested URI.</returns>
        /// <exception cref="WebSocketException">The client followed a redirect.</exception>
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Uri? requested = request.RequestUri;
            HttpResponseMessage response = inner is HttpClient client
                ? await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false)
                : await inner.SendAsync(request, cancellationToken).ConfigureAwait(false);
            Uri? answered = response.RequestMessage?.RequestUri;

            if (requested is not null && answered is not null && answered != requested)
            {
                response.Dispose();
                throw new WebSocketException(WebSocketError.UnsupportedProtocol, "The PLC directory server redirected the WebSocket connection. Redirects are not followed; configure the endpoint that the server redirects to instead.");
            }

            return response;
        }

        /// <summary>Disposes owned transport resources.</summary>
        /// <param name="disposing"><see langword="true"/> when disposing managed resources.</param>
        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (disposeInner)
                {
                    inner.Dispose();
                }

                ownedClient?.Dispose();
            }

            base.Dispose(disposing);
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
