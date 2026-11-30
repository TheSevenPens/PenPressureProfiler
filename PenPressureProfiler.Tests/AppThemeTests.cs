namespace PenPressureProfiler.Tests;

public class AppThemeTests
{
    [Theory]
    [InlineData(null, AppTheme.System)]
    [InlineData("", AppTheme.System)]
    [InlineData("system", AppTheme.System)]
    [InlineData("light", AppTheme.Light)]
    [InlineData("Dark", AppTheme.Dark)]
    [InlineData(" dark ", AppTheme.Dark)]
    [InlineData("purple", AppTheme.System)]
    public void Parse_MapsStoredValues(string? value, AppTheme expected)
        => Assert.Equal(expected, AppThemeNames.Parse(value));

    [Theory]
    [InlineData(AppTheme.System)]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public void ToName_RoundTripsThroughParse(AppTheme theme)
        => Assert.Equal(theme, AppThemeNames.Parse(theme.ToName()));

    [Fact]
    public void UserSettings_SaveAndLoad_KeepsTheme()
    {
        var path = Path.Combine(Path.GetTempPath(), $"ppp-settings-{Guid.NewGuid():N}.json");
        try
        {
            new UserSettings { LastComPort = "COM3", Theme = "dark" }.Save(path);
            var loaded = UserSettings.Load(path);
            Assert.Equal("dark", loaded.Theme);
            Assert.Equal("COM3", loaded.LastComPort);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
