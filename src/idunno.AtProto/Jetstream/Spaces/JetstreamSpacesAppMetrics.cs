// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.CodeAnalysis;
using System.Diagnostics.Metrics;

namespace idunno.AtProto.Jetstream.Spaces;

/// <summary>
/// Metrics for a <see cref="JetstreamSpacesAppClient"/>.
/// </summary>
public sealed class JetstreamSpacesAppMetrics
{
    // For non-DI scenarios, see https://learn.microsoft.com/en-us/dotnet/core/diagnostics/metrics-instrumentation#best-practices
    private static readonly Meter s_meter = new(MeterName, MeterVersion);

    /// <summary>
    /// Creates a new instance of <see cref="JetstreamSpacesAppMetrics"/>.
    /// </summary>
    /// <param name="meterFactory">The <see cref="IMeterFactory"/> to create the meter with, or <see langword="null"/> to use a shared meter.</param>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "IMeterFactory automatically manages the lifetime of any Meter objects it creates")]
    [SuppressMessage("Globalization", "CA1308:Normalize strings to uppercase", Justification = "Guidelines suggest all lower case.")]
    internal JetstreamSpacesAppMetrics(IMeterFactory? meterFactory)
    {
        Meter meter = meterFactory is null ? s_meter : meterFactory.Create(MeterName, MeterVersion);
        string prefix = MeterName.ToLowerInvariant();

        ActiveConnections = meter.CreateUpDownCounter<long>(
            name: $"{prefix}.connections.active",
            description: "Number of open control connections.",
            unit: "{connections}");

        ConnectionsOpened = meter.CreateCounter<long>(
            name: $"{prefix}.total.connections_opened",
            description: "Number of control connections opened.",
            unit: "{connections}");

        ConnectionsClosed = meter.CreateCounter<long>(
            name: $"{prefix}.total.connections_closed",
            description: "Number of control connections closed.",
            unit: "{connections}");

        ConnectionFailures = meter.CreateCounter<long>(
            name: $"{prefix}.total.connections_failed",
            description: "Number of attempts to open a control connection which failed.",
            unit: "{connections}");

        Requests = meter.CreateCounter<long>(
            name: $"{prefix}.total.requests",
            description: "Number of requests from the sidecar, by method and result.",
            unit: "{requests}");

        RequestDuration = meter.CreateHistogram<double>(
            name: $"{prefix}.request.duration",
            description: "Time taken to handle a request from the sidecar, by method and result.",
            unit: "s");

        Notifications = meter.CreateCounter<long>(
            name: $"{prefix}.total.notifications",
            description: "Number of space availability notifications sent to the sidecar, by result.",
            unit: "{notifications}");
    }

    /// <summary>
    /// Gets the meter name publishing metrics.
    /// </summary>
    public static string MeterName => "idunno.AtProto.Jetstream.Spaces";

    /// <summary>
    /// Gets the current version of the meter.
    /// </summary>
    public static string MeterVersion => "1.0.0";

    internal UpDownCounter<long> ActiveConnections { get; }

    internal Counter<long> ConnectionsOpened { get; }

    internal Counter<long> ConnectionsClosed { get; }

    internal Counter<long> ConnectionFailures { get; }

    internal Counter<long> Requests { get; }

    internal Histogram<double> RequestDuration { get; }

    internal Counter<long> Notifications { get; }

    /// <summary>
    /// Records a request from the sidecar being handled.
    /// </summary>
    /// <param name="method">The method, or <c>unknown</c> for a method the client does not implement.</param>
    /// <param name="error">The error sent, or <see langword="null"/> for success.</param>
    /// <param name="duration">How long the request took to handle.</param>
    internal void RecordRequest(string method, JetstreamSpacesAppError? error, TimeSpan duration)
    {
        KeyValuePair<string, object?>[] tags =
        [
            new("method", method),
            new("result", error is null ? "success" : JetstreamSpacesProtocol.ToWireValue(error.Value))
        ];

        Requests.Add(1, tags);
        RequestDuration.Record(duration.TotalSeconds, tags);
    }

    /// <summary>
    /// Records a space availability notification being sent.
    /// </summary>
    /// <param name="error">The error received, or <see langword="null"/> for success.</param>
    internal void RecordNotification(JetstreamSpacesAppError? error) =>
        Notifications.Add(1, new KeyValuePair<string, object?>("result", error is null ? "success" : JetstreamSpacesProtocol.ToWireValue(error.Value)));
}
