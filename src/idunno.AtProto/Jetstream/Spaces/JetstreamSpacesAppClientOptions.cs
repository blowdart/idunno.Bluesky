// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Diagnostics.Metrics;

using Microsoft.Extensions.Logging;

namespace idunno.AtProto.Jetstream.Spaces;

/// <summary>
/// Options for a <see cref="JetstreamSpacesAppClient"/>.
/// </summary>
public sealed class JetstreamSpacesAppClientOptions
{
    /// <summary>
    /// Gets the <see cref="ILoggerFactory"/> to create loggers with, if any.
    /// </summary>
    public ILoggerFactory? LoggerFactory { get; init; }

    /// <summary>
    /// Gets the <see cref="IMeterFactory"/> to create the client's meter with, if any.
    /// </summary>
    /// <remarks>
    /// <para>If <see langword="null"/>, a shared meter named <see cref="JetstreamSpacesAppMetrics.MeterName"/> is used.</para>
    /// </remarks>
    public IMeterFactory? MeterFactory { get; init; }

    /// <summary>
    /// Gets the <see cref="System.TimeProvider"/> used for deadlines, reconnection delays and how long a catalogue is held.
    /// </summary>
    /// <exception cref="ArgumentNullException">Thrown when the value is <see langword="null"/>.</exception>
    /// <remarks>
    /// <para>Defaults to <see cref="TimeProvider.System"/>.</para>
    /// </remarks>
    public TimeProvider TimeProvider
    {
        get;
        init
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
        }
    } = TimeProvider.System;

    /// <summary>
    /// Gets the longest delay between attempts to reconnect.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">Thrown when the value is not positive.</exception>
    /// <remarks>
    /// <para>The delay starts at one second and doubles after each failure, with jitter, up to this value. Defaults to 30 seconds.</para>
    /// </remarks>
    public TimeSpan MaximumReconnectDelay
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(value, TimeSpan.Zero);
            field = value;
        }
    } = TimeSpan.FromSeconds(30);
}
