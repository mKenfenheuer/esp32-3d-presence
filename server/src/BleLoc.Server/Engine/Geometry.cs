// SPDX-License-Identifier: Apache-2.0
using BleLoc.Server.Data;

namespace BleLoc.Server.Engine;

public static class Geometry
{
    /// <summary>Ray casting point-in-polygon test.</summary>
    public static bool Contains(IReadOnlyList<Point2> polygon, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
        {
            var (xi, yi) = (polygon[i].X, polygon[i].Y);
            var (xj, yj) = (polygon[j].X, polygon[j].Y);
            if ((yi > y) != (yj > y) && x < (xj - xi) * (y - yi) / (yj - yi) + xi) inside = !inside;
        }
        return inside;
    }

    /// <summary>True if segment p1-p2 properly intersects segment q1-q2.</summary>
    public static bool SegmentsIntersect(double p1x, double p1y, double p2x, double p2y,
        double q1x, double q1y, double q2x, double q2y)
    {
        var d1 = Cross(q1x, q1y, q2x, q2y, p1x, p1y);
        var d2 = Cross(q1x, q1y, q2x, q2y, p2x, p2y);
        var d3 = Cross(p1x, p1y, p2x, p2y, q1x, q1y);
        var d4 = Cross(p1x, p1y, p2x, p2y, q2x, q2y);
        return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
    }

    private static double Cross(double ax, double ay, double bx, double by, double cx, double cy)
        => (bx - ax) * (cy - ay) - (by - ay) * (cx - ax);

    public static double PolygonArea(IReadOnlyList<Point2> polygon)
    {
        double a = 0;
        for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
            a += (polygon[j].X + polygon[i].X) * (polygon[j].Y - polygon[i].Y);
        return Math.Abs(a / 2);
    }

    public static Point2 Centroid(IReadOnlyList<Point2> polygon)
    {
        if (polygon.Count == 0) return new Point2(0, 0);
        return new Point2(polygon.Average(p => p.X), polygon.Average(p => p.Y));
    }
}
