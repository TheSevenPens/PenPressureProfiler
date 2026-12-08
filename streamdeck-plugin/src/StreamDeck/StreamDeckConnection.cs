using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace StreamDeckPlugin.StreamDeck;

// ─────────────────────────────────────────────────────────────────────────────
// Generic Stream Deck SDK (v2) plugin connection for a native (.exe) plugin.
// No app knowledge: reusable as-is by any plugin. Stream Deck starts the exe
// with  -port N -pluginUUID X -registerEvent registerPlugin -info {json}
// and the plugin talks JSON over ws://127.0.0.1:N.
// Reference: https://docs.elgato.com/streamdeck/sdk/
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>One event from Stream Deck (keyDown, willAppear, didReceiveSettings…).</summary>
public sealed record StreamDeckEvent(
    string Event,
    string? Action,
    string? Context,
    string? Device,
    JsonObject? Payload)
{
    /// <summary>payload.settings (per-action or global, depending on the event).</summary>
    public JsonObject Settings => Payload?["settings"] as JsonObject ?? new JsonObject();

    /// <summary>payload.controller on willAppear etc.: "Keypad" or "Encoder" (a dial).</summary>
    public string? Controller => (Payload?["controller"] as JsonValue)?.ToString();

    /// <summary>dialRotate: payload.ticks, notches turned since the last event
    /// (positive = clockwise). 0 for other events.</summary>
    public int Ticks => Payload?["ticks"] is JsonValue v && v.TryGetValue<int>(out var t) ? t : 0;

    /// <summary>dialRotate: payload.pressed, whether the dial was held down while turning.</summary>
    public bool Pressed => Payload?["pressed"] is JsonValue v && v.TryGetValue<bool>(out var p) && p;
}

public sealed class StreamDeckConnection : IAsyncDisposable
{
    private readonly int _port;
    private readonly string _registerEvent;
    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);

    public StreamDeckConnection(int port, string pluginUuid, string registerEvent, JsonObject? info)
    {
        _port = port;
        PluginUuid = pluginUuid;
        _registerEvent = registerEvent;
        Info = info;
    }

    /// <summary>Parses the command line Stream Deck passes to the plugin.</summary>
    public static StreamDeckConnection FromArgs(string[] args)
    {
        string? Arg(string name)
        {
            int i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }

        if (!int.TryParse(Arg("-port"), out var port) || Arg("-pluginUUID") is not { } uuid || Arg("-registerEvent") is not { } reg)
            throw new ArgumentException("Expected -port, -pluginUUID and -registerEvent (this exe is started by Stream Deck).");

        JsonObject? info = null;
        try { info = Arg("-info") is { } json ? JsonNode.Parse(json) as JsonObject : null; } catch { }
        return new StreamDeckConnection(port, uuid, reg, info);
    }

    /// <summary>The plugin's registration UUID (the context for global settings).</summary>
    public string PluginUuid { get; }

    /// <summary>The -info JSON (application, devices, colors…).</summary>
    public JsonObject? Info { get; }

    /// <summary>Raised for every event from Stream Deck, on the receive loop.
    /// Handlers should be quick; exceptions are logged and swallowed.</summary>
    public event Func<StreamDeckEvent, Task>? EventReceived;

    /// <summary>Raised once registration has been sent (a good moment to call
    /// <see cref="GetGlobalSettingsAsync"/>).</summary>
    public event Func<Task>? Registered;

    /// <summary>Connects, registers and dispatches events until Stream Deck
    /// closes the socket (it does when it quits or unloads the plugin).</summary>
    public async Task RunAsync(CancellationToken ct = default)
    {
        await _ws.ConnectAsync(new Uri($"ws://127.0.0.1:{_port}"), ct);
        await SendAsync(new JsonObject { ["event"] = _registerEvent, ["uuid"] = PluginUuid });
        if (Registered is { } reg) await reg();

        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (_ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            message.SetLength(0);
            ValueWebSocketReceiveResult r;
            do
            {
                r = await _ws.ReceiveAsync(buffer.AsMemory(), ct);
                message.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage && r.MessageType != WebSocketMessageType.Close);

            if (r.MessageType == WebSocketMessageType.Close) break;
            if (r.MessageType != WebSocketMessageType.Text) continue;

            StreamDeckEvent? ev = null;
            try
            {
                if (JsonNode.Parse(message.ToArray()) is JsonObject o && (string?)o["event"] is { } name)
                    ev = new StreamDeckEvent(name, (string?)o["action"], (string?)o["context"],
                                             (string?)o["device"], o["payload"] as JsonObject);
            }
            catch { /* ignore malformed */ }
            if (ev is null || EventReceived is not { } handler) continue;

            try { await handler(ev); }
            catch (Exception ex) { await LogAsync($"Error handling {ev.Event}: {ex}"); }
        }
    }

    // ── Commands to Stream Deck ──────────────────────────────────────────────

    public Task SetTitleAsync(string context, string? title, int? state = null)
    {
        var payload = new JsonObject { ["title"] = title, ["target"] = 0 };
        if (state is { } s) payload["state"] = s;
        return SendAsync(new JsonObject { ["event"] = "setTitle", ["context"] = context, ["payload"] = payload });
    }

    /// <summary>Sets the key image from a data URI or base64 image. Null resets
    /// it to the manifest image.</summary>
    public Task SetImageAsync(string context, string? image, int? state = null)
    {
        var payload = new JsonObject { ["target"] = 0 };
        if (image is not null) payload["image"] = image;
        if (state is { } s) payload["state"] = s;
        return SendAsync(new JsonObject { ["event"] = "setImage", ["context"] = context, ["payload"] = payload });
    }

    public Task SetStateAsync(string context, int state)
        => SendAsync(new JsonObject { ["event"] = "setState", ["context"] = context, ["payload"] = new JsonObject { ["state"] = state } });

    // ── Dials (Stream Deck +, Controllers: ["Encoder"]) ──────────────────────
    // Events: dialRotate (payload.ticks, payload.pressed), dialDown, dialUp,
    // touchTap (payload.tapPos, payload.hold). See StreamDeckEvent.Ticks / Pressed.

    /// <summary>Updates items of the dial's touch-strip layout. Each key is a
    /// layout item ("title", "icon", "value", "indicator"…); its value is the
    /// item's value, or an object of item properties ({"value":…, "opacity":…}).</summary>
    public Task SetFeedbackAsync(string context, JsonObject feedback)
        => SendAsync(new JsonObject { ["event"] = "setFeedback", ["context"] = context, ["payload"] = feedback.DeepClone() });

    /// <summary>Switches the dial's touch-strip layout ("$A1", "$B1"… or a
    /// layout JSON file path relative to the plugin).</summary>
    public Task SetFeedbackLayoutAsync(string context, string layout)
        => SendAsync(new JsonObject { ["event"] = "setFeedbackLayout", ["context"] = context, ["payload"] = new JsonObject { ["layout"] = layout } });

    /// <summary>Changes what Stream Deck says the dial does (null = keep the manifest's).</summary>
    public Task SetTriggerDescriptionAsync(string context, string? rotate = null, string? push = null,
                                           string? touch = null, string? longTouch = null)
    {
        var payload = new JsonObject();
        if (rotate is not null) payload["rotate"] = rotate;
        if (push is not null) payload["push"] = push;
        if (touch is not null) payload["touch"] = touch;
        if (longTouch is not null) payload["longTouch"] = longTouch;
        return SendAsync(new JsonObject { ["event"] = "setTriggerDescription", ["context"] = context, ["payload"] = payload });
    }

    /// <summary>Flashes the alert icon on a key or a dial's touch strip.</summary>
    public Task ShowAlertAsync(string context)
        => SendAsync(new JsonObject { ["event"] = "showAlert", ["context"] = context });

    public Task ShowOkAsync(string context)
        => SendAsync(new JsonObject { ["event"] = "showOk", ["context"] = context });

    public Task SetSettingsAsync(string context, JsonObject settings)
        => SendAsync(new JsonObject { ["event"] = "setSettings", ["context"] = context, ["payload"] = settings.DeepClone() });

    public Task GetGlobalSettingsAsync()
        => SendAsync(new JsonObject { ["event"] = "getGlobalSettings", ["context"] = PluginUuid });

    public Task SetGlobalSettingsAsync(JsonObject settings)
        => SendAsync(new JsonObject { ["event"] = "setGlobalSettings", ["context"] = PluginUuid, ["payload"] = settings.DeepClone() });

    public Task SendToPropertyInspectorAsync(string action, string context, JsonObject payload)
        => SendAsync(new JsonObject
        {
            ["event"] = "sendToPropertyInspector", ["action"] = action, ["context"] = context, ["payload"] = payload.DeepClone(),
        });

    /// <summary>Writes to the plugin's Stream Deck log
    /// (%APPDATA%\Elgato\StreamDeck\logs).</summary>
    public Task LogAsync(string message)
        => SendAsync(new JsonObject { ["event"] = "logMessage", ["payload"] = new JsonObject { ["message"] = message } });

    private async Task SendAsync(JsonObject message)
    {
        var bytes = Encoding.UTF8.GetBytes(message.ToJsonString());
        await _sendLock.WaitAsync();
        try
        {
            if (_ws.State == WebSocketState.Open)
                await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, CancellationToken.None);
        }
        catch { /* Stream Deck went away; RunAsync ends */ }
        finally { _sendLock.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (_ws.State == WebSocketState.Open)
                await _ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
        }
        catch { }
        _ws.Dispose();
    }
}
