using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using System.Reflection;
using PenPressureProfiler.RemoteControl;

namespace PenPressureProfiler;

// Remote control (Stream Deck): hosts the localhost ControlServer, exposes the
// capture pages to it through ICaptureSurface, and owns the Settings-page
// controls for it. The generic server and protocol live in RemoteControl/.
public partial class MainWindow : ICaptureSurface
{
    private ControlServer? _controlServer;
    private CaptureControlHandler? _controlHandler;
    private bool _suppressRemoteSettings;
    private DispatcherTimer? _remotePortDebounce;

    // Pivot index → page name reported to clients. The first four match
    // CaptureTargets and PivotModes.
    private static readonly string[] PivotPageNames =
        [CaptureTargets.Iaf, CaptureTargets.Max, CaptureTargets.Response, CaptureTargets.TimeSeries,
         "scale", "tablet", "about", "settings"];

    // ── ICaptureSurface ──────────────────────────────────────────────────────

    public event EventHandler? StateChanged;

    /// <summary>Tells remote clients that capture state or the page changed.</summary>
    private void RaiseRemoteStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    string ICaptureSurface.CurrentPage
    {
        get
        {
            var i = pivot_nav.SelectedIndex;
            return i >= 0 && i < PivotPageNames.Length ? PivotPageNames[i] : "unknown";
        }
    }

    bool ICaptureSurface.IsCapturing(string target) => target switch
    {
        // The accumulator is shared by iaf / max and accumulates into the
        // measure that's showing (leaving both pages stops it).
        CaptureTargets.Iaf        => _accumulatorEnabled && _accumulatorController.Target == AccumTarget.Iaf,
        CaptureTargets.Max        => _accumulatorEnabled && _accumulatorController.Target == AccumTarget.MaxPressure,
        // One stability capture feeds both response and time series.
        CaptureTargets.Response   => _stabilityEnabled,
        CaptureTargets.TimeSeries => _stabilityEnabled,
        _                         => false,
    };

    void ICaptureSurface.ShowPage(string target)
    {
        var i = Array.IndexOf(PivotPageNames, target);
        // Capture pages, plus scale / tablet for page.next / page.previous.
        if (i >= 0 && i <= TabletPageIndex) pivot_nav.SelectedIndex = i;
    }

    // Same buttons and enabled check as the Space / Delete hotkeys.
    bool ICaptureSurface.PressCaptureToggle() => PressCaptureButton(ActiveCaptureButtons()?.Toggle);
    bool ICaptureSurface.PressClear()         => PressCaptureButton(ActiveCaptureButtons()?.Clear);

    AccumulatorConfig? ICaptureSurface.GetAccumulatorConfig(string target)
    {
        AccumTarget? t = target switch
        {
            CaptureTargets.Iaf => AccumTarget.Iaf,
            CaptureTargets.Max => AccumTarget.MaxPressure,
            _ => null,
        };
        if (t is not { } at) return null;
        var (min, max, bucket) = _accumulatorController.GetConfig(at);
        var (center, width) = _accumRange[at];
        var spec = AccumRange.For(at);
        var buckets = (at == AccumTarget.MaxPressure ? AccumulatorController.MaxPressureBucketWidths
                                                     : AccumulatorController.IafBucketWidths).Order().ToArray();
        return new AccumulatorConfig(center, width, min, max, bucket,
            new AccumulatorLimits(spec.CenterMin, spec.CenterMax, spec.WidthMin, spec.WidthMax, buckets));
    }

    /// <summary>Same paths as the UI: |direction| spinner steps on Center / Width,
    /// set as one value (→ ApplyAccumulatorConfig once; the data is kept, the
    /// range is a view of it), or selecting the item |direction| places away in
    /// the bucket picker (data kept). Stops at the ends.</summary>
    string? ICaptureSurface.AdjustAccumulator(AccumulatorSetting setting, int direction)
    {
        if (_viewMode != "Accumulator" || !page_analysis.IsVisible)
            return "Not on an accumulator page (iaf / max).";

        switch (setting)
        {
            case AccumulatorSetting.Center:
            case AccumulatorSetting.Width:
            {
                bool center = setting == AccumulatorSetting.Center;
                if (!(center ? num_accum_center : num_accum_width).IsEffectivelyEnabled)
                    return $"The {(center ? "center" : "width")} control is unavailable right now.";
                return StepAccumRange(center, direction) ? null
                    : $"{(center ? "Center" : "Width")} can't go {(direction > 0 ? "higher" : "lower")}.";
            }
            case AccumulatorSetting.BucketSize:
            {
                if (!seg_accum_bucket.IsEffectivelyEnabled) return "The bucket picker is unavailable right now.";
                // Picker items are bucket-width labels, smallest first.
                var labels = (seg_accum_bucket.ItemsSource as IEnumerable<string>)?.ToList() ?? [];
                int i = labels.IndexOf(seg_accum_bucket.SelectedItem as string ?? "");
                int next = Math.Clamp(i + direction, 0, Math.Max(0, labels.Count - 1));
                if (i < 0 || next == i)
                    return $"Bucket size can't go {(direction > 0 ? "larger" : "smaller")}.";
                seg_accum_bucket.SelectedItem = labels[next];   // → seg_accum_bucket_Changed
                return null;
            }
            default:
                return "Unknown setting.";
        }
    }

    private ScaleHealthState CurrentScaleHealth()
        => ScaleHealth.Evaluate(_scaleManager.IsReading, _scaleManager.HasError, _lastScaleReadingUtc, DateTime.UtcNow);

    string ICaptureSurface.ScaleStatus => CurrentScaleHealth() switch
    {
        ScaleHealthState.Live   => "live",
        ScaleHealthState.NoData => "nodata",
        _                       => "off",
    };

    /// <summary>Through the Center spinner, like typing the value (→
    /// ApplyAccumulatorConfig; data kept). Only while the scale is live.</summary>
    string? ICaptureSurface.CenterOnScaleReading()
    {
        if (_viewMode != "Accumulator" || !page_analysis.IsVisible)
            return "Not on an accumulator page (iaf / max).";
        if (!num_accum_center.IsEffectivelyEnabled)
            return "The center control is unavailable right now.";
        switch (CurrentScaleHealth())
        {
            case ScaleHealthState.Off:    return "The scale isn't reading.";
            case ScaleHealthState.NoData: return "The scale is reading, but no data is arriving.";
        }
        var center = AccumRange.CenterOnReading(AccumRange.For(_accumulatorController.Target), _physicalPressure);
        num_accum_center.Value = (decimal)center;   // → ValueChanged → apply (no-op if unchanged)
        return null;
    }

    // READINGS: the same methods as the buttons and hotkeys (MainWindow.Readings.cs).
    (string? Error, double? Value, string? Kind, int? Card) ICaptureSurface.RecordReading(bool crossing)
    {
        var (error, value, kind) = RecordReading(crossing ? ReadingSource.Crossing : ReadingSource.Scale);
        return (error, value, kind switch { ReadingKind.Iaf => "iaf", ReadingKind.Max => "max", _ => null },
                error is null ? _readings.Current?.Index : null);
    }
    (string? Error, int? Card) ICaptureSurface.NewReadingCard()
    {
        var error = NewReadingCard();
        return (error, error is null ? _readings.Current?.Index : null);
    }
    (string? Error, double? Value, double? Raw, double? Offset, string? Kind, int? Card) ICaptureSurface.DriftCorrectReading()
    {
        if (DriftCorrectReading() is { } error) return (error, null, null, null, null, null);
        // The correction just applied is to the last recorded value.
        if (_readings.LastRecorded is not { } last) return (null, null, null, null, null, null);
        return (null, last.Card.Value(last.Kind), last.Card.Get(last.Kind), last.Card.Offset(last.Kind),
                last.Kind == ReadingKind.Iaf ? "iaf" : "max", last.Card.Index);
    }
    string? ICaptureSurface.UndoReading()         => UndoReading();

    string ICaptureSurface.RangeOverviewTab => chart_range_overview.Variant.ToName();

    int ICaptureSurface.AccumulatorMinCount => _accumMinCount;

    /// <summary>Selects the next tab in the strip, so it goes through
    /// seg_range_overview_Changed exactly like a click (chart, setting, state).</summary>
    string? ICaptureSurface.CycleRangeOverview()
    {
        if (_viewMode != "Accumulator" || !page_analysis.IsVisible)
            return "Not on an accumulator page (iaf / max).";
        seg_range_overview.SelectedItem = chart_range_overview.Variant.Next().ToLabel();
        return null;
    }

    private static bool PressCaptureButton((Button Button, Action<object?, RoutedEventArgs> Click)? b)
    {
        if (b is not { } x || !x.Button.IsEffectivelyEnabled) return false;
        x.Click(x.Button, new RoutedEventArgs());
        return true;
    }

    private sealed class AvaloniaUiInvoker : IUiInvoker
    {
        public Task<T> InvokeAsync<T>(Func<T> work) => Dispatcher.UIThread.InvokeAsync(work).GetTask();
    }

    // ── Server lifetime ──────────────────────────────────────────────────────

    /// <summary>Called once from OnOpened: fills the settings controls and
    /// starts the server if enabled.</summary>
    private void InitRemoteControl()
    {
        var version = Assembly.GetExecutingAssembly()
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion?.Split('+')[0] ?? "0";
        _controlHandler = new CaptureControlHandler(this, new AvaloniaUiInvoker(), "PenPressureProfiler", version);

        _suppressRemoteSettings = true;
        chk_remote_enabled.IsChecked = _userSettings.RemoteControlEnabled ?? true;
        num_remote_port.Value = _userSettings.EffectiveRemoteControlPort;
        _suppressRemoteSettings = false;

        RefreshStreamDeckPluginStatus();
        _ = RestartRemoteControlAsync();
    }

    private async Task RestartRemoteControlAsync()
    {
        if (_controlServer is { } old)
        {
            _controlServer = null;
            await old.StopAsync();
        }

        if (_controlHandler is not null && (_userSettings.RemoteControlEnabled ?? true))
        {
            var server = new ControlServer(_controlHandler, _userSettings.EffectiveRemoteControlPort);
            server.Start();   // never throws; failure shows in the status line
            _controlServer = server;
        }
        UpdateRemoteStatus();
    }

    private async Task StopRemoteControlAsync()
    {
        if (_controlServer is { } s)
        {
            _controlServer = null;
            await s.StopAsync();
        }
    }

    private void UpdateRemoteStatus()
    {
        if (txt_remote_status is null) return;
        txt_remote_status.Text = _controlServer switch
        {
            null => "Off",
            { Status: ControlServerStatus.Listening } s => $"Listening on localhost:{s.Port}",
            { Status: ControlServerStatus.Failed } s    => s.Error ?? "Couldn't start.",
            _ => "Stopped",
        };
        if (_controlServer?.Status == ControlServerStatus.Failed) txt_remote_status.Foreground = DotError;
        else txt_remote_status.ClearValue(TextBlock.ForegroundProperty);
    }

    // ── Settings controls ────────────────────────────────────────────────────

    private void chk_remote_enabled_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressRemoteSettings) return;
        bool on = chk_remote_enabled.IsChecked == true;
        if ((_userSettings.RemoteControlEnabled ?? true) == on) return;
        _userSettings.RemoteControlEnabled = on;
        _userSettings.Save();
        _ = RestartRemoteControlAsync();
    }

    private void num_remote_port_Changed(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_suppressRemoteSettings) return;
        // Wait for typing to settle so "47821" doesn't try ports 4, 47, 478…
        _remotePortDebounce ??= new DispatcherTimer(TimeSpan.FromMilliseconds(800), DispatcherPriority.Normal, (_, _) =>
        {
            _remotePortDebounce!.Stop();
            ApplyRemotePort();
        });
        _remotePortDebounce.Stop();
        _remotePortDebounce.Start();
    }

    // ── Stream Deck plugin install ───────────────────────────────────────────

    private readonly StreamDeckPluginInstaller _pluginInstaller = StreamDeckPluginInstaller.ForThisApp();
    private DispatcherTimer? _pluginStatusPoll;
    private int _pluginStatusPollsLeft;

    /// <summary>Refreshes the plugin status line and button (cheap: two small
    /// file reads). Called when the Settings page is shown and while waiting
    /// for Stream Deck after Install.</summary>
    private void RefreshStreamDeckPluginStatus(string? error = null)
    {
        if (txt_streamdeck_plugin is null) return;
        var info = _pluginInstaller.Check();
        btn_streamdeck_install.Content   = info.ButtonText;
        btn_streamdeck_install.IsEnabled = info.CanInstall;
        txt_streamdeck_plugin.Text = error ?? info.Description;
        if (error is not null) txt_streamdeck_plugin.Foreground = DotError;
        else txt_streamdeck_plugin.ClearValue(TextBlock.ForegroundProperty);
    }

    private void btn_streamdeck_install_Click(object? sender, RoutedEventArgs e)
    {
        if (_pluginInstaller.OpenBundle() is { } error)
        {
            RefreshStreamDeckPluginStatus(error);
            return;
        }
        txt_streamdeck_plugin.ClearValue(TextBlock.ForegroundProperty);
        txt_streamdeck_plugin.Text = "Opened in Stream Deck. Confirm there if it asks…";

        // Stream Deck installs asynchronously (and may ask first): re-check
        // every 2 s for a minute so the status catches up on its own.
        _pluginStatusPollsLeft = 30;
        _pluginStatusPoll ??= new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) =>
        {
            if (--_pluginStatusPollsLeft <= 0) _pluginStatusPoll!.Stop();
            var info = _pluginInstaller.Check();
            if (info.Status is StreamDeckPluginStatus.UpToDate or StreamDeckPluginStatus.InstalledNewer || _pluginStatusPollsLeft <= 0)
            {
                _pluginStatusPoll!.Stop();
                RefreshStreamDeckPluginStatus();
            }
        });
        _pluginStatusPoll.Start();
    }

    private void ApplyRemotePort()
    {
        if (num_remote_port.Value is not { } v || v < 1024 || v > 65535) return;
        int port = (int)v;
        if (port == _userSettings.EffectiveRemoteControlPort) return;
        _userSettings.RemoteControlPort = port;
        _userSettings.Save();
        _ = RestartRemoteControlAsync();
    }
}
