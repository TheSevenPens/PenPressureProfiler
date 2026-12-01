namespace PenPressureProfiler.Detection;

/// <summary>Which transition the accumulator measures.</summary>
public enum AccumTarget
{
    /// <summary>Initial activation force — force where the pen first reads non-zero.</summary>
    Iaf,
    /// <summary>Max-pressure force — force where the pen reaches 100% (raw == driver max).</summary>
    MaxPressure,
}

/// <summary>
/// Accumulates pen-pressure statistics against physical force. For each scale
/// sample the physical force is binned and an <i>under</i> or <i>at-or-over</i>
/// counter is incremented, classified against the active target's raw-pressure
/// <b>threshold</b> <c>T</c>: at-or-over when <c>T &gt; 0 &amp;&amp; raw ≥ T</c>.
/// The force where "at-or-over" overtakes "under" — read from the per-bucket
/// % column — indicates the target force.
/// <para>
/// The same machinery serves the <see cref="AccumTarget"/>s, which differ only in
/// the threshold and the force scale:
/// <list type="bullet">
///   <item><b>IAF</b>: T = 1 raw unit (≡ pen &gt; 0%); low force, fine buckets.</item>
///   <item><b>Max pressure</b>: T = <see cref="MaxRawPressure"/> (pen at 100%);
///   high force, coarse buckets.</item>
/// </list>
/// Each target keeps its own counts, range and selected bucket width, preserved
/// when toggling. Only the <see cref="Target"/> currently selected accumulates
/// new samples.
/// </para>
/// <para><b>Storage: one fine histogram per target across the whole scale.</b>
/// Samples are counted into fixed bins of <see cref="BinWidthGf"/> (0.05 gf for
/// IAF, 5 gf for Max: a divisor of every bucket width) from 0 to
/// <see cref="ScaleTopGf"/>, plus one bin for negative readings and one overflow
/// bin at or above the top. The displayed range (<see cref="MinGf"/> …
/// <see cref="MaxGf"/>) and bucket width are a <i>view</i>: every bucket, and the
/// below / above totals, are sums of bins. So changing the bucket width or the
/// range never loses data, and samples recorded before a range change show up
/// as soon as the new range covers them. Range edges snap to the bin grid.</para>
/// <para>Fed one count per scale sample, paired with the current (lag-aligned)
/// pen state — the caller handles the scale-lag time alignment.</para>
/// </summary>
public sealed class AccumulatorController
{
    // ── Per-target defaults ───────────────────────────────────────────────────
    public const double IafDefaultMinGf         = 0.0;
    public const double IafDefaultMaxGf         = 10.0;
    public const double IafDefaultWidth         = 0.5;
    public const double MaxPressureDefaultMinGf = 0.0;
    public const double MaxPressureDefaultMaxGf = 500.0;
    public const double MaxPressureDefaultWidth = 25.0;

    /// <summary>Bucket widths (gf) offered for the IAF target.</summary>
    public static readonly double[] IafBucketWidths = { 1.0, 0.5, 0.25, 0.2, 0.1 };
    /// <summary>Bucket widths (gf) for the Max-pressure target (coarse — high force).</summary>
    public static readonly double[] MaxPressureBucketWidths = { 200.0, 100.0, 50.0, 25.0, 10.0, 5.0 };

    // Fine-bin grid per target. The bin width divides every bucket width and
    // every range edge the UI can set (IAF center 0.5 / width 1 gf steps; Max
    // 25 / 50 gf). The top covers the furthest range the UI allows
    // (CenterMax + WidthMax/2 = 45 gf / 1500 gf) with room for loaded files.
    public const double IafBinWidthGf         = 0.05;
    public const double IafScaleTopGf         = 60.0;
    public const double MaxPressureBinWidthGf = 5.0;
    public const double MaxPressureScaleTopGf = 2000.0;

    private readonly TargetState[] _states;
    private uint _lastPenRaw;

    /// <summary>The transition currently being measured (and accumulated).</summary>
    public AccumTarget Target { get; private set; } = AccumTarget.Iaf;

    /// <summary>Driver max raw pressure. Defines the <see cref="AccumTarget.MaxPressure"/>
    /// threshold (raw ≥ max); set by the caller from the active pen session. 0 means
    /// "unknown ceiling" → nothing classifies as at-or-over for that target.</summary>
    public int MaxRawPressure { get; set; }

    public AccumulatorController()
    {
        _states = new TargetState[2];
        _states[(int)AccumTarget.Iaf] = new TargetState(IafBucketWidths, IafBinWidthGf, IafScaleTopGf,
                                                        IafDefaultMinGf, IafDefaultMaxGf, IafDefaultWidth);
        _states[(int)AccumTarget.MaxPressure] = new TargetState(MaxPressureBucketWidths, MaxPressureBinWidthGf, MaxPressureScaleTopGf,
                                                                MaxPressureDefaultMinGf, MaxPressureDefaultMaxGf, MaxPressureDefaultWidth);
    }

    private TargetState Active => _states[(int)Target];
    private View        Sel    => Active.CurrentView;

    /// <summary>Switches which target is measured/displayed. The other target's
    /// data and config are preserved.</summary>
    public void SetTarget(AccumTarget target) => Target = target;

    /// <summary>Bucket widths available for the active target (for the UI picker).</summary>
    public IReadOnlyList<double> CurrentBucketWidths => Active.Widths;

    /// <summary>Fine-bin width (gf) of a target: 0.05 for IAF, 5 for Max.</summary>
    public static double BinWidthGf(AccumTarget t) => t == AccumTarget.MaxPressure ? MaxPressureBinWidthGf : IafBinWidthGf;
    /// <summary>Top of a target's binned scale (gf); readings at or above it share one overflow bin.</summary>
    public static double ScaleTopGf(AccumTarget t) => t == AccumTarget.MaxPressure ? MaxPressureScaleTopGf : IafScaleTopGf;

    public double MinGf       => Active.MinGf;
    public double MaxGf       => Active.MaxGf;
    public double BucketWidth => Active.Width;
    public int    BucketCount => Sel.Under.Length;

    /// <summary>Per-bucket count of scale samples taken while the pen was below the
    /// active target's threshold (summed from the fine bins).</summary>
    public IReadOnlyList<long> UnderCounts   => Sel.Under;
    /// <summary>Per-bucket count of scale samples taken while the pen was at or over
    /// the active target's threshold.</summary>
    public IReadOnlyList<long> AtOrOverCounts => Sel.AtOrOver;

    /// <summary>Counts for samples below the range (force &lt; <see cref="MinGf"/>).</summary>
    public long BelowUnder    => Sel.BelowUnder;
    public long BelowAtOrOver => Sel.BelowAtOrOver;
    /// <summary>Counts for samples at/above the range (force &gt;= <see cref="MaxGf"/>).</summary>
    public long AboveUnder    => Sel.AboveUnder;
    public long AboveAtOrOver => Sel.AboveAtOrOver;

    /// <summary>Lower edge (gf) of bucket <paramref name="i"/>.</summary>
    public double BucketLowerGf(int i)  => Math.Round(MinGf + i * BucketWidth, 6);
    /// <summary>Upper edge of bucket <paramref name="i"/>. The last bucket is cut
    /// short at the range max when the width doesn't divide the range evenly.</summary>
    public double BucketUpperGf(int i)  => Math.Min(BucketLowerGf(i) + BucketWidth, MaxGf);
    /// <summary>Centre (gf) of bucket <paramref name="i"/>.</summary>
    public double BucketCenterGf(int i) => MinGf + (i + 0.5) * BucketWidth;

    /// <summary>All samples of the active target (every bin, in range or not).</summary>
    public long TotalSamples => Active.Total;

    /// <summary>Sets the active target's range and bucket width. <b>Keeps the
    /// data</b>: the counts live in fixed fine bins, and the range is only a view
    /// of them. Edges snap to the bin grid (<see cref="BinWidthGf"/>); min is cut
    /// off at 0 and max at <see cref="ScaleTopGf"/>.</summary>
    public void Configure(double minGf, double maxGf, double bucketWidth)
        => Active.SetView(minGf, maxGf, bucketWidth);

    /// <summary>Switches the active target's displayed bucket width (data kept).</summary>
    public void SetWidth(double bucketWidth) => Active.SetView(Active.MinGf, Active.MaxGf, bucketWidth);

    /// <summary>Zeroes the fine bins under in-range bucket <paramref name="index"/>
    /// of the active target — for cleaning up a noisy bucket. Because the bins are
    /// shared, this removes those samples at every bucket width. Returns false if
    /// the index is out of range.</summary>
    public bool ClearBucket(int index)
    {
        var a = Active;
        if (index < 0 || index >= Sel.Under.Length) return false;
        var (from, to) = a.BucketBins(index);
        a.ClearBins(from, to);
        return true;
    }

    /// <summary>Zeroes every bin below the range (force &lt; <see cref="MinGf"/>,
    /// including negative readings), at every width.</summary>
    public void ClearBelow() => Active.ClearBins(-1, Active.MinBin);

    /// <summary>Zeroes every bin at or above the range max (including the
    /// overflow bin), at every width.</summary>
    public void ClearAbove() => Active.ClearBins(Active.MaxBin, Active.BinCount + 1);

    /// <summary>Tracks the latest pen state; the under/at-or-over classification at
    /// the next scale sample uses this.</summary>
    public void OnPenData(PenReadingData d) => _lastPenRaw = d.RawPressure;

    /// <summary>Raw-pressure threshold for the active target. IAF = 1 (any nonzero);
    /// Max = the driver max. 0 means the threshold is unknown.</summary>
    private long ThresholdRaw => Target switch
    {
        AccumTarget.MaxPressure => MaxRawPressure,
        _                       => 1,
    };

    /// <summary>True when the reading is at or over the active target's threshold
    /// (using the current <see cref="Target"/> and <see cref="MaxRawPressure"/>).
    /// Used both for accumulation and to tint the live ribbon readouts.</summary>
    public bool IsAtOrOver(uint raw)
    {
        long t = ThresholdRaw;
        return t > 0 && raw >= t;
    }

    /// <summary>Which group the most recent sample landed in (for live cell
    /// highlighting), evaluated against the active target's current view.</summary>
    public enum ChangedKind { None, Below, Bucket, Above }

    public ChangedKind LastChanged
    {
        get
        {
            var a = Active;
            if (!a.HasLast)            return ChangedKind.None;
            int bin = a.BinOf(a.LastGf);
            if (bin < a.MinBin)        return ChangedKind.Below;
            if (bin >= a.MaxBin)       return ChangedKind.Above;
            return ChangedKind.Bucket;
        }
    }
    public int  LastBucket           => LastChanged == ChangedKind.Bucket ? Active.BucketOfBin(Active.BinOf(Active.LastGf)) : -1;
    public bool LastUnderIncremented => Active.LastWasUnder;

    /// <summary>Records one scale sample into the active target's fine bins,
    /// using the current pen under/at-or-over state.</summary>
    public void OnScaleData(double gf) => Active.Add(gf, isUnder: !IsAtOrOver(_lastPenRaw));

    /// <summary>Clears the active target's counts (the other target is preserved).</summary>
    public void Clear()
    {
        Active.ClearAll();
        _lastPenRaw = 0;
    }

    // ── Save / load (per target) ──────────────────────────────────────────────

    /// <summary>One bucket width's counts over a range (the v1 / v2 file form).</summary>
    public sealed record LayoutCounts(
        double Width, long[] Under, long[] AtOrOver,
        long BelowUnder, long BelowAtOrOver, long AboveUnder, long AboveAtOrOver);

    /// <summary>A target's fine bins (the v3 file form). <see cref="Under"/> /
    /// <see cref="AtOrOver"/> are the grid bins from 0 gf up (bin i covers
    /// [i·BinWidth, (i+1)·BinWidth)); may be shorter than the grid (trailing
    /// zeros trimmed). Negative = readings below 0 gf; Overflow = at or above
    /// <see cref="ScaleTopGf"/>.</summary>
    public sealed record BinCounts(
        double BinWidth, long[] Under, long[] AtOrOver,
        long NegativeUnder, long NegativeAtOrOver, long OverflowUnder, long OverflowAtOrOver);

    /// <summary>The given target's current range + selected width.</summary>
    public (double Min, double Max, double Width) GetConfig(AccumTarget t)
    {
        var s = _states[(int)t];
        return (s.MinGf, s.MaxGf, s.Width);
    }

    /// <summary>The given target's counts at every bucket width over its current
    /// range (summed from the bins). Written to files alongside the bins so older
    /// app versions can still read them.</summary>
    public IReadOnlyList<LayoutCounts> ExportLayouts(AccumTarget t)
    {
        var s = _states[(int)t];
        return s.Widths.Select(w =>
        {
            var v = s.BuildView(w);
            return new LayoutCounts(w, (long[])v.Under.Clone(), (long[])v.AtOrOver.Clone(),
                                    v.BelowUnder, v.BelowAtOrOver, v.AboveUnder, v.AboveAtOrOver);
        }).ToList();
    }

    /// <summary>Snapshot of the given target's fine bins (deep copy, trailing zeros trimmed).</summary>
    public BinCounts ExportBins(AccumTarget t) => _states[(int)t].ExportBins();

    /// <summary>Replaces the given target's counts with saved fine bins and sets its
    /// range / width. Bins saved with a different bin width are ignored.</summary>
    public void ImportBins(AccumTarget t, double minGf, double maxGf, double selectedWidth, BinCounts bins)
    {
        var s = _states[(int)t];
        s.ClearAll();
        s.SetView(minGf, maxGf, selectedWidth);
        if (Math.Abs(bins.BinWidth - s.BinWidth) > 1e-9) return;
        int n = Math.Min(s.BinCount, Math.Min(bins.Under?.Length ?? 0, bins.AtOrOver?.Length ?? 0));
        for (int i = 0; i < n; i++) { s.Under[i + 1] = bins.Under![i]; s.Over[i + 1] = bins.AtOrOver![i]; }
        s.Under[0] = bins.NegativeUnder;            s.Over[0] = bins.NegativeAtOrOver;
        s.Under[s.BinCount + 1] = bins.OverflowUnder; s.Over[s.BinCount + 1] = bins.OverflowAtOrOver;
        s.Loaded();
    }

    /// <summary>
    /// Loads a v1 / v2 file's per-width counts for one range into the fine bins.
    /// Only one layout is used: the <b>finest</b> width present (most detail).
    /// Each of its buckets' counts go into the single fine bin that holds the
    /// bucket's <b>centre</b>, so re-bucketing at that width or any coarser one
    /// over the same range gives back the saved numbers exactly; a finer width
    /// shows each saved bucket's counts in its middle sub-bucket (the file holds
    /// no finer detail). Its below / above totals go into the negative / overflow
    /// bins, so they stay "outside the range" whatever range is chosen later
    /// (their actual forces weren't saved). The range edges snap to the bin grid.
    /// </summary>
    public void ImportLayouts(
        AccumTarget t, double minGf, double maxGf, double selectedWidth, IReadOnlyList<LayoutCounts> layouts)
    {
        var s = _states[(int)t];
        s.ClearAll();
        s.SetView(minGf, maxGf, selectedWidth);

        var finest = layouts.Where(l => l.Width > 0 && l.Under is not null && l.AtOrOver is not null)
                            .OrderBy(l => l.Width).FirstOrDefault();
        if (finest is null) { s.Invalidate(); return; }

        double lo = Math.Max(0, minGf);
        int n = Math.Min(finest.Under.Length, finest.AtOrOver.Length);
        for (int i = 0; i < n; i++)
        {
            double a = lo + i * finest.Width;
            if (a >= maxGf) break;
            double b = Math.Min(a + finest.Width, maxGf);
            int bin = s.BinOf((a + b) / 2);
            s.Under[bin + 1] += finest.Under[i];
            s.Over[bin + 1]  += finest.AtOrOver[i];
        }
        s.Under[0] += finest.BelowUnder;              s.Over[0] += finest.BelowAtOrOver;
        s.Under[s.BinCount + 1] += finest.AboveUnder; s.Over[s.BinCount + 1] += finest.AboveAtOrOver;
        s.Loaded();
    }

    // ── Internals ─────────────────────────────────────────────────────────────

    /// <summary>One target: its fine bins and its current view (range + width).</summary>
    private sealed class TargetState
    {
        public readonly double[] Widths;
        public readonly double   BinWidth;
        /// <summary>Grid bins over [0, top). Arrays hold BinCount + 2 entries:
        /// [0] = negative readings, [1..BinCount] = grid bins, [BinCount+1] = overflow.</summary>
        public readonly int      BinCount;
        public readonly long[]   Under, Over;

        // View: range as grid-bin indices [MinBin, MaxBin) and the bucket width.
        public int    MinBin, MaxBin;
        public double Width;
        private int   _binsPerBucket = 1;

        public double LastGf;
        public bool   LastWasUnder;
        public bool   HasLast;
        public long   Total;

        private View? _view;

        public TargetState(double[] widths, double binWidth, double top, double min, double max, double width)
        {
            Widths   = widths;
            BinWidth = binWidth;
            BinCount = (int)Math.Round(top / binWidth);
            Under    = new long[BinCount + 2];
            Over     = new long[BinCount + 2];
            SetView(min, max, width);
        }

        public double MinGf => Math.Round(MinBin * BinWidth, 6);
        public double MaxGf => Math.Round(MaxBin * BinWidth, 6);

        public View CurrentView => _view ??= BuildView(Width);

        public void Invalidate() => _view = null;

        /// <summary>Grid bin of a force: -1 below 0, BinCount at or above the top.
        /// A small epsilon keeps a reading exactly on an edge (0.15 gf) in the bin
        /// that starts there despite floating-point division.</summary>
        public int BinOf(double gf)
        {
            if (gf < 0) return -1;
            double q = Math.Floor(gf / BinWidth + 1e-9);
            return q >= BinCount ? BinCount : (int)q;
        }

        public void SetView(double minGf, double maxGf, double width)
        {
            width = SelectWidth(width);
            int k = Math.Max(1, (int)Math.Round(width / BinWidth));
            int lo = (int)Math.Round(Math.Max(0, minGf) / BinWidth);
            int hi = (int)Math.Round(maxGf / BinWidth);
            lo = Math.Clamp(lo, 0, BinCount - 1);
            hi = Math.Clamp(hi, lo + 1, BinCount);
            MinBin = lo; MaxBin = hi; Width = width; _binsPerBucket = k;
            Invalidate();
        }

        private double SelectWidth(double width)
        {
            double best = Widths[0], bestDist = double.MaxValue;
            foreach (var w in Widths)
            {
                double d = Math.Abs(w - width);
                if (d < 1e-9) return w;
                if (d < bestDist) { bestDist = d; best = w; }
            }
            return best;
        }

        /// <summary>Grid-bin range [from, to) of bucket <paramref name="i"/> in the current view.</summary>
        public (int From, int To) BucketBins(int i)
        {
            int from = MinBin + i * _binsPerBucket;
            return (from, Math.Min(from + _binsPerBucket, MaxBin));
        }

        public int BucketOfBin(int bin) => (bin - MinBin) / _binsPerBucket;

        /// <summary>Buckets of <paramref name="width"/> over the current range, summed from the bins.</summary>
        public View BuildView(double width)
        {
            int k = Math.Max(1, (int)Math.Round(width / BinWidth));
            int count = Math.Max(1, (MaxBin - MinBin + k - 1) / k);   // short last bucket if uneven
            var v = new View(new long[count], new long[count]);
            for (int b = MinBin; b < MaxBin; b++)
            {
                int i = (b - MinBin) / k;
                v.Under[i]    += Under[b + 1];
                v.AtOrOver[i] += Over[b + 1];
            }
            for (int j = 0; j <= MinBin; j++)            { v.BelowUnder += Under[j]; v.BelowAtOrOver += Over[j]; }   // [0] = negative + bins below min
            for (int j = MaxBin + 1; j <= BinCount + 1; j++) { v.AboveUnder += Under[j]; v.AboveAtOrOver += Over[j]; }   // bins ≥ max + overflow
            return v;
        }

        public void Add(double gf, bool isUnder)
        {
            int j = BinOf(gf) + 1;
            if (isUnder) Under[j]++; else Over[j]++;
            Total++;
            LastGf = gf; LastWasUnder = isUnder; HasLast = true;
            Invalidate();
        }

        /// <summary>Zeroes grid bins [from, to); -1 = the negative bin, BinCount = overflow.</summary>
        public void ClearBins(int from, int to)
        {
            for (int b = Math.Max(-1, from); b < Math.Min(to, BinCount + 1); b++)
            {
                Total -= Under[b + 1] + Over[b + 1];
                Under[b + 1] = 0; Over[b + 1] = 0;
            }
            Invalidate();
        }

        public void ClearAll()
        {
            Array.Clear(Under); Array.Clear(Over);
            Total = 0;
            LastGf = 0; LastWasUnder = false; HasLast = false;
            Invalidate();
        }

        /// <summary>After bins were filled directly (file load): recount and redraw.</summary>
        public void Loaded()
        {
            long t = 0;
            for (int j = 0; j < Under.Length; j++) t += Under[j] + Over[j];
            Total = t;
            Invalidate();
        }

        public BinCounts ExportBins()
        {
            int last = BinCount;   // trim trailing empty grid bins
            while (last > 0 && Under[last] == 0 && Over[last] == 0) last--;
            return new BinCounts(BinWidth, Under[1..(last + 1)], Over[1..(last + 1)],
                                 Under[0], Over[0], Under[BinCount + 1], Over[BinCount + 1]);
        }
    }

    /// <summary>Buckets of one width over the current range, summed from the bins.</summary>
    private sealed class View(long[] under, long[] atOrOver)
    {
        public readonly long[] Under = under, AtOrOver = atOrOver;
        public long BelowUnder, BelowAtOrOver, AboveUnder, AboveAtOrOver;
    }
}
