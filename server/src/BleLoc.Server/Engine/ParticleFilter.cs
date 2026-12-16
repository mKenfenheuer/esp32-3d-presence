// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.Server.Engine;

public sealed record PositionEstimate(
    int FloorIndex,
    double X,
    double Y,
    double Z,
    double Uncertainty,
    double[] FloorShares,
    double[] RoomShares,
    double OutsideShare);

/// <summary>
/// Particle filter over floor plan positions. The motion model limits the speed, blocks
/// moves through walls and allows floor changes only inside connecting zones (stairs).
/// The measurement model compares filtered RSSI with the signal grid.
/// </summary>
public sealed class ParticleFilter
{
    private readonly Random _rng;
    private double[] _x = [];
    private double[] _y = [];
    private int[] _floor = [];
    private double[] _w = [];
    private double _lastTime;

    public ParticleFilter(Random rng) => _rng = rng;

    public bool Initialised { get; private set; }

    /// <summary>Prior standard deviation of the device offset in dB; small for calibrated devices.</summary>
    public double BiasSigma { get; set; } = 6;
    public int Count => _x.Length;

    public void Reset() => Initialised = false;

    /// <summary>Draws particles from the per-cell likelihood over all floors.</summary>
    public void Initialise(SiteModel site, IReadOnlyList<Observation> obs, double refRssi, double time)
    {
        var n = site.Settings.ParticleCount;
        _x = new double[n]; _y = new double[n]; _floor = new int[n]; _w = new double[n];
        var (cells, cdf) = CellDistribution(site, obs, refRssi);
        for (var i = 0; i < n; i++) DrawFromCells(site, cells, cdf, i);
        Array.Fill(_w, 1.0 / n);
        _lastTime = time;
        Initialised = true;
    }

    public void Step(SiteModel site, IReadOnlyList<Observation> obs, double refRssi, double time)
    {
        if (!Initialised || _x.Length != site.Settings.ParticleCount)
        {
            Initialise(site, obs, refRssi, time);
            return;
        }

        var dt = Math.Clamp(time - _lastTime, 0, 5);
        _lastTime = Math.Max(_lastTime, time);
        Predict(site, dt);
        Weight(site, obs, refRssi);

        var ess = 0.0;
        foreach (var w in _w) ess += w * w;
        ess = 1 / ess;
        if (ess < _x.Length * 0.5) Resample();

        // Inject a few particles from the measurement distribution so the filter recovers
        // after a wrong lock, e.g. after a device was carried away unseen.
        InjectFromMeasurement(site, obs, refRssi, (int)(_x.Length * 0.03));
    }

    private void Predict(SiteModel site, double dt)
    {
        if (dt <= 0) return;
        var maxStep = site.Settings.MaxSpeed * dt;
        var sigma = Math.Max(0.03, maxStep * 0.6);
        for (var i = 0; i < _x.Length; i++)
        {
            var floor = site.Floors[_floor[i]];
            var dx = Gaussian() * sigma;
            var dy = Gaussian() * sigma;
            var len = Math.Sqrt(dx * dx + dy * dy);
            if (len > maxStep + 0.05) { var s = (maxStep + 0.05) / len; dx *= s; dy *= s; }
            var nx = Math.Clamp(_x[i] + dx, 0, floor.Width);
            var ny = Math.Clamp(_y[i] + dy, 0, floor.Depth);
            if (floor.Walkable[floor.Cell(nx, ny)] && !floor.CrossesWall(_x[i], _y[i], nx, ny)) { _x[i] = nx; _y[i] = ny; }

            // Floor change only inside a connecting zone that exists on both floors.
            if (site.Floors.Count > 1 && _rng.NextDouble() < 0.5 * dt)
            {
                var zone = floor.ZoneAt(_x[i], _y[i]);
                if (zone is not null)
                {
                    var target = site.Floors[_rng.Next(site.Floors.Count)];
                    if (target.Index != floor.Index && Math.Abs(target.Level - floor.Level) <= 1 && target.ZoneAt(_x[i], _y[i]) == zone
                        && (zone == Data.ZoneKind.Passage) == (target.Level == floor.Level) && target.Walkable[target.Cell(_x[i], _y[i])])
                        _floor[i] = target.Index;
                }
            }
        }
    }

    private void Weight(SiteModel site, IReadOnlyList<Observation> obs, double refRssi)
    {
        if (obs.Count == 0) return;
        var beta = site.Settings.LikelihoodTempering;
        var logw = new double[_x.Length];
        var max = double.NegativeInfinity;
        for (var i = 0; i < _x.Length; i++)
        {
            var floor = site.Floors[_floor[i]];
            var cell = floor.Cell(_x[i], _y[i]);
            var ll = LogLikelihood(site, obs, refRssi, _floor[i], cell, BiasSigma);
            logw[i] = Math.Log(Math.Max(_w[i], 1e-300)) + beta * ll;
            if (logw[i] > max) max = logw[i];
        }

        double sum = 0;
        for (var i = 0; i < _x.Length; i++) { _w[i] = Math.Exp(logw[i] - max); sum += _w[i]; }
        for (var i = 0; i < _x.Length; i++) _w[i] /= sum;
    }

    /// <summary>
    /// Log-likelihood of the observations at one cell. An unknown device offset b ~ N(0, biasSigma²)
    /// (transmit power of an uncalibrated phone or tag) is integrated out analytically, so only
    /// the RSSI differences between nodes and a weak absolute level carry information.
    /// </summary>
    public static double LogLikelihood(SiteModel site, IReadOnlyList<Observation> obs, double refRssi, int floorIndex, int cell, double biasSigma)
    {
        double sumR2 = 0, sumR = 0, sumInv = 0, sumLog = 0;
        foreach (var o in obs)
        {
            var grid = site.Grids[o.NodeIndex][floorIndex];
            var s2 = grid.Sigma[cell] * grid.Sigma[cell] + o.Variance;
            var r = o.Rssi - (refRssi + grid.Gain[cell]);
            var inv = 1 / s2;
            sumR2 += r * r * inv;
            sumR += r * inv;
            sumInv += inv;
            sumLog += Math.Log(s2);
        }
        if (biasSigma <= 0) return -0.5 * (sumR2 + sumLog);
        var priorInv = 1 / (biasSigma * biasSigma);
        return -0.5 * (sumR2 - sumR * sumR / (sumInv + priorInv) + sumLog + Math.Log(1 + sumInv / priorInv));
    }

    private void Resample()
    {
        var n = _x.Length;
        var nx = new double[n]; var ny = new double[n]; var nf = new int[n];
        var step = 1.0 / n;
        var u = _rng.NextDouble() * step;
        double c = _w[0];
        var j = 0;
        for (var i = 0; i < n; i++)
        {
            var target = u + i * step;
            while (target > c && j < n - 1) c += _w[++j];
            nx[i] = _x[j]; ny[i] = _y[j]; nf[i] = _floor[j];
        }
        _x = nx; _y = ny; _floor = nf;
        Array.Fill(_w, step);
    }

    private void InjectFromMeasurement(SiteModel site, IReadOnlyList<Observation> obs, double refRssi, int count)
    {
        if (count <= 0 || obs.Count == 0) return;
        var (cells, cdf) = CellDistribution(site, obs, refRssi);
        var avg = 1.0 / _x.Length;
        for (var k = 0; k < count; k++)
        {
            var i = _rng.Next(_x.Length);
            DrawFromCells(site, cells, cdf, i);
            _w[i] = avg * 0.5;
        }
        var sum = _w.Sum();
        for (var i = 0; i < _w.Length; i++) _w[i] /= sum;
    }

    private (List<(int Floor, int Cell)> Cells, double[] Cdf) CellDistribution(SiteModel site, IReadOnlyList<Observation> obs, double refRssi)
    {
        var cells = new List<(int, int)>();
        var logs = new List<double>();
        foreach (var floor in site.Floors)
        {
            for (var c = 0; c < floor.CellCount; c++)
            {
                if (!floor.Walkable[c]) continue;
                cells.Add((floor.Index, c));
                logs.Add(obs.Count == 0 ? 0 : site.Settings.LikelihoodTempering * LogLikelihood(site, obs, refRssi, floor.Index, c, BiasSigma));
            }
        }
        var max = logs.Count == 0 ? 0 : logs.Max();
        var cdf = new double[logs.Count];
        double acc = 0;
        for (var i = 0; i < logs.Count; i++) { acc += Math.Exp(logs[i] - max); cdf[i] = acc; }
        return (cells, cdf);
    }

    private void DrawFromCells(SiteModel site, List<(int Floor, int Cell)> cells, double[] cdf, int i)
    {
        if (cells.Count == 0)
        {
            _x[i] = 0; _y[i] = 0; _floor[i] = 0;
            return;
        }
        var u = _rng.NextDouble() * cdf[^1];
        var idx = Array.BinarySearch(cdf, u);
        if (idx < 0) idx = ~idx;
        idx = Math.Min(idx, cells.Count - 1);
        var (fi, cell) = cells[idx];
        var floor = site.Floors[fi];
        var (cx, cy) = floor.CellCenter(cell);
        _x[i] = Math.Clamp(cx + (_rng.NextDouble() - 0.5) * FloorModel.CellSize, 0, floor.Width);
        _y[i] = Math.Clamp(cy + (_rng.NextDouble() - 0.5) * FloorModel.CellSize, 0, floor.Depth);
        _floor[i] = fi;
    }

    public PositionEstimate Estimate(SiteModel site)
    {
        var floorShares = new double[site.Floors.Count];
        var roomShares = new double[site.Rooms.Count];
        double outside = 0;
        for (var i = 0; i < _x.Length; i++)
        {
            floorShares[_floor[i]] += _w[i];
            var floor = site.Floors[_floor[i]];
            var room = floor.CellRoom[floor.Cell(_x[i], _y[i])];
            if (room >= 0) roomShares[room] += _w[i]; else outside += _w[i];
        }

        var best = Array.IndexOf(floorShares, floorShares.Max());
        double sw = 0, sx = 0, sy = 0;
        for (var i = 0; i < _x.Length; i++)
        {
            if (_floor[i] != best) continue;
            sw += _w[i]; sx += _w[i] * _x[i]; sy += _w[i] * _y[i];
        }
        var mx = sw > 0 ? sx / sw : 0;
        var my = sw > 0 ? sy / sw : 0;

        // 95 % radius: weighted quantile of the distance to the mean.
        var dists = new List<(double D, double W)>();
        for (var i = 0; i < _x.Length; i++)
            if (_floor[i] == best) dists.Add((Math.Sqrt((_x[i] - mx) * (_x[i] - mx) + (_y[i] - my) * (_y[i] - my)), _w[i]));
        dists.Sort((a, b) => a.D.CompareTo(b.D));
        double acc = 0, r95 = 0;
        foreach (var (d, w) in dists)
        {
            acc += w;
            r95 = d;
            if (acc >= 0.95 * sw) break;
        }

        var floorModel = site.Floors[best];
        return new PositionEstimate(best, mx, my, floorModel.Elevation + site.Settings.CarryHeight, r95, floorShares, roomShares, outside);
    }

    /// <summary>Particles for the diagnostics view.</summary>
    public IEnumerable<(int Floor, double X, double Y, double W)> Particles()
    {
        for (var i = 0; i < _x.Length; i++) yield return (_floor[i], _x[i], _y[i], _w[i]);
    }

    private double Gaussian()
    {
        var u1 = 1.0 - _rng.NextDouble();
        var u2 = _rng.NextDouble();
        return Math.Sqrt(-2.0 * Math.Log(u1)) * Math.Cos(2 * Math.PI * u2);
    }
}
