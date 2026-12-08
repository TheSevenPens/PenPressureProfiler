using System.Text.Json;
using System.Text.Json.Nodes;

namespace PenPressureProfiler.RemoteControl;

// ─────────────────────────────────────────────────────────────────────────────
// Generic remote-control protocol (no app knowledge). Copy ControlProtocol.cs,
// IControlHandler.cs and ControlServer.cs into another app, implement
// IControlHandler there, and the same Stream Deck plugin connection code works.
// Wire format: docs/remote-control-protocol.md.
// ─────────────────────────────────────────────────────────────────────────────

/// <summary>A command from a client: "do <see cref="Action"/> on <see cref="Target"/>",
/// <see cref="Steps"/> times as one update (for actions that take a count, such
/// as a dial turned several notches; 1 when the message has no "steps").
/// <see cref="Id"/> is the client's correlation id, echoed in the result.
/// <see cref="Source"/> is an optional qualifier some actions take (e.g. where
/// a recorded value comes from); null when the message has no "source".</summary>
public sealed record ControlCommand(string? Id, string Action, string? Target, int Steps = 1, string? Source = null);

/// <summary>Outcome of a command. <see cref="Error"/> is a human-readable reason
/// when <see cref="Ok"/> is false. <see cref="Data"/> is optional extra output
/// (sent as "data"), e.g. the value an action recorded.</summary>
public sealed record ControlResult(bool Ok, string? Error = null, JsonObject? Data = null)
{
    public static ControlResult Success { get; } = new(true);
    public static ControlResult Fail(string error) => new(false, error);
    public static ControlResult WithData(JsonObject data) => new(true, null, data);
}

/// <summary>Describes the app in the hello message: who it is and which
/// actions / targets it accepts.</summary>
public sealed record ControlAppInfo(
    string App,
    string Version,
    IReadOnlyList<string> Actions,
    IReadOnlyList<string> Targets);

/// <summary>Kinds of client → server message.</summary>
public enum ControlMessageKind { Command, GetState }

/// <summary>A parsed client message, or the reason it couldn't be parsed
/// (<see cref="Error"/> non-null; <see cref="Id"/> is kept when it was readable
/// so the error result can still be correlated).</summary>
public sealed record ControlMessage(ControlMessageKind Kind, string? Id, ControlCommand? Command, string? Error)
{
    public bool IsValid => Error is null;
}

/// <summary>Parses client messages and builds server messages. Pure functions,
/// no I/O, so they are easy to unit-test and reuse.</summary>
public static class ControlProtocol
{
    /// <summary>Bumped only for incompatible wire changes.</summary>
    public const int Version = 1;

    /// <summary>Largest "steps" a command may carry.</summary>
    public const int MaxSteps = 100;

    /// <summary>Parses one client message (a WebSocket text frame or the body of
    /// POST /api/command). "type" may be omitted, meaning "command".</summary>
    public static ControlMessage Parse(string json)
    {
        JsonObject? obj;
        try
        {
            obj = JsonNode.Parse(json) as JsonObject;
        }
        catch (JsonException ex)
        {
            return Invalid(null, $"Invalid JSON: {ex.Message}");
        }
        if (obj is null) return Invalid(null, "Expected a JSON object.");

        if (!TryReadId(obj, out var id)) return Invalid(null, "\"id\" must be a string or a number.");

        string type;
        if (obj["type"] is null) type = "command";
        else if (!TryGetString(obj, "type", out type!)) return Invalid(id, "\"type\" must be a string.");

        switch (type)
        {
            case "getState":
                return new ControlMessage(ControlMessageKind.GetState, id, null, null);

            case "command":
                if (!TryGetString(obj, "action", out var action) || string.IsNullOrWhiteSpace(action))
                    return Invalid(id, "Missing \"action\".");
                string? target = null;
                if (obj["target"] is not null && !TryGetString(obj, "target", out target))
                    return Invalid(id, "\"target\" must be a string.");
                int steps = 1;
                if (obj["steps"] is not null && !TryGetSteps(obj["steps"], out steps))
                    return Invalid(id, $"\"steps\" must be a whole number from 1 to {MaxSteps}.");
                string? source = null;
                if (obj["source"] is not null && !TryGetString(obj, "source", out source))
                    return Invalid(id, "\"source\" must be a string.");
                return new ControlMessage(ControlMessageKind.Command, id,
                    new ControlCommand(id, action.Trim(), string.IsNullOrWhiteSpace(target) ? null : target.Trim(), steps,
                                       string.IsNullOrWhiteSpace(source) ? null : source.Trim()), null);

            default:
                return Invalid(id, $"Unknown message type \"{type}\".");
        }
    }

    /// <summary>Sent once to each WebSocket client right after it connects.</summary>
    public static string Hello(ControlAppInfo info) => Serialize(new JsonObject
    {
        ["type"]     = "hello",
        ["protocol"] = Version,
        ["app"]      = info.App,
        ["version"]  = info.Version,
        ["actions"]  = ToArray(info.Actions),
        ["targets"]  = ToArray(info.Targets),
    });

    /// <summary>Reply to one command.</summary>
    public static string Result(string? id, ControlResult result)
    {
        var o = new JsonObject { ["type"] = "result", ["id"] = id, ["ok"] = result.Ok };
        if (result.Error is not null) o["error"] = result.Error;
        if (result.Data is not null) o["data"] = result.Data.DeepClone();
        return Serialize(o);
    }

    /// <summary>The app's state, with "type":"state" put first. The handler owns
    /// every other field.</summary>
    public static string State(JsonObject state)
    {
        var o = new JsonObject { ["type"] = "state" };
        foreach (var (key, value) in state)
            if (key != "type") o[key] = value?.DeepClone();
        return Serialize(o);
    }

    // Relaxed escaping: output is never embedded in HTML, and plain quotes keep
    // error messages readable in curl.
    private static readonly JsonSerializerOptions Compact = new()
    {
        WriteIndented = false,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };
    private static string Serialize(JsonNode node) => node.ToJsonString(Compact);

    private static JsonArray ToArray(IEnumerable<string> items)
        => new(items.Select(s => (JsonNode?)JsonValue.Create(s)).ToArray());

    private static ControlMessage Invalid(string? id, string error)
        => new(ControlMessageKind.Command, id, null, error);

    private static bool TryGetString(JsonObject obj, string name, out string? value)
    {
        value = null;
        if (obj[name] is not JsonValue v || v.GetValueKind() != JsonValueKind.String) return false;
        value = v.GetValue<string>();
        return true;
    }

    /// <summary>Reads "steps": a JSON number that is a whole number in 1…<see cref="MaxSteps"/>
    /// (3 and 3.0 are fine, 2.5 isn't).</summary>
    private static bool TryGetSteps(JsonNode? node, out int steps)
    {
        steps = 1;
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.Number) return false;
        if (!v.TryGetValue<double>(out var d) || d != Math.Floor(d) || d < 1 || d > MaxSteps) return false;
        steps = (int)d;
        return true;
    }

    /// <summary>Reads "id" as a string; numbers are accepted and kept as their
    /// JSON text. Absent / null is fine (id = null).</summary>
    private static bool TryReadId(JsonObject obj, out string? id)
    {
        id = null;
        switch (obj["id"])
        {
            case null:
                return true;
            case JsonValue v when v.GetValueKind() == JsonValueKind.String:
                id = v.GetValue<string>();
                return true;
            case JsonValue v when v.GetValueKind() == JsonValueKind.Number:
                id = v.ToJsonString();
                return true;
            default:
                return false;
        }
    }
}
