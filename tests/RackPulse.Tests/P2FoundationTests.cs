using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Migrations;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Navigation;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Connections;
using RackPulse.Core.Export;
using RackPulse.Core.Navigation;

namespace RackPulse.Tests;

/// <summary>Ola P2-0: base de contratos y helpers puros para ORC-213..221 y guarda de esquema SQLite.</summary>
public sealed class P2FoundationTests
{
    // ---------------------------------------------------------------- Esquema

    [Fact]
    public async Task Schema_ModelMatchesLatestMigration_NoP2MigrationNeeded()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        await using var db = fx.CreateDbContext();

        var snapshot = db.GetService<IMigrationsAssembly>().ModelSnapshot?.Model;
        Assert.NotNull(snapshot);
        if (snapshot is IMutableModel mutable) snapshot = mutable.FinalizeModel();
        snapshot = db.GetService<IModelRuntimeInitializer>().Initialize(snapshot!);
        var differences = db.GetService<IMigrationsModelDiffer>().GetDifferences(
            snapshot.GetRelationalModel(), db.GetService<IDesignTimeModel>().Model.GetRelationalModel());
        Assert.Empty(differences);

        // Columnas que usan ORC-216 (Sites.Notes), ORC-218 (Connections.Color/Kind) y ORC-219 (Devices.TemplateId).
        var conn = db.Database.GetDbConnection();
        await conn.OpenAsync();
        foreach (var (table, column) in new[] { ("Sites", "Notes"), ("Connections", "Color"), ("Connections", "Kind"), ("Devices", "TemplateId") })
        {
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name = '{column}'";
            Assert.Equal(1L, (long)(await cmd.ExecuteScalarAsync())!);
        }
    }

    // ---------------------------------------------------------------- ORC-216 · rackpulse://

    [Theory]
    [InlineData("rackpulse://site/{0}", DeepLinkTarget.Site)]
    [InlineData("RACKPULSE://FLOOR/{0}", DeepLinkTarget.Floor)]
    [InlineData("RackPulse://Room/{0}/", DeepLinkTarget.Room)]
    [InlineData("  rackpulse://rack/{0}  ", DeepLinkTarget.Rack)]
    [InlineData("rackpulse://device/{0}", DeepLinkTarget.Device)]
    [InlineData("rackpulse://port/{0}", DeepLinkTarget.Port)]
    public void UriParser_AcceptsValidLinks(string format, DeepLinkTarget expected)
    {
        var id = Guid.NewGuid();
        Assert.True(RackPulseUriParser.TryParse(string.Format(format, id.ToString("D").ToUpperInvariant()), out var link));
        Assert.Equal(new RackPulseDeepLink(expected, id), link);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("http://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11")]
    [InlineData("rackpulse:rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11")]
    [InlineData("rackpulse://cabinet/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11")]
    [InlineData("rackpulse://rack/")]
    [InlineData("rackpulse://rack/not-a-guid")]
    [InlineData("rackpulse://rack/00000000-0000-0000-0000-000000000000")]
    [InlineData("rackpulse://rack/{6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11}")]
    [InlineData("rackpulse://rack/6f1c3c2e8d0b4c1e9a520e9f7f1d2a11")]
    [InlineData("rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11/extra")]
    [InlineData("rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11?x=1")]
    [InlineData("rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11#f")]
    [InlineData("rackpulse://user@rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11")]
    [InlineData("rackpulse://rack:80/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11")]
    [InlineData("rackpulse://rack/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a1%31")]
    [InlineData("rackpulse://ra ck/6f1c3c2e-8d0b-4c1e-9a52-0e9f7f1d2a11")]
    public void UriParser_RejectsInvalidLinksWithoutThrowing(string? value)
    {
        Assert.False(RackPulseUriParser.TryParse(value, out var link));
        Assert.Null(link);
    }

    [Fact]
    public void UriParser_RejectsOverlongInput_AndRoundTripsBuild()
    {
        Assert.False(RackPulseUriParser.TryParse("rackpulse://rack/" + new string('a', RackPulseUriParser.MaxLength), out _));

        var id = Guid.NewGuid();
        foreach (var target in Enum.GetValues<DeepLinkTarget>())
        {
            var uri = RackPulseUriParser.BuildUri(target, id);
            Assert.Equal("rackpulse", uri.Scheme);
            Assert.True(RackPulseUriParser.TryParse(uri, out var link));
            Assert.Equal(new RackPulseDeepLink(target, id), link);
            Assert.Equal(RackPulseUriParser.Build(target, id), RackPulseUriParser.Build(link!));
        }
        Assert.Throws<ArgumentException>(() => RackPulseUriParser.Build(DeepLinkTarget.Rack, Guid.Empty));
        Assert.Throws<ArgumentOutOfRangeException>(() => RackPulseUriParser.Build((DeepLinkTarget)99, id));
    }

    // ---------------------------------------------------------------- ORC-218 · estilo de conexiones

    [Fact]
    public void ConnectionVisual_DashedOnlyForStructuredCabling()
    {
        Assert.True(ConnectionVisualHelper.Resolve(TopologyConnectionKind.StructuredCabling, null, CableStatus.Active, ConnectionVisualTheme.Dark).IsDashed);
        Assert.False(ConnectionVisualHelper.Resolve(TopologyConnectionKind.PatchCable, null, CableStatus.Active, ConnectionVisualTheme.Dark).IsDashed);
        Assert.False(ConnectionVisualHelper.Resolve(TopologyConnectionKind.UserDrop, null, CableStatus.Active, ConnectionVisualTheme.Light).IsDashed);
        Assert.Empty(ConnectionVisualHelper.Resolve(TopologyConnectionKind.PatchCable, null, CableStatus.Active, ConnectionVisualTheme.Light).DashArray);
        Assert.True(ConnectionVisualHelper.IsPatchCord(TopologyConnectionKind.UserDrop));
    }

    [Theory]
    [InlineData("#1e6fd9", "#FF1E6FD9")]
    [InlineData("#801E6FD9", "#801E6FD9")]
    [InlineData(" Azul ", "#FF1E6FD9")]
    [InlineData("ROJO", "#FFE03131")]
    [InlineData("white", "#FFFFFFFF")]
    public void ConnectionVisual_NormalizesHexAndKnownNames(string input, string expected)
    {
        Assert.True(ConnectionVisualHelper.TryNormalizeColor(input, out var normalized));
        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("#12345")]
    [InlineData("#GGGGGG")]
    [InlineData("1E6FD9")]
    [InlineData("fucsia-neón")]
    public void ConnectionVisual_InvalidColorFallsBackByKindAndStatus(string? color)
    {
        Assert.False(ConnectionVisualHelper.TryNormalizeColor(color, out _));
        var patch = ConnectionVisualHelper.Resolve(TopologyConnectionKind.PatchCable, color, CableStatus.Active, ConnectionVisualTheme.Dark);
        Assert.Equal(ConnectionColorSource.KindFallback, patch.ColorSource);
        Assert.Equal("#FF006FFF", patch.StrokeColor);

        var faulty = ConnectionVisualHelper.Resolve(TopologyConnectionKind.PatchCable, color, CableStatus.Faulty, ConnectionVisualTheme.Dark);
        Assert.Equal(ConnectionColorSource.StatusFallback, faulty.ColorSource);
        Assert.True(faulty.IsFaulty);
        Assert.NotEqual(patch.StrokeColor, faulty.StrokeColor);
    }

    [Fact]
    public void ConnectionVisual_AlwaysMeetsContrastInBothThemes()
    {
        var colors = new string?[] { null, "#000000", "#FFFFFF", "#13151A", "#F5C518", "#10FFFFFF", "Negro", "Blanco", "Amarillo", "Gris" };
        foreach (var theme in Enum.GetValues<ConnectionVisualTheme>())
        foreach (var kind in Enum.GetValues<TopologyConnectionKind>())
        foreach (var status in Enum.GetValues<CableStatus>())
        foreach (var color in colors)
        {
            var style = ConnectionVisualHelper.Resolve(kind, color, status, theme);
            Assert.True(style.ContrastRatio >= ConnectionVisualHelper.MinContrastRatio, $"{theme}/{kind}/{status}/{color} → {style.StrokeColor} ({style.ContrastRatio:0.00})");
            Assert.Equal(style.ContrastRatio, ConnectionVisualHelper.ContrastAgainstBackground(style.StrokeColor, theme), 6);
        }

        var black = ConnectionVisualHelper.Resolve(TopologyConnectionKind.PatchCable, "Negro", CableStatus.Active, ConnectionVisualTheme.Dark);
        Assert.True(black.ContrastAdjusted);
        Assert.Equal(ConnectionColorSource.Explicit, black.ColorSource);
        var blackOnLight = ConnectionVisualHelper.Resolve(TopologyConnectionKind.PatchCable, "Negro", CableStatus.Active, ConnectionVisualTheme.Light);
        Assert.False(blackOnLight.ContrastAdjusted);
        Assert.Equal("#FF000000", blackOnLight.StrokeColor);
    }

    // ---------------------------------------------------------------- ORC-213/214 · CSV

    [Fact]
    public void Csv_EscapesQuotesDelimitersAndFormulas_WithBom()
    {
        var result = CsvDocumentBuilder.Build(
            "Racks · Planta 0",
            new[] { "Nombre", "Notas", "Valor" },
            new[]
            {
                new string?[] { "RACK;01", "dice \"hola\"\nadiós", "-3,5" },
                new string?[] { "=HYPERLINK(\"x\")", null, "+34 600" },
                new string?[] { "@cmd" },
            },
            timestamp: new DateTimeOffset(2026, 11, 30, 10, 15, 0, TimeSpan.Zero));

        Assert.Equal(3, result.RowCount);
        Assert.False(result.Truncated);
        Assert.Equal("rackpulse-racks-planta-0-20261130-1015.csv", result.SuggestedFileName);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, result.Content.Take(3).ToArray());
        var text = Encoding.UTF8.GetString(result.Content, 3, result.Content.Length - 3);
        var expected =
            "Nombre;Notas;Valor\r\n" +
            "\"RACK;01\";\"dice \"\"hola\"\"\nadiós\";-3,5\r\n" +
            "\"'=HYPERLINK(\"\"x\"\")\";;'+34 600\r\n" +
            "'@cmd;;\r\n";
        Assert.Equal(expected, text);
    }

    [Fact]
    public void Csv_TruncatesAtMaxRows_AndCanOmitBom()
    {
        var rows = Enumerable.Range(0, 25).Select(i => (IReadOnlyList<string?>)new[] { i.ToString() });
        var result = CsvDocumentBuilder.Build("x", new[] { "n" }, rows, new CsvExportOptions(MaxRows: 10, IncludeUtf8Bom: false));
        Assert.Equal(10, result.RowCount);
        Assert.True(result.Truncated);
        Assert.Equal((byte)'n', result.Content[0]);
        Assert.Equal(10_000, CsvExportOptions.Default.MaxRows);
        Assert.True(CsvExportOptions.Default.IncludeUtf8Bom);
    }

    // ---------------------------------------------------------------- ORC-219 · impacto de plantilla

    [Fact]
    public async Task TemplateImpact_CountsDevicesAndDistinctConnections()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var library = fx.Get<IDeviceLibraryService>();
        var template = (await library.GetTemplatesAsync()).First();

        var unused = await library.GetTemplateImpactAsync(template.Id);
        Assert.NotNull(unused);
        Assert.False(unused!.HasImpact);
        Assert.Null(await library.GetTemplateImpactAsync(new DeviceTemplateId(Guid.NewGuid())));

        Guid deviceId;
        int expectedConnections;
        await using (var db = fx.CreateDbContext())
        {
            var busiest = await db.Ports.AsNoTracking()
                .Select(p => new { p.DeviceId, Count = db.Connections.Count(c => c.FromPortId == p.Id || c.ToPortId == p.Id) })
                .GroupBy(x => x.DeviceId)
                .Select(g => new { DeviceId = g.Key, Total = g.Sum(x => x.Count) })
                .OrderByDescending(x => x.Total)
                .FirstAsync();
            deviceId = busiest.DeviceId;
            var portIds = await db.Ports.Where(p => p.DeviceId == deviceId).Select(p => (Guid?)p.Id).ToListAsync();
            expectedConnections = await db.Connections.CountAsync(c => portIds.Contains(c.FromPortId) || portIds.Contains(c.ToPortId));
            Assert.True(expectedConnections > 0);
            await db.Devices.Where(d => d.Id == deviceId).ExecuteUpdateAsync(s => s.SetProperty(d => d.TemplateId, template.Id.Value));
        }

        var impact = await library.GetTemplateImpactAsync(template.Id);
        Assert.NotNull(impact);
        Assert.True(impact!.HasImpact);
        Assert.Equal(1, impact.AffectedDeviceCount);
        Assert.Equal(expectedConnections, impact.AffectedConnectionCount);
        var device = Assert.Single(impact.AffectedDevices);
        Assert.Equal(deviceId, device.DeviceId.Value);
        Assert.Equal(expectedConnections, device.ConnectionCount);
        Assert.Equal($"{template.Vendor} {template.Model}", impact.TemplateName);
    }
}
