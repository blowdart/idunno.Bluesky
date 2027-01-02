// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto.Jetstream.Spaces;

/// <summary>
/// One control connection to a <c>jetstream-spaces</c> sidecar, which dispatches the sidecar's requests to the application's
/// backend, routes responses to the application's calls, and enforces the protocol's framing, ordering and capacity rules.
/// </summary>
/// <remarks>
/// <para>A connection is never reused. When it closes its pending calls fail with <see cref="JetstreamSpacesAppError.Unavailable"/>
/// and its handlers are cancelled; nothing moves to a later connection.</para>
/// <para>Each side numbers its own requests, so outgoing calls and incoming requests are tracked separately. Writes are
/// serialized so whole messages never interleave, and outgoing identifiers are allocated under the same lock, so they reach
/// the wire in order.</para>
/// </remarks>
internal sealed class JetstreamSpacesAppConnection : IDisposable
{
    private const int ReceiveChunkSize = 16 * 1024;
    private const int RetainedBufferSize = 64 * 1024;
    private const string UnknownMethodTag = "unknown";

    private static readonly JsonDocumentOptions s_documentOptions = new() { MaxDepth = 64 };

    private readonly WebSocket _socket;
    private readonly IJetstreamSpacesAppBackend _backend;
    private readonly JetstreamSpacesCatalogue _catalogue;
    private readonly JetstreamSpacesAppMetrics _metrics;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;

    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<ulong, TaskCompletionSource<JetstreamSpacesAppError?>> _pendingCalls = new();
    private readonly ConcurrentDictionary<ulong, Task> _handlers = new();

    private ulong _lastIncomingId;
    private ulong _lastOutgoingId;
    private int _activeHandlers;
    private int _queuedWrites;

    /// <summary>
    /// Creates a new instance of <see cref="JetstreamSpacesAppConnection"/> over an open socket.
    /// </summary>
    /// <param name="socket">The open socket, which has negotiated the protocol's subprotocol.</param>
    /// <param name="backend">The application backend requests are dispatched to.</param>
    /// <param name="catalogue">The catalogue served to <c>listManagedSpaces</c>.</param>
    /// <param name="metrics">The metrics to record to.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="timeProvider">The clock for request deadlines.</param>
    internal JetstreamSpacesAppConnection(
        WebSocket socket,
        IJetstreamSpacesAppBackend backend,
        JetstreamSpacesCatalogue catalogue,
        JetstreamSpacesAppMetrics metrics,
        ILogger logger,
        TimeProvider timeProvider)
    {
        _socket = socket;
        _backend = backend;
        _catalogue = catalogue;
        _metrics = metrics;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    /// <summary>
    /// Reads and dispatches messages until the connection closes, then fails pending calls and waits for handlers to finish.
    /// </summary>
    /// <param name="cancellationToken">A cancellation token which closes the connection.</param>
    /// <returns>A task which completes when the connection has closed and every handler has finished.</returns>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A failed connection is logged and ends; the client reconnects.")]
    internal async Task RunAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenRegistration registration = cancellationToken.Register(static state => ((JetstreamSpacesAppConnection)state!).Abort(), this);

        try
        {
            await ReceiveLoopAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            // Closing.
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or IOException)
        {
            if (!_lifetime.IsCancellationRequested)
            {
                JetstreamSpacesAppLogger.ConnectionFailed(_logger, ex);
            }
        }
        finally
        {
            Shutdown();
            await DrainHandlersAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Sends a request to the sidecar and waits for its response.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <param name="parameters">The encoded parameters object.</param>
    /// <param name="cancellationToken">The caller's cancellation token.</param>
    /// <returns><see langword="null"/> on success, otherwise the error.</returns>
    /// <exception cref="OperationCanceledException">Thrown when <paramref name="cancellationToken"/> is cancelled.</exception>
    /// <remarks>
    /// <para>The call fails with <see cref="JetstreamSpacesAppError.Unavailable"/> if the connection is closed or at capacity,
    /// the 12 second deadline passes, or the connection closes before a response arrives.</para>
    /// </remarks>
    internal async Task<JetstreamSpacesAppError?> CallAsync(string method, ReadOnlyMemory<byte> parameters, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (_lifetime.IsCancellationRequested || _pendingCalls.Count >= JetstreamSpacesProtocol.MaximumConcurrentOperations)
        {
            return JetstreamSpacesAppError.Unavailable;
        }

        TaskCompletionSource<JetstreamSpacesAppError?> completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ulong id = 0;

        try
        {
            // The connection may have closed, and been disposed, since the check above.
            using CancellationTokenSource deadline = new(JetstreamSpacesProtocol.s_requestDeadline, _timeProvider);
            using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, _lifetime.Token, cancellationToken);

            if (!TryReserveWrite())
            {
                return JetstreamSpacesAppError.Unavailable;
            }

            try
            {
                await _writeLock.WaitAsync(linked.Token).ConfigureAwait(false);
                try
                {
                    if (_lastOutgoingId == ulong.MaxValue)
                    {
                        // Identifiers must never be reused, so an exhausted connection has to be replaced.
                        Abort();
                        return JetstreamSpacesAppError.Unavailable;
                    }

                    id = _lastOutgoingId + 1;
                    Volatile.Write(ref _lastOutgoingId, id);
                    _pendingCalls[id] = completion;

                    byte[] message = EncodeRequest(id, method, parameters.Span);
                    await _socket.SendAsync(message, WebSocketMessageType.Text, endOfMessage: true, linked.Token).ConfigureAwait(false);
                }
                finally
                {
                    _writeLock.Release();
                }
            }
            finally
            {
                ReleaseWrite();
            }

            return await completion.Task.WaitAsync(linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return JetstreamSpacesAppError.Unavailable;
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or IOException)
        {
            return JetstreamSpacesAppError.Unavailable;
        }
        finally
        {
            if (id != 0)
            {
                // Retire the identifier, so a late response is ignored.
                _pendingCalls.TryRemove(id, out _);
            }
        }
    }

    /// <summary>
    /// Stops the connection without a closing handshake.
    /// </summary>
    internal void Abort()
    {
        if (!_lifetime.IsCancellationRequested)
        {
            try
            {
                _lifetime.Cancel();
            }
            catch (ObjectDisposedException)
            {
                // Already disposed.
            }
        }

        _socket.Abort();
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        _lifetime.Dispose();
        _writeLock.Dispose();
    }

    /// <summary>
    /// Reads whole messages until the sidecar closes the connection or violates the protocol.
    /// </summary>
    /// <returns>A task which completes when reading stops.</returns>
    private async Task ReceiveLoopAsync()
    {
        ArrayBufferWriter<byte> buffer = new(ReceiveChunkSize);
        CancellationToken token = _lifetime.Token;

        while (!token.IsCancellationRequested)
        {
            int allowed = Math.Min(ReceiveChunkSize, JetstreamSpacesProtocol.MaximumMessageSize - buffer.WrittenCount + 1);
            Memory<byte> chunk = buffer.GetMemory(allowed)[..allowed];

            ValueWebSocketReceiveResult received = await _socket.ReceiveAsync(chunk, token).ConfigureAwait(false);

            if (received.MessageType == WebSocketMessageType.Close)
            {
                JetstreamSpacesAppLogger.Closed(_logger, _socket.CloseStatus, _socket.CloseStatusDescription);
                await CloseAsync(WebSocketCloseStatus.NormalClosure, null).ConfigureAwait(false);
                return;
            }

            buffer.Advance(received.Count);

            if (received.MessageType == WebSocketMessageType.Binary)
            {
                await ViolationAsync(WebSocketCloseStatus.InvalidMessageType, "Binary messages are not supported.").ConfigureAwait(false);
                return;
            }

            if (buffer.WrittenCount > JetstreamSpacesProtocol.MaximumMessageSize)
            {
                await ViolationAsync(WebSocketCloseStatus.MessageTooBig, "The message is too large.").ConfigureAwait(false);
                return;
            }

            if (!received.EndOfMessage)
            {
                continue;
            }

            string? violation = ProcessMessage(buffer.WrittenMemory, out bool overloaded);

            if (overloaded)
            {
                await ViolationAsync((WebSocketCloseStatus)1013, "Too many requests are in progress.").ConfigureAwait(false);
                return;
            }

            if (violation is not null)
            {
                await ViolationAsync(WebSocketCloseStatus.ProtocolError, violation).ConfigureAwait(false);
                return;
            }

            if (buffer.Capacity > RetainedBufferSize)
            {
                buffer = new ArrayBufferWriter<byte>(ReceiveChunkSize);
            }
            else
            {
                buffer.Clear();
            }
        }
    }

    /// <summary>
    /// Validates a whole message and dispatches it as a request or a response.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="overloaded">Set when a request arrived with every handler slot and the write queue full.</param>
    /// <returns>A description of the protocol violation, or <see langword="null"/> if the message was valid.</returns>
    private string? ProcessMessage(ReadOnlyMemory<byte> message, out bool overloaded)
    {
        overloaded = false;

        // The runtime's WebSocket already closes with 1007 on invalid UTF-8 in a text frame; this is a backstop.
        if (!Utf8.IsValid(message.Span))
        {
            return "The message is not valid UTF-8.";
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(message, s_documentOptions);
        }
        catch (JsonException)
        {
            return "The message is not valid JSON.";
        }

        using (document)
        {
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return "The message is not an object.";
            }

            JsonElement? id = null, method = null, parameters = null, result = null, error = null;
            HashSet<string> seen = [with(StringComparer.Ordinal)];
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    return "The envelope repeats a property.";
                }

                switch (property.Name)
                {
                    case "id":
                        id = property.Value;
                        break;
                    case "method":
                        method = property.Value;
                        break;
                    case "params":
                        parameters = property.Value;
                        break;
                    case "result":
                        result = property.Value;
                        break;
                    case "error":
                        error = property.Value;
                        break;
                    default:
                        return "The envelope has an unknown property.";
                }
            }

            if (id is not { ValueKind: JsonValueKind.String } ||
                !JetstreamSpacesProtocol.TryParseId(id.Value.GetString()!, out ulong messageId))
            {
                return "The envelope identifier is missing or is not canonical.";
            }

            int kinds = (method is null ? 0 : 1) + (result is null ? 0 : 1) + (error is null ? 0 : 1);
            if (kinds != 1)
            {
                return "The envelope must have exactly one of method, result or error.";
            }

            if (method is not null)
            {
                if (method.Value.ValueKind != JsonValueKind.String || method.Value.GetString() is not { Length: > 0 } methodName)
                {
                    return "The request method must be a nonempty string.";
                }

                if (parameters is not { ValueKind: JsonValueKind.Object })
                {
                    return "The request parameters must be an object.";
                }

                if (messageId <= _lastIncomingId)
                {
                    return "The request identifier was reused or is out of order.";
                }

                _lastIncomingId = messageId;
                overloaded = !Admit(messageId, methodName, parameters.Value.Clone());
                return null;
            }

            if (parameters is not null)
            {
                return "A response must not have parameters.";
            }

            JetstreamSpacesAppError? responseError = null;
            if (result is not null && result.Value.ValueKind != JsonValueKind.Object)
            {
                return "A response result must be an object.";
            }

            if (error is not null)
            {
                if (error.Value.ValueKind != JsonValueKind.String ||
                    !JetstreamSpacesProtocol.TryParseError(error.Value.GetString(), out JetstreamSpacesAppError parsed))
                {
                    return "A response error must be one the protocol defines.";
                }

                responseError = parsed;
            }

            if (messageId > Volatile.Read(ref _lastOutgoingId))
            {
                return "The response is for a request which was never sent.";
            }

            // A response for a retired identifier, one which timed out or was already answered, is ignored.
            if (_pendingCalls.TryRemove(messageId, out TaskCompletionSource<JetstreamSpacesAppError?>? completion))
            {
                completion.TrySetResult(responseError);
            }

            return null;
        }
    }

    /// <summary>
    /// Starts a handler for a request, or refuses it with <see cref="JetstreamSpacesAppError.Unavailable"/> when every handler
    /// slot is in use.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="method">The method.</param>
    /// <param name="parameters">The parameters, cloned so they outlive the message.</param>
    /// <returns><see langword="false"/> if the request could be neither handled nor refused, and the connection must close.</returns>
    private bool Admit(ulong id, string method, JsonElement parameters)
    {
        if (Interlocked.Increment(ref _activeHandlers) > JetstreamSpacesProtocol.MaximumConcurrentOperations)
        {
            Interlocked.Decrement(ref _activeHandlers);

            if (Volatile.Read(ref _queuedWrites) >= JetstreamSpacesProtocol.MaximumQueuedWrites)
            {
                return false;
            }

            string tag = IsKnownMethod(method) ? method : UnknownMethodTag;
            _metrics.RecordRequest(tag, JetstreamSpacesAppError.Unavailable, TimeSpan.Zero);
            Track(id, RefuseAsync(id, JetstreamSpacesAppError.Unavailable));
            return true;
        }

        Track(id, Task.Run(() => HandleAsync(id, method, parameters), CancellationToken.None));
        return true;
    }

    /// <summary>
    /// Tracks a handler so the connection can wait for it when closing.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="handler">The handler.</param>
    private void Track(ulong id, Task handler)
    {
        _handlers[id] = handler;
        handler.ContinueWith(
            _ => _handlers.TryRemove(id, out Task? _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    /// <summary>
    /// Sends an error for a request which could not be admitted.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="error">The error.</param>
    /// <returns>A task which completes when the error has been written, or writing it failed.</returns>
    private async Task RefuseAsync(ulong id, JetstreamSpacesAppError error)
    {
        using CancellationTokenSource deadline = new(JetstreamSpacesProtocol.s_requestDeadline, _timeProvider);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, _lifetime.Token);
        await TrySendErrorAsync(id, error, linked.Token).ConfigureAwait(false);
    }

    /// <summary>
    /// Handles an admitted request within its deadline and sends exactly one response, unless the connection closes first.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="method">The method.</param>
    /// <param name="parameters">The parameters.</param>
    /// <returns>A task which completes when the request has been handled.</returns>
    private async Task HandleAsync(ulong id, string method, JsonElement parameters)
    {
        long started = _timeProvider.GetTimestamp();
        string tag = IsKnownMethod(method) ? method : UnknownMethodTag;
        JetstreamSpacesAppError? outcome = JetstreamSpacesAppError.Unavailable;

        using CancellationTokenSource deadline = new(JetstreamSpacesProtocol.s_requestDeadline, _timeProvider);
        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token, _lifetime.Token);

        try
        {
            outcome = method switch
            {
                JetstreamSpacesProtocol.ListManagedSpacesMethod => await HandleListManagedSpacesAsync(id, parameters, linked.Token).ConfigureAwait(false),
                JetstreamSpacesProtocol.GetAuthorizationMethod => await HandleGetAuthorizationAsync(id, parameters, linked.Token).ConfigureAwait(false),
                _ => await HandleUnknownMethodAsync(id, method, linked.Token).ConfigureAwait(false)
            };
        }
        finally
        {
            Interlocked.Decrement(ref _activeHandlers);
            _metrics.RecordRequest(tag, outcome, _timeProvider.GetElapsedTime(started));
        }
    }

    /// <summary>
    /// Refuses a method the client does not implement.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="method">The method.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    /// <returns>The error sent.</returns>
    private async Task<JetstreamSpacesAppError?> HandleUnknownMethodAsync(ulong id, string method, CancellationToken cancellationToken)
    {
        JetstreamSpacesAppLogger.UnknownMethod(_logger, method);
        await TrySendErrorAsync(id, JetstreamSpacesAppError.MethodNotFound, cancellationToken).ConfigureAwait(false);
        return JetstreamSpacesAppError.MethodNotFound;
    }

    /// <summary>
    /// Serves a page of the application's catalogue.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="parameters">The parameters, <c>{limit?, cursor?}</c>.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    /// <returns>The error sent, or <see langword="null"/> if a page was sent.</returns>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A backend failure is sent to the sidecar as InternalServerError and logged.")]
    private async Task<JetstreamSpacesAppError?> HandleListManagedSpacesAsync(ulong id, JsonElement parameters, CancellationToken cancellationToken)
    {
        int limit = JetstreamSpacesProtocol.DefaultCatalogueLimit;
        string? cursor = null;

        bool valid = JetstreamSpacesProtocol.HasUniqueProperties(parameters);
        if (valid)
        {
            foreach (JsonProperty property in parameters.EnumerateObject())
            {
                switch (property.Name)
                {
                    case "limit" when property.Value.ValueKind == JsonValueKind.Number &&
                                      property.Value.TryGetInt32(out int requested) &&
                                      requested is >= 1 and <= JetstreamSpacesProtocol.MaximumCatalogueLimit:
                        limit = requested;
                        break;
                    case "cursor" when property.Value.ValueKind == JsonValueKind.String:
                        cursor = property.Value.GetString();
                        break;
                    default:
                        valid = false;
                        break;
                }
            }
        }

        if (!valid)
        {
            return await SendErrorAsync(id, JetstreamSpacesAppError.InvalidRequest, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            while (true)
            {
                (JetstreamSpacesCatalogue.PageStatus status, JetstreamSpacesCatalogue.Page? page) =
                    await _catalogue.GetPageAsync(limit, cursor, cancellationToken).ConfigureAwait(false);

                switch (status)
                {
                    case JetstreamSpacesCatalogue.PageStatus.InvalidCursor:
                        return await SendErrorAsync(id, JetstreamSpacesAppError.InvalidRequest, cancellationToken).ConfigureAwait(false);

                    case JetstreamSpacesCatalogue.PageStatus.InvalidCatalogue:
                        JetstreamSpacesAppLogger.CatalogueInvalid(_logger, "An entry is missing, is a record rather than a space, or does not have a DID authority.");
                        return await SendErrorAsync(id, JetstreamSpacesAppError.InternalServerError, cancellationToken).ConfigureAwait(false);
                }

                byte[] message = EncodeResponse(id, writer => WriteCataloguePage(writer, page!));
                if (message.Length <= JetstreamSpacesProtocol.MaximumMessageSize)
                {
                    await SendAsync(message, cancellationToken).ConfigureAwait(false);
                    return null;
                }

                if (limit == 1)
                {
                    JetstreamSpacesAppLogger.CatalogueInvalid(_logger, "A single space is too large to send.");
                    return await SendErrorAsync(id, JetstreamSpacesAppError.InternalServerError, cancellationToken).ConfigureAwait(false);
                }

                // The page does not fit in a message, so send a smaller one; the cursor resumes where it ends.
                limit /= 2;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            return JetstreamSpacesAppError.Unavailable;
        }

        catch (Exception ex) when (ex is not WebSocketException and not ObjectDisposedException and not IOException)
        {
            JetstreamSpacesAppLogger.CatalogueFailed(_logger, ex);
        }
        catch (Exception ex)
        {
            JetstreamSpacesAppLogger.ResponseFailed(_logger, ex);
            return JetstreamSpacesAppError.Unavailable;
        }

        return await SendErrorAsync(id, JetstreamSpacesAppError.InternalServerError, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Asks the backend to authorize the sidecar to read a space, and sends its response, its refusal, or an error.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="parameters">The parameters, <c>{space, excludeGrantIds?}</c>.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    /// <returns>The error sent, or <see langword="null"/> if the backend responded.</returns>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A backend failure is sent to the sidecar as InternalServerError and logged.")]
    private async Task<JetstreamSpacesAppError?> HandleGetAuthorizationAsync(ulong id, JsonElement parameters, CancellationToken cancellationToken)
    {
        if (!TryParseAuthorizationParameters(parameters, out SpaceAtUri? space, out IReadOnlyList<string>? excludeGrantIds))
        {
            return await SendErrorAsync(id, JetstreamSpacesAppError.InvalidRequest, cancellationToken).ConfigureAwait(false);
        }

        JetstreamSpacesAuthorizationRequest request = new(
            space,
            excludeGrantIds,
            (result, token) => SendAsync(EncodeResponse(id, writer => writer.WriteRawValue(result.Span, skipInputValidation: true)), token, clear: true),
            cancellationToken);

        JetstreamSpacesAuthorizationRefusal? refusal;
        try
        {
            refusal = await _backend.Authorize(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            request.Close();
            return request.HasResponded ? null : JetstreamSpacesAppError.Unavailable;
        }
        catch (Exception ex)
        {
            JetstreamSpacesAppLogger.AuthorizationFailed(_logger, space, ex);
            if (request.Close())
            {
                return await SendErrorAsync(id, JetstreamSpacesAppError.InternalServerError, cancellationToken).ConfigureAwait(false);
            }

            return request.HasResponded ? null : JetstreamSpacesAppError.InternalServerError;
        }

        if (!request.Close())
        {
            if (refusal is not null && request.HasResponded)
            {
                JetstreamSpacesAppLogger.RefusalAfterResponse(_logger, space, refusal.Value);
            }

            return request.HasResponded ? null : JetstreamSpacesAppError.Unavailable;
        }

        if (refusal is null)
        {
            JetstreamSpacesAppLogger.AuthorizationNotAnswered(_logger, space);
            return await SendErrorAsync(id, JetstreamSpacesAppError.InternalServerError, cancellationToken).ConfigureAwait(false);
        }

        JetstreamSpacesAppError error = Enum.IsDefined(refusal.Value) ?
            JetstreamSpacesProtocol.ToError(refusal.Value) :
            JetstreamSpacesAppError.InternalServerError;

        return await SendErrorAsync(id, error, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Parses and validates <c>getAuthorization</c> parameters.
    /// </summary>
    /// <param name="parameters">The parameters.</param>
    /// <param name="space">The space.</param>
    /// <param name="excludeGrantIds">The excluded grant identifiers, empty if none were sent.</param>
    /// <returns><see langword="true"/> if the parameters are valid.</returns>
    internal static bool TryParseAuthorizationParameters(
        JsonElement parameters,
        [NotNullWhen(true)] out SpaceAtUri? space,
        [NotNullWhen(true)] out IReadOnlyList<string>? excludeGrantIds)
    {
        space = null;
        excludeGrantIds = null;

        if (Encoding.UTF8.GetByteCount(parameters.GetRawText()) > JetstreamSpacesProtocol.MaximumAuthorizationParametersSize ||
            !JetstreamSpacesProtocol.HasUniqueProperties(parameters))
        {
            return false;
        }

        SpaceAtUri? parsedSpace = null;
        List<string> excluded = [];
        foreach (JsonProperty property in parameters.EnumerateObject())
        {
            switch (property.Name)
            {
                case "space" when property.Value.ValueKind == JsonValueKind.String &&
                                  JetstreamSpacesProtocol.TryParseSpace(property.Value.GetString(), out SpaceAtUri? candidate):
                    parsedSpace = candidate;
                    break;

                case "excludeGrantIds" when property.Value.ValueKind == JsonValueKind.Array &&
                                            property.Value.GetArrayLength() <= JetstreamSpacesProtocol.MaximumExcludedGrants:
                    foreach (JsonElement item in property.Value.EnumerateArray())
                    {
                        if (item.ValueKind != JsonValueKind.String ||
                            item.GetString() is not { } grantId ||
                            grantId.EnumerateRunes().Count() > JetstreamSpacesProtocol.MaximumGrantIdLength)
                        {
                            return false;
                        }

                        excluded.Add(grantId);
                    }

                    break;

                default:
                    return false;
            }
        }

        if (parsedSpace is null)
        {
            return false;
        }

        space = parsedSpace;
        excludeGrantIds = excluded.AsReadOnly();
        return true;
    }

    /// <summary>
    /// Writes a catalogue page result object.
    /// </summary>
    /// <param name="writer">The writer.</param>
    /// <param name="page">The page.</param>
    private static void WriteCataloguePage(Utf8JsonWriter writer, JetstreamSpacesCatalogue.Page page)
    {
        writer.WriteStartObject();
        writer.WriteStartArray("spaces");
        foreach (string space in page.Spaces)
        {
            writer.WriteStringValue(space);
        }

        writer.WriteEndArray();
        writer.WriteString("revision", page.Revision);
        if (page.Cursor is not null)
        {
            writer.WriteString("cursor", page.Cursor);
        }

        writer.WriteEndObject();
    }

    /// <summary>
    /// Sends an error response, and returns the error.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="error">The error.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    /// <returns><paramref name="error"/>.</returns>
    private async Task<JetstreamSpacesAppError?> SendErrorAsync(ulong id, JetstreamSpacesAppError error, CancellationToken cancellationToken)
    {
        await TrySendErrorAsync(id, error, cancellationToken).ConfigureAwait(false);
        return error;
    }

    /// <summary>
    /// Sends an error response, logging rather than throwing if it cannot be written.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="error">The error.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    /// <returns>A task which completes when the error has been written, or writing it failed.</returns>
    private async Task TrySendErrorAsync(ulong id, JetstreamSpacesAppError error, CancellationToken cancellationToken)
    {
        try
        {
            byte[] message = EncodeEnvelope(id, writer => writer.WriteString("error", JetstreamSpacesProtocol.ToWireValue(error)));
            await SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The deadline passed or the connection closed, so the sidecar has given up on the request.
        }
        catch (Exception ex) when (ex is WebSocketException or ObjectDisposedException or IOException or InvalidOperationException)
        {
            JetstreamSpacesAppLogger.ResponseFailed(_logger, ex);
        }
    }

    /// <summary>
    /// Writes a whole message, serialized with every other write and bounded by the write queue.
    /// </summary>
    /// <param name="message">The message.</param>
    /// <param name="cancellationToken">The request's cancellation token.</param>
    /// <param name="clear">Whether to zero the message once written, because it holds a secret.</param>
    /// <returns>A task which completes when the message has been written.</returns>
    /// <exception cref="InvalidOperationException">Thrown when the write queue is full.</exception>
    private async Task SendAsync(byte[] message, CancellationToken cancellationToken, bool clear = false)
    {
        try
        {
            if (!TryReserveWrite())
            {
                throw new InvalidOperationException("The write queue is full.");
            }

            try
            {
                await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await _socket.SendAsync(message, WebSocketMessageType.Text, endOfMessage: true, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    _writeLock.Release();
                }
            }
            finally
            {
                ReleaseWrite();
            }
        }
        finally
        {
            if (clear)
            {
                Array.Clear(message);
            }
        }
    }

    /// <summary>
    /// Reserves a place in the write queue.
    /// </summary>
    /// <returns><see langword="false"/> if the queue is full.</returns>
    private bool TryReserveWrite()
    {
        if (Interlocked.Increment(ref _queuedWrites) > JetstreamSpacesProtocol.MaximumQueuedWrites)
        {
            Interlocked.Decrement(ref _queuedWrites);
            return false;
        }

        return true;
    }

    /// <summary>
    /// Releases a place in the write queue.
    /// </summary>
    private void ReleaseWrite() => Interlocked.Decrement(ref _queuedWrites);

    /// <summary>
    /// Logs a protocol violation and closes the connection with the given status.
    /// </summary>
    /// <param name="status">The close status.</param>
    /// <param name="reason">The violation.</param>
    /// <returns>A task which completes when the connection has closed.</returns>
    private async Task ViolationAsync(WebSocketCloseStatus status, string reason)
    {
        JetstreamSpacesAppLogger.ProtocolViolation(_logger, status, reason);
        await CloseAsync(status, reason).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends a close frame, with a bounded wait, then stops the connection.
    /// </summary>
    /// <param name="status">The close status.</param>
    /// <param name="description">The close description.</param>
    /// <returns>A task which completes when the connection has closed.</returns>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A close failure is ignored and the socket aborted.")]
    private async Task CloseAsync(WebSocketCloseStatus status, string? description)
    {
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(5), _timeProvider);
            await _writeLock.WaitAsync(timeout.Token).ConfigureAwait(false);
            try
            {
                if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    await _socket.CloseOutputAsync(status, description, timeout.Token).ConfigureAwait(false);
                }
            }
            finally
            {
                _writeLock.Release();
            }
        }
        catch (Exception)
        {
            // The socket is aborted below.
        }

        Abort();
    }

    /// <summary>
    /// Cancels handlers and fails every pending call with <see cref="JetstreamSpacesAppError.Unavailable"/>.
    /// </summary>
    private void Shutdown()
    {
        Abort();

        foreach (ulong key in _pendingCalls.Keys)
        {
            if (_pendingCalls.TryRemove(key, out TaskCompletionSource<JetstreamSpacesAppError?>? completion))
            {
                completion.TrySetResult(JetstreamSpacesAppError.Unavailable);
            }
        }
    }

    /// <summary>
    /// Waits for every handler to finish, after they have been cancelled.
    /// </summary>
    /// <returns>A task which completes when every handler has finished.</returns>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Handlers observe their own failures; this only waits for them.")]
    private async Task DrainHandlersAsync()
    {
        Task[] handlers = [.. _handlers.Values];
        try
        {
            await Task.WhenAll(handlers).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Handlers log their own failures.
        }
    }

    /// <summary>
    /// Gets a flag indicating whether the client implements a method.
    /// </summary>
    /// <param name="method">The method.</param>
    /// <returns><see langword="true"/> if the method is implemented.</returns>
    private static bool IsKnownMethod(string method) =>
        method is JetstreamSpacesProtocol.ListManagedSpacesMethod or JetstreamSpacesProtocol.GetAuthorizationMethod;

    /// <summary>
    /// Encodes a request envelope.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="method">The method.</param>
    /// <param name="parameters">The encoded parameters object.</param>
    /// <returns>The encoded request.</returns>
    internal static byte[] EncodeRequest(ulong id, string method, ReadOnlySpan<byte> parameters)
    {
        ArrayBufferWriter<byte> buffer = new();
        using (Utf8JsonWriter writer = new(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("id", id.ToString(CultureInfo.InvariantCulture));
            writer.WriteString("method", method);
            writer.WritePropertyName("params");
            writer.WriteRawValue(parameters, skipInputValidation: true);
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>
    /// Encodes a successful response envelope.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="writeResult">Writes the result object.</param>
    /// <returns>The encoded response.</returns>
    internal static byte[] EncodeResponse(ulong id, Action<Utf8JsonWriter> writeResult) =>
        EncodeEnvelope(id, writer =>
        {
            writer.WritePropertyName("result");
            writeResult(writer);
        });

    /// <summary>
    /// Encodes a response envelope, zeroing the intermediate buffer as it may hold a secret.
    /// </summary>
    /// <param name="id">The request identifier.</param>
    /// <param name="writeBody">Writes the envelope's other property.</param>
    /// <returns>The encoded response.</returns>
    private static byte[] EncodeEnvelope(ulong id, Action<Utf8JsonWriter> writeBody)
    {
        ArrayBufferWriter<byte> buffer = new();
        try
        {
            using (Utf8JsonWriter writer = new(buffer))
            {
                writer.WriteStartObject();
                writer.WriteString("id", id.ToString(CultureInfo.InvariantCulture));
                writeBody(writer);
                writer.WriteEndObject();
            }

            return buffer.WrittenSpan.ToArray();
        }
        finally
        {
            buffer.Clear();
        }
    }
}
