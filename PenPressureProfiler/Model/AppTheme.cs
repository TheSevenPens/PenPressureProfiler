namespace PenPressureProfiler.Model;

/// <summary>The user's colour-theme choice: follow Windows, or force light /
/// dark. Stored in <see cref="UserSettings.Theme"/> as a lowercase string.</summary>
public enum AppTheme
{
    System,
    Light,
    Dark,
}

public static class AppThemeNames
{
    /// <summary>Parses a stored setting value. Missing or unknown values fall
    /// back to <see cref="AppTheme.System"/>.</summary>
    public static AppTheme Parse(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "light" => AppTheme.Light,
        "dark"  => AppTheme.Dark,
        _       => AppTheme.System,
    };

    /// <summary>The lowercase name used in settings.json and the UI.</summary>
    public static string ToName(this AppTheme theme) => theme switch
    {
        AppTheme.Light => "light",
        AppTheme.Dark  => "dark",
        _              => "system",
    };
}
