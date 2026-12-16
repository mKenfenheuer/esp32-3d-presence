// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;

namespace BleLoc.Server.Infrastructure;

/// <summary>Monotonic clock of the server. Engine times are seconds since start.</summary>
public sealed class EngineClock
{
    private readonly Stopwatch _sw = Stopwatch.StartNew();
    private readonly DateTime _startUtc = DateTime.UtcNow;

    public double Now => _sw.Elapsed.TotalSeconds;

    /// <summary>Server uptime in milliseconds, truncated to 32 bits like the frame timestamp.</summary>
    public uint Millis32 => unchecked((uint)_sw.ElapsedMilliseconds);

    public DateTime ToUtc(double engineSeconds) => _startUtc.AddSeconds(engineSeconds);

    public double FromUtc(DateTime utc) => (utc - _startUtc).TotalSeconds;
}
