using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

namespace StreamDeckPlugin.AppLink;

// ─────────────────────────────────────────────────────────────────────────────
// Generic client for the localhost remote-control protocol
// (docs/remote-control-protocol.md). No app knowledge: reusable for any app
// that hosts the same ControlServer.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>A command's result: ok, the error when not, and any "data" the
/// app sent back (e.g. the value an action recorded).</summary>
public sealed record CommandOutcome(bool Ok, string? Error, JsonObject? Data = null);

/// <summary>
/// Keeps one WebSocket connection to the app at ws://127.0.0.1:{port}/ws,
/// reconnecting with backoff whenever it drops or the app isn't running.
/// </summary>
public sealed class AppControlClient : IAsyncDisposable
{
    private static readonly TimeSpan[] Backoff =
        [TimeSpan.FromSeconds(0.5), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(5)];

    private readonly ConcurrentDictionary<string, TaskCompletionSource<CommandOutcome>> _pending = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly CancellationTokenSource _lifetime = new();
    private CancellationTokenSource? _connectionCts;
    private ClientWebSocket? _ws;
    private Task? _loop;
    private long _nextId;

    public AppControlClient(int port) => Port = port;

    public int Port { get; private set; }

    public bool IsConnected { get; private set; }

    /// <summary>The last hello from the app (app name, version, actions, targets).</summary>
    public JsonObject? Hello { get; private set; }

    /// <summary>The last state pushed by the app.</summary>
    public JsonObject? State { get; private set; }

    /// <summary>Raised when the connection comes up (true) or drops (false).</summary>
    public event Action<bool>? ConnectionChanged;

    /// <summary>Raised for every state message.</summary>
    public event Action<JsonObject>? StateReceived;

    public void Start() => _loop ??= Task.Run(() => RunAsync(_lifetime.Token));

    /// <summary>Switches to another port and reconnects.</summary>
    public void SetPort(int port)
    {
        if (port == Port) return;
        Port = port;
        _connectionCts?.Cancel();   // the loop reconnects on the new port
    }

    /// <summary>Sends a command and waits for its result. Fails fast when not
    /// connected. <paramref name="steps"/> &gt; 1 asks the app to apply the action
    /// that many times as one change (e.g. a dial turned several notches).
    /// <paramref name="source"/> is sent as "source" when given.</summary>
    public async Task<CommandOutcome> SendCommandAsync(string action, string? target, int steps = 1, TimeSpan? timeout = null,
                                                       string? source = null)
    {
        if (!IsConnected || _ws is not { } ws) return new CommandOutcome(false, "Not connected to the app.");

        var id = Interlocked.Increment(ref _nextId).ToString();
        var tcs = new TaskCompletionSource<CommandOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try
        {
            var msg = new JsonObject { ["type"] = "command", ["id"] = id, ["action"] = action, ["target"] = target };
            if (steps > 1) msg["steps"] = steps;
            if (source is not null) msg["source"] = source;
            try { await SendAsync(ws, msg.ToJsonString()); }
            catch (Exception ex) { return new CommandOutcome(false, $"Couldn't send to the app: {ex.Message}"); }
            var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout ?? TimeSpan.FromSeconds(3)));
            return done == tcs.Task ? tcs.Task.Result : new CommandOutcome(false, "The app didn't answer in time.");
        }
        finally
        {
            _pending.TryRemove(id, out _);
        }
    }

    private async Task RunAsync(CancellationToken lifetime)
    {
        int attempt = 0;
        while (!lifetime.IsCancellationRequested)
        {
            using var conn = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            _connectionCts = conn;
            using var ws = new ClientWebSocket();
            try
            {
                using (var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(conn.Token))
                {
                    connectTimeout.CancelAfter(TimeSpan.FromSeconds(2));
                    await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{Port}/ws"), connectTimeout.Token);
                }
                _ws = ws;
                attempt = 0;
                SetConnected(true);
                await ReceiveLoopAsync(ws, conn.Token);
            }
            catch { /* app not running, closed, or port switched */ }
            finally
            {
                _ws = null;
                foreach (var p in _pending.Values) p.TrySetResult(new CommandOutcome(false, "Disconnected from the app."));
                SetConnected(false);
            }

            if (lifetime.IsCancellationRequested) break;
            // Port switch: reconnect right away; otherwise back off.
            var delay = conn.IsCancellationRequested ? TimeSpan.Zero : Backoff[Math.Min(attempt++, Backoff.Length - 1)];
            try { await Task.Delay(delay, lifetime); } catch { break; }
        }
    }

    private async Task ReceiveLoopAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        using var message = new MemoryStream();
        while (ws.State == WebSocketState.Open)
        {
            message.SetLength(0);
            ValueWebSocketReceiveResult r;
            do
            {
                r = await ws.ReceiveAsync(buffer.AsMemory(), ct);
                message.Write(buffer, 0, r.Count);
            } while (!r.EndOfMessage && r.MessageType != WebSocketMessageType.Close);
            if (r.MessageType == WebSocketMessageType.Close) return;

            JsonObject? msg;
            try { msg = JsonNode.Parse(message.ToArray()) as JsonObject; } catch { continue; }
            if (msg is null) continue;

            switch ((string?)msg["type"])
            {
                case "hello":
                    Hello = msg;
                    break;
                case "state":
                    State = msg;
                    StateReceived?.Invoke(msg);
                    break;
                case "result":
                    if ((string?)msg["id"] is { } id && _pending.TryGetValue(id, out var tcs))
                        tcs.TrySetResult(new CommandOutcome(msg["ok"]?.GetValue<bool>() == true, (string?)msg["error"],
                                                            msg["data"] as JsonObject));
                    break;
            }
        }
    }

    private void SetConnected(bool connected)
    {
        if (IsConnected == connected) return;
        IsConnected = connected;
        if (!connected) State = null;
        ConnectionChanged?.Invoke(connected);
    }

    private async Task SendAsync(ClientWebSocket ws, string json)
    {
        await _sendLock.WaitAsync();
        try { await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None); }
        finally { _sendLock.Release(); }
    }

    public async ValueTask DisposeAsync()
    {
        _lifetime.Cancel();
        if (_loop is not null) { try { await _loop; } catch { } }
        _lifetime.Dispose();
    }
}
