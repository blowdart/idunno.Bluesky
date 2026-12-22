# Reading the PLC directory stream

`PlcDirectoryStream` reads the [PLC directory's export WebSocket](https://web.plc.directory/spec/v0.1/did-plc).
Unlike Jetstream and the Firehose, it reports PLC DID operations, not repository records. The default endpoint is `wss://plc.directory/export/stream`.

```csharp
using idunno.AtProto.Plc;

PlcDirectoryStream stream = new();
await foreach (DirectoryOperation operation in stream.StreamAsync(
    cursor: lastProcessedSequence,
    cancellationToken: cancellationToken))
{
    await ProcessOperationAsync(operation, cancellationToken);
    await SaveCheckpointAsync(operation.Sequence, cancellationToken);
}
```

Pass `null` to start at the live tip. A saved cursor is exclusive: the first replayed operation has a higher sequence number. Save the sequence only after processing the operation, and use it only with the directory that assigned it.

The default transport uses the SDK's SSRF-protected handler, which requires `wss://` and rejects loopback, link-local and private network destinations. For local testing or a custom transport, pass an `HttpClient` or `IHttpClientFactory`:

```csharp
using System.Net.Http;
using System.Net.Sockets;

using idunno.AtProto.Plc;

SocketsHttpHandler handler = new()
{
    AllowAutoRedirect = false,
    ConnectCallback = async (context, cancellationToken) =>
    {
        Socket socket = new(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(context.DnsEndPoint, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }
};
using HttpClient httpClient = new(handler);
PlcDirectoryStream stream = new(httpClient, new Uri("ws://localhost:3000/export/stream"));
```

> [!WARNING]
> A supplied client or factory is used as configured and does not automatically receive the stream's SSRF protections. Without them, an endpoint can direct the process to loopback, link-local or private network addresses, including cloud metadata services. Configure destination protections yourself, and disable automatic redirects: a redirecting handler may already have sent the request to its target before the stream rejects the response. Caller-supplied transports also need their own TCP keep-alive configuration.

On a transport interruption or `ConsumerTooSlow` close, the reader can reconnect from the last yielded sequence or the supplied cursor. It does not reconnect without a cursor because jumping to the live tip could miss operations. Set `maximumReconnectAttempts` to zero to handle all reconnection in your application.

By default, the stream treats two minutes without a complete message as a transport interruption and reconnects from the last cursor when available. TCP keep-alive is also enabled by default, with a two-minute idle period, 30-second probe interval and five retries. Configure these values with `PlcDirectoryStreamOptions`:

```csharp
PlcDirectoryStream stream = new(options: new PlcDirectoryStreamOptions
{
    ReceiveTimeout = TimeSpan.FromMinutes(5),
    TcpKeepAliveTime = TimeSpan.FromMinutes(1),
    TcpKeepAliveInterval = TimeSpan.FromSeconds(15),
    TcpKeepAliveRetryCount = 3
});
```

Set `ReceiveTimeout` to `null` to disable the receive-idle timeout, or `TcpKeepAliveEnabled` to `false` to disable TCP keep-alive. The receive timeout applies only while waiting for the next complete message, not while processing an operation. With no cursor to resume from, a receive timeout ends the stream rather than reconnecting at the live tip and potentially skipping operations.

Inspect `PlcDirectoryStreamConnectionException.CloseReason` for a server-reported reason. `OutdatedCursor` means the cursor is outside WebSocket retention; use paginated `/export` with the numeric `after` cursor to catch up, then resume the WebSocket from the last sequence processed. `FutureCursor` indicates the requested cursor is ahead of the directory.

`DirectoryOperation.Operation` is a typed `PlcOperation`: an `Update` (`plc_operation`, including current-format genesis operations whose `Prev` is `null`), a `Tombstone` (`plc_tombstone`), a legacy `Create`, or an `UnknownOperation` for types the SDK doesn't recognize. Every operation exposes `RawJson`, the original operation JSON including any fields the SDK does not model. A recognized operation type with missing or invalid fields ends the stream with an `InvalidDataException`. The SDK does not verify signatures, content identifiers, or DID history when reading this stream.

> [!WARNING]
> Operation strings, such as aliases, handles, service values and `RawJson`, are chosen by DID controllers and are not sanitized. They can contain control characters, terminal escape sequences, line breaks or bidirectional formatting characters. Escape or replace these characters before writing them to a console, log or user interface; otherwise a value can alter the display or print a fake line, such as a misleading resume cursor.

```csharp
switch (operation.Operation)
{
    case Update:
        Console.WriteLine($"{operation.Sequence}: DID updated");
        break;
    case Tombstone:
        Console.WriteLine($"{operation.Sequence}: DID tombstoned");
        break;
    default:
        Console.WriteLine($"{operation.Sequence}: operation received");
        break;
}
```

For OpenTelemetry, collect the `idunno.AtProto.DirectoryStream` meter with `AddPlcDirectoryStreamMetrics()`.
See [Metrics](metrics.md) for the instruments and dependency injection setup.

Run the console sample from the repository root:

```powershell
dotnet run --project samples\Samples.DirectoryStream
```

To resume, append `-- --cursor <sequence>` with a sequence the sample previously printed. Press Ctrl+C to stop.
