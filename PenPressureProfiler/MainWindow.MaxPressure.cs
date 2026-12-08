using Avalonia.Controls;
using Avalonia.Interactivity;

namespace PenPressureProfiler;

// Tablet max pressure: the status-bar Max readout (with its OVR badge) and the
// Settings-page off-by-one correction. The pen session applies the correction
// to normalization; the accumulator reads it through _penManager.MaxPressure.
public partial class MainWindow
{
    private bool _suppressMaxOverrideSave;

    /// <summary>Called once from the constructor, after the pen manager is
    /// created and before the pen session starts: fills the Settings checkbox
    /// and hands the saved correction to the pen session.</summary>
    private void InitMaxPressureOverride()
    {
        _suppressMaxOverrideSave = true;
        chk_max_override.IsChecked = _userSettings.MaxPressureOffByOneFix == true;
        _suppressMaxOverrideSave = false;
        ApplyMaxPressureOverride();
    }

    private void chk_max_override_Changed(object? sender, RoutedEventArgs e)
    {
        if (_suppressMaxOverrideSave) return;
        _userSettings.MaxPressureOffByOneFix = chk_max_override.IsChecked == true;
        _userSettings.Save();
        ApplyMaxPressureOverride();
    }

    private void ApplyMaxPressureOverride()
    {
        _penManager.MaxPressureOffByOneFix = _userSettings.MaxPressureOffByOneFix == true;
        UpdateTabletMaxPressure();
    }

    /// <summary>
    /// Shows the tablet's max raw pressure in the status bar. WinTab reports it
    /// through WTInfo(WTI_DEVICES, DVC_NPRESSURE) as the AXIS axMax, which
    /// WinPenKit exposes as <c>IPenSession.MaxPressure</c>. The number of
    /// pressure levels is axMax + 1 (e.g. 8191 → 8192 levels). With the
    /// Settings off-by-one correction on, shows the corrected max (driver
    /// max − 1) and the OVR badge. The pointer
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
            ? $"Off-by-one correction on: treating raw {max} (driver max − 1) as 100% pressure.\n{driverText}\nChange it in Settings › tablet."
            : known
                ? $"Tablet max raw pressure reported by WinTab.\n{driverText}"
                : "Tablet max raw pressure reported by WinTab. WinTab only.";
        ToolTip.SetTip(reading_pressure_max, tip);
        ToolTip.SetTip(badge_max_override, tip);

        txt_max_override_driver.Text = known
            ? $"The tablet driver reports a max of {driver}; corrected, it would be {driver - 1}."
            : "Select a WinTab tablet to see the driver's max.";
    }
}
