// SPDX-License-Identifier: Apache-2.0
using MathNet.Numerics.LinearAlgebra;
using MathNet.Numerics.Optimization;

namespace BleLoc.Server.Engine;

public readonly record struct RangeObservation(double X, double Y, double Z, double Distance, double Sigma);

/// <summary>Weighted non-linear least squares (Levenberg-Marquardt) for x/y at a fixed height.</summary>
public static class Multilateration
{
    public static (double X, double Y, double Rms)? Solve(IReadOnlyList<RangeObservation> ranges, double z)
    {
        if (ranges.Count < 3) return null;

        var n = ranges.Count;
        var observedX = Vector<double>.Build.Dense(n, i => i);
        var observedY = Vector<double>.Build.Dense(n, i => ranges[i].Distance);
        var weights = Vector<double>.Build.Dense(n, i => 1.0 / Math.Max(0.05, ranges[i].Sigma * ranges[i].Sigma));

        Vector<double> Model(Vector<double> p, Vector<double> x)
        {
            var result = Vector<double>.Build.Dense(x.Count);
            for (var k = 0; k < x.Count; k++)
            {
                var r = ranges[(int)x[k]];
                result[k] = Math.Sqrt(Sq(p[0] - r.X) + Sq(p[1] - r.Y) + Sq(z - r.Z));
            }
            return result;
        }

        Matrix<double> Jacobian(Vector<double> p, Vector<double> x)
        {
            var j = Matrix<double>.Build.Dense(x.Count, 2);
            for (var k = 0; k < x.Count; k++)
            {
                var r = ranges[(int)x[k]];
                var d = Math.Max(1e-6, Math.Sqrt(Sq(p[0] - r.X) + Sq(p[1] - r.Y) + Sq(z - r.Z)));
                j[k, 0] = (p[0] - r.X) / d;
                j[k, 1] = (p[1] - r.Y) / d;
            }
            return j;
        }

        // Start at the weighted centroid, pulled towards close nodes.
        double sw = 0, sx = 0, sy = 0;
        foreach (var r in ranges)
        {
            var w = 1.0 / Math.Max(0.25, r.Distance * r.Distance);
            sw += w; sx += w * r.X; sy += w * r.Y;
        }
        var start = Vector<double>.Build.Dense([sx / sw, sy / sw]);

        try
        {
            var objective = ObjectiveFunction.NonlinearModel(Model, Jacobian, observedX, observedY, weights);
            var solver = new LevenbergMarquardtMinimizer(maximumIterations: 50);
            var result = solver.FindMinimum(objective, start);
            var p = result.MinimizingPoint;
            if (double.IsNaN(p[0]) || double.IsNaN(p[1])) return null;
            var residuals = Model(p, observedX) - observedY;
            var rms = Math.Sqrt(residuals.PointwiseMultiply(residuals).Average());
            return (p[0], p[1], rms);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static double Sq(double v) => v * v;
}
