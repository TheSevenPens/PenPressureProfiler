using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PenPressureProfiler;

// Tablet max pressure: the status-bar Max readout (with its OVR badge) and the
// Settings-page override. The pen session applies the override to
// normalization; the accumulator reads it through _penManager.MaxPressure.
public partial class MainWindow
{
    private bool _suppressMaxOverrideSave;

    /// <summary>Called once from the constructor, after the pen manager is
    /// created and before the pen session starts: fills the Settings controls and hands the saved override to the
    /// pen session.</summary>
    private void InitMaxPressureOverride()
    {
        _suppressMaxOverrideSave = true;
        chk_max_override.IsChecked = _userSettings.MaxPressureOverrideEnabled == true;
        num_max_override.Value     = _userSettings.MaxPressureOverride;
        num_max_override.IsEnabled = chk_max_override.IsChecked == true;
        _suppressMaxOverrideSave = false;
        ApplyMaxPressureOverride();
    }

    private void chk_max_override_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressMaxOverrideSave) return;
        bool on = chk_max_override.IsChecked == true;
        num_max_override.IsEnabled = on;
        // First switch-on with no value yet: start one below the driver max,
        // the usual case (8191 reported, 8190 reached).
        if (on && num_max_override.Value is null && _penManager.DriverMaxPressure > 1)
        {
            _suppressMaxOverrideSave = true;
            num_max_override.Value = _penManager.DriverMaxPressure - 1;
            _suppressMaxOverrideSave = false;
            _userSettings.MaxPressureOverride = _penManager.DriverMaxPressure - 1;
        }
        _userSettings.MaxPressureOverrideEnabled = on;
        _userSettings.Save();
        ApplyMaxPressureOverride();
    }

    private void num_max_override_Changed(object? sender, NumericUpDownValueChangedEventArgs e)
    {
        if (_suppressMaxOverrideSave) return;
        int? v = num_max_override.Value is { } d
                 && d >= MaxPressureMath.MinOverride && d <= MaxPressureMath.MaxOverride
            ? (int)d : null;
        if (v is null || v == _userSettings.MaxPressureOverride) return;
        _userSettings.MaxPressureOverride = v;
        _userSettings.Save();
        ApplyMaxPressureOverride();
    }

    private void ApplyMaxPressureOverride()
    {
        _penManager.MaxPressureOverrideEnabled = _userSettings.MaxPressureOverrideEnabled == true;
        _penManager.MaxPressureOverride        = _userSettings.MaxPressureOverride;
        UpdateTabletMaxPressure();
    }

    /// <summary>
    /// Shows the tablet's max raw pressure in the status bar. WinTab reports it
    /// through WTInfo(WTI_DEVICES, DVC_NPRESSURE) as the AXIS axMax, which
    /// WinPenKit exposes as <c>IPenSession.MaxPressure</c>. The number of
    /// pressure levels is axMax + 1 (e.g. 8191 → 8192 levels). With the
    /// Settings override on, shows the override and the OVR badge. The pointer
    /// backend has no driver-reported max, so it shows "-" there.
    /// </summary>
    private void UpdateTabletMaxPressure()
    {
        if (reading_pressure_max is null) return;   // pre-XAML-load guard

        int  driver     = _penManager.DriverMaxPressure;
        bool known      = _penManager.IsRunning && _penManager.IsWintab && driver > 0;
        bool overridden = known && _penManager.IsMaxPressureOverridden;
        int  max        = _penManager.MaxPressure;

        reading_pressure_max.Value   = known ? max.ToString() : "-";
        badge_max_override.IsVisible = overridden;

        string driverText = $"Driver reports {driver} (DVC_NPRESSURE axMax), {(long)driver + 1:N0} pressure levels.";
        string tip = overridden
            ? $"Override on: treating raw {max} as 100% pressure.\n{driverText}\nChange it in Settings › tablet."
            : known
                ? $"Tablet max raw pressure reported by WinTab.\n{driverText}"
                : "Tablet max raw pressure reported by WinTab. WinTab only.";
        ToolTip.SetTip(reading_pressure_max, tip);
        ToolTip.SetTip(badge_max_override, tip);

        txt_max_override_driver.Text = known
            ? $"The tablet driver reports a max of {driver}."
            : "Select a WinTab tablet to see the driver's max.";
    }
}
