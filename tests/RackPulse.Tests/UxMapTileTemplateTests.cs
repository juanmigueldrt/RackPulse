using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Maps;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Tests;

/// <summary>UX · ORC-235: validación segura de plantillas de mapa, OSM Raster por defecto y upgrade idempotente.</summary>
public sealed class UxMapTileTemplateTests
{
    [Fact]
    public void OsmTemplate_IsValid_AndNormalized()
    {
        var r = MapTileTemplateValidator.ValidateTileTemplate("  " + MapTileTemplateValidator.OsmTileTemplate + " ");
        Assert.True(r.IsValid, r.ErrorKey);
        Assert.Equal(MapTileTemplateValidator.OsmTileTemplate, r.Normalized);
        Assert.Equal(string.Empty, r.ErrorKey);
    }

    [Fact]
    public void HttpTemplate_IsValid()
    {
        var r = MapTileTemplateValidator.ValidateTileTemplate("http://tiles.example.org/osm/{z}/{x}/{y}.png?lang=es");
        Assert.True(r.IsValid, r.ErrorKey);
    }

    [Theory]
    [InlineData("https://tiles.example.org/{z}/{y}.png", MapTileTemplateValidator.ErrorPlaceholders)] // falta {x}
    [InlineData("https://tiles.example.org/{z}/{z}/{x}/{y}.png", MapTileTemplateValidator.ErrorPlaceholders)] // {z} duplicado
    [InlineData("https://{s}.tile.example.org/{z}/{x}/{y}.png", MapTileTemplateValidator.ErrorPlaceholders)] // {s}
    [InlineData("https://tiles.example.org/{z}/{x}/{y}{r}.png", MapTileTemplateValidator.ErrorPlaceholders)] // {r}
    [InlineData("https://tiles.example.org/{quadkey}/{z}/{x}/{y}", MapTileTemplateValidator.ErrorPlaceholders)] // {quadkey}
    [InlineData("javascript:alert(1)/{z}/{x}/{y}", MapTileTemplateValidator.ErrorScheme)]
    [InlineData("data:text/html;base64,PHNjcmlwdD4={z}{x}{y}", MapTileTemplateValidator.ErrorScheme)]
    [InlineData("file:///C:/tiles/{z}/{x}/{y}.png", MapTileTemplateValidator.ErrorScheme)]
    [InlineData("https://tiles.example.org/{z}/{x}/{y}.png\"onerror=\"x", MapTileTemplateValidator.ErrorCharacters)]
    [InlineData("https://tiles.example.org/<script>/{z}/{x}/{y}.png", MapTileTemplateValidator.ErrorCharacters)]
    [InlineData("https://tiles.example.org/{z}/{x}/{y}.png'", MapTileTemplateValidator.ErrorCharacters)]
    [InlineData("https://tiles.example.org/my tiles/{z}/{x}/{y}.png", MapTileTemplateValidator.ErrorCharacters)]
    [InlineData("https://user:pass@tiles.example.org/{z}/{x}/{y}.png", MapTileTemplateValidator.ErrorUrl)]
    [InlineData("https://api.mapbox.com/styles/v1/{z}/{x}/{y}", MapTileTemplateValidator.ErrorMapbox)]
    [InlineData("https://API.MAPBOX.com/{z}/{x}/{y}", MapTileTemplateValidator.ErrorMapbox)]
    [InlineData("https://a", MapTileTemplateValidator.ErrorLength)]
    [InlineData("", MapTileTemplateValidator.ErrorEmpty)]
    [InlineData("   ", MapTileTemplateValidator.ErrorEmpty)]
    public void InvalidTemplates_AreRejected(string template, string expectedKey)
    {
        var r = MapTileTemplateValidator.ValidateTileTemplate(template);
        Assert.False(r.IsValid);
        Assert.Equal(expectedKey, r.ErrorKey);
        Assert.Equal(string.Empty, r.Normalized);
    }

    [Fact]
    public void NullTemplate_IsRejected()
        => Assert.Equal(MapTileTemplateValidator.ErrorEmpty, MapTileTemplateValidator.ValidateTileTemplate(null).ErrorKey);

    [Fact]
    public void TooLongTemplate_IsRejected()
    {
        var template = "https://tiles.example.org/" + new string('a', 500) + "/{z}/{x}/{y}.png";
        Assert.True(template.Length > MapTileTemplateValidator.MaxLength);
        Assert.Equal(MapTileTemplateValidator.ErrorLength, MapTileTemplateValidator.ValidateTileTemplate(template).ErrorKey);
    }

    [Theory]
    [InlineData("<b>OSM</b>")]
    [InlineData("© OSM <script>alert(1)</script>")]
    [InlineData("a > b")]
    [InlineData("")]
    public void InvalidAttribution_IsRejected(string attribution)
    {
        var r = MapTileTemplateValidator.ValidateAttribution(attribution);
        Assert.False(r.IsValid);
        Assert.Equal(MapTileTemplateValidator.ErrorAttribution, r.ErrorKey);
    }

    [Fact]
    public void Attribution_PlainText_IsValid_AndEmptyFallsBackToOsm()
    {
        var ok = MapTileTemplateValidator.ValidateAttribution(" © Mis teselas & OSM ");
        Assert.True(ok.IsValid, ok.ErrorKey);
        Assert.Equal("© Mis teselas & OSM", ok.Normalized);
        Assert.False(MapTileTemplateValidator.ValidateAttribution(new string('x', 257)).IsValid);
        Assert.Equal(MapTileTemplateValidator.OsmAttribution, MapTileTemplateValidator.ResolveAttribution("   "));
        Assert.Equal(MapTileTemplateValidator.OsmAttribution, MapTileTemplateValidator.ResolveAttribution(null));
    }

    [Fact]
    public void StyleUrl_RejectsPlaceholdersAndUnsafeSchemes()
    {
        Assert.True(MapTileTemplateValidator.ValidateStyleUrl("https://demotiles.maplibre.org/style.json").IsValid);
        Assert.Equal(MapTileTemplateValidator.ErrorPlaceholders, MapTileTemplateValidator.ValidateStyleUrl("https://x.example.org/{z}/style.json").ErrorKey);
        Assert.Equal(MapTileTemplateValidator.ErrorScheme, MapTileTemplateValidator.ValidateStyleUrl("javascript:alert(1)//style").ErrorKey);
    }

    [Theory]
    [InlineData("https://tile.openstreetmap.org/{z}/{x}/{y}.png", true)]
    [InlineData("  HTTPS://TILE.OPENSTREETMAP.ORG/{z}/{x}/{y}.png  ", true)]
    [InlineData("http://tile.openstreetmap.org/{z}/{x}/{y}.png", true)]
    [InlineData("https://tiles.example.org/{z}/{x}/{y}.png", false)]
    [InlineData(null, false)]
    public void IsDefaultOsmTemplate_ComparesNormalized(string? template, bool expected)
        => Assert.Equal(expected, MapTileTemplateValidator.IsDefaultOsmTemplate(template));

    [Fact]
    public async Task SqliteSettings_DefaultIsOsmRaster_AndRejectsInvalidTemplate()
    {
        Assert.Equal(MapProvider.OsmRaster, SqliteAppSettingsService.DefaultMapSettings.Provider);
        Assert.Equal(MapTileTemplateValidator.OsmTileTemplate, SqliteAppSettingsService.DefaultMapSettings.TileUrlTemplate);
        Assert.Equal(MapTileTemplateValidator.OsmAttribution, SqliteAppSettingsService.DefaultMapSettings.Attribution);

        await using var fx = await SqliteTestFixture.CreateAsync();
        var service = fx.Get<IAppSettingsService>();
        var current = await service.GetMapSettingsAsync();
        Assert.Equal(MapProvider.OsmRaster, current.Provider);
        Assert.Equal(MapTileTemplateValidator.OsmTileTemplate, current.TileUrlTemplate);
        Assert.Equal(MapTileTemplateValidator.OsmAttribution, current.Attribution);

        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveMapSettingsAsync(current with { TileUrlTemplate = "javascript:alert(1)/{z}/{x}/{y}" }));
        await Assert.ThrowsAsync<ArgumentException>(() => service.SaveMapSettingsAsync(current with { Attribution = "<img src=x onerror=alert(1)>" }));
        Assert.Equal(current, await service.GetMapSettingsAsync());

        var invalid = await fx.Get<ISettingsCommandService>().SaveMapSettingsAsync(current with { TileUrlTemplate = "https://{s}.tile.example.org/{z}/{x}/{y}.png" });
        Assert.True(invalid.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, invalid.ErrorCode);
        Assert.Equal(current, await service.GetMapSettingsAsync());

        // Plantilla custom válida con atribución vacía → atribución OSM segura; centro y zoom se conservan.
        var custom = current with { TileUrlTemplate = "https://tiles.example.org/{z}/{x}/{y}.png", Attribution = "  " };
        var saved = await fx.Get<ISettingsCommandService>().SaveMapSettingsAsync(custom);
        Assert.True(saved.Succeeded, saved.ToString());
        var reloaded = await service.GetMapSettingsAsync();
        Assert.Equal("https://tiles.example.org/{z}/{x}/{y}.png", reloaded.TileUrlTemplate);
        Assert.Equal(MapTileTemplateValidator.OsmAttribution, reloaded.Attribution);
        Assert.Equal(current.DefaultCenter, reloaded.DefaultCenter);
        Assert.Equal(current.DefaultZoom, reloaded.DefaultZoom);
    }

    [Fact]
    public async Task UxDataUpgrade_UpdatesLegacyDemoSeed_RespectsCustom_AndIsIdempotent()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await SetRowAsync(fx, MapProvider.MapLibreVector, UxDataUpgrade.LegacyDemoStyleUrl, "https://tiles.example.org/{z}/{x}/{y}.png", "Antigua");

        await using (var db = fx.CreateDbContext())
        {
            Assert.True(await UxDataUpgrade.ApplyAsync(db));
        }
        var row = await GetRowAsync(fx);
        Assert.Equal(MapProvider.OsmRaster, row.MapProvider);
        Assert.Equal(MapTileTemplateValidator.OsmTileTemplate, row.MapTileUrlTemplate);
        Assert.Equal(MapTileTemplateValidator.OsmAttribution, row.MapAttribution);
        Assert.Equal(40.4168, row.MapCenterLatitude, 6);

        // Segunda pasada: no cambia nada.
        await using (var db = fx.CreateDbContext())
        {
            Assert.False(await UxDataUpgrade.ApplyAsync(db));
        }
        Assert.Equal(MapProvider.OsmRaster, (await GetRowAsync(fx)).MapProvider);

        // Configuración personalizada (otro estilo vectorial): se respeta.
        await SetRowAsync(fx, MapProvider.MapLibreVector, "https://styles.example.org/custom.json", "https://tiles.example.org/{z}/{x}/{y}.png", "Mía");
        await using (var db = fx.CreateDbContext())
        {
            Assert.False(await UxDataUpgrade.ApplyAsync(db));
        }
        row = await GetRowAsync(fx);
        Assert.Equal(MapProvider.MapLibreVector, row.MapProvider);
        Assert.Equal("https://styles.example.org/custom.json", row.MapStyleUrl);
        Assert.Equal("Mía", row.MapAttribution);

        // Raster personalizado: también se respeta.
        await SetRowAsync(fx, MapProvider.OsmRaster, UxDataUpgrade.LegacyDemoStyleUrl, "https://tiles.example.org/{z}/{x}/{y}.png", "Mía raster");
        await using (var db = fx.CreateDbContext())
        {
            Assert.False(await UxDataUpgrade.ApplyAsync(db));
        }
        Assert.Equal("https://tiles.example.org/{z}/{x}/{y}.png", (await GetRowAsync(fx)).MapTileUrlTemplate);
    }

    private static async Task SetRowAsync(SqliteTestFixture fx, MapProvider provider, string style, string tiles, string attribution)
    {
        await using var db = fx.CreateDbContext();
        var row = await db.AppSettings.SingleAsync(s => s.Id == AppSettingsEntity.SingletonId);
        row.MapProvider = provider;
        row.MapStyleUrl = style;
        row.MapTileUrlTemplate = tiles;
        row.MapAttribution = attribution;
        await db.SaveChangesAsync();
    }

    private static async Task<AppSettingsEntity> GetRowAsync(SqliteTestFixture fx)
    {
        await using var db = fx.CreateDbContext();
        return await db.AppSettings.AsNoTracking().SingleAsync(s => s.Id == AppSettingsEntity.SingletonId);
    }
}
