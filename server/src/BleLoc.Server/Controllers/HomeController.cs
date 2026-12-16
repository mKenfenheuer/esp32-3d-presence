// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Data;
using BleLoc.Server.Infrastructure;
using BleLoc.Server.Services.Ui;
using BleLoc.Server.Transport;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Controllers;

public sealed class HomeController(AppDbContext db, NodeRuntime runtime, IOptions<BleLocOptions> options) : UiController
{
    public IActionResult Index() => View();

    /// <summary>Floor plan geometry for all SVG maps.</summary>
    [HttpGet]
    public async Task<IActionResult> Geometry(CancellationToken ct)
        => Json(await GeometryService.LoadAsync(db, runtime, Request.PathBase.Value ?? "", ct));

    /// <summary>Plan image of a floor from the data directory.</summary>
    [HttpGet("/Home/Plan/{floorId}")]
    public async Task<IActionResult> Plan(string floorId, CancellationToken ct)
    {
        var floor = await db.Floors.FindAsync([floorId], ct);
        if (floor?.PlanImage is null) return NotFound();
        var path = Path.Combine(options.Value.DataDir, "plans", Path.GetFileName(floor.PlanImage));
        if (!System.IO.File.Exists(path)) return NotFound();
        if (!new FileExtensionContentTypeProvider().TryGetContentType(path, out var type)) type = "application/octet-stream";
        Response.Headers.CacheControl = "private, max-age=86400";
        return PhysicalFile(Path.GetFullPath(path), type);
    }

    [AllowAnonymous]
    public IActionResult Error() => View("~/Views/Shared/Error.cshtml");
}
