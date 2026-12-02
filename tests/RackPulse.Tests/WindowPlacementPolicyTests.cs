using RackPulse.Core.Windowing;

namespace RackPulse.Tests;

public class WindowPlacementPolicyTests
{
    [Theory]
    [InlineData(1920, 1080)] // Full HD exacto
    [InlineData(1366, 768)]
    [InlineData(1600, 900)]
    [InlineData(1280, 1024)] // más alto que 1080 no: menor en ambas
    [InlineData(2560, 1024)] // más ancho pero más bajo que Full HD
    [InlineData(1680, 1200)] // más alto pero más estrecho que Full HD
    public void Decide_FullHdOrSmaller_IsMaximized(int width, int height)
    {
        Assert.Equal(InitialWindowPlacement.Maximized, WindowPlacementPolicy.Decide(width, height));
    }

    [Theory]
    [InlineData(2560, 1440)]
    [InlineData(3840, 2160)]
    [InlineData(2560, 1080)] // ultrapanorámico
    [InlineData(1920, 1200)] // 16:10
    [InlineData(1921, 1080)]
    public void Decide_LargerThanFullHd_IsCentered(int width, int height)
    {
        Assert.Equal(InitialWindowPlacement.Centered, WindowPlacementPolicy.Decide(width, height));
    }

    [Fact]
    public void FitCentered_KeepsDesiredSizeWhenItFits()
    {
        Assert.Equal(new PixelSize(1360, 860), WindowPlacementPolicy.FitCentered(1360, 860, 2560, 1400));
    }

    [Fact]
    public void FitCentered_ClampsToWorkArea()
    {
        Assert.Equal(new PixelSize(2000, 1000), WindowPlacementPolicy.FitCentered(2720, 1720, 2000, 1000));
    }

    [Fact]
    public void FitCentered_NeverReturnsEmptySize()
    {
        Assert.Equal(new PixelSize(1, 1), WindowPlacementPolicy.FitCentered(1360, 860, 0, 0));
    }
}
