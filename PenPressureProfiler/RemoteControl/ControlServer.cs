using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace PenPressureProfiler.RemoteControl;

public enum ControlServerStatus { Stopped, Listening, Failed }

/// <summary>
/// Generic localhost remote-control server: WebSocket at <c>/ws</c> plus a
/// tiny HTTP API (<c>GET /api</c>, <c>GET /api/state</c>,
/// <c>POST /api/command</c>). It has no app knowledge — everything app-specific
/// goes through <see cref="IControlHandler"/>.
/// </summary>
/// <remarks>
/// Built on <see cref="TcpListener"/> bound to the loopback addresses (not
/// HttpListener/http.sys), so it never needs admin rights or a URL ACL and is
/// unreachable from other machines. Requests whose Host isn't a loopback name
/// (DNS rebinding) or that carry a non-local Origin header (a web page in a
/// browser) are refused, so a website can't drive the app.
/// </remarks>
public sealed class ControlServer : IAsyncDisposable
{
    private const int MaxHeaderBytes  = 16 * 1024;
    private const int MaxMessageBytes = 64 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly IControlHandler _handler;
    private readonly List<TcpListener> _listeners = [];
    private readonly ConcurrentDictionary<ClientConnection, byte> _clients = new();
    private CancellationTokenSource? _cts;
    private string? _lastStateJson;
    private readonly object _stateLock = new();

    public ControlServer(IControlHandler handler, int port)
    {
        _handler = handler;
        Port = port;
    }

    /// <summary>The port in use (the one actually bound, when constructed with 0).</summary>
    public int Port { get; private set; }

    public ControlServerStatus Status { get; private set; } = ControlServerStatus.Stopped;

    /// <summary>Why <see cref="Start"/> failed (e.g. port in use), else null.</summary>
    public string? Error { get; private set; }

    public int ClientCount => _clients.Count;

    /// <summary>Starts listening. Never throws for bind failures: returns false
    /// and sets <see cref="Status"/> = Failed with <see cref="Error"/>.</summary>
    public bool Start()
    {
        if (Status == ControlServerStatus.Listening) return true;
        Error = null;
        try
        {
            var v4 = new TcpListener(IPAddress.Loopback, Port) { ExclusiveAddressUse = true };
            v4.Start();
            _listeners.Add(v4);
            Port = ((IPEndPoint)v4.LocalEndpoint).Port;
        }
        catch (SocketException ex)
        {
            StopListeners();
            Status = ControlServerStatus.Failed;
            Error = ex.SocketErrorCode is SocketError.AddressAlreadyInUse or SocketError.AccessDenied
                ? $"Port {Port} is already in use by another program."
                : $"Couldn't listen on port {Port}: {ex.Message}";
            return false;
        }

        // IPv6 loopback too, so "localhost" works whichever address a client
        // resolves first. Optional: IPv4 alone is enough.
        try
        {
            var v6 = new TcpListener(IPAddress.IPv6Loopback, Port) { ExclusiveAddressUse = true };
            v6.Start();
            _listeners.Add(v6);
        }
        catch (SocketException) { }

        _cts = new CancellationTokenSource();
        foreach (var l in _listeners) _ = AcceptLoopAsync(l, _cts.Token);
        _handler.StateChanged += OnHandlerStateChanged;
        Status = ControlServerStatus.Listening;
        return true;
    }

    public async Task StopAsync()
    {
        if (Status != ControlServerStatus.Listening) { Status = ControlServerStatus.Stopped; return; }
        _handler.StateChanged -= OnHandlerStateChanged;
        _cts?.Cancel();
        StopListeners();
        foreach (var c in _clients.Keys) await c.CloseAsync();
        _clients.Clear();
        _cts?.Dispose();
        _cts = null;
        lock (_stateLock) _lastStateJson = null;
        Status = ControlServerStatus.Stopped;
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private void StopListeners()
    {
        foreach (var l in _listeners)
            try { l.Stop(); } catch { /* already closed */ }
        _listeners.Clear();
    }

    // ── Accept / dispatch ────────────────────────────────────────────────────

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(ct); }
            catch { return; }   // listener stopped
            _ = HandleConnectionAsync(client, ct);
        }
    }

    private async Task HandleConnectionAsync(TcpClient client, CancellationToken ct)
    {
        using var _ = client;
        client.NoDelay = true;
        var stream = client.GetStream();
        try
        {
            HttpRequest? req;
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct))
            {
                timeout.CancelAfter(RequestTimeout);
                req = await HttpRequest.ReadAsync(stream, timeout.Token);
            }
            if (req is null) return;

            if (!IsLoopbackHost(req.Header("host")))
            {
                await WriteJsonAsync(stream, 403, "Forbidden", ErrorJson("Host must be localhost."), ct);
                return;
            }
            if (req.Header("origin") is { } origin && !IsLoopbackOrigin(origin))
            {
                await WriteJsonAsync(stream, 403, "Forbidden", ErrorJson("Cross-origin requests are not allowed."), ct);
                return;
            }

            var path = req.Path.Split('?')[0].TrimEnd('/');
            switch (req.Method, path)
            {
                case ("GET", "/ws"):
                    await HandleWebSocketAsync(stream, req, ct);
                    break;
                case ("GET", "" or "/api"):
                    await WriteJsonAsync(stream, 200, "OK", ControlProtocol.Hello(_handler.Info), ct);
                    break;
                case ("GET", "/api/state"):
                    await WriteJsonAsync(stream, 200, "OK", ControlProtocol.State(await _handler.GetStateAsync()), ct);
                    break;
                case ("POST", "/api/command"):
                    await HandleHttpCommandAsync(stream, req, ct);
                    break;
                case (_, "/ws" or "" or "/api" or "/api/state" or "/api/command"):
                    await WriteJsonAsync(stream, 405, "Method Not Allowed", ErrorJson("Method not allowed."), ct);
                    break;
                default:
                    await WriteJsonAsync(stream, 404, "Not Found", ErrorJson("Not found."), ct);
                    break;
            }
        }
        catch (Exception) when (ct.IsCancellationRequested) { }
        catch (Exception) { /* client went away or sent garbage: drop it */ }
    }

    private async Task HandleHttpCommandAsync(Stream stream, HttpRequest req, CancellationToken ct)
    {
        var msg = ControlProtocol.Parse(Encoding.UTF8.GetString(req.Body));
        if (!msg.IsValid)
        {
            await WriteJsonAsync(stream, 400, "Bad Request", ControlProtocol.Result(msg.Id, ControlResult.Fail(msg.Error!)), ct);
            return;
        }
        if (msg.Kind == ControlMessageKind.GetState)
        {
            await WriteJsonAsync(stream, 200, "OK", ControlProtocol.State(await _handler.GetStateAsync()), ct);
            return;
        }
        var result = await ExecuteSafeAsync(msg.Command!);
        await WriteJsonAsync(stream, result.Ok ? 200 : 409, result.Ok ? "OK" : "Conflict",
            ControlProtocol.Result(msg.Id, result), ct);
    }

    private async Task<ControlResult> ExecuteSafeAsync(ControlCommand command)
    {
        try { return await _handler.ExecuteAsync(command); }
        catch (Exception ex) { return ControlResult.Fail($"Command failed: {ex.Message}"); }
    }

    // ── WebSocket ────────────────────────────────────────────────────────────

    private async Task HandleWebSocketAsync(NetworkStream stream, HttpRequest req, CancellationToken ct)
    {
        var key = req.Header("sec-websocket-key");
        bool upgrade = req.Header("upgrade")?.Equals("websocket", StringComparison.OrdinalIgnoreCase) == true;
        if (!upgrade || string.IsNullOrWhiteSpace(key) || req.Header("sec-websocket-version") != "13")
        {
            await WriteJsonAsync(stream, 400, "Bad Request", ErrorJson("Expected a WebSocket upgrade (version 13)."), ct);
            return;
        }

        var accept = Convert.ToBase64String(SHA1.HashData(
            Encoding.ASCII.GetBytes(key.Trim() + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        var handshake = "HTTP/1.1 101 Switching Protocols\r\n" +
                        "Upgrade: websocket\r\n" +
                        "Connection: Upgrade\r\n" +
                        $"Sec-WebSocket-Accept: {accept}\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(handshake), ct);

        using var ws = WebSocket.CreateFromStream(stream, new WebSocketCreationOptions
        {
            IsServer = true,
            KeepAliveInterval = TimeSpan.FromSeconds(20),
        });
        var conn = new ClientConnection(ws);
        _clients.TryAdd(conn, 0);
        try
        {
            await conn.SendAsync(ControlProtocol.Hello(_handler.Info));
            await conn.SendAsync(ControlProtocol.State(await _handler.GetStateAsync()));

            var buffer = new byte[MaxMessageBytes];
            while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
            {
                int count = 0;
                ValueWebSocketReceiveResult r;
                do
                {
                    if (count >= buffer.Length)
                    {
                        await ws.CloseAsync(WebSocketCloseStatus.MessageTooBig, "Message too big", ct);
                        return;
                    }
                    r = await ws.ReceiveAsync(buffer.AsMemory(count), ct);
                    count += r.Count;
                } while (!r.EndOfMessage && r.MessageType != WebSocketMessageType.Close);

                if (r.MessageType == WebSocketMessageType.Close)
                {
                    await conn.CloseAsync();
                    return;
                }
                if (r.MessageType != WebSocketMessageType.Text) continue;

                // Handle in order, one message at a time per client.
                await conn.SendAsync(await HandleMessageAsync(Encoding.UTF8.GetString(buffer, 0, count)));
            }
        }
        finally
        {
            _clients.TryRemove(conn, out _);
        }
    }

    private async Task<string> HandleMessageAsync(string text)
    {
        var msg = ControlProtocol.Parse(text);
        if (!msg.IsValid) return ControlProtocol.Result(msg.Id, ControlResult.Fail(msg.Error!));
        if (msg.Kind == ControlMessageKind.GetState) return ControlProtocol.State(await _handler.GetStateAsync());
        return ControlProtocol.Result(msg.Id, await ExecuteSafeAsync(msg.Command!));
    }

    private void OnHandlerStateChanged(object? sender, JsonObject state)
    {
        var json = ControlProtocol.State(state);
        lock (_stateLock)
        {
            if (json == _lastStateJson) return;
            _lastStateJson = json;
        }
        foreach (var c in _clients.Keys) _ = c.SendAsync(json);
    }

    /// <summary>One WebSocket client. Sends are serialized: a WebSocket allows
    /// only one outstanding send, and results and broadcasts can overlap.</summary>
    private sealed class ClientConnection(WebSocket ws)
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        public async Task SendAsync(string json)
        {
            await _sendLock.WaitAsync();
            try
            {
                if (ws.State == WebSocketState.Open)
                    await ws.SendAsync(Encoding.UTF8.GetBytes(json), WebSocketMessageType.Text, true, CancellationToken.None);
            }
            catch { /* client gone; the receive loop cleans up */ }
            finally { _sendLock.Release(); }
        }

        public async Task CloseAsync()
        {
            try
            {
                using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                if (ws.State is WebSocketState.Open or WebSocketState.CloseReceived)
                    await ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Bye", cts.Token);
            }
            catch { ws.Abort(); }
        }
    }

    // ── HTTP helpers ─────────────────────────────────────────────────────────

    private static string ErrorJson(string message) => new JsonObject { ["error"] = message }.ToJsonString();

    private static async Task WriteJsonAsync(Stream stream, int code, string reason, string json, CancellationToken ct)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var head = $"HTTP/1.1 {code} {reason}\r\n" +
                   "Content-Type: application/json; charset=utf-8\r\n" +
                   $"Content-Length: {body.Length}\r\n" +
                   "Cache-Control: no-store\r\n" +
                   "Connection: close\r\n\r\n";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    /// <summary>True for "localhost", "127.0.0.1", "[::1]" with or without a port.</summary>
    public static bool IsLoopbackHost(string? host)
    {
        if (string.IsNullOrWhiteSpace(host)) return false;
        host = host.Trim();
        string name;
        if (host.StartsWith('['))
        {
            int end = host.IndexOf(']');
            if (end < 0) return false;
            name = host[1..end];
        }
        else
        {
            int colon = host.LastIndexOf(':');
            name = colon >= 0 ? host[..colon] : host;
        }
        if (name.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return true;
        return IPAddress.TryParse(name, out var ip) && IPAddress.IsLoopback(ip);
    }

    public static bool IsLoopbackOrigin(string origin)
        => Uri.TryCreate(origin, UriKind.Absolute, out var uri) && IsLoopbackHost(uri.Authority);

    /// <summary>Just enough HTTP/1.1 request parsing for this API: request line,
    /// headers, and a Content-Length body. No chunked bodies, no keep-alive.</summary>
    private sealed class HttpRequest
    {
        public required string Method { get; init; }
        public required string Path { get; init; }
        public required Dictionary<string, string> Headers { get; init; }
        public byte[] Body { get; init; } = [];

        public string? Header(string name) => Headers.TryGetValue(name, out var v) ? v : null;

        public static async Task<HttpRequest?> ReadAsync(Stream stream, CancellationToken ct)
        {
            var buf = new byte[MaxHeaderBytes];
            int len = 0, headerEnd = -1;
            while (headerEnd < 0)
            {
                if (len == buf.Length) return null;   // headers too large
                int n = await stream.ReadAsync(buf.AsMemory(len), ct);
                if (n == 0) return null;
                int searchFrom = Math.Max(0, len - 3);
                len += n;
                headerEnd = buf.AsSpan(searchFrom, len - searchFrom).IndexOf("\r\n\r\n"u8);
                if (headerEnd >= 0) headerEnd += searchFrom;
            }

            var lines = Encoding.ASCII.GetString(buf, 0, headerEnd).Split("\r\n");
            var parts = lines[0].Split(' ');
            if (parts.Length < 3) return null;

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon > 0) headers[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }

            byte[] body = [];
            if (headers.TryGetValue("content-length", out var cl) && int.TryParse(cl, out var bodyLen) && bodyLen > 0)
            {
                if (bodyLen > MaxMessageBytes) return null;
                body = new byte[bodyLen];
                int have = Math.Min(len - (headerEnd + 4), bodyLen);
                Array.Copy(buf, headerEnd + 4, body, 0, have);
                while (have < bodyLen)
                {
                    int n = await stream.ReadAsync(body.AsMemory(have), ct);
                    if (n == 0) return null;
                    have += n;
                }
            }

            return new HttpRequest { Method = parts[0].ToUpperInvariant(), Path = parts[1], Headers = headers, Body = body };
        }
    }
}
