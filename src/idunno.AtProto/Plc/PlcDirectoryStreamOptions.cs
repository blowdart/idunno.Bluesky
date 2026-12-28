// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.AtProto.Plc;

/// <summary>Configures the PLC directory stream's receive timeout and TCP keep-alive probes.</summary>
public sealed class PlcDirectoryStreamOptions
{
    /// <summary>Initializes a new instance of the <see cref="PlcDirectoryStreamOptions"/> class.</summary>
    public PlcDirectoryStreamOptions()
    {
    }

    /// <summary>Gets or sets the maximum time to wait for a complete message while no data arrives.</summary>
    /// <value>The receive timeout. The default is two minutes; set to <see langword="null"/> to disable it.</value>
    /// <remarks><para>The timeout applies only while waiting for a complete message, not while processing a yielded operation.</para></remarks>
    public TimeSpan? ReceiveTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Gets or sets a value indicating whether TCP keep-alive probes are enabled.</summary>
    /// <value><see langword="true"/> to enable TCP keep-alive probes; otherwise, <see langword="false"/>. The default is <see langword="true"/>.</value>
    public bool TcpKeepAliveEnabled { get; init; } = true;

    /// <summary>Gets or sets the idle duration before the first TCP keep-alive probe.</summary>
    /// <value>The idle duration in whole seconds. The default is two minutes.</value>
    /// <remarks><para>The value must be positive and expressed in whole seconds.</para></remarks>
    public TimeSpan TcpKeepAliveTime { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Gets or sets the interval between TCP keep-alive probes.</summary>
    /// <value>The interval in whole seconds. The default is 30 seconds.</value>
    /// <remarks><para>The value must be positive and expressed in whole seconds.</para></remarks>
    public TimeSpan TcpKeepAliveInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>Gets or sets the number of unacknowledged TCP keep-alive probes before the connection is considered lost.</summary>
    /// <value>The number of probes. The default is five.</value>
    /// <remarks><para>The value must be positive.</para></remarks>
    public int TcpKeepAliveRetryCount { get; init; } = 5;

    /// <summary>Validates the values used by the receive timer and socket options.</summary>
    /// <param name="options">The options to validate.</param>
    /// <exception cref="ArgumentOutOfRangeException">An option contains an invalid duration or retry count.</exception>
    internal static void Validate(PlcDirectoryStreamOptions options)
    {
        if (options.ReceiveTimeout is TimeSpan receiveTimeout &&
            (receiveTimeout <= TimeSpan.Zero || receiveTimeout.TotalMilliseconds > uint.MaxValue - 1))
        {
            throw new ArgumentOutOfRangeException(nameof(options), "ReceiveTimeout must be positive and within the supported cancellation timer range, or null.");
        }

        if (options.TcpKeepAliveEnabled)
        {
            if (!IsValidSocketDuration(options.TcpKeepAliveTime))
            {
                throw new ArgumentOutOfRangeException(nameof(options), "TcpKeepAliveTime must be a positive whole number of seconds within the supported socket option range.");
            }

            if (!IsValidSocketDuration(options.TcpKeepAliveInterval))
            {
                throw new ArgumentOutOfRangeException(nameof(options), "TcpKeepAliveInterval must be a positive whole number of seconds within the supported socket option range.");
            }

            if (options.TcpKeepAliveRetryCount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(options), "TcpKeepAliveRetryCount must be positive.");
            }
        }
    }

    /// <summary>Determines whether a duration can be represented by the TCP keep-alive socket options.</summary>
    /// <param name="duration">The duration to validate.</param>
    /// <returns><see langword="true"/> if the duration is a positive whole number of seconds in range; otherwise, <see langword="false"/>.</returns>
    private static bool IsValidSocketDuration(TimeSpan duration) =>
        duration >= TimeSpan.FromSeconds(1) &&
        duration.Ticks % TimeSpan.TicksPerSecond == 0 &&
        duration.TotalSeconds <= int.MaxValue;
}
