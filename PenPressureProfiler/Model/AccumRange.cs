namespace PenPressureProfiler.Model;

/// <summary>Limits, steps and defaults for one accumulator page's center / width
/// controls (gf).</summary>
public sealed record AccumRangeSpec(
    double CenterMin, double CenterMax, double CenterStep,
    double WidthMin,  double WidthMax,  double WidthStep,
    double DefaultCenter, double DefaultWidth);

/// <summary>
/// The accumulator range expressed as a center and a width: min = center −
/// width/2, max = center + width/2. The idea is "put the center where I think
/// the IAF is, then choose how wide to look around it".
/// </summary>
/// <remarks>
/// Near zero the band is cut off at 0 gf (force can't be negative) rather than
/// shifted, so the center stays exactly where the user put it: center 2,
/// width 10 → 0…7 gf. Center and width are stored as set (not re-derived from
/// min/max), so that cut never feeds back into the controls.
/// </remarks>
public static class AccumRange
{
    // IAF lives at a few gf: fine steps. Max pressure is hundreds of gf.
    public static readonly AccumRangeSpec Iaf =
        new(CenterMin: 0, CenterMax: 30,   CenterStep: 0.5, WidthMin: 1,  WidthMax: 30,   WidthStep: 1,  DefaultCenter: 5,   DefaultWidth: 10);
    public static readonly AccumRangeSpec MaxPressure =
        new(CenterMin: 0, CenterMax: 1000, CenterStep: 25,  WidthMin: 50, WidthMax: 1000, WidthStep: 50, DefaultCenter: 250, DefaultWidth: 500);

    public static AccumRangeSpec For(AccumTarget target)
        => target == AccumTarget.MaxPressure ? MaxPressure : Iaf;

    /// <summary>The range for a center and width, cut off at 0 gf.</summary>
    public static (double Min, double Max) ToMinMax(double center, double width)
    {
        double min = Math.Round(center - width / 2, 6);
        double max = Math.Round(center + width / 2, 6);
        return (Math.Max(0, min), max);
    }

    /// <summary>Center and width of an existing min/max range (e.g. from a saved
    /// accumulator file). Exact: ToMinMax(FromMinMax(a, b)) == (a, b) for a ≥ 0.</summary>
    public static (double Center, double Width) FromMinMax(double min, double max)
        => (Math.Round((min + max) / 2, 6), Math.Round(max - min, 6));

    public static double ClampCenter(AccumRangeSpec s, double center) => Math.Clamp(center, s.CenterMin, s.CenterMax);
    public static double ClampWidth(AccumRangeSpec s, double width)   => Math.Clamp(width, s.WidthMin, s.WidthMax);

    /// <summary>|<paramref name="direction"/>| steps up (+) or down (−) from
    /// <paramref name="value"/>, landing on the step grid (so an off-grid value
    /// from a file snaps to the next grid point in that direction, which counts
    /// as the first step), clamped to the limits. Null if already at the limit.</summary>
    public static double? Step(double value, int direction, double step, double min, double max)
    {
        if (direction == 0 || step <= 0) return null;
        double k = value / step;
        double kNext = direction > 0
            ? Math.Floor(k + 1e-9) + direction
            : Math.Ceiling(k - 1e-9) + direction;
        double next = Math.Clamp(Math.Round(kNext * step, 6), min, max);
        return Math.Abs(next - value) < 1e-9 ? null : next;
    }

    /// <summary>The center for "center on the scale's reading": the reading
    /// clamped to the center limits and rounded to 0.01 gf (what the center
    /// spinner shows). Not snapped to the step grid, like a typed value.</summary>
    public static double CenterOnReading(AccumRangeSpec s, double readingGf)
        => Math.Round(ClampCenter(s, readingGf), 2);

    public static double? StepCenter(AccumRangeSpec s, double center, int direction)
        => Step(center, direction, s.CenterStep, s.CenterMin, s.CenterMax);

    public static double? StepWidth(AccumRangeSpec s, double width, int direction)
        => Step(width, direction, s.WidthStep, s.WidthMin, s.WidthMax);
}
