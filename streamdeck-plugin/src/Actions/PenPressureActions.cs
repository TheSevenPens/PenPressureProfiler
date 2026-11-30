using System.Collections.Concurrent;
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

    private sealed class Key(string action, string context)
    {
        public string Action { get; } = action;
        public string Context { get; } = context;
        public string Target { get; set; } = DefaultTarget;
        /// <summary>What the key shows now, so unchanged state isn't re-sent.</summary>
        public (bool Connected, bool Capturing, string Target)? Shown { get; set; }
    }

    private readonly StreamDeckConnection _sd;
    private readonly AppControlClient _app;
    private readonly ConcurrentDictionary<string, Key> _keys = new();
    private readonly SemaphoreSlim _renderLock = new(1, 1);
    private readonly string? _captureOfflineImage, _clearOfflineImage;

    public PenPressureActions(StreamDeckConnection sd, AppControlClient app, string pluginDir)
    {
        _sd = sd;
        _app = app;
        _captureOfflineImage = SvgDataUri(Path.Combine(pluginDir, "imgs", "key-capture-offline.svg"));
        _clearOfflineImage   = SvgDataUri(Path.Combine(pluginDir, "imgs", "key-clear-offline.svg"));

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
                key.Target = ReadTarget(e.Settings, out bool wasSet);
                if (!wasSet) await _sd.SetSettingsAsync(ctx, new JsonObject { ["target"] = key.Target });
                key.Shown = null;
                await RenderAsync(key);
                break;
            }
            case "willDisappear" when e.Context is { } ctx:
                _keys.TryRemove(ctx, out _);
                break;

            case "didReceiveSettings" when e.Context is { } ctx && _keys.TryGetValue(ctx, out var key):
                key.Target = ReadTarget(e.Settings, out _);
                await RenderAsync(key);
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
        key.Target = ReadTarget(e.Settings, out _);

        if (!_app.IsConnected)
        {
            await _sd.ShowAlertAsync(key.Context);
            return;
        }

        var action = key.Action == CaptureUuid ? "capture.toggle" : "clear";
        var result = await _app.SendCommandAsync(action, key.Target);
        if (!result.Ok)
        {
            await _sd.LogAsync($"{action} {key.Target} failed: {result.Error}");
            await _sd.ShowAlertAsync(key.Context);
            key.Shown = null;   // repaint from the app's real state
            await RenderAsync(key);
        }
        else if (action == "clear")
        {
            await _sd.ShowOkAsync(key.Context);
        }
        // A capture key repaints when the app broadcasts its new state.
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
            bool connected = _app.IsConnected;
            bool capturing = connected && _app.State?["capturing"]?[key.Target] is JsonValue c
                             && c.TryGetValue<bool>(out var b) && b;
            var shown = (connected, capturing, key.Target);
            if (key.Shown == shown) return;
            key.Shown = shown;

            var names = Targets.TryGetValue(key.Target, out var n) ? n : (Title: key.Target, Short: key.Target);
            bool isCapture = key.Action == CaptureUuid;

            if (connected)
            {
                await _sd.SetImageAsync(key.Context, null);   // back to the manifest images
                if (isCapture) await _sd.SetStateAsync(key.Context, capturing ? 1 : 0);
                await _sd.SetTitleAsync(key.Context, names.Title);
            }
            else
            {
                if (isCapture) await _sd.SetStateAsync(key.Context, 0);
                await _sd.SetImageAsync(key.Context, isCapture ? _captureOfflineImage : _clearOfflineImage);
                await _sd.SetTitleAsync(key.Context, names.Short + "\noffline");
            }
        }
        finally { _renderLock.Release(); }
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

    private static bool IsOurs(string? action) => action is CaptureUuid or ClearUuid;

    private static string ReadTarget(JsonObject settings, out bool wasSet)
    {
        var t = (settings["target"] as JsonValue)?.ToString()?.ToLowerInvariant();
        wasSet = t is not null && Targets.ContainsKey(t);
        return wasSet ? t! : DefaultTarget;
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
