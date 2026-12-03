namespace PenPressureProfiler.Tests;

public class MaxPressureMathTests
{
    [Theory]
    [InlineData(false, 8190, 8191, false)]  // switched off
    [InlineData(true,  null, 8191, false)]  // no value
    [InlineData(true,  0,    8191, false)]  // invalid value
    [InlineData(true,  8190, 0,    false)]  // no driver max (no session)
    [InlineData(true,  8190, 8191, true)]
    public void IsActive(bool enabled, int? value, int driverMax, bool expected)
        => Assert.Equal(expected, MaxPressureMath.IsActive(enabled, value, driverMax));

    [Fact]
    public void Effective_UsesOverrideWhenActive()
        => Assert.Equal(8190, MaxPressureMath.Effective(8191, true, 8190));

    [Fact]
    public void Effective_UsesDriverMaxWhenOff()
        => Assert.Equal(8191, MaxPressureMath.Effective(8191, false, 8190));

    [Fact]
    public void Normalize_ReachesFullAtOverride()
        => Assert.Equal(1.0, MaxPressureMath.Normalize(8190, 8190));

    [Fact]
    public void Normalize_CapsAboveMax()
        => Assert.Equal(1.0, MaxPressureMath.Normalize(8191, 8190));

    [Fact]
    public void Normalize_ZeroMaxGivesZero()
        => Assert.Equal(0.0, MaxPressureMath.Normalize(100, 0));

    [Fact]
    public void UserSettings_SaveAndLoad_KeepsOverride()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ppp-settings-{Guid.NewGuid():N}.json");
        try
        {
            new UserSettings { MaxPressureOverrideEnabled = true, MaxPressureOverride = 8190 }.Save(path);
            var loaded = UserSettings.Load(path);
            Assert.True(loaded.MaxPressureOverrideEnabled);
            Assert.Equal(8190, loaded.MaxPressureOverride);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
