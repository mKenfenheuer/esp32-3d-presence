// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Data;
using BleLoc.Server.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Controllers;

public sealed record SurveyRequest(string DeviceId, string FloorId, double X, double Y);
public sealed record FloorRequest(string FloorId);
public sealed record CheckPointRequest(string Name, string FloorId, double X, double Y, string? RoomId);
public sealed record ValidationRequest(string CheckPointId, string DeviceId);

public sealed record CalibrationViewModel(
    IReadOnlyList<NodeCalibrationResult> NodeResults,
    DateTime? LastNodeRun,
    IReadOnlyList<(string Rx, string Tx, int Count)> Pairs,
    IReadOnlyDictionary<string, string> NodeNames,
    IReadOnlyList<TrackedDevice> Devices,
    IReadOnlyList<CheckPoint> CheckPoints,
    IReadOnlyDictionary<int, ValidationResult> LatestValidation,
    IReadOnlyList<(string RoomId, double Median, double P90, int Points)> RoomErrors,
    IReadOnlyDictionary<string, string> RoomNames,
    int SurveyPoints);

public sealed class CalibrationController(AppDbContext db, CalibrationService calibration, SiteModelProvider site) : UiController
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var nodes = await db.Nodes.AsNoTracking().ToListAsync(ct);
        var names = nodes.ToDictionary(n => n.Id, n => string.IsNullOrEmpty(n.Name) ? n.Id : n.Name);
        var pairs = calibration.PairCounts.Select(p => (p.Key.Rx, p.Key.Tx, p.Value)).OrderBy(p => p.Rx).ThenBy(p => p.Tx).ToList();
        var devices = await db.Devices.AsNoTracking().Where(d => d.Enabled).OrderBy(d => d.Name).ToListAsync(ct);
        var checkPoints = await db.CheckPoints.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct);
        var validations = await db.ValidationResults.AsNoTracking().ToListAsync(ct);
        var latest = validations.GroupBy(v => v.CheckPointId).ToDictionary(g => g.Key, g => g.OrderByDescending(v => v.CreatedAt).First());
        var rooms = await db.Rooms.AsNoTracking().ToDictionaryAsync(r => r.Id, r => r.Name, ct);
        var surveyPoints = (await db.Fingerprints.AsNoTracking().Select(f => new { f.FloorId, f.X, f.Y }).ToListAsync(ct)).Distinct().Count();
        return View(new CalibrationViewModel(calibration.LastNodeResults, calibration.LastNodeRun, pairs, names, devices, checkPoints, latest,
            await calibration.RoomErrorsAsync(ct), rooms, surveyPoints));
    }

    [HttpPost]
    public async Task<IActionResult> RunNodes(CancellationToken ct)
    {
        var results = await calibration.RunNodeCalibrationAsync(ct);
        if (results.Count == 0) FlashError("Noch zu wenige Beacon-Messungen zwischen platzierten Knoten. Die Knoten senden ihren Beacon laufend; versuchen Sie es in einigen Minuten erneut.");
        else Flash($"{results.Count} Knoten kalibriert.");
        return RedirectToAction(nameof(Index));
    }

    /// <summary>Current guided step (survey point, validation, reference RSSI).</summary>
    [HttpGet]
    public IActionResult Task()
    {
        var t = calibration.Current;
        return Json(t is null ? null : new { kind = t.Kind.ToString(), t.DeviceId, t.Progress, t.Samples, t.Done, t.Result, t.Error });
    }

    [HttpPost]
    public IActionResult Cancel()
    {
        calibration.Cancel();
        return Json(new { ok = true });
    }

    [HttpPost]
    public IActionResult StartSurvey([FromBody] SurveyRequest r)
    {
        if (string.IsNullOrEmpty(r.DeviceId)) return JsonError("Bitte ein Referenzgerät wählen.");
        try
        {
            calibration.Start(new CalibrationTask(CalibrationTaskKind.SurveyPoint, r.DeviceId, null, r.FloorId, r.X, r.Y, null, DateTime.UtcNow, 10));
            return Json(new { ok = true });
        }
        catch (InvalidOperationException ex) { return JsonError(ex.Message, 409); }
    }

    [HttpGet]
    public async Task<IActionResult> SurveyPoints(string floorId, CancellationToken ct)
    {
        var points = await db.Fingerprints.AsNoTracking().Where(f => f.FloorId == floorId).Select(f => new { f.X, f.Y, f.NodeId }).ToListAsync(ct);
        return Json(points.GroupBy(p => (p.X, p.Y)).Select(g => new { x = g.Key.X, y = g.Key.Y, nodes = g.Count() }));
    }

    [HttpPost]
    public async Task<IActionResult> ClearSurvey([FromBody] FloorRequest r, CancellationToken ct)
    {
        await db.Fingerprints.Where(f => f.FloorId == r.FloorId).ExecuteDeleteAsync(ct);
        site.Invalidate();
        return Json(new { ok = true });
    }

    [HttpGet]
    public async Task<IActionResult> CheckPoints(CancellationToken ct)
        => Json(await db.CheckPoints.AsNoTracking().OrderBy(c => c.Name).ToListAsync(ct));

    [HttpPost]
    public async Task<IActionResult> AddCheckPoint([FromBody] CheckPointRequest r, CancellationToken ct)
    {
        if (!await db.Floors.AnyAsync(f => f.Id == r.FloorId, ct)) return JsonError("Etage nicht gefunden.", 404);
        var cp = new CheckPoint { Name = string.IsNullOrWhiteSpace(r.Name) ? "Prüfpunkt" : r.Name.Trim(), FloorId = r.FloorId, X = r.X, Y = r.Y, RoomId = r.RoomId };
        db.CheckPoints.Add(cp);
        await db.SaveChangesAsync(ct);
        return Json(new { id = cp.Id });
    }

    [HttpPost]
    public async Task<IActionResult> DeleteCheckPoint(int id, CancellationToken ct)
    {
        await db.ValidationResults.Where(v => v.CheckPointId == id).ExecuteDeleteAsync(ct);
        await db.CheckPoints.Where(c => c.Id == id).ExecuteDeleteAsync(ct);
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> StartValidation([FromBody] ValidationRequest r, CancellationToken ct)
    {
        if (!int.TryParse(r.CheckPointId, out var id)) return JsonError("Unbekannter Prüfpunkt.");
        var cp = await db.CheckPoints.FindAsync([id], ct);
        if (cp is null) return JsonError("Unbekannter Prüfpunkt.", 404);
        if (string.IsNullOrEmpty(r.DeviceId)) return JsonError("Bitte ein Gerät wählen.");
        try
        {
            calibration.Start(new CalibrationTask(CalibrationTaskKind.Validation, r.DeviceId, null, cp.FloorId, cp.X, cp.Y, cp.Id, DateTime.UtcNow, 10));
            return Json(new { ok = true });
        }
        catch (InvalidOperationException ex) { return JsonError(ex.Message, 409); }
    }
}
