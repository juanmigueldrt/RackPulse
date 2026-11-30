using System.Text;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Resources;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using static RackPulse.Tests.P1TestHelpers;
using static RackPulse.Tests.P3TestHelpers;

namespace RackPulse.Tests;

/// <summary>P3 · ORC-227: exportación CSV/PDF de las pestañas de Recursos.</summary>
public sealed class P3ResourceExportTests
{
    private static readonly Dictionary<ResourceTab, (string Stem, string[] Headers)> Spanish = new()
    {
        [ResourceTab.Sites] = ("locales", new[] { "Nombre", "Dirección", "Ciudad", "Plantas", "Racks", "Rosetas", "Estado", "Responsable", "Categoría" }),
        [ResourceTab.Floors] = ("pisos", new[] { "Local", "Planta", "Nivel", "Superficie (m²)", "Habitaciones", "Racks", "Responsable" }),
        [ResourceTab.Rooms] = ("habitaciones", new[] { "Local", "Planta", "Habitación", "Categoría", "Rosetas", "Racks", "Responsable", "Origen del responsable" }),
        [ResourceTab.Devices] = ("dispositivos", new[]
        {
            "ID", "Nombre", "Tipo", "Fabricante", "Modelo", "Nº de serie", "Local", "Planta", "Sala", "Rack", "Posición U", "Altura (U)",
            "Puertos en uso", "Puertos totales", "Fecha de compra", "Puesta en servicio", "Responsable", "Origen del responsable",
        }),
        [ResourceTab.Ports] = ("puertos", new[] { "Equipo", "Rack", "Puerto", "Medio", "Estado", "Velocidad", "VLAN", "PoE", "Destino" }),
        [ResourceTab.Connections] = ("conexiones", new[] { "Origen", "Medio / Tipo", "Panel", "Roseta", "Destino", "Estado", "VLAN", "Velocidad" }),
    };

    /// <summary>Datos con responsables: «Sede Export» → P0 (Luis Gil) → salas «Heredada» y «Propia» (Ana) → rack con 2 equipos.</summary>
    private sealed record Scenario(SiteDto Site, FloorDto Floor, RoomDto Inherited, RoomDto Own, RackSummaryDto Rack, RackDeviceDto InheritedDevice, RackDeviceDto OwnDevice);

    private static async Task<Scenario> BuildScenarioAsync(SqliteTestFixture fx)
    {
        var sites = fx.Get<ISiteCommandService>();
        var racks = fx.Get<IRackCommandService>();
        var site = (await sites.CreateSiteAsync(new SiteDraft("Sede Export", "C/ Export 1", "Sevilla", "Operativo", new GeoPoint(37.4, -6), ResponsiblePerson: "Directora Export"))).Value!;
        var floor = (await sites.CreateFloorAsync(new FloorDraft(site.Id, "P0 Export", 0, 800, 600, 20, ResponsiblePerson: "Luis Gil"))).Value!;
        var inherited = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Heredada", "Técnica", Rect(0, 0, 300, 300)))).Value!;
        var own = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Propia", "Oficina", Rect(400, 0, 300, 300), "Ana Torres"))).Value!;
        var rack = (await racks.CreateRackAsync(new CreateRackCommand("RACK-EXPORT", "P0", 24))).Value!;
        // Colocación desde el plano (asigna la sala por posición).
        var placed = await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(100, 100), 0));
        Assert.Equal(inherited.Id, placed.Value!.RoomId);
        var d1 = (await racks.CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Switch, 1, Name: "SW-EXPORT-01", Rj45Count: 8))).Value!;
        var d2 = (await racks.CreateDeviceAsync(new CreateDeviceCommand(rack.Id, DeviceKind.Server, 3, 2, Name: "SRV-EXPORT-01", ResponsiblePerson: "Pedro \"Peter\"; Ruiz"))).Value!;
        return new Scenario(site, floor, inherited, own, rack, d1, d2);
    }

    // =====================================================================================================
    // CSV
    // =====================================================================================================

    [Theory]
    [InlineData(ResourceTab.Sites)]
    [InlineData(ResourceTab.Floors)]
    [InlineData(ResourceTab.Rooms)]
    [InlineData(ResourceTab.Devices)]
    [InlineData(ResourceTab.Ports)]
    [InlineData(ResourceTab.Connections)]
    public async Task Csv_EveryTab_IsUtf8BomRfc4180_WithSpanishHeadersAndConsistentRows(ResourceTab tab)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await BuildScenarioAsync(fx);
        var result = await fx.Get<IResourceExportService>().ExportAsync(new ResourceExportRequest(new ResourceFilterDto(tab), ResourceExportFormat.Csv));

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(ResourceExportFormat.Csv, result.Format);
        Assert.Null(result.OutputFilePath);
        var (stem, headers) = Spanish[tab];
        Assert.Matches($"recursos-{stem}.*\\.csv$", result.SuggestedFileName);
        var bytes = result.Content!;
        Assert.Equal(Utf8Bom, bytes.Take(3).ToArray());
        var text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.EndsWith("\r\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain('﻿', text);

        var rows = ParseCsv(bytes);
        Assert.Equal(headers, rows[0]);
        Assert.True(result.RowCount > 0, $"La semilla debería tener filas en {tab}.");
        Assert.Equal(result.RowCount + 1, rows.Count);
        Assert.All(rows, r => Assert.Equal(headers.Length, r.Count));
        Assert.False(result.Truncated);
    }

    [Fact]
    public async Task Csv_ResponsibleColumns_ShowEffectiveValueAndInheritanceSource_AndEscapeQuotes()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await BuildScenarioAsync(fx);
        var exports = fx.Get<IResourceExportService>();

        var rooms = ParseCsv((await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Rooms, FloorId: s.Floor.Id), ResourceExportFormat.Csv))).Content!);
        var heredada = rooms.Single(r => r[2] == "Heredada");
        Assert.Equal(("Luis Gil", "Heredado de planta"), (heredada[6], heredada[7]));
        var propia = rooms.Single(r => r[2] == "Propia");
        Assert.Equal(("Ana Torres", "Propio"), (propia[6], propia[7]));

        var devicesResult = await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Devices, RoomId: s.Inherited.Id), ResourceExportFormat.Csv));
        var devices = ParseCsv(devicesResult.Content!);
        Assert.Equal(3, devices.Count); // cabecera + 2 equipos del rack de la sala
        var sw = devices.Single(r => r[1] == "SW-EXPORT-01");
        Assert.Equal(("Luis Gil", "Heredado de planta"), (sw[16], sw[17]));
        Assert.Equal(("Sede Export", "P0 Export", "Heredada", "RACK-EXPORT"), (sw[6], sw[7], sw[8], sw[9]));
        Assert.Equal(("U1", "1"), (sw[10], sw[11]));
        var srv = devices.Single(r => r[1] == "SRV-EXPORT-01");
        Assert.Equal(("Pedro \"Peter\"; Ruiz", "Propio"), (srv[16], srv[17]));
        Assert.Equal(("Servidor", "U3–U4", "2"), (srv[2], srv[10], srv[11]));
        // RFC 4180: el campo con comillas y separador va entrecomillado y con comillas dobladas.
        Assert.Contains("\"Pedro \"\"Peter\"\"; Ruiz\"", Encoding.UTF8.GetString(devicesResult.Content!), StringComparison.Ordinal);

        var sitesCsv = ParseCsv((await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Sites, SiteId: s.Site.Id), ResourceExportFormat.Csv))).Content!);
        Assert.Equal("Directora Export", Assert.Single(sitesCsv.Skip(1))[7]);
        var floorsCsv = ParseCsv((await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Floors, SiteId: s.Site.Id), ResourceExportFormat.Csv))).Content!);
        Assert.Equal("Luis Gil", Assert.Single(floorsCsv.Skip(1))[6]);
    }

    // =====================================================================================================
    // PDF
    // =====================================================================================================

    [Theory]
    [InlineData(ResourceTab.Sites, "es-ES")]
    [InlineData(ResourceTab.Floors, "es-ES")]
    [InlineData(ResourceTab.Rooms, "es-ES")]
    [InlineData(ResourceTab.Devices, "es-ES")]
    [InlineData(ResourceTab.Ports, "es-ES")]
    [InlineData(ResourceTab.Connections, "es-ES")]
    [InlineData(ResourceTab.Devices, "en-US")]
    [InlineData(ResourceTab.Rooms, "en-US")]
    public async Task Pdf_EveryTab_WritesValidPdfFile(ResourceTab tab, string culture)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await BuildScenarioAsync(fx);
        var dir = NewTempDirectory("p3-export-pdf");
        try
        {
            var path = Path.Combine(dir, "sub", $"{tab}.pdf");
            var result = await fx.Get<IResourceExportService>().ExportAsync(new ResourceExportRequest(new ResourceFilterDto(tab), ResourceExportFormat.Pdf, path, Culture: culture));
            Assert.True(result.Success, result.ErrorMessage);
            Assert.Equal(Path.GetFullPath(path), result.OutputFilePath);
            Assert.Null(result.Content);
            Assert.EndsWith(".pdf", result.SuggestedFileName, StringComparison.Ordinal);
            Assert.True(result.RowCount > 0);
            var bytes = await File.ReadAllBytesAsync(path);
            Assert.True(bytes.Length > 1000);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString(bytes, 0, 5));
            Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp")); // escritura atómica sin restos
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task Pdf_WithoutOutputPath_Fails_AndEmptyFilterStillProducesPdf()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var exports = fx.Get<IResourceExportService>();
        var missing = await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Devices), ResourceExportFormat.Pdf));
        Assert.False(missing.Success);
        Assert.Equal("Indica la ruta del archivo PDF de destino.", missing.ErrorMessage);

        var dir = NewTempDirectory("p3-export-empty");
        try
        {
            var path = Path.Combine(dir, "vacio.pdf");
            var empty = await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Devices, SearchText: "zz-no-existe-zz"), ResourceExportFormat.Pdf, path));
            Assert.True(empty.Success, empty.ErrorMessage);
            Assert.Equal(0, empty.RowCount);
            Assert.Equal("%PDF-", Encoding.ASCII.GetString((await File.ReadAllBytesAsync(path))[..5]));
        }
        finally
        {
            TryDelete(dir);
        }
    }

    // =====================================================================================================
    // Filtros
    // =====================================================================================================

    [Fact]
    public async Task Filter_SearchVisibleIdsAndHierarchy_AreRespected()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await BuildScenarioAsync(fx);
        var exports = fx.Get<IResourceExportService>();
        var allDevices = await fx.Get<IResourceQueryService>().GetDeviceRowsAsync();

        async Task<List<List<string?>>> Csv(ResourceFilterDto filter, IReadOnlyList<Guid>? visible = null)
        {
            var r = await exports.ExportAsync(new ResourceExportRequest(filter, ResourceExportFormat.Csv, VisibleIds: visible));
            Assert.True(r.Success, r.ErrorMessage);
            var rows = ParseCsv(r.Content!);
            Assert.Equal(r.RowCount + 1, rows.Count);
            return rows;
        }

        // Búsqueda (sin distinguir mayúsculas, sobre nombre/rack/tipo…).
        var search = await Csv(new ResourceFilterDto(ResourceTab.Devices, SearchText: "  export-01 "));
        Assert.Equal(new[] { "SRV-EXPORT-01", "SW-EXPORT-01" }, search.Skip(1).Select(r => r[1]).OrderBy(n => n));
        Assert.Equal(new[] { "SRV-EXPORT-01" }, (await Csv(new ResourceFilterDto(ResourceTab.Devices, SearchText: "servidor"))).Skip(1).Where(r => r[9] == "RACK-EXPORT").Select(r => r[1]));
        Assert.Single((await Csv(new ResourceFilterDto(ResourceTab.Rooms, SearchText: "propia"))).Skip(1));

        // VisibleIds: exactamente esas filas, en ese orden, ignorando ids desconocidos y la búsqueda.
        var visible = new[] { s.OwnDevice.Id.Value, Guid.NewGuid(), s.InheritedDevice.Id.Value, s.OwnDevice.Id.Value };
        var byIds = await Csv(new ResourceFilterDto(ResourceTab.Devices, SearchText: "nada-coincide"), visible);
        Assert.Equal(new[] { "SRV-EXPORT-01", "SW-EXPORT-01" }, byIds.Skip(1).Select(r => r[1]));
        Assert.Single((await Csv(new ResourceFilterDto(ResourceTab.Rooms), new[] { s.Own.Id.Value })).Skip(1));
        Assert.Single((await Csv(new ResourceFilterDto(ResourceTab.Devices), Array.Empty<Guid>())));

        // Jerarquía: local / planta / sala.
        var bySite = await Csv(new ResourceFilterDto(ResourceTab.Devices, SiteId: s.Site.Id));
        Assert.Equal(2, bySite.Count - 1);
        Assert.All(bySite.Skip(1), r => Assert.Equal("Sede Export", r[6]));
        Assert.Equal(2, (await Csv(new ResourceFilterDto(ResourceTab.Devices, FloorId: s.Floor.Id))).Count - 1);
        Assert.Empty((await Csv(new ResourceFilterDto(ResourceTab.Devices, RoomId: s.Own.Id))).Skip(1));
        var hq = await fx.SiteAsync(HqSiteName);
        var hqRows = (await Csv(new ResourceFilterDto(ResourceTab.Devices, SiteId: hq))).Skip(1).ToList();
        Assert.NotEmpty(hqRows);
        Assert.True(hqRows.Count < allDevices.Count);
        Assert.All(hqRows, r => Assert.Equal(HqSiteName, r[6]));
        Assert.Equal(new[] { "DEFAULT", "Heredada", "Propia" }, (await Csv(new ResourceFilterDto(ResourceTab.Rooms, SiteId: s.Site.Id))).Skip(1).Select(r => r[2]));
        Assert.Equal("Propia", Assert.Single((await Csv(new ResourceFilterDto(ResourceTab.Rooms, RoomId: s.Own.Id))).Skip(1))[2]);
        Assert.Equal("Sede Export", Assert.Single((await Csv(new ResourceFilterDto(ResourceTab.Sites, SiteId: s.Site.Id))).Skip(1))[0]);
        var ports = (await Csv(new ResourceFilterDto(ResourceTab.Ports, RoomId: s.Inherited.Id))).Skip(1).ToList();
        Assert.NotEmpty(ports);
        Assert.All(ports, r => Assert.Equal("RACK-EXPORT", r[1]));
    }

    // =====================================================================================================
    // Organización activa
    // =====================================================================================================

    [Fact]
    public async Task Export_IsScopedToActiveOrganization_AndRejectsOtherOrganizationFilter()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var exports = fx.Get<IResourceExportService>();
        await fx.Get<IActiveOrganizationContext>().InitializeAsync();
        var betaDevices = (await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Devices), ResourceExportFormat.Csv))).RowCount;
        Assert.True(betaDevices > 0);

        var beta = await fx.NewOrganizationAsync("Beta Export");
        await fx.SwitchOrganizationAsync(beta.Id);
        var s = await BuildScenarioAsync(fx);

        foreach (var tab in Enum.GetValues<ResourceTab>())
        {
            var r = await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(tab), ResourceExportFormat.Csv));
            Assert.True(r.Success, r.ErrorMessage);
            var rows = ParseCsv(r.Content!).Skip(1).ToList();
            switch (tab)
            {
                case ResourceTab.Sites: Assert.Equal("Sede Export", Assert.Single(rows)[0]); break;
                case ResourceTab.Floors: Assert.Equal("P0 Export", Assert.Single(rows)[1]); break;
                case ResourceTab.Rooms: Assert.All(rows, x => Assert.Equal("Sede Export", x[0])); break;
                case ResourceTab.Devices: Assert.Equal(new[] { "SRV-EXPORT-01", "SW-EXPORT-01" }, rows.Select(x => x[1]).OrderBy(n => n)); break;
                case ResourceTab.Ports: Assert.All(rows, x => Assert.Equal("RACK-EXPORT", x[1])); break;
                default: Assert.Empty(rows); break; // sin conexiones en Beta
            }
        }

        // Filtro con organización explícita distinta de la activa → rechazo.
        var other = await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Devices, OrganizationId: OrganizationDefaults.DefaultOrganizationId), ResourceExportFormat.Csv));
        Assert.False(other.Success);
        Assert.Contains("organización activa", other.ErrorMessage, StringComparison.Ordinal);
        Assert.True((await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Devices, OrganizationId: beta.Id), ResourceExportFormat.Csv))).Success);

        // Un id visible de otra organización no se cuela (betaDevice = primer equipo de Beta).
        var betaDevice = (await fx.Get<IResourceQueryService>().GetDeviceRowsAsync()).First();
        await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        var hqId = (await fx.Get<IResourceQueryService>().GetDeviceRowsAsync()).First().Id.Value;
        await fx.SwitchOrganizationAsync(beta.Id);
        var leak = await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Devices), ResourceExportFormat.Csv, VisibleIds: new[] { hqId, betaDevice.Id.Value }));
        Assert.Equal(new[] { betaDevice.Name }, ParseCsv(leak.Content!).Skip(1).Select(r => r[1]));
        Assert.Equal(s.Rack.Name, ParseCsv(leak.Content!).Skip(1).Single()[9]);

        // De vuelta en Acme, los datos de Beta no aparecen.
        await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        var back = await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Devices), ResourceExportFormat.Csv));
        Assert.Equal(betaDevices, back.RowCount);
        Assert.DoesNotContain(ParseCsv(back.Content!).Skip(1), r => r[9] == "RACK-EXPORT");
    }

    // =====================================================================================================
    // Localización
    // =====================================================================================================

    [Fact]
    public async Task Localization_EnglishHeadersAndValues_ActivityStaysSpanish()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await BuildScenarioAsync(fx);
        var exports = fx.Get<IResourceExportService>();

        var en = await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Rooms, FloorId: s.Floor.Id), ResourceExportFormat.Csv, Culture: "en-US"));
        Assert.True(en.Success, en.ErrorMessage);
        var rows = ParseCsv(en.Content!);
        Assert.Equal(new[] { "Site", "Floor", "Room", "Category", "Outlets", "Racks", "Responsible", "Responsible source" }, rows[0]);
        Assert.Equal("Inherited from floor", rows.Single(r => r[2] == "Heredada")[7]);
        Assert.Equal("Own", rows.Single(r => r[2] == "Propia")[7]);

        var enDevices = ParseCsv((await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Devices, FloorId: s.Floor.Id), ResourceExportFormat.Csv, Culture: "en-US"))).Content!);
        Assert.Equal("Serial number", enDevices[0][5]);
        Assert.Equal("Server", enDevices.Single(r => r[1] == "SRV-EXPORT-01")[2]);
        var esDevices = ParseCsv((await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Devices, FloorId: s.Floor.Id), ResourceExportFormat.Csv, Culture: "es-ES"))).Content!);
        Assert.Equal("Nº de serie", esDevices[0][5]);
        Assert.Equal("Servidor", esDevices.Single(r => r[1] == "SRV-EXPORT-01")[2]);

        // Cultura no soportada → español; la opción CSV también puede fijar la cultura.
        var fr = ParseCsv((await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Sites), ResourceExportFormat.Csv, Culture: "fr-FR"))).Content!);
        Assert.Equal(Spanish[ResourceTab.Sites].Headers, fr[0]);
        var viaCsv = ParseCsv((await exports.ExportAsync(new ResourceExportRequest(new ResourceFilterDto(ResourceTab.Sites), ResourceExportFormat.Csv, Csv: new CsvExportOptions(Culture: "en-US")))).Content!);
        Assert.Equal("Responsible", viaCsv[0][7]);

        // La Actividad se registra en español aunque se exporte en inglés.
        Assert.Contains(await fx.ActivityMessagesAsync(), m => m == $"Exportación CSV de Recursos · Habitaciones: {rows.Count - 1} fila(s)");
    }

    // =====================================================================================================
    // Permisos y Actividad
    // =====================================================================================================

    [Fact]
    public async Task PermissionGate_RequiresImportExport_AndSuccessfulExportsAreRecorded()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var exports = fx.Get<IResourceExportService>();
        var filter = new ResourceFilterDto(ResourceTab.Devices, SearchText: "SW");

        // Lector (sin ImportExport) → rechazo sin Actividad ni archivo.
        await fx.SwitchToAsync("Sara Benítez");
        var before = await fx.ActivityCountAsync();
        var dir = NewTempDirectory("p3-export-perm");
        try
        {
            var deniedCsv = await exports.ExportAsync(new ResourceExportRequest(filter, ResourceExportFormat.Csv));
            Assert.False(deniedCsv.Success);
            Assert.Null(deniedCsv.Content);
            Assert.False(string.IsNullOrWhiteSpace(deniedCsv.ErrorMessage));
            var pdfPath = Path.Combine(dir, "denegado.pdf");
            Assert.False((await exports.ExportAsync(new ResourceExportRequest(filter, ResourceExportFormat.Pdf, pdfPath))).Success);
            Assert.False(File.Exists(pdfPath));
            Assert.Equal(before, await fx.ActivityCountAsync());

            // Sin sesión → rechazo.
            await fx.Get<ICurrentUserService>().SignOutAsync();
            Assert.False((await exports.ExportAsync(new ResourceExportRequest(filter, ResourceExportFormat.Csv))).Success);

            // Administradora → éxito con entrada de Actividad atribuida.
            await fx.SwitchToAsync("Laura Gómez");
            before = await fx.ActivityCountAsync(); // el cambio de sesión también deja Actividad
            var csv = await exports.ExportAsync(new ResourceExportRequest(filter, ResourceExportFormat.Csv));
            Assert.True(csv.Success, csv.ErrorMessage);
            var pdf = await exports.ExportAsync(new ResourceExportRequest(filter, ResourceExportFormat.Pdf, Path.Combine(dir, "ok.pdf")));
            Assert.True(pdf.Success, pdf.ErrorMessage);
            Assert.Equal(before + 2, await fx.ActivityCountAsync());

            await using var db = fx.CreateDbContext();
            var csvEntry = await db.ActivityEntries.AsNoTracking().SingleAsync(e => e.Target == csv.SuggestedFileName);
            Assert.Equal("Laura Gómez", csvEntry.UserName);
            Assert.Equal($"Exportación CSV de Recursos · Dispositivos: {csv.RowCount:N0} fila(s) · búsqueda «SW»", csvEntry.Message);
            var pdfEntry = await db.ActivityEntries.AsNoTracking().SingleAsync(e => e.Target == "ok.pdf");
            Assert.StartsWith("Exportación PDF de Recursos · Dispositivos:", pdfEntry.Message, StringComparison.Ordinal);
        }
        finally
        {
            TryDelete(dir);
        }
    }
}
