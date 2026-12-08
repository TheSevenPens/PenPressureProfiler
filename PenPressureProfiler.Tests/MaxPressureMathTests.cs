namespace PenPressureProfiler.Tests;

public class MaxPressureMathTests
{
    [Theory]
    [InlineData(false, 8191, false)]  // switched off
    [InlineData(true,  0,    false)]  // no driver max (no session)
    [InlineData(true,  1,    false)]  // correction would leave no range
    [InlineData(true,  8191, true)]
    public void IsActive(bool enabled, int driverMax, bool expected)
        => Assert.Equal(expected, MaxPressureMath.IsActive(enabled, driverMax));

    [Theory]
    [InlineData(8191, 8190)]
    [InlineData(4095, 4094)]
    [InlineData(1023, 1022)]
    public void Effective_IsOneBelowDriverMaxWhenOn(int driverMax, int expected)
        => Assert.Equal(expected, MaxPressureMath.Effective(driverMax, true));

    [Fact]
    public void Effective_UsesDriverMaxWhenOff()
        => Assert.Equal(8191, MaxPressureMath.Effective(8191, false));

    [Fact]
    public void Effective_UsesDriverMaxWhenNoSession()
        => Assert.Equal(0, MaxPressureMath.Effective(0, true));

    [Fact]
    public void Normalize_ReachesFullAtCorrectedMax()
        => Assert.Equal(1.0, MaxPressureMath.Normalize(8190, 8190));

    [Fact]
    public void Normalize_CapsAboveMax()
        => Assert.Equal(1.0, MaxPressureMath.Normalize(8191, 8190));

    [Fact]
    public void Normalize_ZeroMaxGivesZero()
        => Assert.Equal(0.0, MaxPressureMath.Normalize(100, 0));

    [Fact]
    public void UserSettings_SaveAndLoad_KeepsOffByOneFix()
        => WithTempPath(path =>
        {
            new UserSettings { MaxPressureOffByOneFix = true }.Save(path);
            Assert.True(UserSettings.Load(path).MaxPressureOffByOneFix);
        });

    [Theory]
    [InlineData(true,  true)]
    [InlineData(false, false)]
    public void UserSettings_Load_MigratesOldOverride(bool oldEnabled, bool expected)
        => WithTempPath(path =>
        {
            File.WriteAllText(path,
                $$"""{ "maxPressureOverrideEnabled": {{(oldEnabled ? "true" : "false")}}, "maxPressureOverride": 8190 }""");
            var loaded = UserSettings.Load(path);
            Assert.Equal(expected, loaded.MaxPressureOffByOneFix);

            // The old keys drop out of the file on the next save.
            loaded.Save(path);
            string json = File.ReadAllText(path);
            Assert.DoesNotContain("maxPressureOverride", json);
        });

    [Fact]
    public void UserSettings_Load_NewSettingWinsOverOld()
        => WithTempPath(path =>
        {
            File.WriteAllText(path,
                """{ "maxPressureOffByOneFix": false, "maxPressureOverrideEnabled": true }""");
            Assert.False(UserSettings.Load(path).MaxPressureOffByOneFix);
        });

    private static void WithTempPath(Action<string> body)
    {
        var path = Path.Combine(Path.GetTempPath(), $"ppp-settings-{Guid.NewGuid():N}.json");
        try { body(path); }
        finally { File.Delete(path); }
    }
}
