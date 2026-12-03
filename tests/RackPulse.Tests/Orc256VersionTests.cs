using RackPulse.Core.Diagnostics;

namespace RackPulse.Tests;

/// <summary>ORC-256 — parseo de la versión de la aplicación (AssemblyInformationalVersion + hito).</summary>
public sealed class Orc256VersionTests
{
    [Fact]
    public void Parse_WithCommitHash_SplitsVersionAndBuild()
    {
        var info = AppVersionInfo.Parse("0.2.0+eab35b5d1c2f3a4b", "M2");

        Assert.Equal("0.2.0", info.Version);
        Assert.Equal("eab35b5d1c2f3a4b", info.BuildMetadata);
        Assert.Equal("eab35b5", info.ShortBuild);
        Assert.Equal("0.2.0+eab35b5d1c2f3a4b", info.BuildText);
        Assert.Equal("M2", info.Milestone);
    }

    [Fact]
    public void Parse_WithoutHash_HasNoBuildMetadata()
    {
        var info = AppVersionInfo.Parse("0.2.0");

        Assert.Equal("0.2.0", info.Version);
        Assert.Null(info.BuildMetadata);
        Assert.Null(info.ShortBuild);
        Assert.Equal("0.2.0", info.BuildText);
        Assert.Null(info.Milestone);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("+abc")]
    public void Parse_EmptyOrMalformed_FallsBackToUnknownVersion(string? raw)
    {
        var info = AppVersionInfo.Parse(raw, "  ");

        Assert.Equal(AppVersionInfo.UnknownVersion, info.Version);
        Assert.Null(info.Milestone);
    }

    [Fact]
    public void Parse_Prerelease_KeepsPrereleaseInVersion()
    {
        var info = AppVersionInfo.Parse("0.3.0-beta.1+abc1234", " M3 ");

        Assert.Equal("0.3.0-beta.1", info.Version);
        Assert.Equal("abc1234", info.ShortBuild);
        Assert.Equal("M3", info.Milestone);
    }

    [Fact]
    public void ToClipboardText_HasVersionBuildMilestoneAndEnvironment()
    {
        var text = AppVersionInfo.Parse("0.2.0+eab35b5", "M2").ToClipboardText(new[] { ".NET 8", "", "SQLite" });
        var lines = text.Split(Environment.NewLine);

        Assert.Equal(new[] { "RackPulse 0.2.0", "Build: 0.2.0+eab35b5", "Milestone: M2", ".NET 8", "SQLite" }, lines);
    }

    [Fact]
    public void FromAssembly_ReadsInformationalVersionAndMilestoneMetadata()
    {
        var info = AppVersionInfo.FromAssembly(typeof(AppVersionInfo).Assembly);

        Assert.False(string.IsNullOrWhiteSpace(info.Version));
        Assert.Null(info.Milestone); // Core no declara hito: solo la App (csproj) lo hace.
    }
}
