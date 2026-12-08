using System.Text.Json.Nodes;

namespace PenPressureProfiler.RemoteControl;

// ─────────────────────────────────────────────────────────────────────────────
// PenPressureProfiler-specific side of remote control. Maps protocol actions
// onto the capture pages through ICaptureSurface (implemented by MainWindow in
// MainWindow.RemoteControl.cs), so the routing logic is testable without UI.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>Pages that remote commands can target (protocol "target" values).</summary>
public static class CaptureTargets
{
    public const string Iaf        = "iaf";
    public const string Max        = "max";
    public const string Response   = "response";
    public const string TimeSeries = "timeseries";

    public static readonly IReadOnlyList<string> All = [Iaf, Max, Response, TimeSeries];

    /// <summary>For "clear" and the iaf / max-only actions: the visible page
    /// (same as omitting the target).</summary>
    public const string Current = "current";
}

/// <summary>Protocol "action" values.</summary>
public static class CaptureActions
{
    public const string Toggle = "capture.toggle";
    public const string Start  = "capture.start";
    public const string Stop   = "capture.stop";
    public const string Clear  = "clear";
    public const string ShowPage = "page.show";

    // Accumulator settings (iaf / max only). One UI step per command: the
    // center / width spinner's increment, or the next bucket size in the picker.
    public const string CenterUp       = "range.center.increase";
    public const string CenterDown     = "range.center.decrease";
    public const string WidthUp        = "range.width.increase";
    public const string WidthDown      = "range.width.decrease";
    public const string BucketUp       = "bucket.increase";
    public const string BucketDown     = "bucket.decrease";

    // Set the center to the scale's current reading (iaf / max; only while the
    // scale is live, i.e. reading and receiving data).
    public const string CenterToReading = "range.center.toReading";

    // Range overview chart (iaf / max): next tab, Zoom strip → Curve → Minimap → …
    public const string OverviewCycle  = "overview.cycle";

    // Next / previous main navigation tab (iaf → max → response → timeseries →
    // scale → tablet → iaf), from whichever page is showing. No target.
    public const string PageNext     = "page.next";
    public const string PagePrevious = "page.previous";

    // READINGS cards (iaf / max). readings.record takes "source": "scale"
    // (default: the live reading, scale must be live) or "crossing" (the range
    // overview's 50% crossing, when it shows one). It answers with
    // "data": {"value", "kind", "source", "card"}.
    public const string ReadingsRecord       = "readings.record";
    public const string ReadingsNewCard      = "readings.newCard";
    public const string ReadingsDriftCorrect = "readings.driftCorrect";
    public const string ReadingsUndo         = "readings.undo";

    public static readonly IReadOnlyList<string> All =
        [Toggle, Start, Stop, Clear, ShowPage, CenterUp, CenterDown, WidthUp, WidthDown, BucketUp, BucketDown, OverviewCycle,
         PageNext, PagePrevious, CenterToReading, ReadingsRecord, ReadingsNewCard, ReadingsDriftCorrect, ReadingsUndo];

    /// <summary>"source" values for <see cref="ReadingsRecord"/>.</summary>
    public static readonly IReadOnlyList<string> RecordSources = ["scale", "crossing"];

    public static bool IsReadingsAction(string action)
        => action is ReadingsRecord or ReadingsNewCard or ReadingsDriftCorrect or ReadingsUndo;

    /// <summary>Actions that take a "steps" count (&gt; 1 is refused on the others).</summary>
    public static bool TakesSteps(string action)
        => AccumulatorAdjustment(action) is not null || action is PageNext or PagePrevious;

    /// <summary>The main navigation tabs page.next / page.previous cycle
    /// through, in the app's order. About and settings (after tablet in the
    /// strip) are left out.</summary>
    public static readonly IReadOnlyList<string> NavPages =
        [CaptureTargets.Iaf, CaptureTargets.Max, CaptureTargets.Response, CaptureTargets.TimeSeries, "scale", "tablet"];

    /// <summary>The tab <paramref name="delta"/> tabs away from
    /// <paramref name="currentPage"/> in <see cref="NavPages"/> order, wrapping
    /// around. From another page (about, settings, which come after tablet in
    /// the app's navigation) +1 is iaf and −1 is tablet.</summary>
    public static string StepPage(string currentPage, int delta)
    {
        var pages = NavPages;
        int n = pages.Count;
        int i = -1;
        for (int k = 0; k < n; k++) if (pages[k] == currentPage) i = k;
        // Off the cycled tabs, stand "between" tablet and iaf.
        int next = i >= 0 ? i + delta : (delta > 0 ? delta - 1 : n + delta);
        return pages[((next % n) + n) % n];
    }

    /// <summary>Actions that only make sense on iaf / max and may omit the
    /// target (= the visible iaf / max page).</summary>
    public static bool IsAccumulatorPageAction(string action)
        => AccumulatorAdjustment(action) is not null || action is OverviewCycle or CenterToReading || IsReadingsAction(action);

    /// <summary>For an accumulator-setting action: which setting and which way.</summary>
    public static (AccumulatorSetting Setting, int Direction)? AccumulatorAdjustment(string action) => action switch
    {
        CenterUp     => (AccumulatorSetting.Center, +1),
        CenterDown   => (AccumulatorSetting.Center, -1),
        WidthUp      => (AccumulatorSetting.Width, +1),
        WidthDown    => (AccumulatorSetting.Width, -1),
        BucketUp     => (AccumulatorSetting.BucketSize, +1),
        BucketDown   => (AccumulatorSetting.BucketSize, -1),
        _ => null,
    };
}

public enum AccumulatorSetting { Center, Width, BucketSize }

/// <summary>An accumulator page's range as set (center, width), the resulting
/// min / max (cut off at 0 gf) and the bucket size, all in gf, plus the
/// controls' limits when known.</summary>
public sealed record AccumulatorConfig(double Center, double Width, double Min, double Max, double Bucket,
                                       AccumulatorLimits? Limits = null);

/// <summary>What the center / width spinners and the bucket picker allow on one
/// accumulator page (gf). <see cref="Buckets"/> is smallest first.</summary>
public sealed record AccumulatorLimits(double CenterMin, double CenterMax, double WidthMin, double WidthMax,
                                       IReadOnlyList<double> Buckets);

/// <summary>
/// What the handler needs from the window. All members are called on the UI
/// thread. Capture state is not per page: iaf / max share the accumulator
/// (it accumulates into whichever of them is showing) and response / time
/// series share the stability capture, so <see cref="IsCapturing"/> answers
/// "is the capture that feeds this page running for it".
/// </summary>
public interface ICaptureSurface
{
    /// <summary>The visible page: a <see cref="CaptureTargets"/> value, or
    /// another page name ("scale", "tablet", "about", "settings").</summary>
    string CurrentPage { get; }

    bool IsCapturing(string target);

    /// <summary>Navigates to a page: a capture page, or "scale" / "tablet"
    /// (page.next / page.previous). Unknown names are ignored.</summary>
    void ShowPage(string target);

    /// <summary>Presses the visible page's Start/Stop button, exactly as the
    /// Space hotkey does. False if it is disabled or there is none.</summary>
    bool PressCaptureToggle();

    /// <summary>Presses the visible page's Clear button, exactly as the
    /// Delete hotkey does. False if it is disabled or there is none.</summary>
    bool PressClear();

    /// <summary>The range and bucket size of an accumulator page (iaf / max);
    /// null for other targets. Each page keeps its own.</summary>
    AccumulatorConfig? GetAccumulatorConfig(string target);

    /// <summary>Moves one accumulator setting of the visible page by
    /// |<paramref name="steps"/>| UI steps (sign = direction), through the same
    /// path as the UI controls and as a single change. Stops at the limit; only
    /// a setting already at its limit is an error. Returns an error message, or
    /// null on success.</summary>
    string? AdjustAccumulator(AccumulatorSetting setting, int steps);

    /// <summary>Sets the visible accumulator page's center to the scale's
    /// current reading (clamped to the limits, through the Center spinner like
    /// the UI). Only while the scale is live: reading, no error, and a reading
    /// within <see cref="Model.ScaleHealth.DataTimeout"/> (the green dot).
    /// Returns an error message, or null on success.</summary>
    string? CenterOnScaleReading();

    /// <summary>The scale connection, as the navigation's dot shows it: "live",
    /// "nodata" (reading, but nothing arriving) or "off".</summary>
    string ScaleStatus { get; }

    /// <summary>The iaf / max range overview tab: "zoom", "curve" or "minimap".
    /// One setting, shared by both pages.</summary>
    string RangeOverviewTab { get; }

    /// <summary>Switches the range overview to its next tab, as clicking it
    /// would (saved, and shown on both pages). Returns an error message, or
    /// null on success.</summary>
    string? CycleRangeOverview();

    /// <summary>Records into the visible page's current READINGS card (IAF on
    /// iaf, Max on max), from the live scale reading or the range overview's
    /// 50% crossing, exactly as Enter / Shift+Enter do. Returns the stored
    /// value and kind ("iaf" / "max"), or an error message.</summary>
    (string? Error, double? Value, string? Kind, int? Card) RecordReading(bool crossing);

    /// <summary>READINGS: new card (N), drift-correct (T), undo (Ctrl+Z). Error or null.</summary>
    /// <summary>Card = the new card's number (#n) on success.</summary>
    (string? Error, int? Card) NewReadingCard();
    /// <summary>On success: the corrected value, the value as recorded, the
    /// subtracted scale reading, its kind ("iaf" / "max") and card number.</summary>
    (string? Error, double? Value, double? Raw, double? Offset, string? Kind, int? Card) DriftCorrectReading();
    string? UndoReading();

    /// <summary>The iaf / max charts' "Min count" filter (0–20): counts below it
    /// are hidden in the range overview (the table shows all). Shared by both pages.</summary>
    int AccumulatorMinCount { get; }

    /// <summary>Raised (on the UI thread) after capture start/stop, a page change,
    /// an accumulator setting change or a range overview tab change.</summary>
    event EventHandler? StateChanged;
}

/// <summary>Runs work on the UI thread.</summary>
public interface IUiInvoker
{
    Task<T> InvokeAsync<T>(Func<T> work);
}

public sealed class CaptureControlHandler : IControlHandler
{
    private readonly ICaptureSurface _surface;
    private readonly IUiInvoker _ui;

    public CaptureControlHandler(ICaptureSurface surface, IUiInvoker ui, string appName, string version)
    {
        _surface = surface;
        _ui = ui;
        Info = new ControlAppInfo(appName, version, CaptureActions.All, CaptureTargets.All);
        _surface.StateChanged += (_, _) => StateChanged?.Invoke(this, BuildState());
    }

    public ControlAppInfo Info { get; }

    public event EventHandler<JsonObject>? StateChanged;

    public Task<ControlResult> ExecuteAsync(ControlCommand command) => _ui.InvokeAsync(() => Execute(command));

    public Task<JsonObject> GetStateAsync() => _ui.InvokeAsync(BuildState);

    /// <summary>Validates and runs a command. Call on the UI thread.</summary>
    public ControlResult Execute(ControlCommand command)
    {
        var action = command.Action;
        if (!CaptureActions.All.Contains(action))
            return ControlResult.Fail($"Unknown action \"{action}\". Expected one of: {string.Join(", ", CaptureActions.All)}.");

        if (command.Steps < 1)
            return ControlResult.Fail("\"steps\" must be at least 1.");
        if (command.Steps > 1 && !CaptureActions.TakesSteps(action))
            return ControlResult.Fail($"\"{action}\" doesn't take \"steps\".");
        var source = command.Source?.ToLowerInvariant();
        if (source is not null && action != CaptureActions.ReadingsRecord)
            return ControlResult.Fail($"\"{action}\" doesn't take \"source\".");
        if (source is not null && !CaptureActions.RecordSources.Contains(source))
            return ControlResult.Fail($"Unknown source \"{command.Source}\". Expected one of: {string.Join(", ", CaptureActions.RecordSources)}.");

        var adjust = CaptureActions.AccumulatorAdjustment(action);
        bool accumPageOnly = CaptureActions.IsAccumulatorPageAction(action);
        var target = command.Target?.ToLowerInvariant();

        // Next / previous page: relative to whichever page is showing; no target.
        if (action is CaptureActions.PageNext or CaptureActions.PagePrevious)
        {
            if (target is not (null or CaptureTargets.Current))
                return ControlResult.Fail($"\"{action}\" takes no target (it moves from the page that is showing).");
            int delta = action == CaptureActions.PageNext ? command.Steps : -command.Steps;
            var to = CaptureActions.StepPage(_surface.CurrentPage, delta);
            if (_surface.CurrentPage != to) _surface.ShowPage(to);
            return _surface.CurrentPage == to ? ControlResult.Success
                : ControlResult.Fail($"Couldn't switch to the {to} page.");
        }

        // Accumulator settings / overview may omit the target (or say "current"):
        // they then act on whichever of iaf / max is showing, and never switch pages.
        if (accumPageOnly && target is null or CaptureTargets.Current)
        {
            var page = _surface.CurrentPage;
            if (page is not (CaptureTargets.Iaf or CaptureTargets.Max))
                return ControlResult.Fail($"\"{action}\" needs the iaf or max page to be showing (the {page} page is).");
            target = page;
        }

        // "clear" may also omit the target (or say "current"): it then clears
        // whichever capture page is showing, like the Delete key, and never
        // switches pages.
        if (action == CaptureActions.Clear && target is null or CaptureTargets.Current)
        {
            var page = _surface.CurrentPage;
            if (!CaptureTargets.All.Contains(page))
                return ControlResult.Fail($"\"clear\" needs a capture page (iaf, max, response or time series) to be showing (the {page} page is).");
            target = page;
        }

        if (target is null)
            return ControlResult.Fail($"Missing \"target\". Expected one of: {string.Join(", ", CaptureTargets.All)}.");
        if (!CaptureTargets.All.Contains(target))
            return ControlResult.Fail($"Unknown target \"{command.Target}\". Expected one of: {string.Join(", ", CaptureTargets.All)}.");

        if (accumPageOnly && target is not (CaptureTargets.Iaf or CaptureTargets.Max))
            return ControlResult.Fail($"\"{action}\" applies only to the iaf and max pages.");

        // Read before navigating: going from max to iaf carries a running
        // accumulator over to iaf, which would flip what "toggle" means.
        bool wasCapturing = _surface.IsCapturing(target);

        if (_surface.CurrentPage != target) _surface.ShowPage(target);
        if (_surface.CurrentPage != target)
            return ControlResult.Fail($"Couldn't switch to the {target} page.");

        if (action == CaptureActions.ShowPage) return ControlResult.Success;   // navigation above is the whole job

        if (adjust is { } a)
            return _surface.AdjustAccumulator(a.Setting, a.Direction * command.Steps) is { } error
                ? ControlResult.Fail(error) : ControlResult.Success;

        if (action == CaptureActions.CenterToReading)
            return _surface.CenterOnScaleReading() is { } readingError
                ? ControlResult.Fail(readingError) : ControlResult.Success;

        switch (action)
        {
            case CaptureActions.ReadingsRecord:
            {
                bool crossing = source == "crossing";
                var (error, value, kind, card) = _surface.RecordReading(crossing);
                if (error is not null) return ControlResult.Fail(error);
                return ControlResult.WithData(new JsonObject
                {
                    ["value"] = value, ["kind"] = kind,
                    ["source"] = crossing ? "crossing" : "scale", ["card"] = card,
                });
            }
            case CaptureActions.ReadingsNewCard:
            {
                var (error, card) = _surface.NewReadingCard();
                return error is not null ? ControlResult.Fail(error)
                                         : ControlResult.WithData(new JsonObject { ["card"] = card });
            }
            case CaptureActions.ReadingsDriftCorrect:
            {
                var (error, value, raw, offset, kind, card) = _surface.DriftCorrectReading();
                if (error is not null) return ControlResult.Fail(error);
                return ControlResult.WithData(new JsonObject
                {
                    ["value"] = value, ["raw"] = raw, ["offset"] = offset, ["kind"] = kind, ["card"] = card,
                });
            }
            case CaptureActions.ReadingsUndo:
                return _surface.UndoReading() is { } e3 ? ControlResult.Fail(e3) : ControlResult.Success;
        }

        if (action == CaptureActions.OverviewCycle)
            return _surface.CycleRangeOverview() is { } cycleError
                ? ControlResult.Fail(cycleError) : ControlResult.Success;

        if (action == CaptureActions.Clear)
            return _surface.PressClear() ? ControlResult.Success
                : ControlResult.Fail($"Clear is unavailable on the {target} page right now.");

        bool want = action switch
        {
            CaptureActions.Start => true,
            CaptureActions.Stop  => false,
            _                    => !wasCapturing,   // toggle
        };
        if (_surface.IsCapturing(target) == want) return ControlResult.Success;

        if (!_surface.PressCaptureToggle())
            return ControlResult.Fail($"Start/Stop is unavailable on the {target} page right now.");
        return _surface.IsCapturing(target) == want
            ? ControlResult.Success
            : ControlResult.Fail($"Capture on the {target} page didn't {(want ? "start" : "stop")}.");
    }

    /// <summary>{"page": "...", "capturing": {"iaf": bool, ...},
    /// "accumulator": {"iaf": {"center","width","min","max","bucket",
    ///   "limits": {"centerMin","centerMax","widthMin","widthMax","buckets": [..]}}, "max": {...}},
    /// "overview": "zoom" | "curve" | "minimap", "minCount": 0–20,
    /// "scale": "live" | "nodata" | "off"}. Call on the UI thread.</summary>
    public JsonObject BuildState()
    {
        var capturing = new JsonObject();
        var accumulator = new JsonObject();
        foreach (var t in CaptureTargets.All)
        {
            capturing[t] = _surface.IsCapturing(t);
            if (_surface.GetAccumulatorConfig(t) is { } c)
            {
                var entry = new JsonObject
                {
                    ["center"] = c.Center, ["width"] = c.Width,
                    ["min"] = c.Min, ["max"] = c.Max, ["bucket"] = c.Bucket,
                };
                if (c.Limits is { } l)
                    entry["limits"] = new JsonObject
                    {
                        ["centerMin"] = l.CenterMin, ["centerMax"] = l.CenterMax,
                        ["widthMin"] = l.WidthMin, ["widthMax"] = l.WidthMax,
                        ["buckets"] = new JsonArray(l.Buckets.Select(b => (JsonNode?)JsonValue.Create(b)).ToArray()),
                    };
                accumulator[t] = entry;
            }
        }
        return new JsonObject
        {
            ["page"] = _surface.CurrentPage,
            ["capturing"] = capturing,
            ["accumulator"] = accumulator,
            ["overview"] = _surface.RangeOverviewTab,
            ["minCount"] = _surface.AccumulatorMinCount,
            ["scale"] = _surface.ScaleStatus,
        };
    }
}
