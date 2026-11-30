using System.Diagnostics;
using System.IO.Compression;
using System.Text.Json.Nodes;
using Microsoft.Win32;

namespace PenPressureProfiler.RemoteControl;

public enum StreamDeckPluginStatus
{
    /// <summary>No Stream Deck app on this PC (nothing to open the plugin with).</summary>
    StreamDeckNotFound,
    /// <summary>This build has no bundled .streamDeckPlugin (or it is unreadable).</summary>
    BundleMissing,
    NotInstalled,
    UpToDate,
    UpdateAvailable,
    /// <summary>The installed plugin is newer than the one bundled with this app.</summary>
    InstalledNewer,
}

public sealed record StreamDeckPluginInfo(StreamDeckPluginStatus Status, Version? Bundled, Version? Installed)
{
    // Stream Deck ignores a package whose version is already installed
    // ("AlreadyInstalled"), so there is nothing to do when up to date.
    public bool CanInstall => Status is StreamDeckPluginStatus.NotInstalled
        or StreamDeckPluginStatus.UpdateAvailable or StreamDeckPluginStatus.InstalledNewer;

    public string Description => Status switch
    {
        StreamDeckPluginStatus.StreamDeckNotFound => "Stream Deck not found. Install the Elgato Stream Deck app first.",
        StreamDeckPluginStatus.BundleMissing      => "The plugin isn't included in this build.",
        StreamDeckPluginStatus.NotInstalled       => $"Not installed (version {Format(Bundled)} available)",
        StreamDeckPluginStatus.UpToDate           => $"Installed ({Format(Installed)})",
        StreamDeckPluginStatus.UpdateAvailable    => $"Update available: {Format(Installed)} installed, {Format(Bundled)} with this app",
        StreamDeckPluginStatus.InstalledNewer     => $"Installed ({Format(Installed)}, newer than this app's {Format(Bundled)})",
        _ => "",
    };

    public string ButtonText => Status switch
    {
        StreamDeckPluginStatus.UpdateAvailable => "Update Stream Deck plugin",
        StreamDeckPluginStatus.InstalledNewer  => "Install this app's plugin version",
        _ => "Install Stream Deck plugin",
    };

    /// <summary>"1.1.0" for 1.1.0.0: trailing zero revision dropped.</summary>
    public static string Format(Version? v) =>
        v is null ? "?" : v.Revision > 0 ? v.ToString(4) : v.ToString(3);
}

/// <summary>
/// Detects and installs the Stream Deck plugin bundled next to the exe as a
/// .streamDeckPlugin (see StreamDeckPlugin.targets). Installing just opens that
/// file with the shell: Stream Deck installs or updates the plugin itself.
/// </summary>
public sealed class StreamDeckPluginInstaller
{
    public const string PluginUuid = "com.thesevenpens.penpressureprofiler";

    private readonly string _bundlePath;
    private readonly string _pluginsDir;
    private readonly Func<bool> _streamDeckPresent;

    public StreamDeckPluginInstaller(string bundlePath, string pluginsDir, Func<bool> streamDeckPresent)
    {
        _bundlePath = bundlePath;
        _pluginsDir = pluginsDir;
        _streamDeckPresent = streamDeckPresent;
    }

    /// <summary>The real locations on this PC.</summary>
    public static StreamDeckPluginInstaller ForThisApp() => new(
        Path.Combine(AppContext.BaseDirectory, PluginUuid + ".streamDeckPlugin"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Elgato", "StreamDeck", "Plugins"),
        IsStreamDeckInstalled);

    public string BundlePath => _bundlePath;

    /// <summary>Never throws: unreadable files count as missing.</summary>
    public StreamDeckPluginInfo Check()
    {
        bool present;
        try { present = _streamDeckPresent(); } catch { present = false; }
        return Evaluate(present, ReadBundledVersion(_bundlePath), ReadInstalledVersion(_pluginsDir));
    }

    public static StreamDeckPluginInfo Evaluate(bool streamDeckPresent, Version? bundled, Version? installed)
    {
        bundled = Normalize(bundled);
        installed = Normalize(installed);
        if (!streamDeckPresent) return new(StreamDeckPluginStatus.StreamDeckNotFound, bundled, installed);
        if (bundled is null)    return new(StreamDeckPluginStatus.BundleMissing, bundled, installed);
        if (installed is null)  return new(StreamDeckPluginStatus.NotInstalled, bundled, installed);
        int cmp = installed.CompareTo(bundled);
        return new(cmp == 0 ? StreamDeckPluginStatus.UpToDate
                 : cmp < 0  ? StreamDeckPluginStatus.UpdateAvailable
                            : StreamDeckPluginStatus.InstalledNewer, bundled, installed);
    }

    /// <summary>Opens the bundled plugin with Stream Deck. Returns an error
    /// message, or null on success.</summary>
    public string? OpenBundle()
    {
        if (!File.Exists(_bundlePath)) return "The plugin file is missing from the app folder.";
        try
        {
            Process.Start(new ProcessStartInfo(_bundlePath) { UseShellExecute = true });
            return null;
        }
        catch (Exception ex)
        {
            return $"Couldn't open the plugin with Stream Deck: {ex.Message}";
        }
    }

    // ── Version reading ──────────────────────────────────────────────────────

    /// <summary>The "Version" of a Stream Deck manifest.json, or null.</summary>
    public static Version? ParseManifestVersion(string json)
    {
        try
        {
            return JsonNode.Parse(json)?["Version"] is JsonValue v && v.TryGetValue<string>(out var s)
                   && Version.TryParse(s, out var version) ? version : null;
        }
        catch { return null; }
    }

    public static Version? ReadBundledVersion(string bundlePath)
    {
        try
        {
            if (!File.Exists(bundlePath)) return null;
            using var zip = ZipFile.OpenRead(bundlePath);
            var entry = zip.GetEntry($"{PluginUuid}.sdPlugin/manifest.json");
            if (entry is null) return null;
            using var reader = new StreamReader(entry.Open());
            return ParseManifestVersion(reader.ReadToEnd());
        }
        catch { return null; }
    }

    public static Version? ReadInstalledVersion(string pluginsDir)
    {
        try
        {
            var path = Path.Combine(pluginsDir, PluginUuid + ".sdPlugin", "manifest.json");
            return File.Exists(path) ? ParseManifestVersion(File.ReadAllText(path)) : null;
        }
        catch { return null; }
    }

    /// <summary>Fills missing components with 0 so "1.1" equals "1.1.0.0".</summary>
    private static Version? Normalize(Version? v) =>
        v is null ? null : new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    /// <summary>Stream Deck is installed if its exe is in the default place or
    /// Windows knows how to open .streamDeckPlugin files.</summary>
    private static bool IsStreamDeckInstalled()
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Elgato", "StreamDeck", "StreamDeck.exe");
        if (File.Exists(exe)) return true;
        using var key = Registry.ClassesRoot.OpenSubKey(".streamDeckPlugin");
        return key is not null;
    }
}
