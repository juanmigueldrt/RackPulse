using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Naming;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Resources;
using RackPulse.Contracts.Search;
using RackPulse.Contracts.Services;
using RackPulse.Core.Traceability;
using RackPulse.Data.Localization;
using RackPulse.Data.Persistence;
using static RackPulse.Tests.P1TestHelpers;
using static RackPulse.Tests.P3TestHelpers;

namespace RackPulse.Tests;

/// <summary>
/// ORC-236 · Dominio Hostelería y Oficinas: catálogos únicos (<see cref="EndpointKindCatalog"/>,
/// <see cref="SiteCategoryCatalog"/>, <see cref="RoomCategoryCatalog"/>), prefijos de nombres, categoría de local
/// (SiteDto, JSON y CSV), búsqueda global e informes.
/// </summary>
public sealed class UxHospitalityCatalogTests
{
    private static readonly EndpointKind[] HospitalityKinds =
    {
        EndpointKind.PosTerminal, EndpointKind.KitchenPrinter, EndpointKind.OrderHandheld, EndpointKind.PaymentTerminal,
        EndpointKind.KitchenDisplay, EndpointKind.IpSpeaker, EndpointKind.DigitalSignage, EndpointKind.VoipPhone,
    };

    private static readonly string[] LegacyRoomCategories = { "CPD / Racks", "Oficinas", "Comunicaciones", "Almacén", "Sala de reuniones", "Otros" };

    // =====================================================================================================
    // EndpointKindCatalog
    // =====================================================================================================

    [Fact]
    public void EndpointKind_LegacyValuesKeepTheirOrder_AndNewOnesAreAppended()
    {
        Assert.Equal(0, (int)EndpointKind.Pc);
        Assert.Equal(1, (int)EndpointKind.AccessPoint);
        Assert.Equal(2, (int)EndpointKind.IpCamera);
        Assert.Equal(3, (int)EndpointKind.Printer);
        Assert.Equal(4, (int)EndpointKind.Other);
        Assert.Equal(Enumerable.Range(5, 8), HospitalityKinds.Select(k => (int)k));
        Assert.Equal(13, Enum.GetValues<EndpointKind>().Length);
    }

    [Fact]
    public void EndpointKindCatalog_CoversEveryKind_WithUniquePrefixes_DistinctLabels_ResourcesAndIcons()
    {
        var kinds = Enum.GetValues<EndpointKind>();
        Assert.Equal(kinds, EndpointKindCatalog.All.Select(i => i.Kind));
        Assert.Equal(EndpointKindCatalog.All.Count, EndpointKindCatalog.All.Select(i => i.Prefix).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(HospitalityKinds, EndpointKindCatalog.Hospitality.Select(i => i.Kind));

        var es = ReadResw("es-ES");
        var en = ReadResw("en-US");
        var iconKeys = IconKeys();
        foreach (var info in EndpointKindCatalog.All)
        {
            Assert.Same(info, EndpointKindCatalog.Get(info.Kind));
            Assert.False(string.IsNullOrWhiteSpace(info.LabelEs), info.Kind.ToString());
            Assert.False(string.IsNullOrWhiteSpace(info.LabelEn), info.Kind.ToString());
            Assert.NotEqual(info.LabelEs, info.LabelEn);
            Assert.Equal(info.LabelEs, EndpointKindCatalog.Label(info.Kind, "es-ES"));
            Assert.Equal(info.LabelEn, EndpointKindCatalog.Label(info.Kind, "en-US"));
            Assert.Equal(info.LabelEs, EndpointKindCatalog.Label(info.Kind, null));
            Assert.True(es.ContainsKey(info.ResourceKey), $"Falta {info.ResourceKey} en es-ES.");
            Assert.True(en.ContainsKey(info.ResourceKey), $"Falta {info.ResourceKey} en en-US.");
            Assert.Equal(info.LabelEs, es[info.ResourceKey]);
            Assert.Equal(info.LabelEn, en[info.ResourceKey]);
            Assert.Contains(info.IconKey, iconKeys);
            Assert.Equal(info.Kind, EndpointKindCatalog.FromLabel(info.LabelEs));
            Assert.Equal(info.Kind, EndpointKindCatalog.FromLabel(info.LabelEn));
        }

        // Prefijos y PoE por defecto de la especificación.
        var expected = new Dictionary<EndpointKind, (string Prefix, bool Poe)>
        {
            [EndpointKind.PosTerminal] = ("TPV", false),
            [EndpointKind.KitchenPrinter] = ("IMC", false),
            [EndpointKind.OrderHandheld] = ("PDA", false),
            [EndpointKind.PaymentTerminal] = ("DAT", false),
            [EndpointKind.KitchenDisplay] = ("KDS", false),
            [EndpointKind.IpSpeaker] = ("ALT", true),
            [EndpointKind.DigitalSignage] = ("TV", false),
            [EndpointKind.VoipPhone] = ("TEL", true),
            [EndpointKind.AccessPoint] = ("AP", true),
            [EndpointKind.IpCamera] = ("CAM", true),
        };
        foreach (var (kind, (prefix, poe)) in expected)
        {
            Assert.Equal(prefix, EndpointKindCatalog.Get(kind).Prefix);
            Assert.Equal(poe, EndpointKindCatalog.Get(kind).DefaultPoe);
        }

        Assert.Equal("Punto de acceso Wi-Fi", EndpointKindCatalog.Label(EndpointKind.AccessPoint, "es-ES"));
        Assert.Equal("CCTV camera / NVR", EndpointKindCatalog.Label(EndpointKind.IpCamera, "en-US"));
        Assert.Equal("Pantalla KDS", EndpointKindCatalog.Label(EndpointKind.KitchenDisplay));
    }

    [Theory]
    [InlineData(EndpointKind.PosTerminal, "tpv")]
    [InlineData(EndpointKind.PosTerminal, "Caja")]
    [InlineData(EndpointKind.KitchenDisplay, "kds")]
    [InlineData(EndpointKind.KitchenPrinter, "comandas")]
    [InlineData(EndpointKind.PaymentTerminal, "datafono")]
    [InlineData(EndpointKind.VoipPhone, "telefono")]
    [InlineData(EndpointKind.IpSpeaker, "hilo musical")]
    [InlineData(EndpointKind.AccessPoint, "wifi")]
    public void EndpointKindCatalog_MatchesQuery_ByLabelKeyOrKeyword_IgnoringAccents(EndpointKind kind, string query)
    {
        Assert.True(EndpointKindCatalog.MatchesQuery(kind, query));
        Assert.Contains(kind, EndpointKindCatalog.KindsMatching(query));
        Assert.False(EndpointKindCatalog.MatchesQuery(kind, "zzz-no-existe"));
        Assert.False(EndpointKindCatalog.MatchesQuery(kind, "  "));
    }

    // =====================================================================================================
    // Categorías de local y de sala
    // =====================================================================================================

    [Fact]
    public void SiteAndRoomCategoryCatalogs_HaveResources_AndKeepLegacyRoomCategories()
    {
        var es = ReadResw("es-ES");
        var en = ReadResw("en-US");

        Assert.Equal(new[] { "Restaurant", "BarCafe", "Office", "Industrial", "DataCenter", "Warehouse", "Other" }, SiteCategoryCatalog.All.Select(s => s.Key));
        foreach (var site in SiteCategoryCatalog.All)
        {
            Assert.True(site.Key.Length <= SiteCategoryCatalog.MaxLength);
            Assert.NotEqual(site.LabelEs, site.LabelEn);
            Assert.Equal(site.LabelEs, es[site.ResourceKey]);
            Assert.Equal(site.LabelEn, en[site.ResourceKey]);
            Assert.Equal(site.Key, SiteCategoryCatalog.Normalize(site.LabelEs));
            Assert.Equal(site.Key, SiteCategoryCatalog.Normalize(site.LabelEn));
            Assert.Equal(site.Key, SiteCategoryCatalog.Normalize(site.Key.ToLowerInvariant()));
        }

        Assert.True(es.ContainsKey(SiteCategoryCatalog.NoneResourceKey) && en.ContainsKey(SiteCategoryCatalog.NoneResourceKey));
        Assert.Null(SiteCategoryCatalog.Normalize(null));
        Assert.Null(SiteCategoryCatalog.Normalize("   "));
        Assert.Equal("Sin categoría", SiteCategoryCatalog.Label(null, "es-ES"));
        Assert.Equal("No category", SiteCategoryCatalog.Label(null, "en-US"));
        Assert.Equal("Bar / Café", SiteCategoryCatalog.Label("BarCafe", "en-US"));
        Assert.Equal("Personalizada", SiteCategoryCatalog.Label("Personalizada", "en-US")); // desconocida → tal cual
        Assert.True(SiteCategoryCatalog.MatchesQuery("Restaurant", "restaurante"));
        Assert.True(SiteCategoryCatalog.MatchesQuery("BarCafe", "cafeteria"));
        Assert.False(SiteCategoryCatalog.MatchesQuery(null, "restaurante"));

        // Salas: las 6 heredadas como valor canónico, en su orden, más las 7 nuevas; «Sala de reuniones» sin duplicar.
        var values = RoomCategoryCatalog.All.Select(r => r.CanonicalValue).ToList();
        Assert.Equal(LegacyRoomCategories, RoomCategoryCatalog.LegacyValues);
        Assert.Equal(LegacyRoomCategories, values.Take(LegacyRoomCategories.Length));
        foreach (var value in new[] { "Barra", "Comedor / Salón", "Cocina", "Terraza", "Almacén / Cámara", "Caja / Recepción", "Despacho" })
            Assert.Contains(value, values);
        Assert.Equal(values.Count, values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Single(values, v => v == "Sala de reuniones");
        foreach (var room in RoomCategoryCatalog.All)
        {
            Assert.NotEqual(room.LabelEs, room.LabelEn);
            Assert.Equal(room.LabelEs, es[room.ResourceKey]);
            Assert.Equal(room.LabelEn, en[room.ResourceKey]);
            Assert.Equal(room.CanonicalValue, RoomCategoryCatalog.ToCanonical(room.LabelEn));
            Assert.Equal(room.CanonicalValue, RoomCategoryCatalog.ToCanonical(room.LabelEs));
        }

        Assert.Equal("Kitchen", RoomCategoryCatalog.Label("Cocina", "en-US"));
        Assert.Equal("Bodega privada", RoomCategoryCatalog.ToCanonical("  Bodega privada "));
        Assert.Equal("Bodega privada", RoomCategoryCatalog.Label("Bodega privada", "en-US"));
        Assert.True(RoomCategoryCatalog.MatchesQuery("Cocina", "kitchen"));
        Assert.True(RoomCategoryCatalog.MatchesQuery("Barra", "barra"));

        Assert.True(es.ContainsKey("Catalog_PaletteGroupHospitality") && en.ContainsKey("Catalog_PaletteGroupHospitality"));
        Assert.NotEqual(es["Catalog_PaletteGroupHospitality"], en["Catalog_PaletteGroupHospitality"]);
    }

    // =====================================================================================================
    // Esquema de nombres
    // =====================================================================================================

    [Fact]
    public async Task NamingScheme_SuggestsHospitalityPrefixes()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using (var db = fx.CreateDbContext())
            await P3DataUpgrade.ApplyAsync(db);
        var naming = fx.Get<INamingSchemeService>();
        var config = await naming.GetConfigAsync();

        foreach (var info in EndpointKindCatalog.All)
        {
            var category = NamingCategory.ForEndpoint(info.Kind);
            Assert.Contains(config.Rules, r => r.Category == category);
            Assert.Equal(info.Prefix, config.RuleFor(category).Prefix);
        }

        var expected = new Dictionary<EndpointKind, string>
        {
            [EndpointKind.PosTerminal] = "TPV-01",
            [EndpointKind.KitchenDisplay] = "KDS-01",
            [EndpointKind.KitchenPrinter] = "IMC-01",
            [EndpointKind.OrderHandheld] = "PDA-01",
            [EndpointKind.PaymentTerminal] = "DAT-01",
            [EndpointKind.IpSpeaker] = "ALT-01",
            [EndpointKind.DigitalSignage] = "TV-01",
            [EndpointKind.VoipPhone] = "TEL-01",
        };
        foreach (var (kind, name) in expected)
        {
            var generated = await naming.GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.ForEndpoint(kind)));
            Assert.True(generated.Succeeded, generated.ToString());
            Assert.Equal(name, generated.Value);
        }

        // Ocupado TPV-01 → sugiere TPV-02.
        var commands = fx.Get<IInfrastructureCommandService>();
        Assert.True((await commands.CreateEndpointAsync(new EndpointDraft("TPV-01", EndpointKind.PosTerminal))).Succeeded);
        Assert.Equal("TPV-02", (await naming.GenerateNameAsync(new GenerateDeviceNameRequest(NamingCategory.ForEndpoint(EndpointKind.PosTerminal)))).Value);
    }

    // =====================================================================================================
    // Categoría de local: SiteDto, JSON y CSV
    // =====================================================================================================

    [Fact]
    public async Task SiteCategory_RoundTrips_ThroughCommands_Query_Json_AndCsv()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var queries = fx.Get<ISiteQueryService>();

        var created = await sites.CreateSiteAsync(new SiteDraft("Restaurante ORC-236", "Calle Mayor 1", "Madrid", "Operativo", new GeoPoint(40.41, -3.70),
            Category: "Restaurante"));
        Assert.True(created.Succeeded, created.ToString());
        Assert.Equal(SiteCategoryCatalog.Restaurant, created.Value!.Category); // la etiqueta se normaliza a la clave
        var id = created.Value.Id;
        Assert.Equal("Restaurant", (await queries.GetSitesAsync()).Single(s => s.Id == id).Category);

        // Editar sin categoría (nula) la conserva; vacía la quita; otra clave la cambia.
        var keep = await sites.UpdateSiteAsync(id, new SiteDraft("Restaurante ORC-236", "Calle Mayor 1", "Madrid", "Operativo", new GeoPoint(40.41, -3.70)));
        Assert.Equal("Restaurant", keep.Value!.Category);
        var clear = await sites.UpdateSiteAsync(id, new SiteDraft("Restaurante ORC-236", "Calle Mayor 1", "Madrid", "Operativo", new GeoPoint(40.41, -3.70), Category: ""));
        Assert.Null(clear.Value!.Category);
        var restore = await sites.UpdateSiteAsync(id, new SiteDraft("Restaurante ORC-236", "Calle Mayor 1", "Madrid", "Operativo", new GeoPoint(40.41, -3.70), Category: "Restaurant"));
        Assert.Equal("Restaurant", restore.Value!.Category);

        // Los locales sembrados siguen sin categoría.
        Assert.Null((await queries.GetSitesAsync()).Single(s => s.Name == HqSiteName).Category);

        // JSON: exportar → importar en base vacía (ReplaceAll) conserva la categoría.
        var json = await fx.Get<IInfrastructureJsonPortService>().ExportAllToJsonAsync();
        var node = JsonNode.Parse(json)!;
        Assert.Equal(InfrastructureExportPackage.CurrentSchemaVersion, node["schemaVersion"]!.GetValue<int>());
        Assert.Equal(1, InfrastructureExportPackage.CurrentSchemaVersion);
        var exportedSite = node["sites"]!.AsArray().Single(s => s!["name"]!.GetValue<string>() == "Restaurante ORC-236")!;
        Assert.Equal("Restaurant", exportedSite["category"]!.GetValue<string>());

        await using var target = await SqliteTestFixture.CreateAsync(seed: false);
        var applied = await target.Get<IInfrastructureJsonPortService>().ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.True(applied.Succeeded, applied.ErrorMessage);
        Assert.Equal("Restaurant", (await target.Get<ISiteQueryService>().GetSitesAsync()).Single(s => s.Id == id).Category);

        // Retrocompatibilidad: un paquete sin «category» se importa con categoría nula.
        foreach (var s in node["sites"]!.AsArray()) s!.AsObject().Remove("category");
        await using var legacy = await SqliteTestFixture.CreateAsync(seed: false);
        var legacyApplied = await legacy.Get<IInfrastructureJsonPortService>().ApplyImportFromJsonAsync(node.ToJsonString(), InfrastructureImportMode.ReplaceAll);
        Assert.True(legacyApplied.Succeeded, legacyApplied.ErrorMessage);
        Assert.All(await legacy.Get<ISiteQueryService>().GetSitesAsync(), s => Assert.Null(s.Category));

        // CSV (Recursos · Locales): columna «Categoría» / «Category» al final, etiqueta localizada.
        var exports = fx.Get<IResourceExportService>();
        var esCsv = ParseCsv((await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Sites), ResourceExportFormat.Csv, Culture: "es-ES"))).Content!);
        var enCsv = ParseCsv((await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Sites), ResourceExportFormat.Csv, Culture: "en-US"))).Content!);
        Assert.Equal("Categoría", esCsv[0][^1]);
        Assert.Equal("Category", enCsv[0][^1]);
        Assert.Equal("Restaurante", esCsv.Single(r => r[0] == "Restaurante ORC-236")[^1]);
        Assert.Equal("Restaurant", enCsv.Single(r => r[0] == "Restaurante ORC-236")[^1]);
        Assert.Equal(string.Empty, esCsv.Single(r => r[0] == HqSiteName)[^1] ?? string.Empty);

        // La búsqueda de la pestaña también encuentra el local por su categoría.
        var filtered = ParseCsv((await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Sites, SearchText: "restaurante"), ResourceExportFormat.Csv))).Content!);
        Assert.Contains(filtered.Skip(1), r => r[0] == "Restaurante ORC-236");
    }

    // =====================================================================================================
    // Salas
    // =====================================================================================================

    [Fact]
    public async Task RoomCategories_KitchenAndBar_ArePersisted()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Bar ORC-236");

        var kitchen = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Cocina principal", RoomCategoryCatalog.ToCanonical("Kitchen"), Rect(0, 0, 100, 100)));
        Assert.True(kitchen.Succeeded, kitchen.ToString());
        var bar = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Barra", "Barra", Rect(200, 0, 100, 100)));
        Assert.True(bar.Succeeded, bar.ToString());
        Assert.Equal("Cocina", kitchen.Value!.Category);
        Assert.Equal("Barra", bar.Value!.Category);

        // Valor personalizado desconocido: se conserva tal cual.
        var custom = await sites.UpdateRoomAsync(bar.Value.Id, new RoomDraft(floor.Id, "Barra", RoomCategoryCatalog.ToCanonical("Bodega privada"), Rect(200, 0, 100, 100)));
        Assert.True(custom.Succeeded, custom.ToString());
        Assert.Equal("Bodega privada", custom.Value!.Category);

        await using var db = fx.CreateDbContext();
        Assert.Equal("Cocina", (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == kitchen.Value.Id.Value)).Category);
        Assert.Equal("Bodega privada", (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == bar.Value.Id.Value)).Category);
    }

    // =====================================================================================================
    // Búsqueda global
    // =====================================================================================================

    [Fact]
    public async Task GlobalSearch_FindsSiteByCategory_EndpointByKindKeyword_AndRoomByCategory()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var site = await sites.CreateSiteAsync(new SiteDraft("La Taberna ORC-236", "Plaza 2", "Sevilla", "Operativo", new GeoPoint(37.38, -5.98),
            Category: SiteCategoryCatalog.Restaurant));
        Assert.True(site.Succeeded, site.ToString());
        var floor = await sites.CreateFloorAsync(new FloorDraft(site.Value!.Id, "P0", 0, 800, 600, 20));
        var room = await sites.CreateRoomAsync(new RoomDraft(floor.Value!.Id, "Zona caliente", "Cocina", Rect(0, 0, 100, 100)));
        Assert.True(room.Succeeded, room.ToString());

        var commands = fx.Get<IInfrastructureCommandService>();
        var pos = await commands.CreateEndpointAsync(new EndpointDraft("CAJA-ORC236-01", EndpointKind.PosTerminal));
        var kds = await commands.CreateEndpointAsync(new EndpointDraft("PANTALLA-ORC236-01", EndpointKind.KitchenDisplay));
        Assert.True(pos.Succeeded && kds.Succeeded);

        var search = fx.Get<IGlobalSearchService>();

        var bySite = await search.SearchAsync("restaurante");
        var siteGroup = Assert.Single(bySite, g => g.Category == GlobalSearchCategory.Site);
        Assert.Contains(siteGroup.Items, i => i.EntityId == site.Value.Id.Value && i.TargetSiteId == site.Value.Id.Value);

        var byKds = await search.SearchAsync("kds");
        Assert.Contains(byKds.Where(g => g.Category == GlobalSearchCategory.Endpoint).SelectMany(g => g.Items), i => i.EntityId == kds.Value!.Id.Value);

        var byTpv = await search.SearchAsync("tpv");
        Assert.Contains(byTpv.Where(g => g.Category == GlobalSearchCategory.Endpoint).SelectMany(g => g.Items), i => i.EntityId == pos.Value!.Id.Value);

        var byKitchen = await search.SearchAsync("cocina");
        var roomGroup = Assert.Single(byKitchen, g => g.Category == GlobalSearchCategory.Room);
        var roomHit = Assert.Single(roomGroup.Items, i => i.EntityId == room.Value!.Id.Value);
        Assert.Equal(floor.Value.Id.Value, roomHit.TargetFloorId);

        // En inglés también: «kitchen» encuentra la sala.
        Assert.Contains((await search.SearchAsync("kitchen")).SelectMany(g => g.Items), i => i.EntityId == room.Value!.Id.Value);
    }

    // =====================================================================================================
    // Informes
    // =====================================================================================================

    [Fact]
    public void ReportTextProvider_HasEndpointKindAndSiteCategoryLabels_InBothLanguages()
    {
        var provider = ReportTextProvider.Default;
        foreach (var info in EndpointKindCatalog.All)
        {
            Assert.Contains(info.PdfTextKey, ReportTextProvider.Keys);
            Assert.Contains(info.CsvTextKey, ReportTextProvider.Keys);
            Assert.Equal(info.LabelEs, provider.Get(info.PdfTextKey, "es-ES"));
            Assert.Equal(info.LabelEn, provider.Get(info.PdfTextKey, "en-US"));
            Assert.Equal(info.LabelEn, provider.Get(info.CsvTextKey, "en"));
        }

        foreach (var info in SiteCategoryCatalog.All)
        {
            Assert.Equal(info.LabelEs, provider.Get(info.PdfTextKey, "es-ES"));
            Assert.Equal(info.LabelEn, provider.Get(info.CsvTextKey, "en-US"));
        }

        Assert.Equal("Pantalla KDS", provider.Get("Pdf_EndpointKind_KitchenDisplay", "es-ES"));
        Assert.Equal("POS / Cash register", provider.Get("Csv_EndpointKind_PosTerminal", "en-US"));
        Assert.Equal("Restaurant", provider.Get("Pdf_SiteCategory_Restaurant", "en-US"));
        Assert.Equal("Restaurante", provider.Get("Csv_SiteCategory_Restaurant", "es-ES"));

        // La regla del 80 % de textos distintos sigue cumpliéndose con las claves nuevas.
        var different = ReportTextProvider.Keys.Count(k => provider.Get(k, "es-ES") != provider.Get(k, "en-US"));
        Assert.True(different > ReportTextProvider.Keys.Count * 0.8);
    }

    [Fact]
    public void TraceLabels_ComeFromTheCatalog_AndResolveBackToTheKind()
    {
        foreach (var kind in Enum.GetValues<EndpointKind>())
        {
            var label = PortTraceDtoBuilder.KindLabel(kind);
            Assert.Equal(EndpointKindCatalog.Label(kind, "es-ES"), label);
            Assert.Equal(kind, EndpointKindCatalog.FromLabel(label));
        }
    }

    [Theory]
    [InlineData("es-ES")]
    [InlineData("en-US")]
    public async Task PdfReport_SiteWithCategoryAndHospitalityEndpoints_GeneratesInEachLanguage(string culture)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var hq = (await fx.Get<ISiteQueryService>().GetSitesAsync()).Single(s => s.Name == HqSiteName);
        var updated = await sites.UpdateSiteAsync(hq.Id, new SiteDraft(hq.Name, hq.Address, hq.City, hq.Status, hq.Location, hq.Notes, Category: SiteCategoryCatalog.Office));
        Assert.True(updated.Succeeded, updated.ToString());
        Assert.True((await fx.Get<IInfrastructureCommandService>().CreateEndpointAsync(new EndpointDraft("TEL-ORC236-01", EndpointKind.VoipPhone))).Succeeded);

        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests", $"orc236-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, $"informe-{culture}.pdf");
            var result = await fx.Get<IPdfReportService>().GenerateReportAsync(new PdfReportRequest(PdfReportScopeKind.Site, hq.Id.Value, path, Culture: culture));
            Assert.True(result.Success, result.ErrorMessage);
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(bytes, 0, 5));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* temporal */ }
        }
    }

    // =====================================================================================================
    // Utilidades
    // =====================================================================================================

    private static Dictionary<string, string> ReadResw(string language)
    {
        var path = Path.Combine(RepoRoot(), "src", "RackPulse.App", "Strings", language, "Resources.resw");
        var doc = XDocument.Load(path);
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var data in doc.Root!.Elements("data"))
            map[(string)data.Attribute("name")!] = (string?)data.Element("value") ?? string.Empty;
        return map;
    }

    private static HashSet<string> IconKeys()
    {
        var path = Path.Combine(RepoRoot(), "src", "RackPulse.App", "Themes", "Icons.xaml");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Load(path);
        return doc.Root!.Elements()
            .Select(e => (string?)e.Attribute(x + "Key"))
            .Where(k => k is not null)
            .Select(k => k!)
            .ToHashSet(StringComparer.Ordinal);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RackPulse.sln")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("No se encontró RackPulse.sln.");
    }
}
