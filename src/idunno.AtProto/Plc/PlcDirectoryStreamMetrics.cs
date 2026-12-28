// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;

namespace idunno.AtProto.Plc;

/// <summary>Publishes metrics for <see cref="PlcDirectoryStream"/>.</summary>
public sealed class PlcDirectoryStreamMetrics
{
    private const string Prefix = "idunno.atproto.directorystream";
    private static readonly Meter s_meter = new(MeterName, MeterVersion);

    /// <summary>Initializes a new instance of the <see cref="PlcDirectoryStreamMetrics"/> class.</summary>
    /// <param name="meterFactory">The factory that owns the meter, or <see langword="null"/> to use the shared meter.</param>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The meter factory manages the lifetime of the meters it creates.")]
    internal PlcDirectoryStreamMetrics(IMeterFactory? meterFactory)
    {
        Meter meter = meterFactory?.Create(MeterName, MeterVersion) ?? s_meter;

        MessagesReceived = meter.CreateCounter<long>(
            name: $"{Prefix}.total.messages",
            unit: "{messages}",
            description: "Number of complete data messages received from the PLC directory stream.");

        OperationsParsed = meter.CreateCounter<long>(
            name: $"{Prefix}.total.operations_parsed",
            unit: "{operations}",
            description: "Number of sequenced PLC operations yielded, including unrecognized operation types.");

        UnknownOperations = meter.CreateCounter<long>(
            name: $"{Prefix}.total.unknown_operations",
            unit: "{operations}",
            description: "Number of PLC operations yielded with an unrecognized, missing or non-string type.");

        ConnectionsOpened = meter.CreateCounter<long>(
            name: $"{Prefix}.total.connections_opened",
            unit: "{connections}",
            description: "Number of PLC directory stream connections opened.");

        ConnectionsClosed = meter.CreateCounter<long>(
            name: $"{Prefix}.total.connections_closed",
            unit: "{connections}",
            description: "Number of opened PLC directory stream connections that ended.");

        ConnectionFailures = meter.CreateCounter<long>(
            name: $"{Prefix}.total.connections_failed",
            unit: "{connections}",
            description: "Number of failed PLC directory stream WebSocket upgrades, excluding cancellation.");

        Reconnections = meter.CreateCounter<long>(
            name: $"{Prefix}.total.reconnects",
            unit: "{connections}",
            description: "Number of PLC directory stream reconnection attempts started.");

        ProtocolErrors = meter.CreateCounter<long>(
            name: $"{Prefix}.total.protocol_errors",
            unit: "{errors}",
            description: "Number of connections dropped because of invalid messages or sequence violations.");

        ActiveConnections = meter.CreateUpDownCounter<long>(
            name: $"{Prefix}.connections.active",
            unit: "{connections}",
            description: "Current number of open PLC directory stream connections.");

        ConnectionDuration = meter.CreateHistogram<double>(
            name: $"{Prefix}.connection.duration",
            unit: "s",
            description: "Duration of completed PLC directory stream connections.");

        MessageInterarrivalDuration = meter.CreateHistogram<double>(
            name: $"{Prefix}.message.interarrival.duration",
            unit: "s",
            description: "Time between reads of successive complete data messages on a PLC directory stream connection.");
    }

    /// <summary>Gets the name of the meter publishing PLC directory stream metrics.</summary>
    /// <value>The name of the meter to subscribe to.</value>
    public static string MeterName => "idunno.AtProto.DirectoryStream";

    /// <summary>Gets the version of the meter publishing PLC directory stream metrics.</summary>
    /// <value>The current version of the meter.</value>
    public static string MeterVersion => "1.0.0";

    internal Counter<long> MessagesReceived { get; }

    internal Counter<long> OperationsParsed { get; }

    internal Counter<long> UnknownOperations { get; }

    internal Counter<long> ConnectionsOpened { get; }

    internal Counter<long> ConnectionsClosed { get; }

    internal Counter<long> ConnectionFailures { get; }

    internal Counter<long> Reconnections { get; }

    internal Counter<long> ProtocolErrors { get; }

    internal UpDownCounter<long> ActiveConnections { get; }

    internal Histogram<double> ConnectionDuration { get; }

    internal Histogram<double> MessageInterarrivalDuration { get; }
}
