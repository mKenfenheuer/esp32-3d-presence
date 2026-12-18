// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using BleLoc.Server.Data;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Services;

/// <summary>
/// Writes room stays and position samples (at most 1 Hz while moving, every 30 s while still),
/// and deletes data past the retention period. Samples go to the database in batches: one
/// SQLite transaction per sample rewrote the WAL every second for every device.
/// </summary>
public sealed class HistoryService : BackgroundService
{
    private readonly LiveState _live;
    private readonly DbWorkQueue _db;
    private readonly SettingsService _settings;
    private readonly SiteModelProvider _site;
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<HistoryService> _log;
    private readonly ConcurrentDictionary<string, (string? Room, string? Floor, DateTime From, long? RowId)> _open = new();
    private readonly ConcurrentDictionary<string, PositionSample> _lastSample = new();
    private readonly ConcurrentQueue<PositionSample> _pending = new();
    private static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan StillInterval = TimeSpan.FromSeconds(30);
    private const double StillMetres = 0.25;

    public HistoryService(LiveState live, DbWorkQueue db, SettingsService settings, SiteModelProvider site, IServiceScopeFactory scopes, ILogger<HistoryService> log)
    {
        _live = live;
        _db = db;
        _settings = settings;
        _site = site;
        _scopes = scopes;
        _log = log;
        _live.Event += OnEvent;
    }

    private void OnEvent(LiveEvent e)
    {
        if (e is not { Type: "device", Data: DeviceDto d }) return;
        if (!_site.Current.DevicesById.TryGetValue(d.Id, out var model) || !model.HistoryEnabled) return;
        var now = DateTime.UtcNow;
        var room = d.Home ? d.RoomId : null;
        var floor = d.Home ? d.FloorId : null;

        if (!_open.TryGetValue(d.Id, out var open) || open.Room != room || open.Floor != floor)
        {
            if (open.RowId is { } previous)
                _db.Enqueue(async db => await db.RoomStays.Where(s => s.Id == previous).ExecuteUpdateAsync(s => s.SetProperty(x => x.To, now)));
            var key = d.Id;
            _open[key] = (room, floor, now, null);
            if (d.Home)
            {
                _db.Enqueue(async db =>
                {
                    var stay = new RoomStay { DeviceId = key, RoomId = room, FloorId = floor, From = now, To = now };
                    db.RoomStays.Add(stay);
                    await db.SaveChangesAsync();
                    if (_open.TryGetValue(key, out var cur) && cur.From == now) _open[key] = cur with { RowId = stay.Id };
                });
            }
        }

        if (d.Home && d.X is not null && d.Y is not null)
        {
            var sample = new PositionSample { DeviceId = d.Id, Time = now, FloorId = d.FloorId, X = (float)d.X.Value, Y = (float)d.Y.Value, Uncertainty = (float)(d.Uncertainty ?? 0) };
            if (Worth(sample, _lastSample.TryGetValue(d.Id, out var last) ? last : null))
            {
                _lastSample[d.Id] = sample;
                _pending.Enqueue(sample);
            }
        }
    }

    /// <summary>A sample is stored once per second while the device moves, else every StillInterval.</summary>
    internal static bool Worth(PositionSample sample, PositionSample? last)
    {
        if (last is null) return true;
        var age = sample.Time - last.Time;
        if (age < TimeSpan.FromSeconds(1)) return false;
        if (age >= StillInterval || sample.FloorId != last.FloorId) return true;
        var dx = sample.X - last.X;
        var dy = sample.Y - last.Y;
        return dx * dx + dy * dy >= StillMetres * StillMetres;
    }

    /// <summary>Writes the samples collected since the last call in one transaction.</summary>
    public void Flush()
    {
        var batch = new List<PositionSample>();
        while (_pending.TryDequeue(out var s)) batch.Add(s);
        if (batch.Count == 0) return;
        _db.Enqueue(async db => { db.PositionSamples.AddRange(batch); await db.SaveChangesAsync(); });
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastCleanup = DateTime.MinValue;
        var lastExtend = DateTime.UtcNow;
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await Task.Delay(FlushInterval, stoppingToken); }
            catch (OperationCanceledException) { Flush(); break; }
            Flush();

            var now = DateTime.UtcNow;
            if (now - lastExtend < TimeSpan.FromSeconds(30)) continue;
            lastExtend = now;
            // Extend open stays so the history shows the current stay with its length.
            foreach (var (_, open) in _open)
                if (open.RowId is { } id)
                    _db.Enqueue(async db => await db.RoomStays.Where(s => s.Id == id).ExecuteUpdateAsync(s => s.SetProperty(x => x.To, now)));

            if (now - lastCleanup > TimeSpan.FromHours(6))
            {
                lastCleanup = now;
                await CleanupAsync(stoppingToken);
            }
        }
    }

    public async Task CleanupAsync(CancellationToken ct)
    {
        var cutoff = DateTime.UtcNow.AddDays(-_settings.HistoryRetentionDays);
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var stays = await db.RoomStays.Where(s => s.To < cutoff).ExecuteDeleteAsync(ct);
        var samples = await db.PositionSamples.Where(s => s.Time < cutoff).ExecuteDeleteAsync(ct);
        if (stays + samples > 0) _log.LogInformation("History cleanup removed {Stays} stays and {Samples} samples", stays, samples);
    }

    /// <summary>Deletes all history of one device (when history is switched off for it).</summary>
    public async Task DeleteDeviceHistoryAsync(string deviceId, CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        await db.RoomStays.Where(s => s.DeviceId == deviceId).ExecuteDeleteAsync(ct);
        await db.PositionSamples.Where(s => s.DeviceId == deviceId).ExecuteDeleteAsync(ct);
        _open.TryRemove(deviceId, out _);
    }
}
