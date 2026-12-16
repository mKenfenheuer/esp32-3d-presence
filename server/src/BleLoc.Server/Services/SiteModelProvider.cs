// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Data;
using BleLoc.Server.Engine;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Services;

/// <summary>Builds the immutable SiteModel from the database and rebuilds it after changes.</summary>
public sealed class SiteModelProvider(IServiceScopeFactory scopes, SettingsService settings, ILogger<SiteModelProvider> log)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile SiteModel? _current;
    private int _version;

    /// <summary>Raised after a rebuild. Handlers run on the caller's thread.</summary>
    public event Action<SiteModel>? Changed;

    public SiteModel Current => _current ?? throw new InvalidOperationException("Site model not loaded.");
    public int Version => _version;

    public async Task<SiteModel> RebuildAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            using var scope = scopes.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var floors = await db.Floors.AsNoTracking().Include(f => f.Rooms).Include(f => f.Walls).Include(f => f.Zones).ToListAsync(ct);
            var nodes = await db.Nodes.AsNoTracking().ToListAsync(ct);
            var devices = await db.Devices.AsNoTracking().ToListAsync(ct);
            var fingerprints = await db.Fingerprints.AsNoTracking().ToListAsync(ct);
            var started = DateTime.UtcNow;
            var model = await Task.Run(() => SiteModel.Build(settings.Engine, floors, nodes, devices, fingerprints), ct);
            log.LogInformation("Site model built: {Floors} floors, {Rooms} rooms, {Nodes} placed nodes, {Devices} devices, radio map {Map} in {Ms} ms",
                model.Floors.Count, model.Rooms.Count, model.Nodes.Count, model.DevicesById.Count, model.HasRadioMap, (int)(DateTime.UtcNow - started).TotalMilliseconds);
            _current = model;
            Interlocked.Increment(ref _version);
            Changed?.Invoke(model);
            return model;
        }
        finally { _gate.Release(); }
    }

    private int _scheduled;

    /// <summary>Schedules a rebuild without waiting; several calls in quick succession collapse into one.</summary>
    public void Invalidate()
    {
        if (Interlocked.Exchange(ref _scheduled, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(200);
            Interlocked.Exchange(ref _scheduled, 0);
            try { await RebuildAsync(); }
            catch (Exception ex) { log.LogError(ex, "Site model rebuild failed"); }
        });
    }
}
