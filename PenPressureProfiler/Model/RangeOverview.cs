namespace PenPressureProfiler.Model;

/// <summary>Which drawing the range overview chart (iaf / max pages) uses.
/// Stored in <see cref="UserSettings.RangeOverviewTab"/> as a lowercase name.</summary>
public enum RangeOverviewVariant
{
    /// <summary>Full-scale track, a funnel, then the range as a strip of buckets.</summary>
    ZoomStrip,
    /// <summary>% at-or-over per bucket plotted on the full-scale axis.</summary>
    Curve,
    /// <summary>Full-scale minimap above a stacked under / over histogram.</summary>
    Minimap,
}

public static class RangeOverviewVariantNames
{
    /// <summary>Parses a stored setting value. Missing or unknown → Zoom strip.</summary>
    public static RangeOverviewVariant Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "curve"   => RangeOverviewVariant.Curve,
        "minimap" => RangeOverviewVariant.Minimap,
        _         => RangeOverviewVariant.ZoomStrip,
    };

    public static string ToName(this RangeOverviewVariant v) => v switch
    {
        RangeOverviewVariant.Curve   => "curve",
        RangeOverviewVariant.Minimap => "minimap",
        _                            => "zoom",
    };

    /// <summary>The next tab, wrapping: Zoom strip → Curve → Minimap → Zoom strip.</summary>
    public static RangeOverviewVariant Next(this RangeOverviewVariant v) => v switch
    {
        RangeOverviewVariant.ZoomStrip => RangeOverviewVariant.Curve,
        RangeOverviewVariant.Curve     => RangeOverviewVariant.Minimap,
        _                              => RangeOverviewVariant.ZoomStrip,
    };

    /// <summary>The tab label shown in the UI.</summary>
    public static string ToLabel(this RangeOverviewVariant v) => v switch
    {
        RangeOverviewVariant.Curve   => "Curve",
        RangeOverviewVariant.Minimap => "Minimap",
        _                            => "Zoom strip",
    };
}

/// <summary>An sRGB colour as bytes, so the maths stays UI-free.</summary>
public readonly record struct Rgb(byte R, byte G, byte B)
{
    public static Rgb FromHex(string hex)
    {
        hex = hex.TrimStart('#');
        return new Rgb(Convert.ToByte(hex[..2], 16), Convert.ToByte(hex[2..4], 16), Convert.ToByte(hex[4..6], 16));
    }

    public static Rgb Lerp(Rgb a, Rgb b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        static byte L(byte x, byte y, double t) => (byte)Math.Round(x + (y - x) * t);
        return new Rgb(L(a.R, b.R, t), L(a.G, b.G, t), L(a.B, b.B, t));
    }
}

/// <summary>
/// A snapshot of one accumulator page, as the range overview chart needs it.
/// Built by MainWindow from <c>AccumulatorController</c> each refresh.
/// </summary>
/// <param name="ScaleMin">Full-scale axis start (gf).</param>
/// <param name="ScaleMax">Full-scale axis end (gf); already extended to contain the range.</param>
/// <param name="LastIndex">Which cell the last sample incremented: -1 = below the
/// range, 0…n-1 = a bucket, n = above the range, null = none yet.</param>
/// <param name="CurrentGf">Latest scale reading (the force needle), or null.</param>
/// <param name="CurrentOver">Whether the pen is at-or-over the threshold right now.</param>
/// <param name="Decimals">Decimals for gf labels: 2 for IAF, 0 for max.</param>
/// <param name="MinCount">Display filter (the ribbon's "Min count"): in each
/// bucket, and in the below / above totals, an under or at-or-over count smaller
/// than this is shown as 0. The raw counts above stay exact (the table uses them);
/// the chart draws the <c>Shown*</c> counts. 0 = no filtering.</param>
public sealed record RangeOverviewData(
    string Title,
    double ScaleMin, double ScaleMax,
    double MinGf, double MaxGf, double CenterGf, double BucketWidth,
    IReadOnlyList<long> Under, IReadOnlyList<long> Over,
    long BelowUnder, long BelowOver, long AboveUnder, long AboveOver,
    int? LastIndex,
    double? CurrentGf, bool CurrentOver,
    int Decimals,
    int MinCount = 0)
{
    public int  BucketCount => Under.Count;
    public long BelowTotal  => BelowUnder + BelowOver;
    public long AboveTotal  => AboveUnder + AboveOver;
    public long WithinTotal { get { long t = 0; for (int i = 0; i < Under.Count; i++) t += Under[i] + Over[i]; return t; } }
    public long Total       => BelowTotal + AboveTotal + WithinTotal;

    // ── Display counts (after the Min count filter) ──────────────────────────
    // Built on each call (callers keep the result): no cached field, so a
    // `with` copy can never carry counts filtered at another MinCount.
    public long[] ShownUnder() => RangeOverviewMath.FilterCounts(Under, MinCount);
    public long[] ShownOver()  => RangeOverviewMath.FilterCounts(Over, MinCount);
    public long ShownBelowUnder => RangeOverviewMath.FilterCount(BelowUnder, MinCount);
    public long ShownBelowOver  => RangeOverviewMath.FilterCount(BelowOver, MinCount);
    public long ShownAboveUnder => RangeOverviewMath.FilterCount(AboveUnder, MinCount);
    public long ShownAboveOver  => RangeOverviewMath.FilterCount(AboveOver, MinCount);
    public long ShownBelowTotal => ShownBelowUnder + ShownBelowOver;
    public long ShownAboveTotal => ShownAboveUnder + ShownAboveOver;

    /// <summary>True when the filter hid at least one non-zero raw count in
    /// <paramref name="under"/> / <paramref name="over"/>.</summary>
    public bool IsFiltered(long under, long over)
        => RangeOverviewMath.FilterCount(under, MinCount) != under || RangeOverviewMath.FilterCount(over, MinCount) != over;

    public double BucketLower(int i) => MinGf + i * BucketWidth;
    public double BucketUpper(int i) => Math.Min(BucketLower(i) + BucketWidth, MaxGf);
    public double BucketCenter(int i) => MinGf + (i + 0.5) * BucketWidth;

    /// <summary>The 50% crossing as the chart shows it: from the counts after
    /// the Min count filter (<see cref="RangeOverviewMath.Crossing50"/>), or null.</summary>
    public double? ShownCrossing50() => RangeOverviewMath.Crossing50(MinGf, BucketWidth, ShownUnder(), ShownOver());
}

/// <summary>
/// UI-free maths for the range overview chart: scale mapping, % at-or-over,
/// the 50% crossing, tick choice and the diverging colour scale.
/// </summary>
public static class RangeOverviewMath
{
    /// <summary>Buckets with fewer samples than this are ignored when finding the 50% crossing.</summary>
    public const long CrossingMinSamples = 15;

    /// <summary>"Min count" display filter: range and default (ribbon slider).</summary>
    public const int MinCountMin = 0, MinCountMax = 20, MinCountDefault = 10;

    /// <summary>A count as the charts show it: 0 when below <paramref name="minCount"/>
    /// (treated as spurious), otherwise unchanged. minCount ≤ 0 = no filtering.</summary>
    public static long FilterCount(long count, int minCount) => count < minCount ? 0 : count;

    public static long[] FilterCounts(IReadOnlyList<long> counts, int minCount)
    {
        var a = new long[counts.Count];
        for (int i = 0; i < a.Length; i++) a[i] = FilterCount(counts[i], minCount);
        return a;
    }

    /// <summary>Clamps a stored Min count setting to its range; null → default.</summary>
    public static int ClampMinCount(int? value) => Math.Clamp(value ?? MinCountDefault, MinCountMin, MinCountMax);

    /// <summary>% of samples at-or-over (0–100), or null with no samples.</summary>
    public static double? PercentOver(long under, long over)
    {
        long t = under + over;
        return t > 0 ? over * 100.0 / t : null;
    }

    /// <summary>Maps a value to x on an axis [scaleMin, scaleMax] drawn from
    /// <paramref name="left"/> across <paramref name="width"/> pixels (clamped).</summary>
    public static double ToX(double value, double scaleMin, double scaleMax, double left, double width)
        => left + RangeMath.ValueToX(value, scaleMin, scaleMax, width);

    /// <summary>
    /// The force where % at-or-over first rises through 50%: the first pair of
    /// adjacent buckets (each with at least <see cref="CrossingMinSamples"/>
    /// samples; sparser buckets are skipped) where % goes from below 50 to 50 or
    /// more, interpolated linearly between the two bucket centres. Null if none.
    /// </summary>
    public static double? Crossing50(double minGf, double bucketWidth,
                                     IReadOnlyList<long> under, IReadOnlyList<long> over,
                                     long minSamples = CrossingMinSamples)
    {
        (double P, double X)? prev = null;
        for (int i = 0; i < under.Count; i++)
        {
            long t = under[i] + over[i];
            if (t < minSamples) continue;
            double p = over[i] * 100.0 / t;
            double x = minGf + (i + 0.5) * bucketWidth;
            if (prev is { } q && q.P < 50 && p >= 50)
                return q.X + (50 - q.P) / (p - q.P) * (x - q.X);
            prev = (p, x);
        }
        return null;
    }

    /// <summary>A 1 / 2 / 5 × 10ⁿ step giving at most <paramref name="maxTicks"/>
    /// intervals across <paramref name="span"/>.</summary>
    public static double NiceStep(double span, int maxTicks)
    {
        if (span <= 0) return 1;
        maxTicks = Math.Max(1, maxTicks);
        double raw = span / maxTicks;
        double mag = Math.Pow(10, Math.Floor(Math.Log10(raw)));
        foreach (var m in new[] { 1.0, 2.0, 5.0, 10.0 })
            if (m * mag >= raw - 1e-12) return m * mag;
        return 10 * mag;
    }

    /// <summary>Axis tick values across [min, max] for an axis
    /// <paramref name="pixelWidth"/> wide, roughly one per 110 px.</summary>
    public static IReadOnlyList<double> Ticks(double min, double max, double pixelWidth)
    {
        var list = new List<double>();
        if (max <= min) return list;
        double step = NiceStep(max - min, Math.Max(2, (int)(pixelWidth / 110)));
        for (double v = Math.Ceiling(min / step - 1e-9) * step; v <= max + 1e-9; v += step)
            list.Add(Math.Round(v, 6) + 0.0);   // + 0.0 turns -0 into 0 (no "-0" label)
        return list;
    }

    /// <summary>Label every Nth bucket edge so labels are at least
    /// <paramref name="minPx"/> apart.</summary>
    public static int LabelEvery(double cellWidth, double minPx = 48)
        => cellWidth <= 0 ? int.MaxValue : Math.Max(1, (int)Math.Ceiling(minPx / cellWidth - 1e-9));

    /// <summary>Diverging colour for a % at-or-over: under → mid at 50% → over.</summary>
    public static Rgb Heat(double percent, Rgb under, Rgb mid, Rgb over)
    {
        percent = Math.Clamp(percent, 0, 100);
        return percent < 50 ? Rgb.Lerp(under, mid, percent / 50) : Rgb.Lerp(mid, over, (percent - 50) / 50);
    }

    /// <summary>Text inside a heat cell is white when the colour is far from neutral.</summary>
    public static bool UseLightText(double percent) => Math.Abs(percent - 50) > 28;

    /// <summary>Curve variant dot radius: grows with the bucket's sample count.</summary>
    public static double DotRadius(long count, long maxCount)
        => 2.5 + 3.5 * Math.Sqrt(maxCount > 0 ? Math.Clamp((double)count / maxCount, 0, 1) : 0);

    /// <summary>Minimap variant: an end bar is cut (break mark) when it is
    /// taller than 1.15 × the tallest in-range bucket.</summary>
    public static bool IsBroken(long count, long maxInRange) => count * 100 > Math.Max(1, maxInRange) * 115;   // exact, no 1.15 rounding

    /// <summary>Share of <paramref name="part"/> in <paramref name="total"/>, in %.</summary>
    public static double Share(long part, long total) => total > 0 ? part * 100.0 / total : 0;
}
