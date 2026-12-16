// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using BleLoc.Server.Engine;
using BleLoc.Server.Infrastructure;

namespace BleLoc.Server.Services;

/// <summary>Device seen nearby but not registered (for the enrollment UI).</summary>
public sealed record NearbyDto(string Id, string? Name, double MaxRssi, string? StrongestNode, DateTime LastSeen, int? TxPower, int Count,
    string? Address = null, bool AddressRandom = false, bool Connectable = false, uint CompanyId = 0,
    IReadOnlyDictionary<string, double>? RssiByNode = null);

/// <summary>
/// Runs the LocalizationCore on one thread: reads measurement batches, publishes
/// estimates, persists Find My address changes and exposes diagnostics snapshots.
/// </summary>
public sealed class LocalizationService(
    MeasurementQueue queue,
    SiteModelProvider siteModel,
    LiveState live,
    EngineClock clock,
    DbWorkQueue dbQueue,
    IEnumerable<IMeasurementObserver> observers,
    ILogger<LocalizationService> log) : BackgroundService
{
    private volatile SiteModel? _pendingSite;
    private volatile IReadOnlyList<NearbyDto> _nearby = [];
    private readonly ConcurrentQueue<double> _latencies = new();
    private readonly ConcurrentDictionary<string, DeviceDiagnostics> _diagnostics = new();
    private long _processed;

    public IReadOnlyList<NearbyDto> Nearby => _nearby;
    public long Processed => Interlocked.Read(ref _processed);

    /// <summary>Latency from advertisement to published estimate, last 2000 values in seconds.</summary>
    public double[] Latencies => _latencies.ToArray();

    public DeviceDiagnostics? Diagnostics(string deviceId) => _diagnostics.TryGetValue(deviceId, out var d) ? d : null;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var core = new LocalizationCore(siteModel.Current);
        foreach (var o in observers) core.AddObserver(o);
        siteModel.Changed += s => _pendingSite = s;
        var lastTick = clock.Now;
        var lastSnapshot = 0.0;
        var reader = queue.Channel.Reader;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                cts.CancelAfter(200);
                try { await reader.WaitToReadAsync(cts.Token); }
                catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested) { }

                if (_pendingSite is { } s)
                {
                    _pendingSite = null;
                    core.UpdateSite(s);
                }

                var now = clock.Now;
                var batch = new List<MeasurementEvent>();
                while (batch.Count < 5000 && reader.TryRead(out var items)) batch.AddRange(items);
                if (batch.Count > 0)
                {
                    Interlocked.Add(ref _processed, batch.Count);
                    Publish(core.Process(batch, now));
                }

                if (now - lastTick >= 0.5)
                {
                    lastTick = now;
                    Publish(core.Tick(now));
                    foreach (var change in core.TakeIdentifierChanges()) PersistIdentifier(change);
                }

                if (now - lastSnapshot >= 1)
                {
                    lastSnapshot = now;
                    _nearby = core.Nearby.Values
                        .OrderByDescending(n => n.LastSeen)
                        .Take(300)
                        .Select(n => new NearbyDto(n.Id, n.Name, Math.Round(n.MaxRssi),
                            n.RssiByNode.Count == 0 ? null : n.RssiByNode.MaxBy(kv => kv.Value).Key,
                            clock.ToUtc(n.LastSeen), n.TxPower, n.Count,
                            n.Address is null ? null : Convert.ToHexStringLower(n.Address), n.AddressRandom, n.Connectable, n.CompanyId,
                            new Dictionary<string, double>(n.RssiByNode)))
                        .ToList();
                    UpdateDiagnostics(core, now);
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogError(ex, "Localisation loop error");
                await Task.Delay(500, stoppingToken);
            }
        }
    }

    private void Publish(IReadOnlyList<DeviceEstimate> estimates)
    {
        foreach (var e in estimates)
        {
            live.Update(e);
            if (e.LatencySeconds is { } l and >= 0 and < 30)
            {
                _latencies.Enqueue(l);
                while (_latencies.Count > 2000) _latencies.TryDequeue(out _);
            }
        }
    }

    private void PersistIdentifier(IdentifierChange change)
    {
        log.LogInformation("Find My device {Device} changed address {Old} → {New}", change.DeviceId, change.OldIdentifier, change.NewIdentifier);
        dbQueue.Enqueue(async db =>
        {
            var device = await db.Devices.FindAsync(change.DeviceId);
            if (device is null) return;
            device.Identifier = change.NewIdentifier;
            await db.SaveChangesAsync();
            siteModel.Invalidate();
        });
    }

    private void UpdateDiagnostics(LocalizationCore core, double now)
    {
        foreach (var (id, t) in core.Trackers)
        {
            var d = new DeviceDiagnostics
            {
                DeviceId = id,
                Rssi = t.Filters.ToDictionary(kv => kv.Key, kv => new FilterDiagnostics(Math.Round(kv.Value.LastRaw), Math.Round(kv.Value.Value, 1),
                    Math.Round(Math.Sqrt(kv.Value.MeasurementVariance), 1), Math.Round(kv.Value.Age(now), 1))),
                Lateration = t.Lateration is { } l ? [Math.Round(l.X, 2), Math.Round(l.Y, 2), Math.Round(l.Rms, 2)] : null,
                Fingerprint = t.Fingerprint is { } f ? [f.Floor, Math.Round(f.X, 2), Math.Round(f.Y, 2)] : null,
                Particles = t.Particles.Initialised
                    ? t.Particles.Particles().Where((_, i) => i % 3 == 0).Select(p => new[] { p.Floor, Math.Round(p.X, 2), Math.Round(p.Y, 2) }).ToList()
                    : [],
            };
            _diagnostics[id] = d;
        }
    }
}

public sealed record FilterDiagnostics(double Raw, double Filtered, double Sigma, double AgeSeconds);

public sealed class DeviceDiagnostics
{
    public string DeviceId { get; init; } = "";
    public Dictionary<string, FilterDiagnostics> Rssi { get; init; } = [];
    public double[]? Lateration { get; init; }
    public double[]? Fingerprint { get; init; }
    public List<double[]> Particles { get; init; } = [];
}
