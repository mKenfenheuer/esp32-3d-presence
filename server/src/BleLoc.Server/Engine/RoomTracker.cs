// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.Server.Engine;

/// <summary>
/// Room assignment with hysteresis: a new room needs more than RoomSwitchShare of the
/// particle mass for at least RoomSwitchHoldSeconds, or RoomSwitchClearShare for half a
/// second. -1 means "outside every room".
/// </summary>
public sealed class RoomTracker
{
    public const int Unknown = int.MinValue;

    public int Current { get; private set; } = Unknown;
    public double Confidence { get; private set; }
    private int _candidate = Unknown;
    private double _candidateSince;

    public void Reset()
    {
        Current = Unknown;
        _candidate = Unknown;
        Confidence = 0;
    }

    /// <returns>True if the room changed.</returns>
    public bool Update(PositionEstimate estimate, EngineSettings settings, double now)
    {
        var top = -1;
        var topShare = estimate.OutsideShare;
        for (var i = 0; i < estimate.RoomShares.Length; i++)
            if (estimate.RoomShares[i] > topShare) { top = i; topShare = estimate.RoomShares[i]; }

        Confidence = Current == Unknown ? topShare : Current >= 0 ? estimate.RoomShares[Current] : estimate.OutsideShare;

        if (Current == Unknown)
        {
            Current = top;
            Confidence = topShare;
            _candidate = Unknown;
            return true;
        }

        if (top == Current || topShare <= settings.RoomSwitchShare)
        {
            _candidate = Unknown;
            return false;
        }

        if (_candidate != top)
        {
            _candidate = top;
            _candidateSince = now;
            return false;
        }

        // Walking through a door gives the new room a clear majority quickly; a cloud split
        // between two rooms (a device near the wall) must hold its lead for the full time.
        var hold = topShare >= settings.RoomSwitchClearShare
            ? Math.Min(settings.RoomSwitchHoldSeconds, EngineSettings.ClearRoomSwitchHoldSeconds)
            : settings.RoomSwitchHoldSeconds;
        if (now - _candidateSince < hold) return false;
        Current = top;
        Confidence = topShare;
        _candidate = Unknown;
        return true;
    }
}
