// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Data;
using BleLoc.Server.Services;
using BleLoc.Server.Transport;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Controllers;

public sealed class DiagnosticsController(
    AppDbContext db,
    LocalizationService localization,
    LiveState live,
    NodeRuntime runtime,
    UdpTransport udp,
    MeasurementQueue queue) : UiController
{
    public async Task<IActionResult> Index(CancellationToken ct)
        => View(await db.Devices.AsNoTracking().Where(d => d.Enabled).OrderBy(d => d.Name).ToListAsync(ct));

    [HttpGet]
    public async Task<IActionResult> Data(string? deviceId, CancellationToken ct)
    {
        var latencies = localization.Latencies.OrderBy(x => x).ToList();
        var names = await db.Nodes.AsNoTracking().ToDictionaryAsync(n => n.Id, n => string.IsNullOrEmpty(n.Name) ? n.Id : n.Name, ct);
        var diag = deviceId is null ? null : localization.Diagnostics(deviceId);
        var dto = deviceId is null ? null : live.Device(deviceId);
        return Json(new
        {
            latency = new
            {
                count = latencies.Count,
                median = latencies.Count == 0 ? (double?)null : CalibrationService.Percentile(latencies, 0.5),
                p95 = latencies.Count == 0 ? (double?)null : CalibrationService.Percentile(latencies, 0.95),
            },
            counters = new Dictionary<string, long>
            {
                ["processed"] = localization.Processed,
                ["rejected"] = Interlocked.Read(ref udp.RejectedFrames),
                ["queue-dropped"] = Interlocked.Read(ref queue.Dropped),
                ["nodes-online"] = runtime.Nodes.Values.Count(n => n.Online),
                ["nodes-pending"] = runtime.Pending.Count,
                ["frames-lost"] = runtime.Nodes.Values.Sum(n => n.FramesLost),
                ["frames-received"] = runtime.Nodes.Values.Sum(n => n.FramesReceived),
            },
            nodeNames = names,
            device = diag is null ? null : new { rssi = diag.Rssi, lateration = diag.Lateration, fingerprint = diag.Fingerprint, particles = diag.Particles },
            estimate = dto is null ? null : new { floorId = dto.FloorId, x = dto.X, y = dto.Y, roomName = dto.RoomName },
        });
    }
}
