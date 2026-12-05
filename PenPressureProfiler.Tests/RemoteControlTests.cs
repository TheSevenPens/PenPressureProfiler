using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using PenPressureProfiler.RemoteControl;

namespace PenPressureProfiler.Tests;

public class ControlProtocolTests
{
    [Fact]
    public void Parses_command_with_id_action_target()
    {
        var m = ControlProtocol.Parse("""{"type":"command","id":"7","action":"capture.toggle","target":"iaf"}""");
        Assert.True(m.IsValid);
        Assert.Equal(ControlMessageKind.Command, m.Kind);
        Assert.Equal(new ControlCommand("7", "capture.toggle", "iaf"), m.Command);
    }

    [Fact]
    public void Type_defaults_to_command_and_numeric_id_is_kept_as_text()
    {
        var m = ControlProtocol.Parse("""{"id":42,"action":"clear","target":"max"}""");
        Assert.True(m.IsValid);
        Assert.Equal("42", m.Id);
        Assert.Equal("clear", m.Command!.Action);
    }

    [Fact]
    public void Parses_getState()
    {
        var m = ControlProtocol.Parse("""{"type":"getState","id":"a"}""");
        Assert.True(m.IsValid);
        Assert.Equal(ControlMessageKind.GetState, m.Kind);
        Assert.Equal("a", m.Id);
    }

    [Theory]
    [InlineData("not json", "Invalid JSON")]
    [InlineData("[1,2]", "JSON object")]
    [InlineData("""{"id":"1"}""", "Missing \"action\"")]
    [InlineData("""{"action":5}""", "Missing \"action\"")]
    [InlineData("""{"action":"clear","target":3}""", "\"target\" must be a string")]
    [InlineData("""{"type":"dance","action":"clear"}""", "Unknown message type")]
    [InlineData("""{"id":{},"action":"clear"}""", "\"id\" must be")]
    public void Rejects_malformed_messages(string json, string expectedError)
    {
        var m = ControlProtocol.Parse(json);
        Assert.False(m.IsValid);
        Assert.Contains(expectedError, m.Error);
    }

    [Fact]
    public void Steps_defaults_to_one()
        => Assert.Equal(1, ControlProtocol.Parse("""{"action":"page.next"}""").Command!.Steps);

    [Theory]
    [InlineData("3", 3)]
    [InlineData("3.0", 3)]
    [InlineData("1", 1)]
    [InlineData("100", 100)]
    public void Parses_steps(string steps, int expected)
    {
        var m = ControlProtocol.Parse($$"""{"action":"range.center.increase","steps":{{steps}}}""");
        Assert.True(m.IsValid);
        Assert.Equal(expected, m.Command!.Steps);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-2")]
    [InlineData("101")]
    [InlineData("2.5")]
    [InlineData("\"3\"")]
    [InlineData("true")]
    public void Rejects_bad_steps(string steps)
    {
        var m = ControlProtocol.Parse($$"""{"id":"s","action":"range.center.increase","steps":{{steps}}}""");
        Assert.False(m.IsValid);
        Assert.Contains("\"steps\" must be a whole number", m.Error);
        Assert.Equal("s", m.Id);
    }

    [Fact]
    public void Keeps_id_on_errors_so_the_client_can_correlate()
    {
        var m = ControlProtocol.Parse("""{"id":"x9","type":"command"}""");
        Assert.False(m.IsValid);
        Assert.Equal("x9", m.Id);
    }

    [Fact]
    public void Builds_result_hello_and_state_messages()
    {
        Assert.Equal("""{"type":"result","id":"1","ok":true}""",
            ControlProtocol.Result("1", ControlResult.Success));
        Assert.Equal("""{"type":"result","id":null,"ok":false,"error":"nope"}""",
            ControlProtocol.Result(null, ControlResult.Fail("nope")));

        var hello = JsonNode.Parse(ControlProtocol.Hello(new ControlAppInfo("App", "1.2.3", ["a.b"], ["t"])))!;
        Assert.Equal("hello", (string?)hello["type"]);
        Assert.Equal(ControlProtocol.Version, (int)hello["protocol"]!);
        Assert.Equal("App", (string?)hello["app"]);
        Assert.Equal("a.b", (string?)hello["actions"]![0]);

        Assert.Equal("""{"type":"state","page":"iaf"}""",
            ControlProtocol.State(new JsonObject { ["type"] = "ignored", ["page"] = "iaf" }));
    }

    [Theory]
    [InlineData("localhost:47820", true)]
    [InlineData("LOCALHOST", true)]
    [InlineData("127.0.0.1:1", true)]
    [InlineData("[::1]:47820", true)]
    [InlineData("evil.example.com:47820", false)]
    [InlineData("192.168.1.5:47820", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Host_must_be_loopback(string? host, bool ok) => Assert.Equal(ok, ControlServer.IsLoopbackHost(host));

    [Theory]
    [InlineData("http://localhost:3000", true)]
    [InlineData("https://example.com", false)]
    [InlineData("null", false)]
    public void Origin_must_be_loopback(string origin, bool ok) => Assert.Equal(ok, ControlServer.IsLoopbackOrigin(origin));
}

/// <summary>Models the window's capture semantics: iaf / max share one
/// accumulator that follows the visible measure and stops when leaving both;
/// response / time series share the stability capture.</summary>
internal sealed class FakeSurface : ICaptureSurface
{
    public string Page = "settings";
    public bool Accumulating, Stability;
    public string AccumTarget = CaptureTargets.Iaf;
    public bool ButtonsEnabled = true;
    public int Clears, Navigations;

    public string CurrentPage => Page;

    public bool IsCapturing(string target) => target switch
    {
        CaptureTargets.Iaf or CaptureTargets.Max => Accumulating && AccumTarget == target,
        CaptureTargets.Response or CaptureTargets.TimeSeries => Stability,
        _ => false,
    };

    public void ShowPage(string target)
    {
        Navigations++;
        Page = target;
        if (target is CaptureTargets.Iaf or CaptureTargets.Max) AccumTarget = target;
        else Accumulating = false;   // leaving the accumulator stops it
        Raise();
    }

    public bool PressCaptureToggle()
    {
        if (!ButtonsEnabled) return false;
        if (Page is CaptureTargets.Iaf or CaptureTargets.Max) Accumulating = !Accumulating;
        else if (Page is CaptureTargets.Response or CaptureTargets.TimeSeries) Stability = !Stability;
        else return false;
        Raise();
        return true;
    }

    public bool PressClear()
    {
        if (!ButtonsEnabled) return false;
        Clears++;
        return true;
    }

    // Accumulator settings per page; adjustments act on the visible page.
    public readonly Dictionary<string, AccumulatorConfig> Accum = new()
    {
        ["iaf"] = new(5, 10, 0, 10, 0.5),
        ["max"] = new(250, 500, 0, 500, 25),
    };
    public readonly List<(AccumulatorSetting, int, string)> Adjustments = [];
    public string? AdjustError;

    public AccumulatorConfig? GetAccumulatorConfig(string target) => Accum.GetValueOrDefault(target);

    public string? AdjustAccumulator(AccumulatorSetting setting, int direction)
    {
        Adjustments.Add((setting, direction, Page));
        if (AdjustError is not null) return AdjustError;
        var c = Accum[Page];
        Accum[Page] = setting switch
        {
            AccumulatorSetting.Center => c with { Center = c.Center + direction, Min = c.Min + direction, Max = c.Max + direction },
            AccumulatorSetting.Width  => c with { Width = c.Width + 2 * direction, Min = c.Min - direction, Max = c.Max + direction },
            _ => c with { Bucket = c.Bucket * (direction > 0 ? 2 : 0.5) },
        };
        Raise();
        return null;
    }

    // Center on the scale's reading: only while the scale is live.
    public string ScaleStatus { get; set; } = "off";
    public double ScaleReading;
    public readonly List<string> CenterOnReadingCalls = [];

    public string? CenterOnScaleReading()
    {
        CenterOnReadingCalls.Add(Page);
        if (ScaleStatus != "live") return "The scale isn't reading.";
        var c = Accum[Page];
        Accum[Page] = c with { Center = ScaleReading };
        Raise();
        return null;
    }

    // Range overview tab (one setting for both pages).
    public RangeOverviewVariant Overview = RangeOverviewVariant.ZoomStrip;
    public readonly List<string> OverviewCycles = [];
    public string RangeOverviewTab => Overview.ToName();
    public int AccumulatorMinCount { get; set; } = 10;

    public string? CycleRangeOverview()
    {
        OverviewCycles.Add(Page);
        Overview = Overview.Next();
        Raise();
        return null;
    }

    // READINGS: records what the handler asked for.
    public readonly List<(string Call, string Page)> ReadingCalls = [];
    public double? Crossing;
    public string? ReadingError;

    public (string? Error, double? Value, string? Kind, int? Card) RecordReading(bool crossing)
    {
        ReadingCalls.Add((crossing ? "record.crossing" : "record.scale", Page));
        if (ReadingError is not null) return (ReadingError, null, null, null);
        if (crossing)
            return Crossing is { } cx ? (null, cx, Page, 1) : ("No crossing value right now — not recorded.", null, null, null);
        return ScaleStatus == "live" ? (null, ScaleReading, Page, 1) : ("Scale not live — not recorded.", null, null, null);
    }
    public (string? Error, int? Card) NewReadingCard() { ReadingCalls.Add(("newCard", Page)); return (ReadingError, ReadingError is null ? 4 : null); }
    public (string? Error, double? Value, double? Raw, double? Offset, string? Kind, int? Card) DriftCorrectReading()
    {
        ReadingCalls.Add(("drift", Page));
        return ReadingError is null ? (null, 7.5, 10.6, 3.1, "iaf", 2) : (ReadingError, null, null, null, null, null);
    }
    public string? UndoReading()         { ReadingCalls.Add(("undo", Page)); return ReadingError; }

    public event EventHandler? StateChanged;
    public void Raise() => StateChanged?.Invoke(this, EventArgs.Empty);
}

internal sealed class InlineInvoker : IUiInvoker
{
    public Task<T> InvokeAsync<T>(Func<T> work) => Task.FromResult(work());
}

public class CaptureControlHandlerTests
{
    private readonly FakeSurface _s = new();
    private CaptureControlHandler Handler() => new(_s, new InlineInvoker(), "PPP", "1.0");
    private ControlResult Run(string action, string? target) => Handler().Execute(new ControlCommand("1", action, target));

    [Fact]
    public void Toggle_navigates_to_the_target_page_and_starts()
    {
        var r = Run(CaptureActions.Toggle, "iaf");
        Assert.True(r.Ok);
        Assert.Equal("iaf", _s.Page);
        Assert.True(_s.IsCapturing("iaf"));
    }

    [Fact]
    public void Toggle_on_the_capturing_page_stops_without_navigating()
    {
        _s.Page = "response"; _s.Stability = true;
        Assert.True(Run(CaptureActions.Toggle, "response").Ok);
        Assert.False(_s.Stability);
        Assert.Equal(0, _s.Navigations);
    }

    [Fact]
    public void Toggle_iaf_while_max_accumulates_leaves_iaf_capturing()
    {
        // Navigating max → iaf carries the running accumulator to iaf; toggle
        // must mean "iaf wasn't capturing, so start it", not stop it.
        _s.Page = "max"; _s.AccumTarget = "max"; _s.Accumulating = true;
        Assert.True(Run(CaptureActions.Toggle, "iaf").Ok);
        Assert.Equal("iaf", _s.Page);
        Assert.True(_s.IsCapturing("iaf"));
    }

    [Fact]
    public void Start_and_stop_are_idempotent()
    {
        Assert.True(Run(CaptureActions.Start, "timeseries").Ok);
        Assert.True(Run(CaptureActions.Start, "timeseries").Ok);
        Assert.True(_s.Stability);
        Assert.True(Run(CaptureActions.Stop, "timeseries").Ok);
        Assert.True(Run(CaptureActions.Stop, "timeseries").Ok);
        Assert.False(_s.Stability);
    }

    [Fact]
    public void Clear_navigates_and_presses_clear()
    {
        Assert.True(Run(CaptureActions.Clear, "max").Ok);
        Assert.Equal("max", _s.Page);
        Assert.Equal(1, _s.Clears);
    }

    [Fact]
    public void Disabled_buttons_report_an_error()
    {
        _s.ButtonsEnabled = false;
        Assert.False(Run(CaptureActions.Toggle, "iaf").Ok);
        Assert.False(Run(CaptureActions.Clear, "iaf").Ok);
    }

    [Theory]
    [InlineData("capture.dance", "iaf", "Unknown action")]
    [InlineData("capture.toggle", null, "Missing \"target\"")]
    [InlineData("clear", "scale", "Unknown target")]
    public void Rejects_bad_commands_without_touching_the_ui(string action, string? target, string error)
    {
        var r = Run(action, target);
        Assert.False(r.Ok);
        Assert.Contains(error, r.Error);
        Assert.Equal(0, _s.Navigations);
    }

    [Fact]
    public void Page_show_navigates_without_pressing_anything()
    {
        _s.Page = "response"; _s.Stability = true;
        Assert.True(Run(CaptureActions.ShowPage, "max").Ok);
        Assert.Equal("max", _s.Page);
        Assert.Equal(0, _s.Clears);
        Assert.False(_s.IsCapturing("max"));
        Assert.True(_s.Stability);   // stability keeps running across pages
    }

    [Fact]
    public void Page_show_on_the_current_page_is_a_no_op()
    {
        _s.Page = "iaf";
        Assert.True(Run(CaptureActions.ShowPage, "iaf").Ok);
        Assert.Equal(0, _s.Navigations);
    }

    [Fact]
    public void Page_show_works_with_disabled_buttons_and_rejects_other_pages()
    {
        _s.ButtonsEnabled = false;
        Assert.True(Run(CaptureActions.ShowPage, "timeseries").Ok);
        Assert.False(Run(CaptureActions.ShowPage, "settings").Ok);
    }

    [Fact]
    public void State_page_is_not_a_target_on_other_pages()
    {
        _s.Page = "scale";
        var page = (string?)Handler().BuildState()["page"];
        Assert.Equal("scale", page);
        Assert.DoesNotContain(page, CaptureTargets.All);
    }

    [Theory]
    [InlineData(CaptureActions.CenterUp,     AccumulatorSetting.Center,     +1)]
    [InlineData(CaptureActions.CenterDown,   AccumulatorSetting.Center,     -1)]
    [InlineData(CaptureActions.WidthUp,      AccumulatorSetting.Width,      +1)]
    [InlineData(CaptureActions.WidthDown,    AccumulatorSetting.Width,      -1)]
    [InlineData(CaptureActions.BucketUp,     AccumulatorSetting.BucketSize, +1)]
    [InlineData(CaptureActions.BucketDown,   AccumulatorSetting.BucketSize, -1)]
    public void Accumulator_adjust_navigates_then_adjusts_that_page(string action, AccumulatorSetting setting, int dir)
    {
        _s.Page = "response";
        Assert.True(Run(action, "max").Ok);
        Assert.Equal([(setting, dir, "max")], _s.Adjustments);
    }

    [Theory]
    [InlineData("response")]
    [InlineData("timeseries")]
    public void Accumulator_adjust_is_only_for_iaf_and_max(string target)
    {
        var r = Run(CaptureActions.BucketUp, target);
        Assert.False(r.Ok);
        Assert.Contains("only to the iaf and max", r.Error);
        Assert.Equal(0, _s.Navigations);
        Assert.Empty(_s.Adjustments);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("current")]
    [InlineData("CURRENT")]
    public void Accumulator_adjust_without_target_acts_on_the_visible_page(string? target)
    {
        _s.Page = "max";
        Assert.True(Run(CaptureActions.WidthUp, target).Ok);
        Assert.Equal([(AccumulatorSetting.Width, +1, "max")], _s.Adjustments);
        Assert.Equal(0, _s.Navigations);
    }

    [Theory]
    [InlineData("response")]
    [InlineData("settings")]
    public void Accumulator_adjust_without_target_fails_off_iaf_and_max_without_navigating(string page)
    {
        _s.Page = page;
        var r = Run(CaptureActions.CenterUp, null);
        Assert.False(r.Ok);
        Assert.Contains("needs the iaf or max page", r.Error);
        Assert.Equal(0, _s.Navigations);
        Assert.Empty(_s.Adjustments);
    }

    [Theory]
    [InlineData(CaptureActions.Toggle)]
    [InlineData(CaptureActions.Start)]
    [InlineData(CaptureActions.ShowPage)]
    public void Other_actions_still_need_a_real_target(string action)
    {
        _s.Page = "iaf";
        Assert.False(Run(action, null).Ok);
        Assert.False(Run(action, "current").Ok);
    }

    [Theory]
    [InlineData("iaf", null)]
    [InlineData("max", "current")]
    [InlineData("response", null)]
    [InlineData("timeseries", "Current")]
    public void Clear_without_target_clears_the_visible_capture_page(string page, string? target)
    {
        _s.Page = page;
        Assert.True(Run(CaptureActions.Clear, target).Ok);
        Assert.Equal(1, _s.Clears);
        Assert.Equal(page, _s.Page);
        Assert.Equal(0, _s.Navigations);
    }

    [Theory]
    [InlineData("settings")]
    [InlineData("scale")]
    [InlineData("tablet")]
    public void Clear_without_target_fails_on_other_pages_without_navigating(string page)
    {
        _s.Page = page;
        var r = Run(CaptureActions.Clear, null);
        Assert.False(r.Ok);
        Assert.Contains("needs a capture page", r.Error);
        Assert.Equal(0, _s.Clears);
        Assert.Equal(0, _s.Navigations);
    }

    [Fact]
    public void Clear_with_explicit_target_still_switches_pages()
    {
        _s.Page = "settings";
        Assert.True(Run(CaptureActions.Clear, "response").Ok);
        Assert.Equal("response", _s.Page);
        Assert.Equal(1, _s.Clears);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("current")]
    public void Overview_cycle_without_target_cycles_on_the_visible_page(string? target)
    {
        _s.Page = "iaf";
        Assert.True(Run(CaptureActions.OverviewCycle, target).Ok);
        Assert.Equal(["iaf"], _s.OverviewCycles);
        Assert.Equal(RangeOverviewVariant.Curve, _s.Overview);
        Assert.Equal(0, _s.Navigations);
    }

    [Fact]
    public void Overview_cycle_wraps_through_all_three_tabs()
    {
        _s.Page = "max";
        var seen = new List<string>();
        for (int i = 0; i < 3; i++)
        {
            Assert.True(Run(CaptureActions.OverviewCycle, null).Ok);
            seen.Add(_s.RangeOverviewTab);
        }
        Assert.Equal(["curve", "minimap", "zoom"], seen);
    }

    [Theory]
    [InlineData("response")]
    [InlineData("scale")]
    public void Overview_cycle_fails_off_iaf_and_max_without_navigating(string page)
    {
        _s.Page = page;
        var r = Run(CaptureActions.OverviewCycle, null);
        Assert.False(r.Ok);
        Assert.Contains("needs the iaf or max page", r.Error);
        Assert.Empty(_s.OverviewCycles);
        Assert.Equal(0, _s.Navigations);
    }

    [Fact]
    public void Overview_cycle_with_a_target_navigates_and_rejects_other_pages()
    {
        _s.Page = "response";
        Assert.True(Run(CaptureActions.OverviewCycle, "max").Ok);
        Assert.Equal("max", _s.Page);
        Assert.Equal(["max"], _s.OverviewCycles);
        var r = Run(CaptureActions.OverviewCycle, "timeseries");
        Assert.False(r.Ok);
        Assert.Contains("only to the iaf and max", r.Error);
    }

    [Fact]
    public void State_reports_the_overview_tab_and_updates_on_cycle()
    {
        var h = Handler();
        Assert.Equal("zoom", (string?)h.BuildState()["overview"]);
        JsonObject? seen = null;
        h.StateChanged += (_, s) => seen = s;
        _s.Page = "iaf";
        h.Execute(new ControlCommand(null, CaptureActions.OverviewCycle, null));
        Assert.Equal("curve", (string?)seen!["overview"]);
    }

    [Fact]
    public void State_reports_the_min_count_filter()
    {
        _s.AccumulatorMinCount = 7;
        Assert.Equal(7, (int)Handler().BuildState()["minCount"]!);
    }

    [Fact]
    public void Hello_lists_overview_cycle()
        => Assert.Contains(CaptureActions.OverviewCycle, Handler().Info.Actions);

    [Fact]
    public void Accumulator_adjust_reports_limits()
    {
        _s.AdjustError = "Center can't go lower.";
        var r = Run(CaptureActions.CenterDown, "iaf");
        Assert.False(r.Ok);
        Assert.Equal("Center can't go lower.", r.Error);
    }

    [Fact]
    public void State_has_accumulator_settings_per_page_and_updates_on_adjust()
    {
        var h = Handler();
        JsonObject? seen = null;
        h.StateChanged += (_, s) => seen = s;
        h.Execute(new ControlCommand(null, CaptureActions.WidthUp, "iaf"));

        var acc = seen!["accumulator"]!;
        Assert.Equal(12.0, (double)acc["iaf"]!["width"]!);
        Assert.Equal(5.0, (double)acc["iaf"]!["center"]!);
        Assert.Equal(11.0, (double)acc["iaf"]!["max"]!);
        Assert.Equal(0.5, (double)acc["iaf"]!["bucket"]!);
        Assert.Equal(500.0, (double)acc["max"]!["max"]!);
        Assert.Null(acc["response"]);
    }

    // ── Stream Deck + dials: "steps", page.next / page.previous ─────────────

    private ControlResult Run(string action, string? target, int steps)
        => Handler().Execute(new ControlCommand("1", action, target, steps));

    [Theory]
    [InlineData(CaptureActions.CenterUp,   AccumulatorSetting.Center,     +3)]
    [InlineData(CaptureActions.CenterDown, AccumulatorSetting.Center,     -3)]
    [InlineData(CaptureActions.WidthUp,    AccumulatorSetting.Width,      +3)]
    [InlineData(CaptureActions.BucketDown, AccumulatorSetting.BucketSize, -3)]
    public void Accumulator_adjust_applies_all_steps_as_one_change(string action, AccumulatorSetting setting, int signedSteps)
    {
        _s.Page = "iaf";
        int changes = 0;
        var h = Handler();
        h.StateChanged += (_, _) => changes++;
        Assert.True(h.Execute(new ControlCommand("1", action, null, Math.Abs(signedSteps))).Ok);
        Assert.Equal([(setting, signedSteps, "iaf")], _s.Adjustments);
        Assert.Equal(1, changes);
        Assert.Equal(0, _s.Navigations);
    }

    [Theory]
    [InlineData(CaptureActions.Toggle, "iaf")]
    [InlineData(CaptureActions.Clear, null)]
    [InlineData(CaptureActions.ShowPage, "max")]
    [InlineData(CaptureActions.OverviewCycle, null)]
    public void Steps_are_refused_where_they_mean_nothing(string action, string? target)
    {
        _s.Page = "iaf";
        var r = Run(action, target, 2);
        Assert.False(r.Ok);
        Assert.Contains("doesn't take \"steps\"", r.Error);
        Assert.Equal(0, _s.Navigations);
        Assert.Equal(0, _s.Clears);
        Assert.Empty(_s.OverviewCycles);
    }

    [Theory]
    // current page, delta, expected
    [InlineData("iaf",        +1, "max")]
    [InlineData("max",        +1, "response")]
    [InlineData("timeseries", +1, "scale")]
    [InlineData("scale",      +1, "tablet")]
    [InlineData("tablet",     +1, "iaf")]          // wraps
    [InlineData("iaf",        -1, "tablet")]       // wraps
    [InlineData("scale",      -1, "timeseries")]
    [InlineData("response",   -1, "max")]
    [InlineData("iaf",        +2, "response")]
    [InlineData("max",        +6, "max")]          // full turn
    [InlineData("max",        -9, "scale")]
    [InlineData("settings",   +1, "iaf")]          // about / settings: after tablet
    [InlineData("settings",   -1, "tablet")]
    [InlineData("about",      +2, "max")]
    [InlineData("about",      -6, "iaf")]
    public void StepPage_wraps_through_the_main_tabs(string page, int delta, string expected)
        => Assert.Equal(expected, CaptureActions.StepPage(page, delta));

    [Theory]
    [InlineData(CaptureActions.PageNext,     "iaf",        1, "max")]
    [InlineData(CaptureActions.PageNext,     "timeseries", 1, "scale")]
    [InlineData(CaptureActions.PageNext,     "tablet",     1, "iaf")]
    [InlineData(CaptureActions.PagePrevious, "iaf",        1, "tablet")]
    [InlineData(CaptureActions.PageNext,     "iaf",        3, "timeseries")]
    [InlineData(CaptureActions.PagePrevious, "settings",   1, "tablet")]
    [InlineData(CaptureActions.PageNext,     "scale",      1, "tablet")]
    public void Page_next_and_previous_navigate_from_the_visible_page(string action, string page, int steps, string expected)
    {
        _s.Page = page;
        Assert.True(Run(action, null, steps).Ok);
        Assert.Equal(expected, _s.Page);
        Assert.Equal(1, _s.Navigations);   // one navigation however many steps
        Assert.Equal(0, _s.Clears);
    }

    [Fact]
    public void Page_next_a_full_turn_stays_put_and_accepts_current()
    {
        _s.Page = "max";
        Assert.True(Run(CaptureActions.PageNext, "current", CaptureActions.NavPages.Count).Ok);
        Assert.Equal("max", _s.Page);
        Assert.Equal(0, _s.Navigations);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("current")]
    public void Center_to_reading_acts_on_the_visible_page_when_the_scale_is_live(string? target)
    {
        _s.Page = "max"; _s.ScaleStatus = "live"; _s.ScaleReading = 312.4;
        Assert.True(Run(CaptureActions.CenterToReading, target).Ok);
        Assert.Equal(["max"], _s.CenterOnReadingCalls);
        Assert.Equal(312.4, _s.Accum["max"].Center);
        Assert.Equal(0, _s.Navigations);
    }

    [Theory]
    [InlineData("off")]
    [InlineData("nodata")]
    public void Center_to_reading_fails_when_the_scale_is_idle(string status)
    {
        _s.Page = "iaf"; _s.ScaleStatus = status;
        var r = Run(CaptureActions.CenterToReading, null);
        Assert.False(r.Ok);
        Assert.Equal(5, _s.Accum["iaf"].Center);
    }

    [Theory]
    [InlineData("response")]
    [InlineData("scale")]
    public void Center_to_reading_fails_off_iaf_and_max_without_navigating(string page)
    {
        _s.Page = page; _s.ScaleStatus = "live";
        var r = Run(CaptureActions.CenterToReading, null);
        Assert.False(r.Ok);
        Assert.Contains("needs the iaf or max page", r.Error);
        Assert.Empty(_s.CenterOnReadingCalls);
        Assert.Equal(0, _s.Navigations);
    }

    [Fact]
    public void Center_to_reading_takes_no_steps_and_is_listed()
    {
        _s.Page = "iaf"; _s.ScaleStatus = "live";
        Assert.False(Run(CaptureActions.CenterToReading, null, 2).Ok);
        Assert.Empty(_s.CenterOnReadingCalls);
        Assert.Contains(CaptureActions.CenterToReading, Handler().Info.Actions);
    }

    [Fact]
    public void State_reports_the_scale_status()
    {
        Assert.Equal("off", (string?)Handler().BuildState()["scale"]);
        _s.ScaleStatus = "live";
        Assert.Equal("live", (string?)Handler().BuildState()["scale"]);
    }

    [Fact]
    public void Page_show_still_refuses_scale_and_tablet()
    {
        // Only page.next / page.previous reach scale / tablet; the Page keys
        // (page.show) keep to the capture pages.
        _s.Page = "iaf";
        Assert.False(Run(CaptureActions.ShowPage, "scale").Ok);
        Assert.False(Run(CaptureActions.ShowPage, "tablet").Ok);
        Assert.Equal(0, _s.Navigations);
    }

    [Fact]
    public void Nav_pages_are_the_capture_pages_then_scale_and_tablet()
        => Assert.Equal(["iaf", "max", "response", "timeseries", "scale", "tablet"], CaptureActions.NavPages);

    [Fact]
    public void Page_next_takes_no_target()
    {
        _s.Page = "iaf";
        var r = Run(CaptureActions.PageNext, "response");
        Assert.False(r.Ok);
        Assert.Contains("takes no target", r.Error);
        Assert.Equal(0, _s.Navigations);
    }

    [Fact]
    public void Page_next_leaving_iaf_stops_the_accumulator_like_page_show()
    {
        // Same as the Page key: leaving iaf / max stops the shared accumulator.
        _s.Page = "iaf"; _s.Accumulating = true;
        Assert.True(Run(CaptureActions.PageNext, null).Ok);   // → max: carries over
        Assert.True(_s.IsCapturing("max"));
        Assert.True(Run(CaptureActions.PageNext, null).Ok);   // → response: stops
        Assert.False(_s.Accumulating);
    }

    [Fact]
    public void Hello_lists_page_next_and_previous()
    {
        Assert.Contains(CaptureActions.PageNext, Handler().Info.Actions);
        Assert.Contains(CaptureActions.PagePrevious, Handler().Info.Actions);
    }

    [Fact]
    public void State_reports_accumulator_limits_when_known()
    {
        _s.Accum["iaf"] = _s.Accum["iaf"] with { Limits = new AccumulatorLimits(0, 30, 1, 30, [0.1, 0.2, 0.25, 0.5, 1]) };
        var acc = Handler().BuildState()["accumulator"]!;
        var l = acc["iaf"]!["limits"]!;
        Assert.Equal(30.0, (double)l["centerMax"]!);
        Assert.Equal(1.0, (double)l["widthMin"]!);
        Assert.Equal(5, l["buckets"]!.AsArray().Count);
        Assert.Equal(0.1, (double)l["buckets"]![0]!);
        Assert.Null(acc["max"]!["limits"]);   // unknown → left out
    }

    [Fact]
    public void Hello_lists_page_show()
        => Assert.Contains(CaptureActions.ShowPage, Handler().Info.Actions);

    [Fact]
    public void Target_is_case_insensitive()
        => Assert.True(Run(CaptureActions.Start, "IAF").Ok);

    [Fact]
    public void State_reports_page_and_per_target_capture()
    {
        _s.Page = "max"; _s.AccumTarget = "max"; _s.Accumulating = true; _s.Stability = true;
        var state = Handler().BuildState();
        Assert.Equal("max", (string?)state["page"]);
        var c = state["capturing"]!;
        Assert.False((bool)c["iaf"]!);
        Assert.True((bool)c["max"]!);
        Assert.True((bool)c["response"]!);
        Assert.True((bool)c["timeseries"]!);
    }

    [Fact]
    public void Surface_changes_raise_state_changed()
    {
        var h = Handler();
        JsonObject? seen = null;
        h.StateChanged += (_, s) => seen = s;
        h.Execute(new ControlCommand(null, CaptureActions.Start, "response"));
        Assert.NotNull(seen);
        Assert.True((bool)seen!["capturing"]!["response"]!);
    }
}

public class ControlServerTests : IAsyncLifetime
{
    private readonly FakeSurface _surface = new();
    private ControlServer _server = null!;
    private string Base => $"http://127.0.0.1:{_server.Port}";

    public Task InitializeAsync()
    {
        _server = new ControlServer(new CaptureControlHandler(_surface, new InlineInvoker(), "PPP", "1.0"), 0);
        Assert.True(_server.Start(), _server.Error);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _server.StopAsync();

    [Fact]
    public async Task Http_get_state_and_post_command()
    {
        using var http = new HttpClient();
        var state = JsonNode.Parse(await http.GetStringAsync($"{Base}/api/state"))!;
        Assert.Equal("state", (string?)state["type"]);
        Assert.False((bool)state["capturing"]!["iaf"]!);

        var resp = await http.PostAsync($"{Base}/api/command",
            new StringContent("""{"id":"h1","action":"capture.start","target":"iaf"}""", Encoding.UTF8, "application/json"));
        var result = JsonNode.Parse(await resp.Content.ReadAsStringAsync())!;
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.True((bool)result["ok"]!);
        Assert.Equal("h1", (string?)result["id"]);
        Assert.True(_surface.IsCapturing("iaf"));

        // clear without a target clears the visible capture page (iaf, after
        // the command above) and stays there.
        var clear = await http.PostAsync($"{Base}/api/command", new StringContent("""{"action":"clear"}"""));
        Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        Assert.Equal(1, _surface.Clears);
        Assert.Equal("iaf", _surface.Page);

        var bad = await http.PostAsync($"{Base}/api/command", new StringContent("""{"action":"clear","target":"nowhere"}"""));
        Assert.Equal(HttpStatusCode.Conflict, bad.StatusCode);

        var hello = JsonNode.Parse(await http.GetStringAsync($"{Base}/api"))!;
        Assert.Equal("hello", (string?)hello["type"]);
    }

    [Fact]
    public async Task Http_refuses_browser_origins()
    {
        using var http = new HttpClient();
        using var req = new HttpRequestMessage(HttpMethod.Post, $"{Base}/api/command")
        {
            Content = new StringContent("""{"action":"clear","target":"iaf"}"""),
        };
        req.Headers.Add("Origin", "https://example.com");
        var resp = await http.SendAsync(req);
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        Assert.Equal(0, _surface.Clears);
    }

    [Fact]
    public async Task WebSocket_hello_state_command_result_and_broadcast()
    {
        using var a = new ClientWebSocket();
        using var b = new ClientWebSocket();
        await a.ConnectAsync(new Uri($"ws://127.0.0.1:{_server.Port}/ws"), default);
        await b.ConnectAsync(new Uri($"ws://localhost:{_server.Port}/ws"), default);

        Assert.Equal("hello", (string?)(await Receive(a))["type"]);
        Assert.Equal("state", (string?)(await Receive(a))["type"]);
        await Receive(b); await Receive(b);

        await Send(a, """{"type":"command","id":"w1","action":"capture.toggle","target":"response"}""");

        // a gets the broadcast state(s) and its own result, in either order;
        // b gets only state.
        JsonNode? result = null, stateA = null;
        while (result is null || stateA is null)
        {
            var m = await Receive(a);
            if ((string?)m["type"] == "result") result = m; else stateA = m;
        }
        Assert.True((bool)result["ok"]!);
        Assert.Equal("w1", (string?)result["id"]);

        JsonNode stateB;
        do stateB = await Receive(b);
        while (!(bool)stateB["capturing"]!["response"]!);
        Assert.Equal("response", (string?)stateB["page"]);

        await Send(a, "garbage");
        var err = await Receive(a);
        Assert.False((bool)err["ok"]!);
    }

    [Fact]
    public async Task Port_in_use_fails_without_throwing()
    {
        var second = new ControlServer(new CaptureControlHandler(new FakeSurface(), new InlineInvoker(), "PPP", "1.0"), _server.Port);
        Assert.False(second.Start());
        Assert.Equal(ControlServerStatus.Failed, second.Status);
        Assert.Contains("in use", second.Error);
        await second.StopAsync();
    }

    private static async Task Send(ClientWebSocket ws, string text)
        => await ws.SendAsync(Encoding.UTF8.GetBytes(text), WebSocketMessageType.Text, true, default);

    private static async Task<JsonNode> Receive(ClientWebSocket ws)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buf = new byte[8192];
        var r = await ws.ReceiveAsync(buf, cts.Token);
        return JsonNode.Parse(Encoding.UTF8.GetString(buf, 0, r.Count))!;
    }
}

public class RemoteControlSettingsTests
{
    [Fact]
    public void Defaults_and_round_trip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ppp-settings-{Guid.NewGuid():N}.json");
        try
        {
            var s = new UserSettings();
            Assert.Null(s.RemoteControlEnabled);
            Assert.Equal(47820, s.EffectiveRemoteControlPort);

            s.RemoteControlEnabled = false;
            s.RemoteControlPort = 50000;
            s.Save(path);
            var loaded = UserSettings.Load(path);
            Assert.False(loaded.RemoteControlEnabled);
            Assert.Equal(50000, loaded.EffectiveRemoteControlPort);

            loaded.RemoteControlPort = 80;   // privileged / invalid → default
            Assert.Equal(47820, loaded.EffectiveRemoteControlPort);
        }
        finally { File.Delete(path); }
    }
}

public class ReadingsRemoteTests
{
    private readonly FakeSurface _s = new() { Page = CaptureTargets.Iaf };
    private CaptureControlHandler Handler() => new(_s, new InlineInvoker(), "PPP", "1.0");
    private ControlResult Run(string action, string? target = null, string? source = null)
        => Handler().Execute(new ControlCommand("1", action, target, 1, source));

    [Fact]
    public void Parses_source()
    {
        var m = ControlProtocol.Parse("""{"action":"readings.record","source":" crossing "}""");
        Assert.True(m.IsValid);
        Assert.Equal("crossing", m.Command!.Source);
        Assert.Null(ControlProtocol.Parse("""{"action":"readings.record"}""").Command!.Source);
        Assert.Equal("\"source\" must be a string.", ControlProtocol.Parse("""{"action":"readings.record","source":3}""").Error);
    }

    [Fact]
    public void Result_carries_data()
    {
        var json = ControlProtocol.Result("9", ControlResult.WithData(new System.Text.Json.Nodes.JsonObject { ["value"] = 7.5 }));
        Assert.Equal("""{"type":"result","id":"9","ok":true,"data":{"value":7.5}}""", json);
    }

    [Fact]
    public void Record_scale_by_default_returns_the_value()
    {
        _s.ScaleStatus = "live"; _s.ScaleReading = 10.6;
        var r = Run(CaptureActions.ReadingsRecord);
        Assert.True(r.Ok);
        Assert.Equal(("record.scale", "iaf"), _s.ReadingCalls.Single());
        Assert.Equal(10.6, (double)r.Data!["value"]!);
        Assert.Equal("iaf", (string?)r.Data["kind"]);
        Assert.Equal("scale", (string?)r.Data["source"]);
    }

    [Fact]
    public void Record_crossing_uses_the_crossing_and_reports_when_there_is_none()
    {
        _s.Crossing = 7.46;
        var r = Run(CaptureActions.ReadingsRecord, source: "crossing");
        Assert.True(r.Ok);
        Assert.Equal("crossing", (string?)r.Data!["source"]);
        Assert.Equal(7.46, (double)r.Data["value"]!);

        _s.Crossing = null;
        r = Run(CaptureActions.ReadingsRecord, source: "CROSSING");
        Assert.False(r.Ok);
        Assert.Equal("No crossing value right now — not recorded.", r.Error);
    }

    [Fact]
    public void Record_failures_come_back_as_errors()
    {
        _s.ScaleStatus = "off";
        Assert.Equal("Scale not live — not recorded.", Run(CaptureActions.ReadingsRecord, source: "scale").Error);
        _s.ReadingError = "IAF already recorded on this card — press N for a new card.";
        Assert.Equal(_s.ReadingError, Run(CaptureActions.ReadingsRecord).Error);
    }

    [Fact]
    public void Unknown_or_misplaced_source_is_refused()
    {
        Assert.StartsWith("Unknown source \"pen\"", Run(CaptureActions.ReadingsRecord, source: "pen").Error);
        Assert.Equal("\"readings.undo\" doesn't take \"source\".", Run(CaptureActions.ReadingsUndo, source: "scale").Error);
        Assert.Empty(_s.ReadingCalls);
    }

    [Fact]
    public void Readings_actions_need_iaf_or_max_and_never_switch_pages()
    {
        _s.Page = CaptureTargets.Response;
        var r = Run(CaptureActions.ReadingsNewCard);
        Assert.False(r.Ok);
        Assert.Contains("iaf or max", r.Error);
        Assert.Empty(_s.ReadingCalls);
        Assert.Equal(0, _s.Navigations);
    }

    [Theory]
    [InlineData(CaptureActions.ReadingsNewCard, "newCard")]
    [InlineData(CaptureActions.ReadingsDriftCorrect, "drift")]
    [InlineData(CaptureActions.ReadingsUndo, "undo")]
    public void NewCard_drift_and_undo_call_the_window(string action, string call)
    {
        _s.Page = CaptureTargets.Max;
        Assert.True(Run(action).Ok);
        Assert.Equal((call, "max"), _s.ReadingCalls.Single());

        _s.ReadingError = "Nothing to undo.";
        Assert.Equal("Nothing to undo.", Run(action).Error);
    }

    [Fact]
    public void DriftCorrect_returns_the_corrected_value()
    {
        _s.Page = CaptureTargets.Iaf;
        var r = Run(CaptureActions.ReadingsDriftCorrect);
        Assert.True(r.Ok);
        Assert.Equal(7.5,  (double)r.Data!["value"]!);
        Assert.Equal(10.6, (double)r.Data!["raw"]!);
        Assert.Equal(3.1,  (double)r.Data!["offset"]!);
        Assert.Equal("iaf", (string)r.Data!["kind"]!);
        Assert.Equal(2,    (int)r.Data!["card"]!);
    }

    [Fact]
    public void NewCard_returns_the_new_card_number()
    {
        _s.Page = CaptureTargets.Iaf;
        var r = Run(CaptureActions.ReadingsNewCard);
        Assert.True(r.Ok);
        Assert.Equal(4, (int)r.Data!["card"]!);
    }

    [Fact]
    public void Readings_actions_are_advertised()
    {
        foreach (var a in new[] { "readings.record", "readings.newCard", "readings.driftCorrect", "readings.undo" })
            Assert.Contains(a, Handler().Info.Actions);
    }
}
