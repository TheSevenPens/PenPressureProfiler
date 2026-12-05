using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json.Nodes;
using StreamDeckPlugin.AppLink;
using StreamDeckPlugin.StreamDeck;

namespace StreamDeckPlugin.Actions;

// ─────────────────────────────────────────────────────────────────────────────
// PenPressureProfiler-specific Stream Deck actions. This is the only part of
// the plugin that knows the app's action and target names; copy the rest
// (StreamDeck/, AppLink/) unchanged for another app.
// ─────────────────────────────────────────────────────────────────────────────

public sealed class PenPressureActions
{
    public const string PluginUuid  = "com.thesevenpens.penpressureprofiler";
    public const string CaptureUuid = PluginUuid + ".capture";
    public const string ClearUuid   = PluginUuid + ".clear";
    public const string PageUuid    = PluginUuid + ".page";
    public const string AdjustUuid  = PluginUuid + ".adjust";
    public const string OverviewUuid = PluginUuid + ".overview";
    // READINGS: record into the current reading card (IAF on IAF, Max on Max).
    public const string RecordScaleUuid    = PluginUuid + ".record.scale";
    public const string RecordCrossingUuid = PluginUuid + ".record.crossing";
    // READINGS: start a new, empty reading card (like N in the app).
    public const string NewCardUuid        = PluginUuid + ".readings.newcard";
    // READINGS: drift-correct the last recorded value (like T in the app).
    public const string DriftUuid          = PluginUuid + ".readings.drift";

    /// <summary>The READINGS keys (Record Scale / Record Crossing / New Card / Drift Correct):
    /// no settings, follow the visible IAF / Max page, briefly show a result.</summary>
    private static bool IsRecord(string? action) => action is RecordScaleUuid or RecordCrossingUuid or NewCardUuid or DriftUuid;

    /// <summary>How long a Record key shows the value it recorded.</summary>
    private static readonly TimeSpan RecordedTitleTime = TimeSpan.FromSeconds(2);
    // Dials (Stream Deck +). Each is its own action, so any can go on any dial.
    public const string DialCenterUuid = PluginUuid + ".dial.center";
    public const string DialWidthUuid  = PluginUuid + ".dial.width";
    public const string DialBucketUuid = PluginUuid + ".dial.bucket";
    public const string DialPageUuid   = PluginUuid + ".dial.page";

    private static DialKind? DialOf(string? action) => action switch
    {
        DialCenterUuid => DialKind.Center,
        DialWidthUuid  => DialKind.Width,
        DialBucketUuid => DialKind.Bucket,
        DialPageUuid   => DialKind.Page,
        _ => null,
    };
    public const int    DefaultPort = 47820;
    private const string DefaultTarget = "iaf";

    // target → (key title when online, short name for the offline title)
    private static readonly Dictionary<string, (string Title, string Short)> Targets = new()
    {
        ["iaf"]        = ("IAF", "IAF"),
        ["max"]        = ("Max", "Max"),
        ["response"]   = ("Response", "Resp."),
        ["timeseries"] = ("Time\nSeries", "Time"),
    };

    // Adjust key: setting → (state field, title label). Only iaf / max have them.
    private static readonly Dictionary<string, (string Field, string Label)> Settings = new()
    {
        ["center"] = ("center", "Ctr"),
        ["width"]  = ("width", "Width"),
        ["bucket"] = ("bucket", "Bucket"),
    };
    private static readonly string[] AdjustTargets = ["iaf", "max"];

    // Overview key: state "overview" value → key title (the app's tab name).
    private static readonly Dictionary<string, string> OverviewTitles = new()
    {
        ["zoom"]    = "Zoom\nstrip",
        ["curve"]   = "Curve",
        ["minimap"] = "Minimap",
    };

    private sealed class Key(string action, string context)
    {
        public string Action { get; } = action;
        public string Context { get; } = context;
        public string Target { get; set; } = DefaultTarget;
        // Adjust keys only.
        public string Setting { get; set; } = "center";
        public bool Up { get; set; } = true;
        // Dials only: coarse steps (push / tap toggles; saved in the settings).
        public bool Coarse { get; set; }
        /// <summary>The dial's touch strip as last sent (JSON), so unchanged state isn't re-sent.</summary>
        public string? ShownFeedback { get; set; }
        /// <summary>Record keys: showing the recorded value until then (UTC).</summary>
        public DateTime ShowValueUntil { get; set; }
        /// <summary>What the key shows now, so unchanged state isn't re-sent.</summary>
        public (bool Connected, bool On, string Title, string Image)? Shown { get; set; }
    }

    private readonly StreamDeckConnection _sd;
    private readonly AppControlClient _app;
    private readonly ConcurrentDictionary<string, Key> _keys = new();
    private readonly SemaphoreSlim _renderLock = new(1, 1);
    private readonly Dictionary<string, string?> _images = new();

    public PenPressureActions(StreamDeckConnection sd, AppControlClient app, string pluginDir)
    {
        _sd = sd;
        _app = app;
        // Images set at runtime (offline looks, adjust direction); the rest come
        // from the manifest.
        foreach (var name in new[] { "key-capture-offline", "key-clear-offline", "key-page-offline",
                                     "key-adjust-up", "key-adjust-down", "key-adjust-up-offline", "key-adjust-down-offline",
                                     "key-overview", "key-overview-offline",
                                     "key-record-scale", "key-record-scale-offline",
                                     "key-record-crossing", "key-record-crossing-offline",
                                     "key-newcard", "key-newcard-offline",
                                     "key-drift", "key-drift-offline" })
            _images[name] = SvgDataUri(Path.Combine(pluginDir, "imgs", name + ".svg"));

        _sd.EventReceived += OnEventAsync;
        _sd.Registered    += () => _sd.GetGlobalSettingsAsync();
        _app.ConnectionChanged += connected => { _ = RenderAllAsync(); };
        _app.StateReceived     += state => { _ = RenderAllAsync(); };
    }

    private async Task OnEventAsync(StreamDeckEvent e)
    {
        switch (e.Event)
        {
            case "willAppear" when e.Context is { } ctx && IsOurs(e.Action):
            {
                var key = _keys.GetOrAdd(ctx, _ => new Key(e.Action!, ctx));
                if (!ReadSettings(key, e.Settings)) await _sd.SetSettingsAsync(ctx, ToSettings(key));
                key.Shown = null;
                key.ShownFeedback = null;
                await RenderAsync(key);
                break;
            }
            case "willDisappear" when e.Context is { } ctx:
                _keys.TryRemove(ctx, out _);
                break;

            case "didReceiveSettings" when e.Context is { } ctx && _keys.TryGetValue(ctx, out var key):
                ReadSettings(key, e.Settings);
                await RenderAsync(key);
                break;

            case "dialRotate" when e.Context is { } ctx && DialOf(e.Action) is { } dial:
                await OnDialRotateAsync(_keys.GetOrAdd(ctx, _ => new Key(e.Action!, ctx)), dial, e);
                break;

            case "dialDown" or "touchTap" when e.Context is { } ctx && DialOf(e.Action) is { } dial:
                await OnDialPushAsync(_keys.GetOrAdd(ctx, _ => new Key(e.Action!, ctx)), dial, e);
                break;

            case "keyDown" when e.Context is { } ctx && IsOurs(e.Action):
                await OnKeyDownAsync(_keys.GetOrAdd(ctx, _ => new Key(e.Action!, ctx)), e);
                break;

            case "didReceiveGlobalSettings":
                _app.SetPort(ReadPort(e.Settings["port"]) ?? DefaultPort);
                break;

            case "propertyInspectorDidAppear" when e.Context is { } ctx && e.Action is { } action:
                await SendStatusAsync(action, ctx);
                break;

            case "sendToPlugin" when e.Context is { } ctx && e.Action is { } action
                                  && IsStatusRequest(e.Payload):
                // The inspector also sends the port it just saved globally.
                if (ReadPort(e.Payload?["port"]) is { } newPort) _app.SetPort(newPort);
                await SendStatusAsync(action, ctx);
                break;
        }
    }

    private async Task OnKeyDownAsync(Key key, StreamDeckEvent e)
    {
        // keyDown carries the current settings too; trust them over our cache.
        ReadSettings(key, e.Settings);

        if (IsRecord(key.Action))
        {
            await OnRecordKeyAsync(key);
            return;
        }

        if (!_app.IsConnected)
        {
            await _sd.ShowAlertAsync(key.Context);
            return;
        }

        var action = key.Action switch
        {
            CaptureUuid => "capture.toggle",
            PageUuid    => "page.show",
            AdjustUuid  => key.Setting == "bucket"
                ? $"bucket.{(key.Up ? "increase" : "decrease")}"
                : $"range.{key.Setting}.{(key.Up ? "increase" : "decrease")}",   // range.center.* / range.width.*
            OverviewUuid => "overview.cycle",
            _           => "clear",
        };

        // Adjust and Overview keys act on whichever of IAF / Max is showing and
        // never switch pages: elsewhere they're dimmed and just alert.
        string? target = key.Target;
        if (key.Action is AdjustUuid or OverviewUuid)
        {
            if (CurrentAccumPage() is null)
            {
                await _sd.ShowAlertAsync(key.Context);
                return;
            }
            target = null;   // = the visible iaf / max page (the app checks again)
        }
        // Clear keys clear whichever capture page is showing (like the Delete
        // key) and never switch pages: elsewhere they're dimmed and just alert.
        else if (key.Action == ClearUuid)
        {
            if (CurrentCapturePage() is null)
            {
                await _sd.ShowAlertAsync(key.Context);
                return;
            }
            target = null;   // = the visible capture page (the app checks again)
        }

        var result = await _app.SendCommandAsync(action, target);
        if (!result.Ok)
        {
            await _sd.LogAsync($"{action} {target ?? "current page"} failed: {result.Error}");
            await _sd.ShowAlertAsync(key.Context);
            key.Shown = null;   // repaint from the app's real state
            await RenderAsync(key);
        }
        else if (action == "clear")
        {
            await _sd.ShowOkAsync(key.Context);
        }
        // Other keys repaint when the app broadcasts its new state.
    }

    /// <summary>Record Scale / Record Crossing: records into the current reading
    /// card on whichever of IAF / Max is showing (never switches pages). The
    /// key shows the recorded value for a moment; ⚠ when the app refuses (scale
    /// not live, no crossing, that value already on the card).</summary>
    private async Task OnRecordKeyAsync(Key key)
    {
        if (!_app.IsConnected || CurrentAccumPage() is null)
        {
            await _sd.ShowAlertAsync(key.Context);
            return;
        }
        bool newCard = key.Action == NewCardUuid;
        bool drift   = key.Action == DriftUuid;
        var source = key.Action == RecordCrossingUuid ? "crossing" : "scale";
        string what = newCard ? "readings.newCard" : drift ? "readings.driftCorrect" : $"readings.record ({source})";
        var result = newCard ? await _app.SendCommandAsync("readings.newCard", null)
                   : drift   ? await _app.SendCommandAsync("readings.driftCorrect", null)
                   :           await _app.SendCommandAsync("readings.record", null, source: source);
        if (!result.Ok)
        {
            await _sd.LogAsync($"{what} failed: {result.Error}");
            await _sd.ShowAlertAsync(key.Context);
            return;
        }

        string text = newCard ? NewCardTitle(result.Data)
                    : drift   ? RecordedTitle(result.Data, "Corrected")
                    :           RecordedTitle(result.Data);
        key.ShowValueUntil = DateTime.UtcNow + RecordedTitleTime;
        await _renderLock.WaitAsync();
        try
        {
            key.Shown = null;   // repaint normally afterwards
            await _sd.SetTitleAsync(key.Context, text);
        }
        finally { _renderLock.Release(); }
        await _sd.ShowOkAsync(key.Context);

        _ = Task.Delay(RecordedTitleTime + TimeSpan.FromMilliseconds(50)).ContinueWith(_ => RenderAsync(key));
    }

    /// <summary>"New\n#4" from a readings.newCard result ("New card" from an
    /// app that doesn't send the number).</summary>
    internal static string NewCardTitle(JsonObject? data)
        => data?["card"] is JsonValue v && v.TryGetValue<int>(out var n) ? $"New\n#{n}" : "New\ncard";

    /// <summary>"10.60" (IAF) / "412.0" (Max) from a readings.record or
    /// readings.driftCorrect result; <paramref name="fallback"/> from an app
    /// that doesn't send the value.</summary>
    internal static string RecordedTitle(JsonObject? data, string fallback = "OK")
    {
        if (data?["value"] is not JsonValue v || !v.TryGetValue<double>(out var value)) return fallback;
        bool max = (data["kind"] as JsonValue)?.ToString() == "max";
        return value.ToString(max ? "F1" : "F2", CultureInfo.InvariantCulture);
    }

    /// <summary>A dial turned: all of the event's notches go to the app as one
    /// command ("steps"). Center / width / bucket act on whichever of IAF / Max
    /// is showing and never switch pages, like the Adjust keys; elsewhere they
    /// just alert. The page dial moves to the next / previous capture page.</summary>
    private async Task OnDialRotateAsync(Key key, DialKind dial, StreamDeckEvent e)
    {
        ReadSettings(key, e.Settings);
        if (DialMath.RotateCommand(dial, e.Ticks, key.Coarse) is not { } cmd) return;

        if (!_app.IsConnected || (dial != DialKind.Page && CurrentAccumPage() is null))
        {
            await _sd.ShowAlertAsync(key.Context);
            return;
        }

        var result = await _app.SendCommandAsync(cmd.Action, null, cmd.Steps);
        if (!result.Ok)
        {
            // E.g. already at a limit. The strip repaints from the app's state.
            await _sd.LogAsync($"{cmd.Action} ×{cmd.Steps} failed: {result.Error}");
            await _sd.ShowAlertAsync(key.Context);
            key.ShownFeedback = null;
            await RenderAsync(key);
        }
        // Otherwise the strip repaints when the app broadcasts its new state.
    }

    /// <summary>Dial pushed or its strip tapped: the center dial centers on the
    /// scale's current reading (the app refuses unless the scale is live: ⚠);
    /// the width dial toggles fine / coarse steps (saved with the dial); the
    /// others do nothing.</summary>
    private async Task OnDialPushAsync(Key key, DialKind dial, StreamDeckEvent e)
    {
        ReadSettings(key, e.Settings);
        switch (DialMath.PushAction(dial))
        {
            case DialPush.ToggleCoarse:
                key.Coarse = !key.Coarse;
                await _sd.SetSettingsAsync(key.Context, ToSettings(key));
                await RenderAsync(key);
                break;

            case DialPush.Command when DialMath.PushCommand(dial) is { } action:
                if (!_app.IsConnected || CurrentAccumPage() is null)
                {
                    await _sd.ShowAlertAsync(key.Context);
                    return;
                }
                var result = await _app.SendCommandAsync(action, null);
                if (!result.Ok)
                {
                    await _sd.LogAsync($"{action} failed: {result.Error}");
                    await _sd.ShowAlertAsync(key.Context);
                }
                // On success the strip repaints from the app's new state.
                break;
        }
    }

    private async Task RenderAllAsync()
    {
        foreach (var key in _keys.Values) await RenderAsync(key);
    }

    private async Task RenderAsync(Key key)
    {
        await _renderLock.WaitAsync();
        try
        {
            if (DialOf(key.Action) is { } dial)
            {
                await RenderDialAsync(key, dial);
                return;
            }

            bool connected = _app.IsConnected;
            var state = _app.State;
            var names = Targets.TryGetValue(key.Target, out var n) ? n : (Title: key.Target, Short: key.Target);

            // "On" = state 1: capture key → its page is capturing; page key → its
            // page is the one showing (state.page is another name, e.g. "scale",
            // when the analysis area isn't visible, so no page key lights then).
            bool on = connected && key.Action switch
            {
                CaptureUuid => state?["capturing"]?[key.Target] is JsonValue c && c.TryGetValue<bool>(out var b) && b,
                PageUuid    => (state?["page"] as JsonValue)?.ToString() == key.Target,
                _           => false,
            };

            string title, image;   // image "" = manifest image
            if (IsRecord(key.Action))
            {
                // Leave the recorded value up for its moment.
                if (DateTime.UtcNow < key.ShowValueUntil) return;
                bool crossing = key.Action == RecordCrossingUuid;
                bool newCard  = key.Action == NewCardUuid;
                bool drift    = key.Action == DriftUuid;
                var page = connected ? CurrentAccumPage() : null;
                string what = crossing ? "Crossing" : "Scale";
                title = newCard
                    ? (page is not null ? "New\ncard" : $"New card\n{(connected ? "–" : "offline")}")
                    : drift
                    ? (page is not null ? $"Drift\n{Targets[page].Short}" : $"Drift\n{(connected ? "–" : "offline")}")
                    : page is not null
                        ? $"Rec {Targets[page].Short}\n{what}"
                        : $"Rec {what}\n{(connected ? "–" : "offline")}";
                var img = newCard ? "key-newcard" : drift ? "key-drift" : crossing ? "key-record-crossing" : "key-record-scale";
                image = page is null ? img + "-offline" : "";
            }
            else if (key.Action == AdjustUuid)
            {
                // The visible IAF / Max page's value; dimmed with "–" elsewhere.
                var (field, label) = Settings[key.Setting];
                var page = connected ? CurrentAccumPage() : null;
                if (page is not null)
                {
                    string value = state?["accumulator"]?[page]?[field] is JsonValue v && v.TryGetValue<double>(out var d)
                        ? d.ToString("0.##", CultureInfo.InvariantCulture) + " gf" : "";
                    title = $"{Targets[page].Short} {label}\n{value}";
                }
                else title = $"{label}\n{(connected ? "–" : "offline")}";
                image = $"key-adjust-{(key.Up ? "up" : "down")}{(page is null ? "-offline" : "")}";
            }
            else if (key.Action == OverviewUuid)
            {
                // The chart showing on the IAF / Max page; dimmed with "–" elsewhere.
                var page = connected ? CurrentAccumPage() : null;
                var tab = (state?["overview"] as JsonValue)?.ToString();
                title = page is not null
                    ? (tab is not null && OverviewTitles.TryGetValue(tab, out var t) ? t : "Chart")
                    : $"Chart\n{(connected ? "–" : "offline")}";
                image = page is null ? "key-overview-offline" : "key-overview";
            }
            else if (key.Action == ClearUuid)
            {
                // "Clear" + the visible capture page; dimmed with "–" elsewhere.
                var page = connected ? CurrentCapturePage() : null;
                title = page is not null
                    ? $"Clear\n{Targets[page].Title.Replace('\n', ' ')}"
                    : $"Clear\n{(connected ? "–" : "offline")}";
                image = page is null ? "key-clear-offline" : "";
            }
            else
            {
                title = connected ? names.Title : names.Short + "\noffline";
                image = connected ? "" : key.Action switch
                {
                    CaptureUuid => "key-capture-offline",
                    PageUuid    => "key-page-offline",
                    _           => "key-clear-offline",
                };
            }

            var shown = (connected, on, title, image);
            if (key.Shown == shown) return;
            key.Shown = shown;

            bool twoState = key.Action is CaptureUuid or PageUuid;
            await _sd.SetImageAsync(key.Context, image == "" ? null : _images.GetValueOrDefault(image));
            if (twoState) await _sd.SetStateAsync(key.Context, on ? 1 : 0);
            await _sd.SetTitleAsync(key.Context, title);
        }
        finally { _renderLock.Release(); }
    }

    /// <summary>Paints a dial's touch strip (layout $B1, or $A1 for the page
    /// dial: no bar). Call under the render lock.</summary>
    private async Task RenderDialAsync(Key key, DialKind dial)
    {
        var f = DialMath.Feedback(dial, _app.State, _app.IsConnected, key.Coarse);
        double opacity = f.Dimmed ? 0.35 : 1.0;
        var feedback = new JsonObject
        {
            ["title"] = f.Title,
            ["value"] = new JsonObject { ["value"] = f.Value, ["opacity"] = f.Dimmed ? 0.6 : 1.0 },
            ["icon"]  = new JsonObject { ["opacity"] = opacity },
        };
        if (f.Indicator is { } bar)
            feedback["indicator"] = new JsonObject { ["value"] = bar, ["opacity"] = opacity };

        var json = feedback.ToJsonString();
        if (key.ShownFeedback == json) return;
        key.ShownFeedback = json;
        await _sd.SetFeedbackAsync(key.Context, feedback);
    }

    /// <summary>Tells an open property inspector whether the app is reachable.</summary>
    private Task SendStatusAsync(string action, string context)
        => _sd.SendToPropertyInspectorAsync(action, context, new JsonObject
        {
            ["connected"] = _app.IsConnected,
            ["port"]      = _app.Port,
            ["app"]       = (string?)_app.Hello?["app"],
            ["version"]   = (string?)_app.Hello?["version"],
        });

    private static bool IsOurs(string? action)
        => action is CaptureUuid or ClearUuid or PageUuid or AdjustUuid or OverviewUuid || IsRecord(action)
           || DialOf(action) is not null;

    /// <summary>Reads a key's settings, falling back to defaults. Returns false
    /// if any value was missing/invalid (so the defaults should be saved).</summary>
    private static bool ReadSettings(Key key, JsonObject settings)
    {
        static string? Str(JsonObject s, string name) => (s[name] as JsonValue)?.ToString()?.ToLowerInvariant();

        var t = Str(settings, "target");
        bool complete;
        // Overview and READINGS keys have no settings: they follow the visible IAF / Max page.
        if (key.Action == OverviewUuid || IsRecord(key.Action)) return true;
        // Dials: just the fine / coarse choice (center / width); false if unset.
        if (DialOf(key.Action) is { } dial)
        {
            if (!DialMath.HasCoarse(dial)) return true;
            if (settings["coarse"] is JsonValue cv && cv.TryGetValue<bool>(out var coarse))
            {
                key.Coarse = coarse;
                return true;
            }
            key.Coarse = false;
            return false;
        }
        // Clear keys have no page (they clear whichever capture page is
        // showing). Keys from plugin ≤ 1.5 stored one: report incomplete so
        // willAppear re-saves the settings without it.
        if (key.Action == ClearUuid) return t is null;
        if (key.Action != AdjustUuid)
        {
            complete = t is not null && Targets.ContainsKey(t);
            key.Target = complete ? t! : DefaultTarget;
            return complete;
        }

        // Adjust keys have no page (they follow the visible IAF / Max page).
        // Keys from plugin ≤ 1.3 stored one: report incomplete so willAppear
        // re-saves the settings without it.
        complete = t is null;
        var setting = Str(settings, "setting");
        // Keys set up with plugin 1.2 (range "min" / "max") migrate to the
        // center / width model: min ± → center ±, max ± → width ±, so a set of
        // four range keys becomes the four keys the new model needs. Reported
        // as incomplete so willAppear saves the new value onto the key.
        setting = setting switch { "min" => "center", "max" => "width", _ => setting };
        if (setting is not null && Settings.ContainsKey(setting))
        {
            key.Setting = setting;
            if (Str(settings, "setting") != setting) complete = false;
        }
        else { key.Setting = "center"; complete = false; }
        var dir = Str(settings, "direction");
        if (dir is "up" or "down") key.Up = dir == "up";
        else { key.Up = true; complete = false; }
        return complete;
    }

    private static JsonObject ToSettings(Key key) => key.Action switch
    {
        AdjustUuid   => new JsonObject { ["setting"] = key.Setting, ["direction"] = key.Up ? "up" : "down" },
        OverviewUuid => new JsonObject(),
        RecordScaleUuid or RecordCrossingUuid or NewCardUuid or DriftUuid => new JsonObject(),
        DialCenterUuid or DialWidthUuid => new JsonObject { ["coarse"] = key.Coarse },
        DialBucketUuid or DialPageUuid  => new JsonObject(),
        ClearUuid    => new JsonObject(),
        _            => new JsonObject { ["target"] = key.Target },
    };

    /// <summary>The visible capture page (iaf / max / response / timeseries),
    /// or null on any other page.</summary>
    private string? CurrentCapturePage()
    {
        var page = (_app.State?["page"] as JsonValue)?.ToString();
        return page is not null && Targets.ContainsKey(page) ? page : null;
    }

    /// <summary>"iaf" / "max" when that page is showing in the app, else null.</summary>
    private string? CurrentAccumPage()
    {
        var page = (_app.State?["page"] as JsonValue)?.ToString();
        return AdjustTargets.Contains(page) ? page : null;
    }

    private static bool IsStatusRequest(JsonObject? payload) => (string?)payload?["request"] == "status";

    private static int? ReadPort(JsonNode? node)
        => node is JsonValue v && int.TryParse(v.ToString(), out var p) && p is >= 1024 and <= 65535 ? p : null;

    private static string? SvgDataUri(string path)
    {
        try { return "data:image/svg+xml;charset=utf8," + Uri.EscapeDataString(File.ReadAllText(path)); }
        catch { return null; }
    }
}
