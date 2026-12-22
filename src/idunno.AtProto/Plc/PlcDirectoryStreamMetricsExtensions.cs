// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using idunno.AtProto.Plc;

#pragma warning disable IDE0130 // Namespace does not match folder structure
namespace OpenTelemetry.Metrics;
#pragma warning restore IDE0130 // Namespace does not match folder structure

/// <summary>Provides extension methods for registering PLC directory stream metrics.</summary>
public static class PlcDirectoryStreamMetricsExtensions
{
    /// <summary>Enables the instrumentation data collection for <see cref="PlcDirectoryStream"/>.</summary>
    /// <param name="builder">The <see cref="MeterProviderBuilder"/> being configured.</param>
    /// <returns>The same <see cref="MeterProviderBuilder"/> for chaining calls.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="builder"/> is <see langword="null"/>.</exception>
    public static MeterProviderBuilder AddPlcDirectoryStreamMetrics(this MeterProviderBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddMeter(PlcDirectoryStreamMetrics.MeterName);
    }
}
