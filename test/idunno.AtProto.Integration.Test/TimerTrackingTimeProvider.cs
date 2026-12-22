// Copyright (c) Barry Dorrans. All rights reserved.
// Licensed under the MIT License.

using System.Threading.Channels;

using Microsoft.Extensions.Time.Testing;

namespace idunno.AtProto.Integration.Test;

/// <summary>Signals when selected timer durations have been registered with the fake clock.</summary>
/// <param name="watchedDueTimes">The timer durations to signal.</param>
internal sealed class TimerTrackingTimeProvider(params TimeSpan[] watchedDueTimes) : FakeTimeProvider
{
    private readonly Channel<bool> _timers = Channel.CreateUnbounded<bool>();

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ITimer timer = base.CreateTimer(callback, state, dueTime, period);
        if (watchedDueTimes.Contains(dueTime))
        {
            Assert.True(_timers.Writer.TryWrite(true));
        }

        return timer;
    }

    internal async Task WaitForTimerAsync(CancellationToken cancellationToken)
    {
        _ = await _timers.Reader.ReadAsync(cancellationToken).AsTask()
            .WaitAsync(TimeSpan.FromSeconds(30), cancellationToken);
    }
}
