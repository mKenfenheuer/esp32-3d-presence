// SPDX-License-Identifier: Apache-2.0
using System.Threading.Channels;
using BleLoc.Server.Engine;

namespace BleLoc.Server.Services;

/// <summary>Hands decoded measurement frames from the UDP receiver to the localisation service.</summary>
public sealed class MeasurementQueue
{
    public Channel<IReadOnlyList<MeasurementEvent>> Channel { get; } = System.Threading.Channels.Channel.CreateBounded<IReadOnlyList<MeasurementEvent>>(
        new BoundedChannelOptions(2000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public long Dropped;

    public void Write(IReadOnlyList<MeasurementEvent> batch)
    {
        if (!Channel.Writer.TryWrite(batch)) Interlocked.Increment(ref Dropped);
    }
}
