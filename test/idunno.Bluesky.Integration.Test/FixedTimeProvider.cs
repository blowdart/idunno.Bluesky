// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

namespace idunno.Bluesky.Integration.Test;

/// <summary>Provides a controllable clock for integration tests.</summary>
/// <param name="initialTime">The initial UTC time, or the default test time when omitted.</param>
internal sealed class FixedTimeProvider(DateTimeOffset? initialTime = null) : TimeProvider
{
    private DateTimeOffset _utcNow = initialTime ?? new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero);
    private long _timestamp;

    /// <summary>Advances the clock by a specified duration.</summary>
    /// <param name="amount">The duration to advance.</param>
    public void Advance(TimeSpan amount)
    {
        _utcNow = _utcNow.Add(amount);
        _timestamp += (long)(amount.TotalSeconds * TimestampFrequency);
    }

    public override DateTimeOffset GetUtcNow() => _utcNow;

    public override long GetTimestamp() => _timestamp;
}
