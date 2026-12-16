// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.Server.Engine;

/// <summary>Log-distance path loss model: rssi(d) = ref - 10 n log10(d).</summary>
public static class PathLoss
{
    public const double MinDistance = 0.3;
    public const double MaxDistance = 16;

    public static double Distance(double rssi, double refRssi, double exponent)
    {
        var d = Math.Pow(10, (refRssi - rssi) / (10 * exponent));
        return Math.Clamp(d, 0.1, MaxDistance);
    }

    public static double Rssi(double distance, double refRssi, double exponent)
        => refRssi - 10 * exponent * Math.Log10(Math.Max(distance, MinDistance));

    /// <summary>Gain relative to the 1 m reference, i.e. rssi = ref + Gain.</summary>
    public static double Gain(double distance, double exponent)
        => -10 * exponent * Math.Log10(Math.Max(distance, MinDistance));

    /// <summary>First-order error propagation of an RSSI standard deviation into metres.</summary>
    public static double DistanceSigma(double distance, double rssiSigma, double exponent)
        => distance * Math.Log(10) / (10 * exponent) * rssiSigma;
}
