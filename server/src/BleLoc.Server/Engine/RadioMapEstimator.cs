// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.Server.Engine;

/// <summary>Weighted k-nearest-neighbour search in signal space over surveyed grid cells.</summary>
public static class RadioMapEstimator
{
    public static (int Floor, double X, double Y)? Estimate(SiteModel site, IReadOnlyList<Observation> obs, double refRssi, int k = 4)
    {
        if (!site.HasRadioMap || obs.Count < 2) return null;

        var best = new List<(double Dist, int Floor, int Cell)>();
        foreach (var floor in site.Floors)
        {
            for (var c = 0; c < floor.CellCount; c++)
            {
                // Compare shapes, not levels: remove the mean residual (unknown device offset).
                double sum = 0, sumSq = 0;
                var mapped = 0;
                foreach (var o in obs)
                {
                    var g = site.Grids[o.NodeIndex][floor.Index];
                    if (g.FromMap[c]) mapped++;
                    var r = o.Rssi - (refRssi + g.Gain[c]);
                    sum += r;
                    sumSq += r * r;
                }
                if (mapped * 2 < obs.Count) continue;
                var mean = sum / obs.Count;
                var dist = Math.Sqrt(Math.Max(0, sumSq / obs.Count - mean * mean));
                if (best.Count < k) best.Add((dist, floor.Index, c));
                else
                {
                    var worst = 0;
                    for (var i = 1; i < best.Count; i++) if (best[i].Dist > best[worst].Dist) worst = i;
                    if (dist < best[worst].Dist) best[worst] = (dist, floor.Index, c);
                }
            }
        }
        if (best.Count == 0) return null;

        var floorVotes = best.GroupBy(b => b.Floor).OrderByDescending(g => g.Sum(b => 1 / (b.Dist + 0.5))).First().Key;
        double sw = 0, sx = 0, sy = 0;
        foreach (var b in best.Where(b => b.Floor == floorVotes))
        {
            var (x, y) = site.Floors[b.Floor].CellCenter(b.Cell);
            var w = 1 / (b.Dist + 0.5);
            sw += w; sx += w * x; sy += w * y;
        }
        return (floorVotes, sx / sw, sy / sw);
    }
}
