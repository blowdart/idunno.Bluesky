// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Globalization;

using idunno.AtProto.Plc;

namespace Samples.DirectoryStream;

/// <summary>Demonstrates live reading and cursor-based resumption of PLC directory operations.</summary>
internal static class Program
{
    /// <summary>Prints directory operations until interrupted or the stream cannot resume.</summary>
    /// <param name="args">The optional cursor argument.</param>
    /// <returns>The process exit code.</returns>
    private static async Task<int> Main(string[] args)
    {
        long? cursor = null;
        if (args.Length != 0)
        {
            if (args is not ["--cursor", string value] ||
                !long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long sequence))
            {
                Console.Error.WriteLine("Usage: Samples.DirectoryStream [--cursor <sequence>]");
                return 1;
            }

            cursor = sequence;
        }

        using CancellationTokenSource cancellation = new();
        void CancelHandler(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = true;
            cancellation.Cancel();
        }

        Console.CancelKeyPress += CancelHandler;

        try
        {
            PlcDirectoryStream stream = new();
            await foreach (DirectoryOperation operation in stream.StreamAsync(cursor, cancellationToken: cancellation.Token).ConfigureAwait(false))
            {
#pragma warning disable CS0618 // The sample demonstrates reading deprecated legacy operations still present in the PLC registry.
                string description = operation.Operation switch
                {
                    Update { Prev: null } update => $"created, also known as {string.Join(", ", update.AlsoKnownAs)}",
                    Update update => $"updated, also known as {string.Join(", ", update.AlsoKnownAs)}",
                    Tombstone => "tombstoned",
                    Create create => $"created (legacy) with handle {create.Handle}",
                    UnknownOperation unknown => $"unknown operation type {unknown.Type ?? "(none)"}",
                    _ => "unrecognized operation"
                };
#pragma warning restore CS0618
                Console.WriteLine(FormattableString.Invariant($"#{operation.Sequence} {operation.CreatedAt:O} {operation.Did} {description} ({operation.Cid})"));
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            return 0;
        }
        catch (PlcDirectoryStreamConnectionException exception)
        {
            Console.Error.WriteLine(exception.CloseReason switch
            {
                "OutdatedCursor" => "The cursor is too old. Catch up with the directory's paginated /export API before resuming.",
                "FutureCursor" => "The cursor is ahead of the directory. Use a sequence previously displayed by this directory.",
                "ConsumerTooSlow" => "The directory disconnected a slow consumer. Resume with the last sequence displayed.",
                _ => exception.InnerException?.Message ?? exception.Message
            });
            return 1;
        }
        catch (InvalidDataException exception)
        {
            Console.Error.WriteLine(exception.Message);
            return 1;
        }
        finally
        {
            Console.CancelKeyPress -= CancelHandler;
        }

        return 0;
    }
}
