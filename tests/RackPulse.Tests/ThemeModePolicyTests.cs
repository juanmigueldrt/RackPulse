using RackPulse.Core.Appearance;

namespace RackPulse.Tests;

public class ThemeModePolicyTests
{
    [Theory]
    [InlineData(ThemeMode.Light, false, false)]
    [InlineData(ThemeMode.Light, true, false)]
    [InlineData(ThemeMode.Dark, false, true)]
    [InlineData(ThemeMode.Dark, true, true)]
    [InlineData(ThemeMode.System, false, false)]
    [InlineData(ThemeMode.System, true, true)]
    public void IsDark_follows_the_system_only_in_automatic_mode(ThemeMode mode, bool systemIsDark, bool expected)
    {
        Assert.Equal(expected, ThemeModePolicy.IsDark(mode, systemIsDark));
    }

    [Theory]
    [InlineData(ThemeMode.Light)]
    [InlineData(ThemeMode.Dark)]
    [InlineData(ThemeMode.System)]
    public void Stored_mode_round_trips(ThemeMode mode)
    {
        Assert.Equal(mode, ThemeModePolicy.Parse(ThemeModePolicy.ToStorage(mode)));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("sepia")]
    public void Missing_or_unknown_value_falls_back_to_light(string? stored)
    {
        Assert.Equal(ThemeMode.Light, ThemeModePolicy.Parse(stored));
    }

    [Fact]
    public void Parse_ignores_case_and_whitespace()
    {
        Assert.Equal(ThemeMode.System, ThemeModePolicy.Parse(" system "));
        Assert.Equal(ThemeMode.Dark, ThemeModePolicy.Parse("DARK"));
    }
}
