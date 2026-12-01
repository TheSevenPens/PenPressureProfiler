using System.Text.Json;
using PenPressureProfiler.Detection;

namespace PenPressureProfiler.Tests;

/// <summary>The accumulator stores one fine histogram per target; ranges and
/// bucket widths are views of it, so neither change loses data.</summary>
public class AccumulatorFineBinTests
{
    private static PenReadingData Pen(uint raw) =>
        new(raw, 0, 0, 0, 0, 0, 0, 0, false, false, false, false, PacketCount: 1);

    private static void Feed(AccumulatorController c, uint raw, double gf)
    {
        c.OnPenData(Pen(raw));
        c.OnScaleData(gf);
    }

    /// <summary>Deterministic samples spread across and beyond the range.</summary>
    private static void FeedMany(AccumulatorController c, int n, double lo, double hi, int seed = 1)
    {
        var r = new Random(seed);
        for (int i = 0; i < n; i++)
        {
            double gf = lo + r.NextDouble() * (hi - lo);
            Feed(c, raw: r.NextDouble() < gf / hi ? 5u : 0u, gf);
        }
    }

    private static long ViewTotal(AccumulatorController c)
        => c.UnderCounts.Sum() + c.AtOrOverCounts.Sum()
         + c.BelowUnder + c.BelowAtOrOver + c.AboveUnder + c.AboveAtOrOver;

    [Theory]
    [InlineData(AccumTarget.Iaf)]
    [InlineData(AccumTarget.MaxPressure)]
    public void Bin_width_divides_every_bucket_width_and_ui_range_step(AccumTarget t)
    {
        double bin = AccumulatorController.BinWidthGf(t);
        var widths = t == AccumTarget.Iaf ? AccumulatorController.IafBucketWidths : AccumulatorController.MaxPressureBucketWidths;
        var spec = AccumRange.For(t);
        foreach (var x in widths.Append(spec.CenterStep).Append(spec.WidthStep / 2))
            Assert.Equal(0, Math.Abs(x / bin - Math.Round(x / bin)), 9);
        // The scale covers the furthest range the UI can set.
        Assert.True(AccumulatorController.ScaleTopGf(t) >= spec.CenterMax + spec.WidthMax / 2);
    }

    [Fact]
    public void Range_change_keeps_data_and_reveals_it_when_covered()
    {
        var c = new AccumulatorController();   // IAF 0–10 gf
        Feed(c, 0, 2.0);
        Feed(c, 5, 12.0);                      // above the range for now
        Assert.Equal(1L, c.AboveAtOrOver);

        c.Configure(10, 20, 0.5);              // new range covers 12 gf
        Assert.Equal(2, c.TotalSamples);
        Assert.Equal(1L, c.BelowUnder);        // 2 gf is now below
        Assert.Equal(1L, c.AtOrOverCounts[(int)((12.0 - 10) / 0.5)]);
        Assert.Equal(0L, c.AboveAtOrOver);

        c.Configure(0, 10, 0.5);               // and back: same as before
        Assert.Equal(1L, c.UnderCounts[4]);
        Assert.Equal(1L, c.AboveAtOrOver);
    }

    [Fact]
    public void Every_width_and_range_sums_to_the_total()
    {
        var c = new AccumulatorController();
        FeedMany(c, 3000, -1, 50);
        long total = c.TotalSamples;
        Assert.Equal(3000, total);
        foreach (var (min, max) in new[] { (0.0, 10.0), (3.0, 7.0), (12.5, 25.5), (0.0, 45.0) })
            foreach (var w in AccumulatorController.IafBucketWidths)
            {
                c.Configure(min, max, w);
                Assert.Equal(total, ViewTotal(c));
            }
    }

    [Fact]
    public void Coarse_bucket_equals_the_sum_of_its_fine_buckets()
    {
        var c = new AccumulatorController();
        c.SetTarget(AccumTarget.MaxPressure);
        FeedMany(c, 2000, 0, 600);
        c.Configure(100, 500, 5);
        var fineU = c.UnderCounts.ToArray();
        var fineO = c.AtOrOverCounts.ToArray();
        c.SetWidth(100);
        for (int i = 0; i < c.BucketCount; i++)
        {
            Assert.Equal(fineU.Skip(i * 20).Take(20).Sum(), c.UnderCounts[i]);
            Assert.Equal(fineO.Skip(i * 20).Take(20).Sum(), c.AtOrOverCounts[i]);
        }
    }

    [Theory]
    [InlineData(0.3, 3)]      // exactly on an edge (0.3 / 0.05 = 5.999…): bucket that starts there
    [InlineData(0.2999, 2)]
    [InlineData(0.7, 7)]
    public void Readings_on_an_edge_land_in_the_bucket_that_starts_there(double gf, int bucket)
    {
        var c = new AccumulatorController();
        c.Configure(0, 10, 0.1);
        Feed(c, 0, gf);
        Assert.Equal(1L, c.UnderCounts[bucket]);
    }

    [Fact]
    public void Erasing_a_bucket_removes_it_at_every_width()
    {
        var c = new AccumulatorController();   // IAF 0–10, 0.5
        Feed(c, 0, 2.1);
        Feed(c, 5, 2.4);
        Feed(c, 5, 6.0);
        Assert.True(c.ClearBucket(4));         // [2.0, 2.5)
        c.SetWidth(1.0);
        Assert.Equal(0L, c.UnderCounts[2] + c.AtOrOverCounts[2]);   // [2, 3)
        Assert.Equal(1L, c.AtOrOverCounts[6]);
        Assert.Equal(1, c.TotalSamples);
    }

    [Fact]
    public void Erasing_below_and_above_clears_those_bins_for_any_range()
    {
        var c = new AccumulatorController();
        c.Configure(4, 8, 0.5);
        Feed(c, 0, -0.5);
        Feed(c, 0, 1.0);
        Feed(c, 5, 6.0);
        Feed(c, 5, 30.0);
        Feed(c, 5, 99.0);                      // beyond the scale top (overflow)
        c.ClearBelow();
        c.ClearAbove();
        Assert.Equal(1, c.TotalSamples);
        c.Configure(0, 45, 1);
        Assert.Equal(1, ViewTotal(c));
        Assert.Equal(1L, c.AtOrOverCounts[6]);
    }

    [Fact]
    public void Clear_empties_only_the_active_target()
    {
        var c = new AccumulatorController();
        Feed(c, 0, 3);
        c.SetTarget(AccumTarget.MaxPressure);
        Feed(c, 0, 300);
        c.Clear();
        Assert.Equal(0, c.TotalSamples);
        c.SetTarget(AccumTarget.Iaf);
        Assert.Equal(1, c.TotalSamples);
    }

    [Fact]
    public void Last_changed_follows_the_current_view()
    {
        var c = new AccumulatorController();   // IAF 0–10, 0.5
        Assert.Equal(AccumulatorController.ChangedKind.None, c.LastChanged);
        Feed(c, 0, 3.2);
        Assert.Equal(AccumulatorController.ChangedKind.Bucket, c.LastChanged);
        Assert.Equal(6, c.LastBucket);
        Assert.True(c.LastUnderIncremented);
        c.SetWidth(1.0);
        Assert.Equal(3, c.LastBucket);
        c.Configure(5, 10, 1.0);
        Assert.Equal(AccumulatorController.ChangedKind.Below, c.LastChanged);
        c.Configure(0, 3, 1.0);
        Assert.Equal(AccumulatorController.ChangedKind.Above, c.LastChanged);
    }

    [Fact]
    public void Range_edges_snap_to_the_bin_grid()
    {
        var c = new AccumulatorController();
        c.SetTarget(AccumTarget.MaxPressure);  // 5 gf bins
        c.Configure(102, 498, 25);
        Assert.Equal(100.0, c.MinGf);
        Assert.Equal(500.0, c.MaxGf);
        c.Configure(-50, 9999, 25);            // cut at 0 and at the scale top
        Assert.Equal(0.0, c.MinGf);
        Assert.Equal(AccumulatorController.MaxPressureScaleTopGf, c.MaxGf);
    }

    [Fact]
    public void Save_and_load_round_trip_keeps_bins_range_and_width()
    {
        var a = new AccumulatorController();
        FeedMany(a, 1500, -1, 40, seed: 3);
        a.Configure(2, 9, 0.25);
        a.SetTarget(AccumTarget.MaxPressure);
        FeedMany(a, 800, 0, 1600, seed: 4);
        a.Configure(300, 700, 50);

        var json = JsonSerializer.Serialize(AccumulatorSnapshotIo.Build(a, null));
        var snap = JsonSerializer.Deserialize<AccumulatorSnapshotFile>(json)!;
        Assert.Equal(3, snap.Version);

        var b = new AccumulatorController();
        var loaded = AccumulatorSnapshotIo.Apply(snap, b);
        Assert.Equal([AccumTarget.Iaf, AccumTarget.MaxPressure], loaded);
        Assert.Equal(AccumTarget.MaxPressure, b.Target);
        foreach (var t in new[] { AccumTarget.Iaf, AccumTarget.MaxPressure })
        {
            a.SetTarget(t); b.SetTarget(t);
            Assert.Equal(a.GetConfig(t), b.GetConfig(t));
            Assert.Equal(a.TotalSamples, b.TotalSamples);
            var ea = a.ExportBins(t); var eb = b.ExportBins(t);
            Assert.Equal(ea.Under, eb.Under);
            Assert.Equal(ea.AtOrOver, eb.AtOrOver);
            Assert.Equal((ea.NegativeUnder, ea.NegativeAtOrOver, ea.OverflowUnder, ea.OverflowAtOrOver),
                         (eb.NegativeUnder, eb.NegativeAtOrOver, eb.OverflowUnder, eb.OverflowAtOrOver));
        }
    }

    [Fact]
    public void V3_file_still_carries_v2_layouts_for_older_apps()
    {
        var a = new AccumulatorController();
        FeedMany(a, 500, 0, 12);
        var snap = AccumulatorSnapshotIo.Build(a, null);
        var iaf = snap.Targets!.Single(t => t.Target == "Iaf");
        Assert.Equal(AccumulatorController.IafBucketWidths.Length, iaf.Layouts.Count);
        var l = iaf.Layouts.Single(x => x.Width == a.BucketWidth);
        Assert.Equal(a.UnderCounts, l.Under);
        Assert.Equal(a.AboveUnder, l.AboveUnder);
    }

    private static AccumulatorSnapshotFile V2File() => new()
    {
        Version = 2, ActiveTarget = "Iaf",
        Targets =
        [
            new AccumulatorTargetSnapshot
            {
                Target = "Iaf", MinGf = 1, MaxGf = 4, SelectedWidth = 0.5,
                Layouts =
                [
                    new() { Width = 1.0, Under = [9, 9, 9], AtOrOver = [9, 9, 9], BelowUnder = 99 },   // coarser: ignored
                    new() { Width = 0.5, Under = [10, 8, 6, 4, 2, 0], AtOrOver = [0, 2, 4, 6, 8, 10],
                            BelowUnder = 7, BelowAtOrOver = 1, AboveUnder = 2, AboveAtOrOver = 30 },
                ],
            },
        ],
    };

    [Fact]
    public void V2_file_loads_its_finest_layout_exactly_at_that_width_and_coarser()
    {
        var c = new AccumulatorController();
        AccumulatorSnapshotIo.Apply(V2File(), c);

        Assert.Equal((1.0, 4.0, 0.5), c.GetConfig(AccumTarget.Iaf));
        Assert.Equal([10L, 8, 6, 4, 2, 0], c.UnderCounts);
        Assert.Equal([0L, 2, 4, 6, 8, 10], c.AtOrOverCounts);
        Assert.Equal((7L, 1L, 2L, 30L), (c.BelowUnder, c.BelowAtOrOver, c.AboveUnder, c.AboveAtOrOver));

        c.SetWidth(1.0);                       // coarser: sums of pairs
        Assert.Equal([18L, 10, 2], c.UnderCounts);
        Assert.Equal(30 + 30 + 8 + 32, c.TotalSamples);
    }

    [Fact]
    public void V2_out_of_range_totals_stay_outside_any_range()
    {
        var c = new AccumulatorController();
        AccumulatorSnapshotIo.Apply(V2File(), c);
        c.Configure(0, 45, 1);                 // the widest range
        Assert.Equal(8L, c.BelowUnder + c.BelowAtOrOver);   // were below 1 gf: force unknown, kept below
        Assert.Equal(32L, c.AboveUnder + c.AboveAtOrOver);
    }

    [Fact]
    public void V2_counts_sit_at_their_bucket_centres_for_a_finer_width()
    {
        var c = new AccumulatorController();
        AccumulatorSnapshotIo.Apply(V2File(), c);
        c.SetWidth(0.25);                      // [1,1.25) [1.25,1.5) …: bucket [1,1.5) centre 1.25 → 2nd
        Assert.Equal(0L, c.UnderCounts[0]);
        Assert.Equal(10L, c.UnderCounts[1]);
    }

    [Fact]
    public void V1_legacy_file_loads_into_iaf()
    {
        var snap = new AccumulatorSnapshotFile
        {
            MinGf = 0, MaxGf = 2, SelectedWidth = 1,
            Layouts = [new() { Width = 1, Under = [3, 4], AtOrOver = [1, 2] }],
        };
        var c = new AccumulatorController();
        c.SetTarget(AccumTarget.MaxPressure);
        AccumulatorSnapshotIo.Apply(snap, c);
        Assert.Equal(AccumTarget.Iaf, c.Target);
        Assert.Equal([3L, 4], c.UnderCounts);
        Assert.Equal(10, c.TotalSamples);
    }
}
