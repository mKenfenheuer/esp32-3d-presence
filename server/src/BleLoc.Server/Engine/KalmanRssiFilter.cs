// SPDX-License-Identifier: Apache-2.0
namespace BleLoc.Server.Engine;

/// <summary>
/// One-dimensional Kalman filter for the RSSI of one device/node pair. The measurement
/// noise follows an exponentially weighted estimate of the innovation variance.
/// </summary>
public sealed class KalmanRssiFilter
{
    private const double ProcessNoisePerSecond = 20.0;  // dB² per second: follows a walking person within about a second
    private const double MinMeasurementVariance = 4.0;  // (2 dB)²
    private const double MaxMeasurementVariance = 100.0;// (10 dB)²
    private const double ResetAfterSeconds = 10;

    public double Value { get; private set; }
    public double Variance { get; private set; }
    public double MeasurementVariance { get; private set; } = 25;
    public double LastUpdate { get; private set; } = double.NegativeInfinity;
    public double LastRaw { get; private set; }
    public int Count { get; private set; }

    public bool IsInitialised => Count > 0;

    public double Age(double now) => now - LastUpdate;

    public void Update(double rssi, double time)
    {
        LastRaw = rssi;
        if (Count == 0 || time - LastUpdate > ResetAfterSeconds)
        {
            Value = rssi;
            Variance = MeasurementVariance;
            LastUpdate = time;
            Count = 1;
            return;
        }

        var dt = Math.Max(0, time - LastUpdate);
        Variance += ProcessNoisePerSecond * dt;

        var innovation = rssi - Value;
        // Track the measurement noise from the innovations, bounded to sane values.
        var expected = Math.Max(innovation * innovation - Variance, MinMeasurementVariance);
        MeasurementVariance = Math.Clamp(0.95 * MeasurementVariance + 0.05 * expected, MinMeasurementVariance, MaxMeasurementVariance);

        var gain = Variance / (Variance + MeasurementVariance);
        Value += gain * innovation;
        Variance *= 1 - gain;
        LastUpdate = Math.Max(LastUpdate, time);
        Count++;
    }

    /// <summary>Uncertainty of the filtered value at a later time.</summary>
    public double VarianceAt(double now) => Variance + ProcessNoisePerSecond * Math.Max(0, now - LastUpdate);
}
