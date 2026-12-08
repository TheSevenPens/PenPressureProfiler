using System.Text.Json;
using System.Text.Json.Serialization;

namespace PenPressureProfiler.Model;

/// <summary>
/// Small per-user preferences that persist across app restarts, stored as JSON
/// in <c>%LOCALAPPDATA%\PenPressureProfiler\settings.json</c>. Loading and
/// saving never throw: a missing, unreadable or corrupt file just yields
/// defaults, and a failed save is ignored (a preference is not worth a crash).
/// </summary>
/// <summary>A saved accumulator range as center and width (gf).</summary>
public sealed class AccumRangeSetting
{
    [JsonPropertyName("center")] public double Center { get; set; }
    [JsonPropertyName("width")]  public double Width  { get; set; }
}

public sealed class UserSettings
{
    public static readonly string DefaultPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "PenPressureProfiler", "settings.json");

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>The COM port the user last picked for the scale, e.g. "COM3".
    /// May name a port that no longer exists (device unplugged).</summary>
    [JsonPropertyName("lastComPort")]
    public string? LastComPort { get; set; }

    /// <summary>Colour theme: "system" (follow Windows), "light" or "dark".
    /// Kept as a string so an unknown value can't break loading the rest of
    /// the file; read it through <see cref="AppThemeNames.Parse"/>.</summary>
    [JsonPropertyName("theme")]
    public string? Theme { get; set; }

    /// <summary>Default port for the localhost remote-control server (Stream Deck).</summary>
    public const int DefaultRemoteControlPort = 47820;

    /// <summary>Whether the localhost remote-control server runs. Null (never
    /// set) means on.</summary>
    [JsonPropertyName("remoteControlEnabled")]
    public bool? RemoteControlEnabled { get; set; }

    /// <summary>Port for the remote-control server. Null means
    /// <see cref="DefaultRemoteControlPort"/>.</summary>
    [JsonPropertyName("remoteControlPort")]
    public int? RemoteControlPort { get; set; }

    /// <summary>The effective port: the saved one if valid, else the default.</summary>
    [JsonIgnore]
    public int EffectiveRemoteControlPort =>
        RemoteControlPort is >= 1024 and <= 65535 ? RemoteControlPort.Value : DefaultRemoteControlPort;

    /// <summary>Accumulator range per page, keyed "iaf" / "max". Missing → the
    /// page's default (see <see cref="AccumRange"/>). Earlier versions didn't
    /// save the range at all, so there is nothing older to migrate.</summary>
    [JsonPropertyName("accumulatorRanges")]
    public Dictionary<string, AccumRangeSetting>? AccumulatorRanges { get; set; }

    /// <summary>The iaf / max range overview tab: "zoom", "curve" or "minimap".
    /// Read it through <see cref="RangeOverviewVariantNames.Parse"/>.</summary>
    [JsonPropertyName("rangeOverviewTab")]
    public string? RangeOverviewTab { get; set; }

    /// <summary>iaf / max "Min count" chart filter (0–20; null = default 10).
    /// Read it through <see cref="RangeOverviewMath.ClampMinCount"/>.</summary>
    [JsonPropertyName("accumulatorMinCount")]
    public int? AccumulatorMinCount { get; set; }

    /// <summary>Whether the tablet max-pressure off-by-one correction is on
    /// (treat the driver's max minus one as the max). Null (never set) means
    /// off. See <see cref="MaxPressureMath"/>.</summary>
    [JsonPropertyName("maxPressureOffByOneFix")]
    public bool? MaxPressureOffByOneFix { get; set; }

    /// <summary>Legacy (before the off-by-one correction): whether the fixed
    /// max-pressure override was on. Read only to migrate; <see cref="Load"/>
    /// clears it so it drops out of the file on the next save.</summary>
    [JsonPropertyName("maxPressureOverrideEnabled")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? LegacyMaxPressureOverrideEnabled { get; set; }

    /// <summary>Legacy: the fixed raw max the old override used. Dropped on
    /// load; the correction is relative to the driver's max instead.</summary>
    [JsonPropertyName("maxPressureOverride")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LegacyMaxPressureOverride { get; set; }

    public static UserSettings Load(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            if (!File.Exists(path)) return new UserSettings();
            var settings = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(path)) ?? new UserSettings();
            settings.MigrateLegacy();
            return settings;
        }
        catch (Exception)
        {
            return new UserSettings();
        }
    }

    /// <summary>Carries an old fixed max-pressure override over to the
    /// off-by-one correction. The old override was nearly always used for the
    /// off-by-one case (8191 reported, 8190 reached), so "on" stays "on"; the
    /// fixed number itself is dropped.</summary>
    private void MigrateLegacy()
    {
        if (MaxPressureOffByOneFix is null && LegacyMaxPressureOverrideEnabled is { } wasOn)
            MaxPressureOffByOneFix = wasOn;
        LegacyMaxPressureOverrideEnabled = null;
        LegacyMaxPressureOverride        = null;
    }

    public void Save(string? path = null)
    {
        try
        {
            path ??= DefaultPath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch (Exception)
        {
            // Best effort: losing a remembered preference is harmless.
        }
    }
}
