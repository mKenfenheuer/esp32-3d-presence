// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.Server.Engine;

/// <summary>
/// One radio observation that ties a node without position to a known point.
/// Expected value at a candidate point p: Base - 10 n log10(d) - walls/floors (+ the
/// unknown receive offset of the new node, if it was the receiver).
/// </summary>
/// <param name="Observed">Median RSSI (beacons) or median gain relative to the device reference (devices).</param>
/// <param name="ReceiverIsNew">True when the new node measured the value, so its unknown rx offset applies.</param>
/// <param name="Kind">"node" for a node beacon, "device" for a located device.</param>
public sealed record PlacementAnchor(
    int FloorIndex, double X, double Y, double Z,
    double Base, double Exponent, double Observed, double Sigma, bool ReceiverIsNew, string Kind);

public sealed record PlacementEstimate(int FloorIndex, double X, double Y, int RoomIndex, double Accuracy, double FloorShare, bool FromRadio);

/// <summary>
/// Estimates where a node hangs that is not on the plan yet. Grid search over every
/// walkable cell of every floor with the same path loss and wall model as the engine;
/// the receive offset of the new node is solved per cell with a prior. An optional
/// room (from the Home Assistant area of the device) pulls the result into that room.
/// </summary>
public static class NodeLocator
{
    /// <summary>Distinct anchors needed before the radio estimate counts.</summary>
    public const int MinAnchors = 3;
    private const double OffsetPriorSigma = 6;
    private const double OutsideRoomPenalty = 6;

    public static PlacementEstimate? Locate(SiteModel site, IReadOnlyList<PlacementAnchor> anchors, int? roomIndex, double mountHeight = 1.2)
    {
        var room = roomIndex is int ri && ri >= 0 && ri < site.Rooms.Count ? site.Rooms[ri] : null;
        if (anchors.Count < MinAnchors || site.Floors.Count == 0)
            return room is null ? null : RoomCenter(site, room);

        var settings = site.Settings;
        var cells = new List<(int Floor, int Cell, double X, double Y, double Cost)>();
        var residuals = new double[anchors.Count];
        foreach (var floor in site.Floors)
        {
            var z = floor.Elevation + mountHeight;
            for (var c = 0; c < floor.CellCount; c++)
            {
                if (floor.Walkable.Length == floor.CellCount && !floor.Walkable[c]) continue;
                var (x, y) = floor.CellCenter(c);
                double sumW = 0, sumWr = 0, fixedCost = 0;
                for (var i = 0; i < anchors.Count; i++)
                {
                    var a = anchors[i];
                    var d = Math.Sqrt((x - a.X) * (x - a.X) + (y - a.Y) * (y - a.Y) + (z - a.Z) * (z - a.Z));
                    var loss = a.FloorIndex == floor.Index
                        ? floor.WallLoss(x, y, a.X, a.Y)
                        : settings.FloorAttenuationDb * Math.Abs(floor.Level - site.Floors[a.FloorIndex].Level);
                    var expected = a.Base + PathLoss.Gain(d, a.Exponent) - loss;
                    var r = a.Observed - expected;
                    residuals[i] = r;
                    var w = 1 / (a.Sigma * a.Sigma);
                    if (a.ReceiverIsNew) { sumW += w; sumWr += w * r; }
                    else fixedCost += w * r * r;
                }
                // Receive offset of the new node: weighted mean residual, shrunk towards 0.
                var offset = sumWr / (sumW + 1 / (OffsetPriorSigma * OffsetPriorSigma));
                var cost = fixedCost + offset * offset / (OffsetPriorSigma * OffsetPriorSigma);
                for (var i = 0; i < anchors.Count; i++)
                {
                    if (!anchors[i].ReceiverIsNew) continue;
                    var r = residuals[i] - offset;
                    cost += r * r / (anchors[i].Sigma * anchors[i].Sigma);
                }
                if (room is not null)
                {
                    var cellRoom = floor.CellRoom.Length == floor.CellCount ? floor.CellRoom[c] : -1;
                    if (cellRoom != room.Index) cost += OutsideRoomPenalty;
                }
                cells.Add((floor.Index, c, x, y, cost));
            }
        }
        if (cells.Count == 0) return room is null ? null : RoomCenter(site, room);

        // Posterior over the cells; tempered because neighbouring samples are correlated.
        var min = cells.Min(c => c.Cost);
        var tempering = Math.Clamp(settings.LikelihoodTempering, 0.05, 1);
        var weights = cells.Select(c => Math.Exp(-0.5 * tempering * (c.Cost - min))).ToArray();
        var total = weights.Sum();
        var best = cells[Array.IndexOf(weights, weights.Max())];
        var floorShare = cells.Select((c, i) => c.Floor == best.Floor ? weights[i] : 0).Sum() / total;

        double sw = 0, sx = 0, sy = 0;
        for (var i = 0; i < cells.Count; i++)
        {
            if (cells[i].Floor != best.Floor) continue;
            sw += weights[i]; sx += weights[i] * cells[i].X; sy += weights[i] * cells[i].Y;
        }
        var bestFloor = site.Floors[best.Floor];
        var (mx, my) = (sx / sw, sy / sw);
        // The mean may fall into a wall or another room (L-shaped rooms): keep the best cell then.
        var meanCell = bestFloor.Cell(mx, my);
        var walkable = bestFloor.Walkable.Length != bestFloor.CellCount || bestFloor.Walkable[meanCell];
        var sameRoom = bestFloor.CellRoom.Length != bestFloor.CellCount || bestFloor.CellRoom[meanCell] == bestFloor.CellRoom[best.Cell];
        var (px, py) = walkable && sameRoom ? (mx, my) : (best.X, best.Y);

        double spread = 0;
        for (var i = 0; i < cells.Count; i++)
        {
            if (cells[i].Floor != best.Floor) continue;
            spread += weights[i] * ((cells[i].X - px) * (cells[i].X - px) + (cells[i].Y - py) * (cells[i].Y - py));
        }
        var accuracy = Math.Max(FloorModel.CellSize, Math.Sqrt(spread / sw));
        var cellIndex = bestFloor.Cell(px, py);
        var roomAt = bestFloor.CellRoom.Length == bestFloor.CellCount ? bestFloor.CellRoom[cellIndex] : -1;
        return new PlacementEstimate(best.Floor, Math.Round(px, 1), Math.Round(py, 1), roomAt, Math.Round(accuracy, 1), Math.Round(floorShare, 2), true);
    }

    /// <summary>Centre of the room: mean of its cells, so concave rooms still get a point inside.</summary>
    public static PlacementEstimate RoomCenter(SiteModel site, RoomModel room)
    {
        var floor = site.Floors[room.FloorIndex];
        double sx = 0, sy = 0;
        var n = 0;
        var inside = new List<(double X, double Y)>();
        for (var c = 0; c < floor.CellCount && floor.CellRoom.Length == floor.CellCount; c++)
        {
            if (floor.CellRoom[c] != room.Index) continue;
            var (x, y) = floor.CellCenter(c);
            sx += x; sy += y; n++;
            inside.Add((x, y));
        }
        double px, py;
        if (n == 0)
        {
            var centroid = Geometry.Centroid(room.Polygon);
            (px, py) = (centroid.X, centroid.Y);
        }
        else
        {
            (px, py) = (sx / n, sy / n);
            if (floor.CellRoom[floor.Cell(px, py)] != room.Index)
            {
                var (cx, cy) = (px, py);
                (px, py) = inside.MinBy(p => (p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy));
            }
        }
        // Half the diagonal of the room is the honest uncertainty of "somewhere in this room".
        var w = room.Polygon.Max(p => p.X) - room.Polygon.Min(p => p.X);
        var h = room.Polygon.Max(p => p.Y) - room.Polygon.Min(p => p.Y);
        return new PlacementEstimate(room.FloorIndex, Math.Round(px, 1), Math.Round(py, 1), room.Index,
            Math.Round(Math.Max(0.5, Math.Sqrt(w * w + h * h) / 2), 1), 1, false);
    }
}
