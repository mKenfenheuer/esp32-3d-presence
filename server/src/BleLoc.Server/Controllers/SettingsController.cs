// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Data;
using BleLoc.Server.Engine;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Services;
using BleLoc.Server.Transport;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Controllers;

public sealed record SettingsViewModel(
    IReadOnlyList<IdentityUser> Users,
    IReadOnlyList<ApiKey> ApiKeys,
    string? NewApiKey,
    EngineSettings Engine,
    int RetentionDays,
    bool ReportUnresolvedRpa,
    string IgnorePrefixes,
    IReadOnlyList<FirmwareImage> Firmware,
    string ServerId,
    bool IsIngress);

public sealed class EngineForm
{
    public double DefaultRefRssi { get; set; }
    public double DefaultAbsorption { get; set; }
    public double BeaconTxRefRssi { get; set; }
    public double FloorAttenuationDb { get; set; }
    public double CarryHeight { get; set; }
    public double MaxSpeed { get; set; }
    public int ParticleCount { get; set; }
    public double RoomSwitchShare { get; set; }
    public double RoomSwitchHoldSeconds { get; set; }
    public double AwayTimeoutSeconds { get; set; }
    public double TrackerAlertMinutes { get; set; }
    public string BeaconUuid { get; set; } = "";
    public int RetentionDays { get; set; }
    public bool ReportUnresolvedRpa { get; set; }
    public string? IgnorePrefixes { get; set; }
}

public sealed class SettingsController(
    AppDbContext db,
    UserManager<IdentityUser> users,
    ApiKeyService apiKeys,
    SettingsService settings,
    SiteModelProvider site,
    UdpTransport udp,
    FirmwareService firmware) : UiController
{
    public async Task<IActionResult> Index(CancellationToken ct)
    {
        var model = new SettingsViewModel(
            await users.Users.OrderBy(u => u.UserName).ToListAsync(ct),
            await db.ApiKeys.AsNoTracking().OrderByDescending(k => k.CreatedAt).ToListAsync(ct),
            TempData["ApiKey"] as string,
            settings.Engine,
            settings.HistoryRetentionDays,
            settings.ReportUnresolvedRpa,
            string.Join(", ", settings.IgnorePrefixes),
            await db.Firmware.AsNoTracking().OrderByDescending(f => f.UploadedAt).ToListAsync(ct),
            settings.ServerId,
            User.Identity?.AuthenticationType == AuthSchemes.Ingress);
        return View(model);
    }

    [HttpPost]
    public async Task<IActionResult> Engine(EngineForm f, CancellationToken ct)
    {
        if (!Guid.TryParse(f.BeaconUuid, out var uuid)) { FlashError("Die Beacon-UUID ist ungültig."); return RedirectToAction(nameof(Index)); }
        var engine = settings.Engine with
        {
            DefaultRefRssi = Math.Clamp(f.DefaultRefRssi, -100, -20),
            DefaultAbsorption = Math.Clamp(f.DefaultAbsorption, 1, 5),
            BeaconTxRefRssi = Math.Clamp(f.BeaconTxRefRssi, -100, -20),
            FloorAttenuationDb = Math.Clamp(f.FloorAttenuationDb, 0, 40),
            CarryHeight = Math.Clamp(f.CarryHeight, 0, 2.5),
            MaxSpeed = Math.Clamp(f.MaxSpeed, 0.2, 5),
            ParticleCount = Math.Clamp(f.ParticleCount, 100, 3000),
            RoomSwitchShare = Math.Clamp(f.RoomSwitchShare, 0.3, 0.95),
            RoomSwitchHoldSeconds = Math.Clamp(f.RoomSwitchHoldSeconds, 0, 10),
            AwayTimeoutSeconds = Math.Clamp(f.AwayTimeoutSeconds, 10, 3600),
            TrackerAlertMinutes = Math.Clamp(f.TrackerAlertMinutes, 0, 1440),
            BeaconUuid = uuid,
        };
        var beaconChanged = engine.BeaconUuid != settings.Engine.BeaconUuid || engine.BeaconTxRefRssi != settings.Engine.BeaconTxRefRssi;
        var nodeChanged = beaconChanged || f.ReportUnresolvedRpa != settings.ReportUnresolvedRpa || (f.IgnorePrefixes ?? "") != string.Join(", ", settings.IgnorePrefixes);
        await settings.SetEngineAsync(engine, ct);
        await settings.SetAsync(SettingsService.RetentionKey, Math.Clamp(f.RetentionDays, 1, 3650).ToString(), ct);
        await settings.SetAsync(SettingsService.ReportRpaKey, f.ReportUnresolvedRpa ? "true" : "false", ct);
        await settings.SetAsync(SettingsService.IgnorePrefixesKey, f.IgnorePrefixes ?? "", ct);
        await site.RebuildAsync(ct);
        if (nodeChanged) _ = udp.BroadcastConfigAsync();
        Flash("Einstellungen gespeichert.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> CreateApiKey(string name, CancellationToken ct)
    {
        var (_, plain) = await apiKeys.CreateAsync(string.IsNullOrWhiteSpace(name) ? "API-Schlüssel" : name.Trim(), ct);
        TempData["ApiKey"] = plain;
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> RevokeApiKey(int id, CancellationToken ct)
    {
        await apiKeys.RevokeAsync(id, ct);
        Flash("API-Schlüssel widerrufen.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> AddUser(string userName, string password)
    {
        var result = await users.CreateAsync(new IdentityUser(userName?.Trim() ?? ""), password ?? "");
        if (result.Succeeded) Flash($"Benutzer „{userName}“ angelegt.");
        else FlashError(string.Join(" ", result.Errors.Select(e => e.Description)));
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> DeleteUser(string id)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        if (user.UserName == User.Identity?.Name) { FlashError("Das eigene Konto kann nicht gelöscht werden."); return RedirectToAction(nameof(Index)); }
        await users.DeleteAsync(user);
        Flash($"Benutzer „{user.UserName}“ gelöscht.");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> ChangePassword(string currentPassword, string newPassword)
    {
        var user = await users.GetUserAsync(User);
        if (user is null) { FlashError("Nur für lokal angemeldete Benutzer."); return RedirectToAction(nameof(Index)); }
        var result = await users.ChangePasswordAsync(user, currentPassword ?? "", newPassword ?? "");
        if (result.Succeeded) Flash("Passwort geändert.");
        else FlashError(string.Join(" ", result.Errors.Select(e => e.Description)));
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [RequestSizeLimit(16_000_000)]
    public async Task<IActionResult> UploadFirmware(IFormFile? file, string version, string? board, CancellationToken ct)
    {
        if (file is null || file.Length == 0 || string.IsNullOrWhiteSpace(version))
        {
            FlashError("Bitte Datei und Version angeben.");
            return RedirectToAction(nameof(Index));
        }
        await using var stream = file.OpenReadStream();
        var image = await firmware.SaveAsync(stream, file.FileName, version.Trim(), string.IsNullOrWhiteSpace(board) ? null : board.Trim(), ct);
        Flash($"Firmware {image.Version} gespeichert ({image.Size / 1024} KiB).");
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    public async Task<IActionResult> DeleteFirmware(int id, CancellationToken ct)
    {
        var fw = await db.Firmware.FindAsync([id], ct);
        if (fw is not null)
        {
            if (firmware.PathFor(fw.FileName) is { } path) System.IO.File.Delete(path);
            db.Firmware.Remove(fw);
            await db.SaveChangesAsync(ct);
            await firmware.RefreshAsync(ct);
        }
        return RedirectToAction(nameof(Index));
    }
}
