// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers;
using System.Diagnostics.CodeAnalysis;
using System.Net.WebSockets;
using System.Text.Json;

using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace idunno.AtProto.Jetstream.Spaces;

/// <summary>
/// The application side of a <c>jetstream-spaces</c> sidecar's control connection. It serves the sidecar the application's
/// catalogue of spaces and authorizes it to read them, through an <see cref="IJetstreamSpacesAppBackend"/>, and tells the
/// sidecar about new spaces.
/// </summary>
/// <remarks>
/// <para>Call <see cref="RunAsync(CancellationToken)"/> once, for the lifetime of the application, for example from a hosted
/// service. It connects and, whenever the connection is lost, reconnects with a growing delay, until it is cancelled.</para>
/// <para>The sidecar accepts one application connection at a time, so run one client per sidecar. The control connection
/// carries delegations, so keep it on loopback or a private network, and protect the broker secret as you would a password.</para>
/// </remarks>
public sealed class JetstreamSpacesAppClient : IAsyncDisposable
{
    private static readonly TimeSpan s_initialReconnectDelay = TimeSpan.FromSeconds(1);

    private readonly Uri _controlUri;
    private readonly string _brokerSecret;
    private readonly IJetstreamSpacesAppBackend _backend;
    private readonly TimeProvider _timeProvider;
    private readonly TimeSpan _maximumReconnectDelay;
    private readonly ILogger _logger;
    private readonly JetstreamSpacesAppMetrics _metrics;
    private readonly JetstreamSpacesCatalogue _catalogue;
    private readonly CancellationTokenSource _disposed = new();

    private JetstreamSpacesAppConnection? _connection;
    private TaskCompletionSource? _runCompletion;
    private int _running;
    private int _disposing;

    /// <summary>
    /// Creates a new instance of <see cref="JetstreamSpacesAppClient"/>.
    /// </summary>
    /// <param name="service">
    /// The root of the sidecar's private listener, for example <c>http://127.0.0.1:3002</c>. <c>ws</c> and <c>wss</c> are also
    /// accepted. The client connects to its <c>/app</c> path.
    /// </param>
    /// <param name="brokerSecret">The secret shared with the sidecar through its <c>--broker-token-file</c>.</param>
    /// <param name="backend">The application backend, which answers the sidecar's requests.</param>
    /// <param name="options">Options for the client, if any.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/>, <paramref name="brokerSecret"/> or <paramref name="backend"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="service"/> is not an absolute <c>http</c>, <c>https</c>, <c>ws</c> or <c>wss</c> URI, or has
    /// user information, a path, a query or a fragment, or when <paramref name="brokerSecret"/>, once trimmed, is empty or has a
    /// character other than printable ASCII.
    /// </exception>
    public JetstreamSpacesAppClient(
        Uri service,
        string brokerSecret,
        IJetstreamSpacesAppBackend backend,
        JetstreamSpacesAppClientOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(backend);

        _controlUri = ToControlUri(service);
        _brokerSecret = JetstreamSpacesProtocol.ValidateBrokerSecret(brokerSecret);
        _backend = backend;

        options ??= new JetstreamSpacesAppClientOptions();
        _timeProvider = options.TimeProvider;
        _maximumReconnectDelay = options.MaximumReconnectDelay;
        _logger = options.LoggerFactory?.CreateLogger<JetstreamSpacesAppClient>() ?? NullLogger<JetstreamSpacesAppClient>.Instance;
        _metrics = new JetstreamSpacesAppMetrics(options.MeterFactory);
        _catalogue = new JetstreamSpacesCatalogue(backend, _timeProvider);
    }

    /// <summary>
    /// Gets a flag indicating whether the client is connected to the sidecar.
    /// </summary>
    public bool IsConnected => Volatile.Read(ref _connection) is not null;

    /// <summary>
    /// Connects to the sidecar and serves its requests, reconnecting whenever the connection is lost, until cancelled.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token which stops the client.</param>
    /// <returns>A task which completes when the client stops.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the client is already running.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the client has been disposed before the call.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled, or the client is disposed whilst running.</exception>
    /// <remarks>
    /// <para>A failed connection is logged, not thrown. The delay before reconnecting starts at one second and doubles after each
    /// failure, with jitter, up to <see cref="JetstreamSpacesAppClientOptions.MaximumReconnectDelay"/>. It resets once a
    /// connection succeeds.</para>
    /// <para>The task never completes successfully. As with a pending <see cref="HttpClient"/> request, disposing the client
    /// stops it with an <see cref="OperationCanceledException"/>.</para>
    /// </remarks>
    public async Task RunAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposing) != 0, this);

        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            throw new InvalidOperationException("The client is already running.");
        }

        TaskCompletionSource runCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Volatile.Write(ref _runCompletion, runCompletion);

        try
        {
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposed.Token);
            CancellationToken token = linked.Token;

            int failures = 0;
            while (!token.IsCancellationRequested)
            {
                if (await ConnectAndServeAsync(token).ConfigureAwait(false))
                {
                    failures = 0;
                }
                else
                {
                    failures++;
                }

                if (token.IsCancellationRequested)
                {
                    break;
                }

                TimeSpan delay = GetReconnectDelay(failures);
                JetstreamSpacesAppLogger.Reconnecting(_logger, delay);

                try
                {
                    await Task.Delay(delay, _timeProvider, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    break;
                }
            }

            // The loop only ends once the caller cancels or the client is disposed.
            cancellationToken.ThrowIfCancellationRequested();
            throw new OperationCanceledException("The client has been disposed.", token);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
            runCompletion.TrySetResult();
        }
    }

    /// <summary>
    /// Tells the sidecar a new space is in the application's catalogue, so it starts reading it without waiting for its next
    /// full reconciliation.
    /// </summary>
    /// <param name="space">The space, which must already be committed to the catalogue.</param>
    /// <param name="cancellationToken">A cancellation token.</param>
    /// <returns><see langword="null"/> if the sidecar accepted the notification, otherwise the error.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="space"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="space"/> is a record, or does not have a DID authority.</exception>
    /// <exception cref="ObjectDisposedException">Thrown when the client has been disposed before the call.</exception>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled, or the client is disposed during the call.</exception>
    /// <remarks>
    /// <para>This makes a single attempt, with a deadline of 12 seconds. It returns <see cref="JetstreamSpacesAppError.Unavailable"/>
    /// if the client is not connected, the deadline passes, the connection closes, or the sidecar is busy. A timeout does not
    /// mean the sidecar rejected the notification, and notifying again for the same space is safe. Retry
    /// <see cref="JetstreamSpacesAppError.Unavailable"/> with a growing, jittered delay and an overall deadline; other errors are
    /// permanent.</para>
    /// <para>As with a pending <see cref="HttpClient"/> request, disposing the client cancels a notification in progress.</para>
    /// <para>A notification only hints that the sidecar should look at the space. It does not add the space to the catalogue, and
    /// a failed notification does not remove it. The sidecar finds missed spaces when it next reconciles the catalogue.</para>
    /// <para>Do not hold authorization or catalogue locks whilst notifying or waiting to retry.</para>
    /// </remarks>
    public async Task<JetstreamSpacesAppError?> NotifySpaceAvailable(SpaceAtUri space, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(space);
        if (!JetstreamSpacesProtocol.IsManageableSpace(space))
        {
            throw new ArgumentException("The space must not be a record, and must have a DID authority.", nameof(space));
        }

        byte[] parameters = EncodeNotifyParameters(space);
        if (parameters.Length > JetstreamSpacesProtocol.MaximumNotifyParametersSize)
        {
            throw new ArgumentException("The space is too long to send.", nameof(space));
        }

        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposing) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        CancellationToken disposed;
        try
        {
            disposed = _disposed.Token;
        }
        catch (ObjectDisposedException)
        {
            // The client finished disposing after the check above.
            throw new ObjectDisposedException(GetType().FullName);
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, disposed);

        JetstreamSpacesAppConnection? connection = Volatile.Read(ref _connection);
        JetstreamSpacesAppError? result = connection is null ?
            JetstreamSpacesAppError.Unavailable :
            await connection.CallAsync(JetstreamSpacesProtocol.NotifySpaceAvailableMethod, parameters, linked.Token).ConfigureAwait(false);

        // Disposal closes the connection, which can fail the call as Unavailable before the cancellation is observed.
        if (result == JetstreamSpacesAppError.Unavailable && disposed.IsCancellationRequested)
        {
            throw new OperationCanceledException("The client has been disposed.", disposed);
        }

        _metrics.RecordNotification(result);
        return result;
    }

    /// <summary>
    /// Stops the client, closing its connection, and waits for it to stop.
    /// </summary>
    /// <returns>A task which completes when the client has stopped.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposing, 1) != 0)
        {
            return;
        }

        await _disposed.CancelAsync().ConfigureAwait(false);

        if (Volatile.Read(ref _runCompletion) is { } runCompletion)
        {
            await runCompletion.Task.ConfigureAwait(false);
        }

        _catalogue.Dispose();
        _disposed.Dispose();
    }

    /// <summary>
    /// Connects to the sidecar and serves the connection until it closes.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token which stops the client.</param>
    /// <returns><see langword="true"/> if the connection was established.</returns>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A failed connection is logged and retried.")]
    private async Task<bool> ConnectAndServeAsync(CancellationToken cancellationToken)
    {
        ClientWebSocket socket = CreateSocket();
        try
        {
            JetstreamSpacesAppLogger.Connecting(_logger, _controlUri);

            try
            {
                using CancellationTokenSource deadline = new(JetstreamSpacesProtocol.s_requestDeadline, _timeProvider);
                using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, cancellationToken);
                await socket.ConnectAsync(_controlUri, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return false;
            }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException or HttpRequestException)
            {
                _metrics.ConnectionFailures.Add(1);
                JetstreamSpacesAppLogger.ConnectFailed(_logger, socket.HttpStatusCode, ex);
                return false;
            }

            if (!string.Equals(socket.SubProtocol, JetstreamSpacesProtocol.Subprotocol, StringComparison.Ordinal))
            {
                _metrics.ConnectionFailures.Add(1);
                JetstreamSpacesAppLogger.WrongSubprotocol(_logger, socket.SubProtocol);
                socket.Abort();
                return false;
            }

            JetstreamSpacesAppLogger.Connected(_logger);
            _metrics.ConnectionsOpened.Add(1);
            _metrics.ActiveConnections.Add(1);

            using JetstreamSpacesAppConnection connection = new(socket, _backend, _catalogue, _metrics, _logger, _timeProvider);
            Volatile.Write(ref _connection, connection);
            try
            {
                await connection.RunAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _connection, null);
                _metrics.ActiveConnections.Add(-1);
                _metrics.ConnectionsClosed.Add(1);
            }

            return true;
        }
        finally
        {
            socket.Dispose();
        }
    }

    /// <summary>
    /// Creates a socket configured for the control connection: authenticated, without a proxy or <c>Origin</c> header, asking
    /// for the protocol's subprotocol, and pinging the sidecar.
    /// </summary>
    /// <returns>The socket.</returns>
    private ClientWebSocket CreateSocket()
    {
        ClientWebSocket socket = new();
        socket.Options.Proxy = null;
        socket.Options.AddSubProtocol(JetstreamSpacesProtocol.Subprotocol);
        socket.Options.SetRequestHeader("Authorization", $"Bearer {_brokerSecret}");
        socket.Options.KeepAliveInterval = JetstreamSpacesProtocol.s_keepAliveInterval;
#if NET9_0_OR_GREATER
        socket.Options.KeepAliveTimeout = JetstreamSpacesProtocol.s_keepAliveTimeout;
#endif
        socket.Options.CollectHttpResponseDetails = true;
        return socket;
    }

    /// <summary>
    /// Gets the delay before the next connection attempt: one second, doubled for each failure up to the maximum, then jittered
    /// down by up to half so reconnecting clients spread out.
    /// </summary>
    /// <param name="failures">The number of consecutive failed connection attempts.</param>
    /// <returns>The delay.</returns>
    [SuppressMessage("Security", "CA5394:Do not use insecure randomness", Justification = "Jitter is not security sensitive.")]
    private TimeSpan GetReconnectDelay(int failures)
    {
        double capped = Math.Min(
            _maximumReconnectDelay.TotalMilliseconds,
            s_initialReconnectDelay.TotalMilliseconds * Math.Pow(2, Math.Min(failures, 30)));
        return TimeSpan.FromMilliseconds(capped * (0.5 + (Random.Shared.NextDouble() / 2)));
    }

    /// <summary>
    /// Checks the service URI and converts it to the control endpoint's URI.
    /// </summary>
    /// <param name="service">The service URI.</param>
    /// <returns>The control endpoint's <c>ws</c> or <c>wss</c> URI.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="service"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">Thrown when <paramref name="service"/> is not a valid sidecar root.</exception>
    internal static Uri ToControlUri(Uri service)
    {
        ArgumentNullException.ThrowIfNull(service);

        if (!service.IsAbsoluteUri)
        {
            throw new ArgumentException("The service must be an absolute URI.", nameof(service));
        }

        string scheme = service.Scheme switch
        {
            "http" or "ws" => "ws",
            "https" or "wss" => "wss",
            _ => throw new ArgumentException("The service must use http, https, ws or wss.", nameof(service))
        };

        if (service.UserInfo.Length != 0 ||
            service.AbsolutePath != "/" ||
            service.Query.Length != 0 ||
            service.Fragment.Length != 0)
        {
            throw new ArgumentException("The service must not have user information, a path, a query or a fragment.", nameof(service));
        }

        UriBuilder builder = new(service)
        {
            Scheme = scheme,
            Port = service.IsDefaultPort ? -1 : service.Port,
            Path = JetstreamSpacesProtocol.Path
        };

        return builder.Uri;
    }

    /// <summary>
    /// Encodes <c>notifySpaceAvailable</c> parameters.
    /// </summary>
    /// <param name="space">The space.</param>
    /// <returns>The encoded parameters object.</returns>
    private static byte[] EncodeNotifyParameters(SpaceAtUri space)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("space", space.ToString());
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }
}
