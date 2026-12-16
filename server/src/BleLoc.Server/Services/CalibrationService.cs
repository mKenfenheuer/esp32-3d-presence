// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using BleLoc.Server.Data;
using BleLoc.Server.Engine;
using Microsoft.EntityFrameworkCore;

namespace BleLoc.Server.Services;

public enum CalibrationTaskKind
{
    DeviceReference,
    SurveyPoint,
    Validation,
}

/// <summary>State of the running guided step, polled by the UI.</summary>
public sealed record CalibrationTask(
    CalibrationTaskKind Kind,
    string DeviceId,
    string? NodeId,
    string? FloorId,
    double? X,
    double? Y,
    int? CheckPointId,
    DateTime Started,
    double DurationSeconds)
{
    public int Samples { get; set; }
    public bool Done { get; set; }
    public string? Result { get; set; }
    public string? Error { get; set; }
    public double Progress => Math.Clamp((DateTime.UtcNow - Started).TotalSeconds / DurationSeconds, 0, 1);
}

public sealed record NodeCalibrationResult(string NodeId, string Name, double RxOffset, double Absorption, int Pairs, double RmsDb);

/// <summary>
/// Calibration in four stages (design document, "Kalibrierung"): node-to-node beacons,
/// reference RSSI per device, radio map survey and validation at check points.
/// </summary>
public sealed class CalibrationService : IMeasurementObserver
{
    private const int MaxPairSamples = 300;

    private readonly IServiceScopeFactory _scopes;
    private readonly SiteModelProvider _site;
    private readonly LiveState _live;
    private readonly ILogger<CalibrationService> _log;
    private readonly ConcurrentDictionary<(string Rx, string Tx), Queue<double>> _pairs = new();
    private readonly object _taskLock = new();
    private readonly List<double> _rawSamples = [];
    private readonly Dictionary<string, List<double>> _surveySamples = [];
    private readonly List<double> _errors = [];
    private CalibrationTask? _task;

    public CalibrationService(IServiceScopeFactory scopes, SiteModelProvider site, LiveState live, ILogger<CalibrationService> log)
    {
        _scopes = scopes;
        _site = site;
        _live = live;
        _log = log;
        _live.Event += OnLiveEvent;
    }

    public CalibrationTask? Current { get { lock (_taskLock) return _task; } }
    public IReadOnlyList<NodeCalibrationResult> LastNodeResults { get; private set; } = [];
    public DateTime? LastNodeRun { get; private set; }

    /// <summary>Beacon pairs with sample counts, for the calibration page.</summary>
    public IReadOnlyDictionary<(string Rx, string Tx), int> PairCounts => _pairs.ToDictionary(p => p.Key, p => p.Value.Count);

    public void OnMeasurement(MeasurementEvent m, SiteModel site)
    {
        if (site.BeaconToNode.TryGetValue(m.DeviceId, out var tx))
        {
            if (tx == m.NodeId) return;
            var q = _pairs.GetOrAdd((m.NodeId, tx), _ => new Queue<double>());
            lock (q)
            {
                q.Enqueue(m.Rssi);
                while (q.Count > MaxPairSamples) q.Dequeue();
            }
            return;
        }

        lock (_taskLock)
        {
            if (_task is null || _task.Done) return;
            if (!site.DevicesById.TryGetValue(_task.DeviceId, out var device) || device.Identifier != m.DeviceId) return;
            switch (_task.Kind)
            {
                case CalibrationTaskKind.DeviceReference when m.NodeId == _task.NodeId:
                    _rawSamples.Add(m.Rssi);
                    _task.Samples++;
                    break;
                case CalibrationTaskKind.SurveyPoint:
                    if (!_surveySamples.TryGetValue(m.NodeId, out var list)) _surveySamples[m.NodeId] = list = [];
                    list.Add(m.Rssi);
                    _task.Samples++;
                    break;
            }
        }
    }

    private void OnLiveEvent(LiveEvent e)
    {
        if (e is not { Type: "device", Data: DeviceDto d }) return;
        lock (_taskLock)
        {
            if (_task is not { Kind: CalibrationTaskKind.Validation, Done: false } t || t.DeviceId != d.Id) return;
            if (d.X is null || d.FloorId != t.FloorId) { _errors.Add(double.PositiveInfinity); t.Samples++; return; }
            _errors.Add(Math.Sqrt(Math.Pow(d.X.Value - t.X!.Value, 2) + Math.Pow(d.Y!.Value - t.Y!.Value, 2)));
            t.Samples++;
        }
    }

    public CalibrationTask Start(CalibrationTask task)
    {
        lock (_taskLock)
        {
            if (_task is { Done: false }) throw new InvalidOperationException("Another calibration step is running.");
            _task = task;
            _rawSamples.Clear();
            _surveySamples.Clear();
            _errors.Clear();
        }
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(task.DurationSeconds));
            try { await FinishAsync(task); }
            catch (Exception ex)
            {
                _log.LogError(ex, "Calibration step failed");
                lock (_taskLock) { task.Error = ex.Message; task.Done = true; }
            }
        });
        return task;
    }

    public void Cancel()
    {
        lock (_taskLock)
        {
            if (_task is { Done: false }) { _task.Error = "Cancelled"; _task.Done = true; }
        }
    }

    private async Task FinishAsync(CalibrationTask task)
    {
        List<double> raw;
        Dictionary<string, List<double>> survey;
        List<double> errors;
        lock (_taskLock)
        {
            if (_task != task || task.Done) return;
            raw = [.. _rawSamples];
            survey = _surveySamples.ToDictionary(kv => kv.Key, kv => kv.Value.ToList());
            errors = [.. _errors];
        }

        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        string? result = null, error = null;

        switch (task.Kind)
        {
            case CalibrationTaskKind.DeviceReference:
            {
                if (raw.Count < 10) { error = $"Only {raw.Count} measurements received. Keep the device 1 m in front of the node."; break; }
                var node = await db.Nodes.FindAsync(task.NodeId);
                var device = await db.Devices.FindAsync(task.DeviceId);
                if (node is null || device is null) { error = "Node or device no longer exists."; break; }
                // At 1 m the path loss term is zero: measured = ref + rx offset.
                device.RefRssi = Math.Round(Median(raw) - node.RxOffset, 1);
                await db.SaveChangesAsync();
                result = $"Reference RSSI {device.RefRssi:0.0} dBm from {raw.Count} measurements";
                _site.Invalidate();
                break;
            }
            case CalibrationTaskKind.SurveyPoint:
            {
                var site = _site.Current;
                if (!site.DevicesById.TryGetValue(task.DeviceId, out var device)) { error = "Device not found."; break; }
                var refRssi = site.RefRssiFor(device, null);
                var count = 0;
                foreach (var (nodeId, values) in survey.Where(s => s.Value.Count >= 5))
                {
                    var mean = values.Average();
                    var std = Math.Sqrt(values.Sum(v => (v - mean) * (v - mean)) / values.Count);
                    db.Fingerprints.Add(new FingerprintSample
                    {
                        FloorId = task.FloorId!, X = task.X!.Value, Y = task.Y!.Value, NodeId = nodeId,
                        MeanRssi = Math.Round(mean, 1), StdDev = Math.Round(std, 1), Count = values.Count, DeviceRefRssi = refRssi,
                    });
                    count++;
                }
                if (count == 0) { error = "No node received the device often enough."; break; }
                await db.SaveChangesAsync();
                result = $"{count} nodes recorded";
                _site.Invalidate();
                break;
            }
            case CalibrationTaskKind.Validation:
            {
                if (errors.Count < 3) { error = "Too few position updates. Is the device switched on?"; break; }
                errors.Sort();
                var finite = errors.Select(e => double.IsInfinity(e) ? 99 : e).ToList();
                var vr = new ValidationResult
                {
                    CheckPointId = task.CheckPointId!.Value, DeviceId = task.DeviceId,
                    MedianError = Math.Round(Percentile(finite, 0.5), 2), P90Error = Math.Round(Percentile(finite, 0.9), 2), Samples = finite.Count,
                };
                db.ValidationResults.Add(vr);
                await db.SaveChangesAsync();
                result = $"Median {vr.MedianError:0.00} m, 90th percentile {vr.P90Error:0.00} m";
                break;
            }
        }

        lock (_taskLock)
        {
            task.Result = result;
            task.Error = error;
            task.Done = true;
        }
    }

    /// <summary>
    /// Fits rx offset and path loss exponent per receiving node from the beacons of the
    /// other nodes (known distances from the floor plan).
    /// </summary>
    public async Task<IReadOnlyList<NodeCalibrationResult>> RunNodeCalibrationAsync(CancellationToken ct = default)
    {
        var site = _site.Current;
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var results = new List<NodeCalibrationResult>();

        var pairs = _pairs.ToDictionary(p => p.Key, p => { lock (p.Value) return p.Value.ToArray(); });
        foreach (var fit in NodeCalibrator.Fit(site, pairs))
        {
            var node = await db.Nodes.FindAsync([fit.NodeId], ct);
            if (node is null) continue;
            node.RxOffset = fit.RxOffset;
            node.Absorption = fit.Absorption;
            node.CalibratedAt = DateTime.UtcNow;
            results.Add(fit);
        }

        await db.SaveChangesAsync(ct);
        LastNodeResults = results;
        LastNodeRun = DateTime.UtcNow;
        _log.LogInformation("Node calibration updated {Count} nodes", results.Count);
        if (results.Count > 0) _site.Invalidate();
        return results;
    }

    /// <summary>Median and 90th percentile per room from the latest validation of each check point.</summary>
    public async Task<IReadOnlyList<(string RoomId, double Median, double P90, int Points)>> RoomErrorsAsync(CancellationToken ct = default)
    {
        using var scope = _scopes.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var all = await db.ValidationResults.AsNoTracking().Include(v => v.CheckPoint).ToListAsync(ct);
        var latest = all.GroupBy(v => v.CheckPointId).Select(g => g.OrderByDescending(v => v.CreatedAt).First()).ToList();
        return latest.Where(v => v.CheckPoint?.RoomId is not null)
            .GroupBy(v => v.CheckPoint!.RoomId!)
            .Select(g => (g.Key, Math.Round(Percentile(g.Select(v => v.MedianError).OrderBy(x => x).ToList(), 0.5), 2),
                Math.Round(Percentile(g.Select(v => v.P90Error).OrderBy(x => x).ToList(), 0.9), 2), g.Count()))
            .ToList();
    }

    public static double Median(IEnumerable<double> values) => Percentile(values.OrderBy(v => v).ToList(), 0.5);

    public static double Percentile(IReadOnlyList<double> sorted, double p)
    {
        if (sorted.Count == 0) return double.NaN;
        var pos = (sorted.Count - 1) * p;
        var lo = (int)Math.Floor(pos);
        var hi = (int)Math.Ceiling(pos);
        return sorted[lo] + (sorted[hi] - sorted[lo]) * (pos - lo);
    }
}

/// <summary>Least-squares fit of rx offset and path loss exponent per receiving node.</summary>
public static class NodeCalibrator
{
    public const int MinSamplesPerPair = 20;

    public static List<NodeCalibrationResult> Fit(SiteModel site, IReadOnlyDictionary<(string Rx, string Tx), double[]> pairs)
    {
        var settings = site.Settings;
        var results = new List<NodeCalibrationResult>();
        foreach (var rx in site.Nodes)
        {
            var points = new List<(double LogD, double Rssi)>();
            foreach (var tx in site.Nodes.Where(t => t.Id != rx.Id))
            {
                if (!pairs.TryGetValue((rx.Id, tx.Id), out var values) || values.Length < MinSamplesPerPair) continue;
                var d = Math.Sqrt(Math.Pow(rx.X - tx.X, 2) + Math.Pow(rx.Y - tx.Y, 2) + Math.Pow(rx.Z - tx.Z, 2));
                if (d < 0.5) continue;
                // Remove known wall and floor losses so only offset and exponent remain.
                var rxFloor = site.Floors[rx.FloorIndex];
                var loss = rx.FloorIndex == tx.FloorIndex
                    ? rxFloor.WallLoss(rx.X, rx.Y, tx.X, tx.Y)
                    : settings.FloorAttenuationDb * Math.Abs(rxFloor.Level - site.Floors[tx.FloorIndex].Level);
                points.Add((Math.Log10(d), CalibrationService.Median(values) + loss - settings.BeaconTxRefRssi));
            }
            if (points.Count == 0) continue;

            double offset, exponent;
            if (points.Count == 1)
            {
                exponent = settings.DefaultAbsorption;
                offset = points[0].Rssi + 10 * exponent * points[0].LogD;
            }
            else
            {
                // rssi' = offset - 10 n log10(d): linear regression in log10(d).
                var mx = points.Average(p => p.LogD);
                var my = points.Average(p => p.Rssi);
                var sxx = points.Sum(p => (p.LogD - mx) * (p.LogD - mx));
                var sxy = points.Sum(p => (p.LogD - mx) * (p.Rssi - my));
                var slope = sxx < 1e-6 ? -10 * settings.DefaultAbsorption : sxy / sxx;
                exponent = Math.Clamp(-slope / 10, 1.5, 5);
                offset = my + 10 * exponent * mx;
            }
            offset = Math.Clamp(offset, -20, 20);
            var rms = Math.Sqrt(points.Average(p => Math.Pow(p.Rssi - (offset - 10 * exponent * p.LogD), 2)));
            results.Add(new NodeCalibrationResult(rx.Id, rx.Name, Math.Round(offset, 2), Math.Round(exponent, 2), points.Count, Math.Round(rms, 1)));
        }
        return results;
    }
}

/// <summary>Runs the node calibration every night at 03:00 local time.</summary>
public sealed class NightlyCalibration(CalibrationService calibration, ILogger<NightlyCalibration> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var now = DateTime.Now;
            var next = now.Date.AddHours(3);
            if (next <= now) next = next.AddDays(1);
            try { await Task.Delay(next - now, stoppingToken); }
            catch (OperationCanceledException) { return; }
            try { await calibration.RunNodeCalibrationAsync(stoppingToken); }
            catch (Exception ex) { log.LogError(ex, "Nightly node calibration failed"); }
        }
    }
}
