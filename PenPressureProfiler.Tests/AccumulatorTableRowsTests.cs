using System.Globalization;
using PenPressureProfiler.Detection;
using PenPressureProfiler.ViewModels;

namespace PenPressureProfiler.Tests;

/// <summary>
/// Regression: the BUCKETS table kept its row labels from an earlier range
/// when a range change left the number of rows the same (e.g. moving Center
/// from 7.5 to 9.5 at width 1, 0.1 gf buckets). The counts were right but sat
/// under stale labels: a 9.2 gf reading showed in the "7.20 &lt; 7.30" row.
/// </summary>
public class AccumulatorTableRowsTests
{
    private static string Gf(double v) => v.ToString("F2", CultureInfo.CurrentCulture);

    [Fact]
    public void Moving_the_range_with_the_same_row_count_rebuilds_the_rows()
    {
        var c = new AccumulatorController();
        c.Configure(7, 8, 0.1);                       // 10 rows: 7.0 … 8.0
        var oldLabels = AccumulatorRow.Labels(c);
        var rows = oldLabels.Select(l => new AccumulatorRow(l, Avalonia.Media.Brushes.White)).ToList();

        c.Configure(9, 10, 0.1);                      // still 10 rows: 9.0 … 10.0
        var labels = AccumulatorRow.Labels(c);
        Assert.Equal(oldLabels.Length, labels.Length);
        Assert.True(AccumulatorRow.NeedsRebuild(rows, labels));
        Assert.Equal($"{Gf(9.2)} < {Gf(9.3)}", labels[1 + 2]);
    }

    [Fact]
    public void Unchanged_range_keeps_the_rows()
    {
        var c = new AccumulatorController();
        var labels = AccumulatorRow.Labels(c);
        var rows = labels.Select(l => new AccumulatorRow(l, Avalonia.Media.Brushes.White)).ToList();
        Assert.False(AccumulatorRow.NeedsRebuild(rows, AccumulatorRow.Labels(c)));
        Assert.True(AccumulatorRow.NeedsRebuild(null, labels));
    }

    /// <summary>A sample lands in the row whose label contains it, for ranges
    /// not starting at 0 and every bucket width, on both pages.</summary>
    [Theory]
    [InlineData(AccumTarget.Iaf, 2.0, 12.0, 9.2)]
    [InlineData(AccumTarget.Iaf, 9.0, 10.0, 9.2)]
    [InlineData(AccumTarget.Iaf, 0.5, 7.5, 3.33)]
    [InlineData(AccumTarget.MaxPressure, 325, 1325, 412)]
    [InlineData(AccumTarget.MaxPressure, 250, 550, 549)]
    public void A_sample_counts_in_the_row_labelled_with_its_force(AccumTarget t, double min, double max, double gf)
    {
        var c = new AccumulatorController();
        c.SetTarget(t);
        c.Configure(min, max, c.CurrentBucketWidths[0]);
        c.OnScaleData(gf);
        foreach (var w in c.CurrentBucketWidths)
        {
            c.SetWidth(w);
            var labels = AccumulatorRow.Labels(c);
            int bucket = Enumerable.Range(0, c.BucketCount).Single(i => c.UnderCounts[i] == 1);
            var parts = labels[bucket + 1].Split(" < ");
            double lo = double.Parse(parts[0], CultureInfo.CurrentCulture);
            double hi = double.Parse(parts[1], CultureInfo.CurrentCulture);
            Assert.True(lo <= gf && gf < hi, $"width {w}: {gf} gf counted in row \"{labels[bucket + 1]}\"");
            Assert.Equal(AccumulatorController.ChangedKind.Bucket, c.LastChanged);
            Assert.Equal(bucket, c.LastBucket);   // the live highlight marks the same row
        }
    }

    [Fact]
    public void Labels_have_below_and_above_rows_around_the_buckets()
    {
        var c = new AccumulatorController();
        c.Configure(2, 4, 0.5);
        var labels = AccumulatorRow.Labels(c);
        Assert.Equal(c.BucketCount + 2, labels.Length);
        Assert.Equal($"< {Gf(2)}", labels[0]);
        Assert.Equal($"{Gf(2)} < {Gf(2.5)}", labels[1]);
        Assert.Equal($"≥ {Gf(4)}", labels[^1]);
    }
}
