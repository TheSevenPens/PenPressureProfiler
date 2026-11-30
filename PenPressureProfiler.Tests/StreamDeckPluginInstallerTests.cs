using System.IO.Compression;
using PenPressureProfiler.RemoteControl;
using S = PenPressureProfiler.RemoteControl.StreamDeckPluginStatus;

namespace PenPressureProfiler.Tests;

public class StreamDeckPluginInstallerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"ppp-sd-{Guid.NewGuid():N}");
    private string Bundle  => Path.Combine(_dir, "bundle.streamDeckPlugin");
    private string Plugins => Path.Combine(_dir, "Plugins");

    public StreamDeckPluginInstallerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private static Version V(string s) => Version.Parse(s);

    [Theory]
    [InlineData(false, "1.1.0.0", "1.1.0.0", S.StreamDeckNotFound)]
    [InlineData(true,  null,      "1.0.0.0", S.BundleMissing)]
    [InlineData(true,  "1.1.0.0", null,      S.NotInstalled)]
    [InlineData(true,  "1.1.0.0", "1.1.0.0", S.UpToDate)]
    [InlineData(true,  "1.1.0.0", "1.1",     S.UpToDate)]          // missing parts count as 0
    [InlineData(true,  "1.2.0.0", "1.1.0.0", S.UpdateAvailable)]
    [InlineData(true,  "1.10.0.0", "1.9.0.0", S.UpdateAvailable)]  // numeric, not string, compare
    [InlineData(true,  "1.1.0.0", "1.1.0.1", S.InstalledNewer)]
    public void Evaluate_compares_versions(bool sd, string? bundled, string? installed, S expected)
    {
        var info = StreamDeckPluginInstaller.Evaluate(sd, bundled is null ? null : V(bundled), installed is null ? null : V(installed));
        Assert.Equal(expected, info.Status);
    }

    [Fact]
    public void Descriptions_and_buttons()
    {
        var up = StreamDeckPluginInstaller.Evaluate(true, V("1.2.0.0"), V("1.1.0.0"));
        Assert.Equal("Update available: 1.1.0 installed, 1.2.0 with this app", up.Description);
        Assert.Equal("Update Stream Deck plugin", up.ButtonText);
        Assert.True(up.CanInstall);

        Assert.Equal("Installed (1.1.0)", StreamDeckPluginInstaller.Evaluate(true, V("1.1.0.0"), V("1.1.0.0")).Description);
        Assert.Equal("Install Stream Deck plugin", StreamDeckPluginInstaller.Evaluate(true, V("1.1.0.0"), null).ButtonText);
        Assert.False(StreamDeckPluginInstaller.Evaluate(false, V("1.1.0.0"), null).CanInstall);
        Assert.False(StreamDeckPluginInstaller.Evaluate(true, null, null).CanInstall);
        Assert.False(StreamDeckPluginInstaller.Evaluate(true, V("1.1.0.0"), V("1.1.0.0")).CanInstall);   // Stream Deck would ignore it
    }

    [Theory]
    [InlineData("""{"Name":"x","Version":"1.2.3.4"}""", "1.2.3.4")]
    [InlineData("""{"Version":"banana"}""", null)]
    [InlineData("""{"Version":3}""", null)]
    [InlineData("""{}""", null)]
    [InlineData("not json", null)]
    public void Parses_manifest_version(string json, string? expected)
        => Assert.Equal(expected is null ? null : V(expected), StreamDeckPluginInstaller.ParseManifestVersion(json));

    [Fact]
    public void Check_reads_the_bundle_zip_and_the_installed_folder()
    {
        var installer = new StreamDeckPluginInstaller(Bundle, Plugins, () => true);
        Assert.Equal(S.BundleMissing, installer.Check().Status);

        // A .streamDeckPlugin is a zip with the .sdPlugin folder at its root.
        using (var zip = ZipFile.Open(Bundle, ZipArchiveMode.Create))
        using (var w = new StreamWriter(zip.CreateEntry($"{StreamDeckPluginInstaller.PluginUuid}.sdPlugin/manifest.json").Open()))
            w.Write("""{"Version":"1.2.0.0"}""");
        Assert.Equal(S.NotInstalled, installer.Check().Status);

        var installedDir = Path.Combine(Plugins, $"{StreamDeckPluginInstaller.PluginUuid}.sdPlugin");
        Directory.CreateDirectory(installedDir);
        File.WriteAllText(Path.Combine(installedDir, "manifest.json"), """{"Version":"1.1.0.0"}""");
        var info = installer.Check();
        Assert.Equal(S.UpdateAvailable, info.Status);
        Assert.Equal(V("1.1.0.0"), info.Installed);
        Assert.Equal(V("1.2.0.0"), info.Bundled);
    }

    [Fact]
    public void Corrupt_bundle_counts_as_missing_and_never_throws()
    {
        File.WriteAllText(Bundle, "not a zip");
        Assert.Equal(S.BundleMissing, new StreamDeckPluginInstaller(Bundle, Plugins, () => true).Check().Status);
        Assert.Equal(S.StreamDeckNotFound,
            new StreamDeckPluginInstaller(Bundle, Plugins, () => throw new InvalidOperationException()).Check().Status);
    }

    [Fact]
    public void Open_reports_a_missing_bundle()
        => Assert.NotNull(new StreamDeckPluginInstaller(Bundle, Plugins, () => true).OpenBundle());
}
