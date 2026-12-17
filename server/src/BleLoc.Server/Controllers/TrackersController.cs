// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Services;
using Microsoft.AspNetCore.Mvc;

namespace BleLoc.Server.Controllers;

/// <summary>Trackers in and near the house: AirTag, Find Hub, SmartTag, Tile.</summary>
public sealed class TrackersController(TrackerService trackers, SettingsService settings) : UiController
{
    public IActionResult Index()
    {
        ViewBag.AlertMinutes = settings.Engine.TrackerAlertMinutes;
        return View();
    }

    [HttpGet]
    public IActionResult Data() => Json(trackers.List());

    [HttpPost]
    public async Task<IActionResult> Sound(string id, CancellationToken ct)
    {
        var (ok, message) = await trackers.SoundAsync(id, ct);
        return ok ? Json(new { ok = true }) : JsonError(message, 409);
    }
}
