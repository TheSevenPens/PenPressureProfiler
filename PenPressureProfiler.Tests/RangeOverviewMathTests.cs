namespace PenPressureProfiler.Tests;

public class RangeOverviewMathTests
{
    [Fact]
    public void PercentOver_is_null_without_samples()
        => Assert.Null(RangeOverviewMath.PercentOver(0, 0));

    [Fact]
    public void PercentOver_is_share_at_or_over()
        => Assert.Equal(25.0, RangeOverviewMath.PercentOver(30, 10)!.Value, 6);

    [Fact]
    public void ToX_maps_and_clamps()
    {
        Assert.Equal(8 + 250, RangeOverviewMath.ToX(250, 0, 1000, 8, 1000), 6);
        Assert.Equal(8, RangeOverviewMath.ToX(-5, 0, 1000, 8, 1000), 6);
        Assert.Equal(1008, RangeOverviewMath.ToX(2000, 0, 1000, 8, 1000), 6);
    }

    [Fact]
    public void Crossing_interpolates_between_bucket_centres()
    {
        // Buckets of 10 gf from 0: centres 5, 15, 25. % = 20, 40, 80.
        long[] under = { 80, 60, 20 };
        long[] over  = { 20, 40, 80 };
        // 40% @ 15 → 80% @ 25: 50% at 15 + 10/40·10 = 17.5
        Assert.Equal(17.5, RangeOverviewMath.Crossing50(0, 10, under, over)!.Value, 6);
    }

    [Fact]
    public void Crossing_skips_sparse_buckets()
    {
        // Middle bucket has only 3 samples and is ignored: 20% @ 5 → 80% @ 25.
        long[] under = { 80, 0, 20 };
        long[] over  = { 20, 3, 80 };
        Assert.Equal(15.0, RangeOverviewMath.Crossing50(0, 10, under, over)!.Value, 6);
    }

    [Fact]
    public void Crossing_takes_the_first_rise()
    {
        long[] under = { 90, 40, 90, 10 };
        long[] over  = { 10, 60, 10, 90 };
        // 10% @ 5 → 60% @ 15: 5 + 40/50·10 = 13
        Assert.Equal(13.0, RangeOverviewMath.Crossing50(0, 10, under, over)!.Value, 6);
    }

    [Fact]
    public void Crossing_exactly_fifty_counts()
    {
        long[] under = { 100, 50 };
        long[] over  = { 0, 50 };
        Assert.Equal(15.0, RangeOverviewMath.Crossing50(0, 10, under, over)!.Value, 6);
    }

    [Fact]
    public void Crossing_is_null_when_never_rising_through_fifty()
    {
        Assert.Null(RangeOverviewMath.Crossing50(0, 10, new long[] { 50, 50 }, new long[] { 50, 60 }));   // starts ≥ 50
        Assert.Null(RangeOverviewMath.Crossing50(0, 10, new long[] { 90, 80 }, new long[] { 10, 20 }));   // never reaches 50
        Assert.Null(RangeOverviewMath.Crossing50(0, 10, new long[] { 0, 0 }, new long[] { 0, 0 }));       // empty
    }

    [Theory]
    [InlineData(1000, 7, 200)]
    [InlineData(30, 7, 5)]
    [InlineData(1000, 4, 500)]
    [InlineData(10, 10, 1)]
    [InlineData(1, 4, 0.5)]
    public void NiceStep_picks_1_2_5(double span, int maxTicks, double expected)
        => Assert.Equal(expected, RangeOverviewMath.NiceStep(span, maxTicks), 9);

    [Fact]
    public void Ticks_cover_the_scale()
    {
        var t = RangeOverviewMath.Ticks(0, 1000, 800);   // 7 intervals max → step 200
        Assert.Equal(new[] { 0.0, 200, 400, 600, 800, 1000 }, t);
        Assert.False(double.IsNegative(t[0]));   // would print as "-0"
    }

    [Theory]
    [InlineData(60, 1)]
    [InlineData(48, 1)]
    [InlineData(20, 3)]
    [InlineData(5, 10)]
    public void LabelEvery_keeps_labels_48px_apart(double cellWidth, int expected)
        => Assert.Equal(expected, RangeOverviewMath.LabelEvery(cellWidth));

    private static readonly Rgb Under = Rgb.FromHex("#2563EB");
    private static readonly Rgb Mid   = Rgb.FromHex("#E5E7EB");
    private static readonly Rgb Over  = Rgb.FromHex("#D97706");

    [Fact]
    public void Heat_ends_and_middle()
    {
        Assert.Equal(Under, RangeOverviewMath.Heat(0, Under, Mid, Over));
        Assert.Equal(Mid,   RangeOverviewMath.Heat(50, Under, Mid, Over));
        Assert.Equal(Over,  RangeOverviewMath.Heat(100, Under, Mid, Over));
    }

    [Fact]
    public void Heat_interpolates_each_half()
    {
        var q = RangeOverviewMath.Heat(25, Under, Mid, Over);
        Assert.Equal(Rgb.Lerp(Under, Mid, 0.5), q);
        Assert.Equal(new Rgb(0x85, 0xA5, 0xEB), q);
        Assert.Equal(Rgb.Lerp(Mid, Over, 0.5), RangeOverviewMath.Heat(75, Under, Mid, Over));
    }

    [Fact]
    public void Heat_clamps_out_of_range_percent()
        => Assert.Equal(Over, RangeOverviewMath.Heat(140, Under, Mid, Over));

    [Theory]
    [InlineData(10, true)]
    [InlineData(21, true)]
    [InlineData(22, false)]
    [InlineData(50, false)]
    [InlineData(79, true)]
    public void Light_text_only_on_strong_colours(double p, bool expected)
        => Assert.Equal(expected, RangeOverviewMath.UseLightText(p));

    [Fact]
    public void DotRadius_runs_from_2_5_to_6()
    {
        Assert.Equal(2.5, RangeOverviewMath.DotRadius(0, 100), 6);
        Assert.Equal(6.0, RangeOverviewMath.DotRadius(100, 100), 6);
        Assert.Equal(2.5 + 3.5 * 0.5, RangeOverviewMath.DotRadius(25, 100), 6);
    }

    [Fact]
    public void IsBroken_above_115_percent_of_tallest()
    {
        Assert.False(RangeOverviewMath.IsBroken(115, 100));
        Assert.True(RangeOverviewMath.IsBroken(116, 100));
    }

    [Fact]
    public void Share_handles_zero_total()
    {
        Assert.Equal(0, RangeOverviewMath.Share(5, 0));
        Assert.Equal(25, RangeOverviewMath.Share(1, 4), 6);
    }

    [Theory]
    [InlineData(null, RangeOverviewVariant.ZoomStrip)]
    [InlineData("zoom", RangeOverviewVariant.ZoomStrip)]
    [InlineData(" Curve ", RangeOverviewVariant.Curve)]
    [InlineData("minimap", RangeOverviewVariant.Minimap)]
    [InlineData("bogus", RangeOverviewVariant.ZoomStrip)]
    public void Variant_names_parse(string? value, RangeOverviewVariant expected)
        => Assert.Equal(expected, RangeOverviewVariantNames.Parse(value));

    [Theory]
    [InlineData(RangeOverviewVariant.ZoomStrip)]
    [InlineData(RangeOverviewVariant.Curve)]
    [InlineData(RangeOverviewVariant.Minimap)]
    public void Variant_names_round_trip(RangeOverviewVariant v)
        => Assert.Equal(v, RangeOverviewVariantNames.Parse(v.ToName()));

    [Fact]
    public void Next_cycles_zoom_curve_minimap()
    {
        Assert.Equal(RangeOverviewVariant.Curve, RangeOverviewVariant.ZoomStrip.Next());
        Assert.Equal(RangeOverviewVariant.Minimap, RangeOverviewVariant.Curve.Next());
        Assert.Equal(RangeOverviewVariant.ZoomStrip, RangeOverviewVariant.Minimap.Next());
    }

    [Fact]
    public void Data_totals()
    {
        var d = new RangeOverviewData("t", 0, 1000, 250, 550, 400, 100,
            new long[] { 1, 2, 3 }, new long[] { 4, 5, 6 }, 7, 8, 9, 10, 1, null, false, 0);
        Assert.Equal(21, d.WithinTotal);
        Assert.Equal(15, d.BelowTotal);
        Assert.Equal(19, d.AboveTotal);
        Assert.Equal(55, d.Total);
        Assert.Equal(550, d.BucketUpper(2));
        Assert.Equal(300, d.BucketCenter(0));
    }
}
