namespace PenPressureProfiler.Model;

/// <summary>
/// The tablet max-pressure off-by-one correction. Some drivers report a max
/// raw pressure (WinTab DVC_NPRESSURE axMax) one higher than the pen ever
/// reaches, e.g. 8191 when the hardest press reads 8190, so 100% logical
/// pressure is unreachable. With the correction on, the driver's max minus one
/// is treated as the max for normalization and the accumulator's max target.
/// Being relative to the driver's value, it carries over between tablets with
/// different pressure ranges.
/// </summary>
public static class MaxPressureMath
{
    /// <summary>True when the correction should replace the driver's max: it is
    /// switched on and the driver reported a max above 1 (so the corrected max
    /// stays positive).</summary>
    public static bool IsActive(bool enabled, int driverMax)
        => enabled && driverMax > 1;

    /// <summary>The max raw pressure to use: one below the driver's when the
    /// correction is active, else the driver's.</summary>
    public static int Effective(int driverMax, bool enabled)
        => IsActive(enabled, driverMax) ? driverMax - 1 : driverMax;

    /// <summary>Raw pressure as a fraction of <paramref name="max"/>, capped at
    /// 1.0 (with the correction on, a raw reading can still hit the driver's
    /// max). 0 when there is no max.</summary>
    public static double Normalize(uint raw, int max)
        => max <= 0 ? 0 : Math.Min(1.0, raw / (double)max);
}
