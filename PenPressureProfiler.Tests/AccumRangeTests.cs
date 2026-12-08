using PenPressureProfiler.Detection;

namespace PenPressureProfiler.Tests;

public class AccumRangeTests
{
    [Theory]
    [InlineData(5,   10,  0,   10)]    // IAF default = the old 0–10
    [InlineData(250, 500, 0,   500)]   // Max default = the old 0–500
    [InlineData(4,   2,   3,   5)]
    [InlineData(2.5, 3,   1,   4)]
    [InlineData(2,   10,  0,   7)]     // cut off at 0, center stays put
    [InlineData(0,   4,   0,   2)]
    [InlineData(0.5, 0.2, 0.4, 0.6)]   // no floating-point noise
    public void Center_width_to_min_max(double center, double width, double min, double max)
        => Assert.Equal((min, max), AccumRange.ToMinMax(center, width));

    [Theory]
    [InlineData(0,   10,  5,   10)]
    [InlineData(0.5, 9.5, 5,   9)]
    [InlineData(0,   7,   3.5, 7)]
    public void Min_max_to_center_width(double min, double max, double center, double width)
        => Assert.Equal((center, width), AccumRange.FromMinMax(min, max));

    [Theory]
    [InlineData(0.3, 9.7)]
    [InlineData(0, 525)]
    [InlineData(12.25, 14.75)]
    public void Loaded_min_max_round_trips_exactly(double min, double max)
    {
        var (c, w) = AccumRange.FromMinMax(min, max);
        Assert.Equal((min, max), AccumRange.ToMinMax(c, w));
    }

    [Fact]
    public void Defaults_match_the_old_ranges_and_lie_on_the_step_grid()
    {
        foreach (var s in new[] { AccumRange.Iaf, AccumRange.MaxPressure })
        {
            Assert.Equal(0, s.DefaultCenter % s.CenterStep, 9);
            Assert.Equal(0, s.DefaultWidth % s.WidthStep, 9);
            Assert.InRange(s.DefaultCenter, s.CenterMin, s.CenterMax);
            Assert.InRange(s.DefaultWidth, s.WidthMin, s.WidthMax);
        }
        Assert.Same(AccumRange.MaxPressure, AccumRange.For(AccumTarget.MaxPressure));
        Assert.Same(AccumRange.Iaf, AccumRange.For(AccumTarget.Iaf));
    }

    [Theory]
    // value, direction, step, min, max, expected (null = at limit)
    [InlineData(5,    +1, 0.5, 0, 30, 5.5)]
    [InlineData(5,    -1, 0.5, 0, 30, 4.5)]
    [InlineData(0,    -1, 0.5, 0, 30, null)]   // at the bottom
    [InlineData(30,   +1, 0.5, 0, 30, null)]   // at the top
    [InlineData(29.8, +1, 0.5, 0, 30, 30.0)]   // off-grid: to the next grid point, clamped
    [InlineData(3.2,  +1, 0.5, 0, 30, 3.5)]    // off-grid up
    [InlineData(3.2,  -1, 0.5, 0, 30, 3.0)]    // off-grid down
    [InlineData(1,    -1, 1,   1, 30, null)]   // width can't reach 0
    [InlineData(0.3,  +1, 0.1, 0, 1,  0.4)]    // no floating-point drift
    public void Step_moves_one_grid_point_and_stops_at_limits(double value, int dir, double step, double min, double max, double? expected)
        => Assert.Equal(expected, AccumRange.Step(value, dir, step, min, max));

    [Theory]
    // Several steps at once (a Stream Deck dial turned several notches).
    [InlineData(5,    +3, 0.5, 0, 30, 6.5)]
    [InlineData(5,    -4, 0.5, 0, 30, 3.0)]
    [InlineData(29,   +5, 0.5, 0, 30, 30.0)]   // stops at the top
    [InlineData(1,    -5, 0.5, 0, 30, 0.0)]    // stops at the bottom
    [InlineData(0,    -5, 0.5, 0, 30, null)]   // already at the bottom
    [InlineData(3.2,  +2, 0.5, 0, 30, 4.0)]    // off-grid: snapping is the first step
    [InlineData(3.2,  -2, 0.5, 0, 30, 2.5)]
    [InlineData(250,  +4, 25,  0, 1000, 350.0)]
    public void Step_moves_several_grid_points_at_once(double value, int dir, double step, double min, double max, double? expected)
        => Assert.Equal(expected, AccumRange.Step(value, dir, step, min, max));

    [Theory]
    [InlineData(4.2,     4.2)]
    [InlineData(4.3333,  4.33)]   // rounded to what the spinner shows
    [InlineData(-0.4,    0.0)]    // tablet rests slightly below tare
    [InlineData(55.0,    30.0)]   // clamped to the IAF limit
    public void Center_on_reading_clamps_and_rounds(double reading, double expected)
        => Assert.Equal(expected, AccumRange.CenterOnReading(AccumRange.Iaf, reading));

    [Fact]
    public void Clamp_keeps_saved_values_in_range()
    {
        Assert.Equal(30, AccumRange.ClampCenter(AccumRange.Iaf, 99));
        Assert.Equal(0, AccumRange.ClampCenter(AccumRange.Iaf, -3));
        Assert.Equal(1, AccumRange.ClampWidth(AccumRange.Iaf, 0));
        Assert.Equal(50, AccumRange.ClampWidth(AccumRange.MaxPressure, 10));
        Assert.Equal(1000, AccumRange.ClampWidth(AccumRange.MaxPressure, 5000));
    }

    [Fact]
    public void Ranges_round_trip_through_settings()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ppp-range-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Null(UserSettings.Load(path).AccumulatorRanges);   // old/absent file → defaults

            var s = new UserSettings
            {
                AccumulatorRanges = new()
                {
                    ["iaf"] = new AccumRangeSetting { Center = 2.5, Width = 6 },
                    ["max"] = new AccumRangeSetting { Center = 300, Width = 200 },
                },
            };
            s.Save(path);
            var loaded = UserSettings.Load(path).AccumulatorRanges!;
            Assert.Equal(2.5, loaded["iaf"].Center);
            Assert.Equal(6, loaded["iaf"].Width);
            Assert.Equal(300, loaded["max"].Center);
        }
        finally { File.Delete(path); }
    }
}
