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

On a transport interruption or `ConsumerTooSlow` close, the reader can reconnect from the last yielded sequence or the supplied cursor. It does not reconnect without a cursor because jumping to the live tip could miss operations. Set `maximumReconnectAttempts` to zero to handle all reconnection in your application.

Inspect `PlcDirectoryStreamConnectionException.CloseReason` for a server-reported reason. `OutdatedCursor` means the cursor is outside WebSocket retention; use paginated `/export` with the numeric `after` cursor to catch up, then resume the WebSocket from the last sequence processed. `FutureCursor` indicates the requested cursor is ahead of the directory.

`DirectoryOperation.Operation` is a typed `PlcOperation`: an `Update` (`plc_operation`, including current-format genesis operations whose `Prev` is `null`), a `Tombstone` (`plc_tombstone`), a legacy `Create`, or an `UnknownOperation` for types the SDK doesn't recognize. Every operation exposes `RawJson`, the original operation JSON including any fields the SDK does not model. A recognized operation type with missing or invalid fields ends the stream with an `InvalidDataException`. The SDK does not verify signatures, content identifiers, or DID history when reading this stream.

```csharp
switch (operation.Operation)
{
    case Update update:
        Console.WriteLine($"{operation.Did} now known as {string.Join(", ", update.AlsoKnownAs)}");
        break;
    case Tombstone:
        Console.WriteLine($"{operation.Did} was tombstoned");
        break;
    case UnknownOperation unknown:
        Console.WriteLine($"Unrecognized {unknown.Type}: {unknown.RawJson}");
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
