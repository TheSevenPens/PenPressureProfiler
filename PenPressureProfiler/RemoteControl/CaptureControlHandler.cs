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
}

/// <summary>Protocol "action" values.</summary>
public static class CaptureActions
{
    public const string Toggle = "capture.toggle";
    public const string Start  = "capture.start";
    public const string Stop   = "capture.stop";
    public const string Clear  = "clear";
    public const string ShowPage = "page.show";

    public static readonly IReadOnlyList<string> All = [Toggle, Start, Stop, Clear, ShowPage];
}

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

    /// <summary>Navigates to a capture page.</summary>
    void ShowPage(string target);

    /// <summary>Presses the visible page's Start/Stop button, exactly as the
    /// Space hotkey does. False if it is disabled or there is none.</summary>
    bool PressCaptureToggle();

    /// <summary>Presses the visible page's Clear button, exactly as the
    /// Delete hotkey does. False if it is disabled or there is none.</summary>
    bool PressClear();

    /// <summary>Raised (on the UI thread) after capture start/stop or a page change.</summary>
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

        var target = command.Target?.ToLowerInvariant();
        if (target is null)
            return ControlResult.Fail($"Missing \"target\". Expected one of: {string.Join(", ", CaptureTargets.All)}.");
        if (!CaptureTargets.All.Contains(target))
            return ControlResult.Fail($"Unknown target \"{command.Target}\". Expected one of: {string.Join(", ", CaptureTargets.All)}.");

        // Read before navigating: going from max to iaf carries a running
        // accumulator over to iaf, which would flip what "toggle" means.
        bool wasCapturing = _surface.IsCapturing(target);

        if (_surface.CurrentPage != target) _surface.ShowPage(target);
        if (_surface.CurrentPage != target)
            return ControlResult.Fail($"Couldn't switch to the {target} page.");

        if (action == CaptureActions.ShowPage) return ControlResult.Success;   // navigation above is the whole job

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

    /// <summary>{"page": "...", "capturing": {"iaf": bool, ...}}. Call on the UI thread.</summary>
    public JsonObject BuildState()
    {
        var capturing = new JsonObject();
        foreach (var t in CaptureTargets.All) capturing[t] = _surface.IsCapturing(t);
        return new JsonObject { ["page"] = _surface.CurrentPage, ["capturing"] = capturing };
    }
}
