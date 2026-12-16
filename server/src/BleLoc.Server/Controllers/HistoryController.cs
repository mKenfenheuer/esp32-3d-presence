// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Controllers;

public sealed record HistoryViewModel(
    IReadOnlyList<TrackedDevice> Devices,
    string? DeviceId,
    DateTime From,
    DateTime To,
    IReadOnlyList<RoomStay> Stays,
    IReadOnlyDictionary<string, string> RoomNames,
    IReadOnlyDictionary<string, string> FloorNames);

public sealed class HistoryController(AppDbContext db) : UiController
{
    public async Task<IActionResult> Index(string? deviceId, DateTime? from, DateTime? to, CancellationToken ct)
    {
        var devices = await db.Devices.AsNoTracking().OrderBy(d => d.Name).ToListAsync(ct);
        deviceId ??= devices.FirstOrDefault(d => d.HistoryEnabled)?.Id;
        var toUtc = (to ?? DateTime.Now.AddMinutes(1)).ToUniversalTime();
        var fromUtc = (from ?? DateTime.Now.AddHours(-24)).ToUniversalTime();
        var stays = deviceId is null
            ? []
            : await db.RoomStays.AsNoTracking().Where(s => s.DeviceId == deviceId && s.To >= fromUtc && s.From <= toUtc).OrderByDescending(s => s.From).Take(500).ToListAsync(ct);
        var rooms = await db.Rooms.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var floors = await db.Floors.AsNoTracking().ToDictionaryAsync(f => f.Id, f => f.Name, ct);
        return View(new HistoryViewModel(devices, deviceId, fromUtc, toUtc, stays, rooms, floors));
    }

    /// <summary>Position samples for the playback, at most 20 000.</summary>
    [HttpGet]
    public async Task<IActionResult> Samples(string deviceId, DateTime from, DateTime to, CancellationToken ct)
    {
        var f = from.ToUniversalTime();
        var t = to.ToUniversalTime();
        var samples = await db.PositionSamples.AsNoTracking()
            .Where(s => s.DeviceId == deviceId && s.Time >= f && s.Time <= t)
            .OrderBy(s => s.Time).Take(20_000)
            .Select(s => new { t = s.Time, floorId = s.FloorId, x = s.X, y = s.Y, u = s.Uncertainty })
            .ToListAsync(ct);
        return Json(samples.Select(s => new { t = DateTime.SpecifyKind(s.t, DateTimeKind.Utc), s.floorId, s.x, s.y, s.u }));
    }
}
