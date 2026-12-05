using System.Text.Json.Nodes;
using PenPressureProfiler.RemoteControl;
using StreamDeckPlugin.Actions;

namespace PenPressureProfiler.Tests;

/// <summary>The Stream Deck plugin's dial logic (streamdeck-plugin/src/Actions/DialMath.cs),
/// checked against the app's real command handler where it matters.</summary>
public class StreamDeckDialTests
{
    [Theory]
    [InlineData(DialKind.Center, +1, false, "range.center.increase", 1)]
    [InlineData(DialKind.Center, -3, false, "range.center.decrease", 3)]
    [InlineData(DialKind.Center, +2, true,  "range.center.increase", 10)]   // coarse ×5
    [InlineData(DialKind.Width,  -1, true,  "range.width.decrease",  5)]
    [InlineData(DialKind.Width,  +4, false, "range.width.increase",  4)]
    [InlineData(DialKind.Bucket, +2, true,  "bucket.increase",       2)]    // no coarse for buckets
    [InlineData(DialKind.Bucket, -1, false, "bucket.decrease",       1)]
    [InlineData(DialKind.Page,   +1, false, "page.next",             1)]
    [InlineData(DialKind.Page,   -2, true,  "page.previous",         2)]    // no coarse for pages
    [InlineData(DialKind.Center, +50, true, "range.center.increase", 100)]  // capped at the protocol limit
    public void Rotate_sends_one_command_for_all_ticks(DialKind dial, int ticks, bool coarse, string action, int steps)
        => Assert.Equal((action, steps), DialMath.RotateCommand(dial, ticks, coarse));

    [Theory]
    [InlineData(DialKind.Center, DialPush.Command)]
    [InlineData(DialKind.Width,  DialPush.ToggleCoarse)]
    [InlineData(DialKind.Bucket, DialPush.None)]
    [InlineData(DialKind.Page,   DialPush.None)]
    public void Push_actions(DialKind dial, DialPush expected) => Assert.Equal(expected, DialMath.PushAction(dial));

    [Fact]
    public void Center_push_centers_on_the_scale_reading_in_the_app()
    {
        var action = DialMath.PushCommand(DialKind.Center)!;
        Assert.Equal(CaptureActions.CenterToReading, action);
        Assert.Null(DialMath.PushCommand(DialKind.Width));

        var s = new FakeSurface { Page = "iaf", ScaleStatus = "live", ScaleReading = 4.2 };
        var h = new CaptureControlHandler(s, new InlineInvoker(), "PPP", "1.0");
        Assert.True(h.Execute(new ControlCommand(null, action, null)).Ok);
        Assert.Equal(4.2, s.Accum["iaf"].Center);
    }

    [Fact]
    public void Zero_ticks_send_nothing() => Assert.Null(DialMath.RotateCommand(DialKind.Center, 0, false));

    [Theory]
    [InlineData(DialKind.Center)]
    [InlineData(DialKind.Width)]
    [InlineData(DialKind.Bucket)]
    [InlineData(DialKind.Page)]
    public void Rotate_commands_are_ones_the_app_accepts(DialKind dial)
    {
        foreach (var ticks in new[] { +1, -1, +7 })
        {
            var (action, steps) = DialMath.RotateCommand(dial, ticks, coarse: true)!.Value;
            Assert.Contains(action, CaptureActions.All);
            Assert.True(CaptureActions.TakesSteps(action));
            Assert.InRange(steps, 1, ControlProtocol.MaxSteps);
        }
        Assert.Equal(ControlProtocol.MaxSteps, DialMath.MaxSteps);
    }

    [Fact]
    public void Rotate_commands_drive_the_app_handler()
    {
        var s = new FakeSurface { Page = "iaf" };
        var h = new CaptureControlHandler(s, new InlineInvoker(), "PPP", "1.0");
        var (action, steps) = DialMath.RotateCommand(DialKind.Center, -2, coarse: true)!.Value;
        Assert.True(h.Execute(new ControlCommand(null, action, null, steps)).Ok);
        Assert.Equal([(AccumulatorSetting.Center, -10, "iaf")], s.Adjustments);

        (action, steps) = DialMath.RotateCommand(DialKind.Page, +1, coarse: false)!.Value;
        Assert.True(h.Execute(new ControlCommand(null, action, null, steps)).Ok);
        Assert.Equal("max", s.Page);

        s.Page = "timeseries";
        Assert.True(h.Execute(new ControlCommand(null, action, null, steps)).Ok);
        Assert.Equal("scale", s.Page);
    }

    private static JsonObject State(string page) => (JsonObject)JsonNode.Parse("""
        {"type":"state","page":"PAGE",
         "accumulator":{
           "iaf":{"center":5,"width":10,"min":0,"max":10,"bucket":0.5,
                  "limits":{"centerMin":0,"centerMax":30,"widthMin":1,"widthMax":30,"buckets":[0.1,0.2,0.25,0.5,1]}},
           "max":{"center":250,"width":500,"min":0,"max":500,"bucket":25}}}
        """.Replace("PAGE", page))!;

    [Fact]
    public void Center_strip_shows_the_visible_page_value_and_bar()
    {
        var f = DialMath.Feedback(DialKind.Center, State("iaf"), connected: true, coarse: false);
        Assert.Equal(new DialFeedback("IAF Center", "5 gf", 17, false), f);   // 5 of 0–30
    }

    [Fact]
    public void Coarse_shows_in_the_title_for_center_and_width_only()
    {
        Assert.Equal("IAF Width ×5", DialMath.Feedback(DialKind.Width, State("iaf"), true, coarse: true).Title);
        Assert.Equal("IAF Bucket", DialMath.Feedback(DialKind.Bucket, State("iaf"), true, coarse: true).Title);
    }

    [Fact]
    public void Bucket_bar_is_its_place_in_the_picker()
    {
        var f = DialMath.Feedback(DialKind.Bucket, State("iaf"), true, false);
        Assert.Equal("0.5 gf", f.Value);
        Assert.Equal(75, f.Indicator);   // 4th of 5
    }

    [Fact]
    public void Missing_limits_still_show_the_value()
    {
        var f = DialMath.Feedback(DialKind.Center, State("max"), true, false);
        Assert.Equal(new DialFeedback("Max Center", "250 gf", 0, false), f);
    }

    [Theory]
    [InlineData("response")]
    [InlineData("settings")]
    public void Accumulator_dials_dim_off_iaf_and_max(string page)
    {
        var f = DialMath.Feedback(DialKind.Width, State(page), true, false);
        Assert.Equal(new DialFeedback("Width", "–", 0, true), f);
    }

    [Theory]
    [InlineData(DialKind.Center)]
    [InlineData(DialKind.Page)]
    public void Offline_shows_offline(DialKind dial)
    {
        var f = DialMath.Feedback(dial, null, connected: false, coarse: false);
        Assert.Equal("offline", f.Value);
        Assert.True(f.Dimmed);
    }

    [Theory]
    [InlineData("iaf", "IAF")]
    [InlineData("timeseries", "Time Series")]
    [InlineData("scale", "Scale")]
    [InlineData("tablet", "Tablet")]
    [InlineData("settings", "Settings")]
    public void Page_strip_shows_the_page_name(string page, string name)
        => Assert.Equal(new DialFeedback("Page", name, null, false), DialMath.Feedback(DialKind.Page, State(page), true, false));

    [Theory]
    [InlineData(0, 0, 30, 0)]
    [InlineData(30, 0, 30, 100)]
    [InlineData(99, 0, 30, 100)]
    [InlineData(5, 5, 5, 0)]
    public void Percent_is_clamped(double v, double min, double max, int expected)
        => Assert.Equal(expected, DialMath.Percent(v, min, max));
}
