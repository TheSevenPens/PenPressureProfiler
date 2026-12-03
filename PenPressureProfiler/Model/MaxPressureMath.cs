namespace PenPressureProfiler.Model;

/// <summary>
/// The tablet max-pressure override. Some drivers report a max raw pressure
/// (WinTab DVC_NPRESSURE axMax) the pen never actually reaches, e.g. 8191 when
/// the hardest press reads 8190, so 100% logical pressure is unreachable. The
/// override says "treat this raw value as the max" for normalization and the
/// accumulator's max target.
/// </summary>
public static class MaxPressureMath
{
    public const int MinOverride = 1;
    public const int MaxOverride = 65535;

    /// <summary>True when the override should replace the driver's max: it is
    /// switched on, holds a valid value, and the driver reported a max.</summary>
    public static bool IsActive(bool enabled, int? overrideValue, int driverMax)
        => enabled && overrideValue is >= MinOverride and <= MaxOverride && driverMax > 0;

    /// <summary>The max raw pressure to use: the override when active, else the
    /// driver's.</summary>
    public static int Effective(int driverMax, bool enabled, int? overrideValue)
        => IsActive(enabled, overrideValue, driverMax) ? overrideValue!.Value : driverMax;

    /// <summary>Raw pressure as a fraction of <paramref name="max"/>, capped at
    /// 1.0 (with an override below the driver max, raw can exceed it). 0 when
    /// there is no max.</summary>
    public static double Normalize(uint raw, int max)
        => max <= 0 ? 0 : Math.Min(1.0, raw / (double)max);
}
