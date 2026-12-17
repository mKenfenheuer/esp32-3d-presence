// SPDX-License-Identifier: Apache-2.0
using BleLoc.Protocol;
using BleLoc.Protocol.V1;
using BleLoc.Server.Data;
using BleLoc.Server.Services;
using BleLoc.Server.Services.Ui;
using BleLoc.Server.Transport;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Controllers;

public sealed class DeviceForm
{
    /// <summary>irk | address | findmy</summary>
    public string Mode { get; set; } = "irk";
    public string Name { get; set; } = "";
    public DeviceKind Kind { get; set; }
    public string? Person { get; set; }
    public string Icon { get; set; } = "mdi:cellphone";
    public string? Irk { get; set; }
    public string? Identifier { get; set; }
    public string? NodeId { get; set; }
    public bool HistoryEnabled { get; set; } = true;
    public bool Enabled { get; set; } = true;
    public double? RefRssi { get; set; }
}

public sealed record DevicesViewModel(
    IReadOnlyList<TrackedDevice> Devices,
    IReadOnlyDictionary<string, DeviceDto> Live,
    IReadOnlyList<NearbyDto> Nearby,
    IReadOnlyList<Data.Node> Nodes);

public sealed record EnrollRequest(string NodeId, string? Name);
public sealed record ReferenceRequest(string DeviceId, string NodeId);

public sealed class DevicesController(
    AppDbContext db,
    LiveState live,
    LocalizationService localization,
    EnrollmentService enrollment,
    CalibrationService calibration,
    HistoryService history,
    UdpTransport udp,
    SiteModelProvider site,
    DeviceSetupService setup) : UiController
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var devices = await db.Devices.AsNoTracking().OrderBy(d => d.Name).ToListAsync(ct);
        var liveDtos = live.Devices().ToDictionary(d => d.Id);
        var nodes = await db.Nodes.AsNoTracking().OrderBy(n => n.Name).ToListAsync(ct);
        return View(new DevicesViewModel(devices, liveDtos, localization.Nearby, nodes));
    }

    /// <summary>Nearby, not registered devices (JSON, refreshed by the add dialog).</summary>
    [HttpGet]
    public IActionResult Nearby() => Json(localization.Nearby);

    [HttpPost]
    public async Task<IActionResult> Create(DeviceForm form, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(form.Name)) return Fail("Bitte einen Namen angeben.");
        var device = new TrackedDevice
        {
            Name = form.Name.Trim(), Kind = form.Kind, Person = Blank(form.Person), Icon = string.IsNullOrWhiteSpace(form.Icon) ? "mdi:cellphone" : form.Icon.Trim(),
            HistoryEnabled = form.HistoryEnabled, Enabled = true,
        };

        switch (form.Mode)
        {
            case "irk":
                if (!Hex.TryParse(form.Irk?.Trim(), 16, out var irk)) return Fail("Der IRK besteht aus 32 Hex-Zeichen.");
                device.Irk = irk;
                device.Identifier = DeviceIds.ForIrk(ScenarioImporter.IrkId(irk));
                break;
            case "address":
                var id = form.Identifier?.Trim().ToLowerInvariant() ?? "";
                if (!(id.StartsWith(DeviceIds.Mac) || id.StartsWith(DeviceIds.IBeacon) || id.StartsWith(DeviceIds.FindMy)))
                {
                    // Accept a bare MAC address too.
                    if (Hex.TryParse(id, 6, out var mac)) id = DeviceIds.ForMac(mac);
                    else return Fail("Bitte ein Gerät aus der Liste wählen oder eine MAC-Adresse eingeben.");
                }
                device.Identifier = id;
                if (id.StartsWith(DeviceIds.IBeacon) || id.StartsWith(DeviceIds.Mac)) device.Icon = form.Icon == "mdi:cellphone" ? "mdi:tag" : device.Icon;
                break;
            case "findmy":
                var candidate = localization.Nearby
                    .Where(n => n.Id.StartsWith(DeviceIds.FindMy, StringComparison.Ordinal) && n.StrongestNode == form.NodeId && DateTime.UtcNow - n.LastSeen < TimeSpan.FromSeconds(60))
                    .OrderByDescending(n => n.MaxRssi)
                    .FirstOrDefault();
                if (candidate is null) return Fail("Kein Find-My-Tag direkt am gewählten Knoten gefunden. Legen Sie das Tag an den Knoten und versuchen Sie es erneut.");
                device.Identifier = candidate.Id;
                device.Kind = DeviceKind.Item;
                break;
            default:
                return Fail("Unbekannte Art.");
        }

        if (await db.Devices.AnyAsync(d => d.Identifier == device.Identifier, ct)) return Fail("Dieses Gerät ist bereits eingelernt.");
        var baseId = Slug.From(device.Name);
        device.Id = baseId;
        for (var i = 2; await db.Devices.AnyAsync(d => d.Id == device.Id, ct); i++) device.Id = $"{baseId}_{i}";

        db.Devices.Add(device);
        await db.SaveChangesAsync(ct);
        await site.RebuildAsync(ct);
        if (device.Irk is not null) _ = udp.BroadcastConfigAsync();
        Flash($"Gerät „{device.Name}“ eingelernt ({device.Identifier}).");
        return RedirectToAction(nameof(Index));
    }

    public async Task<IActionResult> Edit(string id, CancellationToken ct)
    {
        var device = await db.Devices.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
        if (device is null) return NotFound();
        ViewBag.Nodes = await db.Nodes.AsNoTracking().OrderBy(n => n.Name).ToListAsync(ct);
        ViewBag.Live = live.Device(id);
        return View(device);
    }

    [HttpPost]
    public async Task<IActionResult> Edit(string id, DeviceForm form, CancellationToken ct)
    {
        var device = await db.Devices.FindAsync([id], ct);
        if (device is null) return NotFound();
        if (!string.IsNullOrWhiteSpace(form.Name)) device.Name = form.Name.Trim();
        device.Kind = form.Kind;
        device.Person = Blank(form.Person);
        device.Icon = string.IsNullOrWhiteSpace(form.Icon) ? device.Icon : form.Icon.Trim();
        device.RefRssi = form.RefRssi;
        var historyOff = device.HistoryEnabled && !form.HistoryEnabled;
        device.HistoryEnabled = form.HistoryEnabled;
        var irkChanged = device.Enabled != form.Enabled && device.Irk is not null;
        device.Enabled = form.Enabled;
        await db.SaveChangesAsync(ct);
        if (historyOff) await history.DeleteDeviceHistoryAsync(id, ct);
        await site.RebuildAsync(ct);
        if (irkChanged) _ = udp.BroadcastConfigAsync();
        Flash("Gerät gespeichert.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> Delete(string id, CancellationToken ct)
    {
        var device = await db.Devices.FindAsync([id], ct);
        if (device is null) return NotFound();
        db.Devices.Remove(device);
        await db.SaveChangesAsync(ct);
        await history.DeleteDeviceHistoryAsync(id, ct);
        await site.RebuildAsync(ct);
        if (device.Irk is not null) _ = udp.BroadcastConfigAsync();
        live.Publish(new LiveEvent("removed", new { kind = "device", id }));
        Flash($"Gerät „{device.Name}“ gelöscht.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> EnrollStart([FromBody] EnrollRequest r, CancellationToken ct)
    {
        var since = DateTime.UtcNow;
        var cmd = new Command { Action = Command.Types.Action.EnrollStart, EnrollName = NodeConfigBuilder.Truncate(string.IsNullOrWhiteSpace(r.Name) ? "BLE-Loc" : r.Name.Trim(), 31), EnrollTimeoutS = 120 };
        var ack = await udp.SendCommandAsync(r.NodeId, cmd, ct);
        if (ack is null) return JsonError("Der Knoten hat nicht geantwortet.");
        if (ack.Result != Ack.Types.Result.Ok) return JsonError($"Der Knoten meldet: {ack.Result}");
        return Json(new { since = since.ToString("O") });
    }

    [HttpGet]
    public IActionResult EnrollResult(DateTime since)
    {
        var s = since.ToUniversalTime();
        var r = enrollment.Recent.FirstOrDefault(e => !e.Failed && e.ReceivedAt >= s.AddSeconds(-1));
        return r is null ? Json(null) : Json(new { irk = r.IrkHex, name = r.Name, nodeId = r.NodeId });
    }

    // ---------------------------------------------------------------- add a device by name

    /// <summary>Starts the scan session: nodes report names and details for 3 minutes.</summary>
    [HttpPost]
    public async Task<IActionResult> ScanStart(CancellationToken ct)
    {
        await setup.StartScanAsync(ct);
        return Json(new { ok = true });
    }

    [HttpPost]
    public async Task<IActionResult> ScanStop(CancellationToken ct)
    {
        await setup.StopScanAsync(ct);
        return Json(new { ok = true });
    }

    /// <summary>Devices in range; polling keeps the scan session open.</summary>
    [HttpGet]
    public async Task<IActionResult> Scan(CancellationToken ct)
    {
        if (setup.ScanActive) await setup.StartScanAsync(ct);
        return Json(new { active = setup.ScanActive, candidates = setup.Candidates() });
    }

    [HttpPost]
    public async Task<IActionResult> Setup([FromBody] SetupRequest request, CancellationToken ct)
    {
        try { return Json(await setup.StartAsync(request, ct)); }
        catch (SetupException ex) { return JsonError(ex.Message, 409); }
    }

    [HttpGet]
    public async Task<IActionResult> SetupStatus(string id, CancellationToken ct)
        => await setup.PollAsync(id, ct) is { } status ? Json(status) : JsonError("Unbekannter Vorgang.", 404);

    [HttpPost]
    public async Task<IActionResult> SetupCancel(string id, CancellationToken ct)
    {
        await setup.CancelAsync(id, ct);
        return Json(new { ok = true });
    }

    /// <summary>Starts the 30 s reference RSSI measurement at 1 m in front of a node.</summary>
    [HttpPost]
    public IActionResult CalibrateReference([FromBody] ReferenceRequest r)
    {
        if (string.IsNullOrEmpty(r.NodeId)) return JsonError("Bitte einen Knoten wählen.");
        try
        {
            calibration.Start(new CalibrationTask(CalibrationTaskKind.DeviceReference, r.DeviceId, r.NodeId, null, null, null, null, DateTime.UtcNow, 30));
            return Json(new { ok = true });
        }
        catch (InvalidOperationException ex) { return JsonError(ex.Message, 409); }
    }

    private IActionResult Fail(string message)
    {
        FlashError(message);
        return RedirectToAction(nameof(Index));
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
