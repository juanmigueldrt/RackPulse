using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;
using RackPulse.Mock;

namespace RackPulse.Tests;

/// <summary>
/// Cierre P2-1 · ORC-213 (exportación CSV de listados) y ORC-214 (lista de materiales por rack) sobre SQLite real
/// (<see cref="SqliteTestFixture"/>) y sobre los servicios simulados de <c>RackPulse.Mock</c>.
/// </summary>
public sealed class P2CsvAndBomTests
{
    private static readonly byte[] Utf8Bom = { 0xEF, 0xBB, 0xBF };

    private static readonly Dictionary<CsvExportEntityKind, (string Stem, string FirstHeader, int Columns)> Expected = new()
    {
        [CsvExportEntityKind.Resources] = ("recursos", "Código", 17),
        [CsvExportEntityKind.Racks] = ("racks", "Nombre", 10),
        [CsvExportEntityKind.Vlans] = ("vlan", "VLAN ID", 7),
        [CsvExportEntityKind.Wlans] = ("wlan", "SSID", 7),
        [CsvExportEntityKind.Users] = ("usuarios", "Nombre", 8),
        [CsvExportEntityKind.ActivityLog] = ("actividad", "Fecha (UTC)", 7),
    };

    // =====================================================================================================
    // ORC-213 · SqliteCsvExportService
    // =====================================================================================================

    [Theory]
    [InlineData(CsvExportEntityKind.Resources)]
    [InlineData(CsvExportEntityKind.Racks)]
    [InlineData(CsvExportEntityKind.Vlans)]
    [InlineData(CsvExportEntityKind.Wlans)]
    [InlineData(CsvExportEntityKind.Users)]
    [InlineData(CsvExportEntityKind.ActivityLog)]
    public async Task SqliteCsv_ExportsEveryKind_WithBomHeadersAndConsistentRows(CsvExportEntityKind kind)
    {
        await using var fx = await SignedInFixtureAsync();
        var expectedRows = await SourceRowCountAsync(fx, kind);

        var result = await fx.Get<ICsvExportService>().ExportAsync(kind);

        AssertCsvShape(result, kind, expectedRows);
    }

    [Fact]
    public async Task SqliteCsv_Racks_MatchDatabaseCountsAndFreeUnits()
    {
        await using var fx = await SignedInFixtureAsync();
        var result = await fx.Get<ICsvExportService>().ExportAsync(CsvExportEntityKind.Racks);
        var rows = ParseCsv(result).Skip(1).ToList();

        await using var db = fx.CreateDbContext();
        var racks = await db.Racks.AsNoTracking().Select(r => new { r.Name, r.HeightU }).ToListAsync();
        var used = await db.Devices.AsNoTracking().GroupBy(d => d.RackId).Select(g => new { g.Key, U = g.Sum(d => d.HeightU), N = g.Count() }).ToListAsync();
        Assert.Equal(racks.Count, rows.Count);
        foreach (var rack in racks)
        {
            var row = rows.Single(r => r[0] == rack.Name);
            var rackId = await db.Racks.Where(r => r.Name == rack.Name).Select(r => r.Id).SingleAsync();
            var u = used.SingleOrDefault(x => x.Key == rackId);
            var usedU = Math.Min(rack.HeightU, u?.U ?? 0);
            Assert.Equal(rack.HeightU.ToString(), row[5]);
            Assert.Equal(usedU.ToString(), row[6]);
            Assert.Equal((rack.HeightU - usedU).ToString(), row[7]);
            Assert.Equal((u?.N ?? 0).ToString(), row[8]);
        }
    }

    [Fact]
    public async Task SqliteCsv_EscapesRfc4180_AndGuardsFormulas_OnRealData()
    {
        await using var fx = await SignedInFixtureAsync();
        await using (var db = fx.CreateDbContext())
        {
            var first = await db.Racks.OrderBy(r => r.Name).FirstAsync();
            first.Location = "Fila \"A\"; pasillo\r\nnorte";
            var second = await db.Racks.OrderBy(r => r.Name).Skip(1).FirstAsync();
            second.Location = "=HYPERLINK(\"http://x\")";
            await db.SaveChangesAsync();
        }

        var result = await fx.Get<ICsvExportService>().ExportAsync(CsvExportEntityKind.Racks);
        var text = Encoding.UTF8.GetString(result.Content, 3, result.Content.Length - 3);

        Assert.Contains("\"Fila \"\"A\"\"; pasillo\r\nnorte\"", text, StringComparison.Ordinal);
        Assert.Contains("\"'=HYPERLINK(\"\"http://x\"\")\"", text, StringComparison.Ordinal);
        Assert.DoesNotContain(";=HYPERLINK", text, StringComparison.Ordinal);

        // El parser RFC 4180 de la suite recupera el valor original (con el apóstrofo anti-fórmula) y la forma de la fila.
        var rows = ParseCsv(result);
        Assert.All(rows, r => Assert.Equal(10, r.Count));
        Assert.Contains(rows, r => r[4] == "Fila \"A\"; pasillo\r\nnorte");
        Assert.Contains(rows, r => r[4] == "'=HYPERLINK(\"http://x\")");
    }

    [Fact]
    public async Task SqliteCsv_Users_NeverExportPasswordHashes()
    {
        await using var fx = await SignedInFixtureAsync();
        List<string> hashes;
        await using (var db = fx.CreateDbContext())
        {
            hashes = await db.Users.AsNoTracking().Where(u => u.PasswordHash != null && u.PasswordHash != "").Select(u => u.PasswordHash!).ToListAsync();
        }
        Assert.NotEmpty(hashes);

        var result = await fx.Get<ICsvExportService>().ExportAsync(CsvExportEntityKind.Users);
        var text = Encoding.UTF8.GetString(result.Content);
        var header = ParseCsv(result)[0];

        Assert.DoesNotContain(header.Select(h => h ?? string.Empty), h => h.Contains("Contrase", StringComparison.OrdinalIgnoreCase)
            || h.Contains("Hash", StringComparison.OrdinalIgnoreCase) || h.Contains("Password", StringComparison.OrdinalIgnoreCase));
        foreach (var hash in hashes)
        {
            Assert.DoesNotContain(hash, text, StringComparison.Ordinal);
        }
        Assert.Contains("Laura Gómez", text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CsvExportEntityKind.Resources, 3)]
    [InlineData(CsvExportEntityKind.Racks, 1)]
    [InlineData(CsvExportEntityKind.Users, 2)]
    [InlineData(CsvExportEntityKind.ActivityLog, 4)]
    public async Task SqliteCsv_TruncatesCleanly_WithSmallMaxRows(CsvExportEntityKind kind, int maxRows)
    {
        await using var fx = await SignedInFixtureAsync();
        Assert.True(await SourceRowCountAsync(fx, kind) > maxRows);

        var result = await fx.Get<ICsvExportService>().ExportAsync(kind, new CsvExportOptions(MaxRows: maxRows));

        Assert.Equal(maxRows, result.RowCount);
        Assert.True(result.Truncated);
        var rows = ParseCsv(result);
        Assert.Equal(maxRows + 1, rows.Count);
        Assert.All(rows, r => Assert.Equal(Expected[kind].Columns, r.Count));
    }

    [Fact]
    public async Task SqliteCsv_ExactMaxRows_IsNotTruncated_AndCustomOptionsAreHonoured()
    {
        await using var fx = await SignedInFixtureAsync();
        var csv = fx.Get<ICsvExportService>();
        var count = await SourceRowCountAsync(fx, CsvExportEntityKind.Racks);

        var exact = await csv.ExportAsync(CsvExportEntityKind.Racks, new CsvExportOptions(MaxRows: count));
        Assert.Equal(count, exact.RowCount);
        Assert.False(exact.Truncated);

        var noBom = await csv.ExportAsync(CsvExportEntityKind.Racks, new CsvExportOptions(IncludeUtf8Bom: false, Delimiter: ','));
        Assert.NotEqual(Utf8Bom, noBom.Content.Take(3).ToArray());
        Assert.StartsWith("Nombre,Local,Planta,Sala", Encoding.UTF8.GetString(noBom.Content), StringComparison.Ordinal);
    }

    [Fact]
    public async Task SqliteCsv_RecordsExportInActivityLog()
    {
        await using var fx = await SignedInFixtureAsync();
        await fx.SwitchToAsync("Laura Gómez");
        var before = await ActivityCountAsync(fx);

        var result = await fx.Get<ICsvExportService>().ExportAsync(CsvExportEntityKind.Vlans);

        Assert.Equal(before + 1, await ActivityCountAsync(fx));
        await using var db = fx.CreateDbContext();
        var entry = await db.ActivityEntries.AsNoTracking().Where(e => e.Target == result.SuggestedFileName).SingleAsync();
        Assert.Equal("Laura Gómez", entry.UserName);
        Assert.Contains("Exportación CSV de VLAN", entry.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SqliteCsv_WithoutViewPermission_ThrowsUnauthorizedAccess()
    {
        await using var fx = await SignedInFixtureAsync();
        // Igual que en la app: el singleton se resuelve antes de abrir/cerrar sesión (su permiso se evalúa en cada llamada).
        var csv = fx.Get<ICsvExportService>();
        var session = fx.Get<ICurrentUserService>();
        Assert.True((await session.SignInAsync("laura.gomez", "admin")).Succeeded);
        await session.SignOutAsync();
        var before = await ActivityCountAsync(fx);

        foreach (var kind in Enum.GetValues<CsvExportEntityKind>())
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(() => csv.ExportAsync(kind));
        }
        Assert.Equal(before, await ActivityCountAsync(fx));

        // Un lector (solo View) sí puede exportar.
        Assert.True((await session.SignInAsync("sara.benitez", "viewer")).Succeeded);
        var ok = await csv.ExportAsync(CsvExportEntityKind.Racks);
        Assert.True(ok.RowCount > 0);
    }

    [Fact]
    public async Task SqliteCsv_UnknownKind_Throws()
    {
        await using var fx = await SignedInFixtureAsync();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => fx.Get<ICsvExportService>().ExportAsync((CsvExportEntityKind)99));
    }

    // =====================================================================================================
    // ORC-213 · MockCsvExportService
    // =====================================================================================================

    [Theory]
    [InlineData(CsvExportEntityKind.Resources)]
    [InlineData(CsvExportEntityKind.Racks)]
    [InlineData(CsvExportEntityKind.Vlans)]
    [InlineData(CsvExportEntityKind.Wlans)]
    [InlineData(CsvExportEntityKind.Users)]
    [InlineData(CsvExportEntityKind.ActivityLog)]
    public async Task MockCsv_ExportsEveryKind_WithBomAndSameHeadersAsSqlite(CsvExportEntityKind kind)
    {
        using var mock = MockProvider();
        var result = await mock.GetRequiredService<ICsvExportService>().ExportAsync(kind);
        var expectedRows = kind switch
        {
            CsvExportEntityKind.Resources => (await mock.GetRequiredService<IResourceQueryService>().GetDeviceRowsAsync()).Count,
            CsvExportEntityKind.Racks => (await mock.GetRequiredService<IRackQueryService>().GetRacksAsync()).Count,
            CsvExportEntityKind.Vlans => (await mock.GetRequiredService<INetworkService>().GetNetworksAsync()).Count,
            CsvExportEntityKind.Wlans => (await mock.GetRequiredService<INetworkService>().GetWlansAsync()).Count,
            CsvExportEntityKind.Users => (await mock.GetRequiredService<IUserDirectoryService>().GetUsersAsync()).Count,
            _ => Math.Min(CsvExportOptions.DefaultMaxRows,
                (int)(await mock.GetRequiredService<IActivityLogService>().QueryAsync(new ActivityFilterDto(), 1, 1)).Total),
        };
        AssertCsvShape(result, kind, expectedRows);

        // Mismas cabeceras que la implementación SQLite.
        await using var fx = await SignedInFixtureAsync();
        var sqlite = await fx.Get<ICsvExportService>().ExportAsync(kind);
        Assert.Equal(ParseCsv(sqlite)[0], ParseCsv(result)[0]);
    }

    [Fact]
    public async Task MockCsv_TruncatesAndValidatesOptions()
    {
        using var mock = MockProvider();
        var csv = mock.GetRequiredService<ICsvExportService>();

        var truncated = await csv.ExportAsync(CsvExportEntityKind.Resources, new CsvExportOptions(MaxRows: 2));
        Assert.Equal(2, truncated.RowCount);
        Assert.True(truncated.Truncated);
        Assert.Equal(3, ParseCsv(truncated).Count);

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => csv.ExportAsync(CsvExportEntityKind.Racks, new CsvExportOptions(MaxRows: -1)));
        await Assert.ThrowsAsync<ArgumentException>(() => csv.ExportAsync(CsvExportEntityKind.Racks, new CsvExportOptions(Delimiter: '"')));
    }

    // =====================================================================================================
    // ORC-214 · SqliteRackBomService
    // =====================================================================================================

    [Fact]
    public async Task SqliteBom_GroupsDevices_ComputesUnitsPortsAndCablingExactly()
    {
        await using var fx = await SignedInFixtureAsync();
        var b = await BuildBomRackAsync(fx);

        var bom = await fx.Get<IRackBomService>().BuildRackBomAsync(b.RackId);

        Assert.NotNull(bom);
        Assert.Equal(b.RackId, bom!.RackId);
        Assert.Equal("RACK-BOM 01", bom.RackName);
        Assert.Equal("Sala BOM", bom.LocationPath); // sin colocar en plano → ubicación libre
        Assert.Equal(24, bom.RackHeightU);
        Assert.Equal(1 + 1 + 1 + 1 + 2, bom.UsedUnits);
        Assert.Equal(24 - 6, RackBomCsvLayout.FreeUnits(bom));
        Assert.Equal(25.0, RackBomCsvLayout.OccupancyPercent(bom));
        Assert.Equal(5, RackBomCsvLayout.DeviceCount(bom));

        // Agrupación por fabricante/modelo/categoría/U: dos switches Cisco idénticos, uno Aruba, un panel y un servidor 2U.
        Assert.Equal(4, bom.DeviceGroups.Count);
        var cisco = bom.DeviceGroups.Single(g => g.Kind == DeviceKind.Switch && g.Manufacturer == "Cisco");
        Assert.Equal(2, cisco.Quantity);
        Assert.Equal(1, cisco.UnitsPerDevice);
        Assert.Equal(2, cisco.TotalUnits);
        Assert.Equal(new[] { "SW-A", "SW-C" }, cisco.DeviceNames); // de U alta a baja
        var aruba = bom.DeviceGroups.Single(g => g.Kind == DeviceKind.Switch && g.Manufacturer == "Aruba");
        Assert.Equal(1, aruba.Quantity);
        Assert.Equal(new[] { "SW-B" }, aruba.DeviceNames);
        var server = bom.DeviceGroups.Single(g => g.Kind == DeviceKind.Server);
        Assert.Equal(2, server.UnitsPerDevice);
        Assert.Equal(2, server.TotalUnits);
        Assert.Equal(bom.UsedUnits, bom.DeviceGroups.Sum(g => g.TotalUnits));
        Assert.Equal(bom.DeviceGroups.OrderBy(g => g.Kind).Select(g => g.Kind), bom.DeviceGroups.Select(g => g.Kind));

        // Cableado: 3 latiguillos (2 cobre + 1 SFP+) y 1 tirada estructurada desde la cara trasera del panel.
        var c = bom.Connections;
        Assert.Equal(3, c.PatchCableCount);
        Assert.Equal(1, c.StructuredCablingCount);
        Assert.Equal(b.TotalPorts, c.TotalPorts);
        Assert.Equal(7, c.UsedPorts);
        var rj45 = c.ByMedium.Single(m => m.Medium == PortMedium.Rj45);
        var sfp = c.ByMedium.Single(m => m.Medium == PortMedium.SfpPlus);
        Assert.Equal(5, rj45.UsedPorts);
        Assert.Equal(2, rj45.PatchCables);
        Assert.Equal(1, rj45.StructuredCables);
        Assert.Equal(2, sfp.UsedPorts);
        Assert.Equal(1, sfp.PatchCables);
        Assert.Equal(0, sfp.StructuredCables);
        Assert.Equal(c.TotalPorts, c.ByMedium.Sum(m => m.TotalPorts));
        Assert.Equal(b.Rj45Ports, rj45.TotalPorts);
        Assert.Equal(b.SfpPorts, sfp.TotalPorts);
        Assert.Equal(c.PatchCableCount + c.StructuredCablingCount, c.ByCategory.Values.Sum());
        Assert.Equal(2, c.ByCategory["Cat6A"]);
        Assert.Equal("Cat6A", c.ByCategory.Keys.First()); // mayor recuento primero
    }

    [Fact]
    public async Task SqliteBom_ExportCsv_Utf8BomFileNameAndCoherentRows()
    {
        await using var fx = await SignedInFixtureAsync();
        var b = await BuildBomRackAsync(fx);
        var service = fx.Get<IRackBomService>();

        var csv = await service.ExportRackBomCsvAsync(b.RackId);
        var bom = await service.BuildRackBomAsync(b.RackId);

        Assert.NotNull(csv);
        Assert.Equal(Utf8Bom, csv!.Content.Take(3).ToArray());
        Assert.Matches(@"^BOM_RACK-BOM_01_\d{8}\.csv$", csv.SuggestedFileName);
        Assert.False(csv.Truncated);

        var rows = ParseCsv(csv);
        Assert.Equal<string?>(RackBomCsvLayout.Headers, rows[0]);
        Assert.All(rows, r => Assert.Equal(RackBomCsvLayout.Headers.Count, r.Count));
        Assert.Equal(RackBomCsvLayout.BuildRows(bom!).Count(), csv.RowCount);
        Assert.Equal(csv.RowCount + 1, rows.Count);

        string? Cell(string section, string concept, int column) => rows.Single(r => r[0] == section && r[1] == concept)[column];
        Assert.Equal("RACK-BOM 01", Cell("Rack", "Nombre", 8));
        Assert.Equal("6", Cell("Rack", "U ocupadas", 8));
        Assert.Equal("18", Cell("Rack", "U libres", 8));
        Assert.Equal("25,0", Cell("Rack", "Ocupación (%)", 8));
        Assert.Equal("5", Cell("Equipos", "Total", 5));
        Assert.Equal("6", Cell("Equipos", "Total", 7));
        Assert.Equal("3", Cell("Cableado", "Latiguillos", 5));
        Assert.Equal("1", Cell("Cableado", "Cableado estructurado", 5));
        Assert.Equal("7", Cell("Cableado", "Puertos usados", 5));
        Assert.Equal((b.TotalPorts - 7).ToString(), Cell("Cableado", "Puertos libres", 5));
        var ciscoRow = rows.Single(r => r[0] == "Equipos" && r[1] == "Grupo" && r[2] == "Cisco");
        Assert.Equal(new[] { "Switch", "2", "1", "2", "SW-A, SW-C" }, ciscoRow.Skip(4).ToArray());
        Assert.Contains(rows, r => r[0] == "Por medio" && r[1] == RackBomCsvLayout.MediumLabel(PortMedium.SfpPlus)
            && r[8]!.Contains("Latiguillos 1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SqliteBom_PlacedRack_UsesSiteFloorRoomPath()
    {
        await using var fx = await SignedInFixtureAsync();
        var rackId = await fx.RackAsync("RACK-CPD-01");

        var bom = await fx.Get<IRackBomService>().BuildRackBomAsync(rackId);

        Assert.NotNull(bom);
        Assert.StartsWith(P1TestHelpers.HqSiteName + " › ", bom!.LocationPath, StringComparison.Ordinal);
        await using var db = fx.CreateDbContext();
        Assert.Equal(await db.Devices.CountAsync(d => d.RackId == rackId.Value), RackBomCsvLayout.DeviceCount(bom));
        Assert.Equal(await db.Ports.CountAsync(p => p.Device!.RackId == rackId.Value), bom.Connections.TotalPorts);
        Assert.True(bom.Connections.PatchCableCount > 0);
        Assert.True(bom.Connections.StructuredCablingCount > 0);
    }

    [Fact]
    public async Task SqliteBom_UnknownOrEmptyRack_ReturnsNull()
    {
        await using var fx = await SignedInFixtureAsync();
        var service = fx.Get<IRackBomService>();

        Assert.Null(await service.BuildRackBomAsync(new RackId(Guid.NewGuid())));
        Assert.Null(await service.ExportRackBomCsvAsync(new RackId(Guid.NewGuid())));
        Assert.Null(await service.BuildRackBomAsync(new RackId(Guid.Empty)));
        Assert.Null(await service.ExportRackBomCsvAsync(new RackId(Guid.Empty)));
    }

    [Fact]
    public async Task SqliteBom_EmptyRack_HasNoGroupsNorPorts()
    {
        await using var fx = await SignedInFixtureAsync();
        var rack = await fx.Get<IInfrastructureCommandService>().CreateRackAsync(new CreateRackCommand("RACK-VACÍO", "", 12));
        Assert.True(rack.Succeeded, rack.ErrorMessage);

        var bom = await fx.Get<IRackBomService>().BuildRackBomAsync(rack.Value!.Id);
        var csv = await fx.Get<IRackBomService>().ExportRackBomCsvAsync(rack.Value.Id);

        Assert.NotNull(bom);
        Assert.Equal("Sin ubicar en plano", bom!.LocationPath);
        Assert.Empty(bom.DeviceGroups);
        Assert.Equal(0, bom.UsedUnits);
        Assert.Equal(12, RackBomCsvLayout.FreeUnits(bom));
        Assert.Equal(0, bom.Connections.TotalPorts);
        Assert.Empty(bom.Connections.ByMedium);
        Assert.Empty(bom.Connections.ByCategory);
        Assert.Matches(@"^BOM_RACK-VACIO_\d{8}\.csv$", csv!.SuggestedFileName);
    }

    [Theory]
    [InlineData("RACK-CPD-01", "BOM_RACK-CPD-01_20261130.csv")]
    [InlineData("Rack «Sótano» / 2", "BOM_Rack_Sotano_2_20261130.csv")]
    [InlineData("  ", "BOM_rack_20261130.csv")]
    [InlineData(null, "BOM_rack_20261130.csv")]
    [InlineData("a:b*c?d", "BOM_a_b_c_d_20261130.csv")]
    public void BomFileName_IsAsciiAndSafe(string? rackName, string expected)
        => Assert.Equal(expected, RackBomCsvLayout.SuggestFileName(rackName, new DateTimeOffset(2026, 11, 30, 23, 0, 0, TimeSpan.Zero)));

    // =====================================================================================================
    // ORC-214 · MockRackBomService
    // =====================================================================================================

    [Fact]
    public async Task MockBom_EveryRack_IsConsistent_AndExportsCsv()
    {
        using var mock = MockProvider();
        var racks = await mock.GetRequiredService<IRackQueryService>().GetRacksAsync();
        var service = mock.GetRequiredService<IRackBomService>();
        Assert.NotEmpty(racks);

        foreach (var summary in racks)
        {
            var bom = await service.BuildRackBomAsync(summary.Id);
            Assert.NotNull(bom);
            Assert.Equal(summary.Name, bom!.RackName);
            Assert.Equal(bom.UsedUnits, bom.DeviceGroups.Sum(g => g.TotalUnits));
            Assert.All(bom.DeviceGroups, g =>
            {
                Assert.Equal(g.Quantity * g.UnitsPerDevice, g.TotalUnits);
                Assert.Equal(g.Quantity, g.DeviceNames.Count);
            });
            Assert.InRange(bom.Connections.UsedPorts, 0, bom.Connections.TotalPorts);
            Assert.Equal(bom.Connections.TotalPorts, bom.Connections.ByMedium.Sum(m => m.TotalPorts));
            Assert.Equal(bom.Connections.UsedPorts, bom.Connections.ByMedium.Sum(m => m.UsedPorts));
            Assert.Equal(bom.Connections.StructuredCablingCount, bom.Connections.ByMedium.Sum(m => m.StructuredCables));
            Assert.Equal(bom.Connections.PatchCableCount + bom.Connections.StructuredCablingCount, bom.Connections.ByCategory.Values.Sum());

            var csv = await service.ExportRackBomCsvAsync(summary.Id);
            Assert.NotNull(csv);
            Assert.Equal(Utf8Bom, csv!.Content.Take(3).ToArray());
            Assert.Equal(RackBomCsvLayout.SuggestFileName(bom.RackName, bom.GeneratedAt), csv.SuggestedFileName);
            Assert.StartsWith("BOM_", csv.SuggestedFileName, StringComparison.Ordinal);
            var rows = ParseCsv(csv);
            Assert.Equal<string?>(RackBomCsvLayout.Headers, rows[0]);
            Assert.All(rows, r => Assert.Equal(RackBomCsvLayout.Headers.Count, r.Count));
            Assert.Equal(csv.RowCount + 1, rows.Count);
        }

        // Algún rack del mock tiene latiguillos y tendidos estructurados.
        var all = new List<RackBomDto>();
        foreach (var r in racks) all.Add((await service.BuildRackBomAsync(r.Id))!);
        Assert.Contains(all, x => x.Connections.PatchCableCount > 0);
        Assert.Contains(all, x => x.Connections.StructuredCablingCount > 0);
    }

    [Fact]
    public async Task MockBom_UnknownRack_ReturnsNull()
    {
        using var mock = MockProvider();
        var service = mock.GetRequiredService<IRackBomService>();
        Assert.Null(await service.BuildRackBomAsync(new RackId(Guid.NewGuid())));
        Assert.Null(await service.ExportRackBomCsvAsync(new RackId(Guid.NewGuid())));
    }

    // =====================================================================================================
    // Utilidades
    // =====================================================================================================

    private sealed record BomRack(RackId RackId, int TotalPorts, int Rj45Ports, int SfpPorts);

    /// <summary>
    /// Rack de 24U con SW-A (Cisco, U20), SW-B (Aruba, U19), SW-C (Cisco, U18), PP-1 (U16) y SRV-1 (2U, U10):
    /// SW-A p1 ↔ PP-1 p1 y SW-B p1 ↔ PP-1 p2 (latiguillos Cat6A), SW-A p25 ↔ SW-C p25 (SFP+, sin categoría) y
    /// PP-1 p1 trasero → roseta (estructurado Cat6).
    /// </summary>
    private static async Task<BomRack> BuildBomRackAsync(SqliteTestFixture fx)
    {
        var commands = fx.Get<IInfrastructureCommandService>();
        var rack = await commands.CreateRackAsync(new CreateRackCommand("RACK-BOM 01", "Sala BOM", 24));
        Assert.True(rack.Succeeded, rack.ErrorMessage);
        var rackId = rack.Value!.Id;

        async Task Device(DeviceKind kind, int u, int h, string name, string manufacturer, string model)
        {
            var r = await commands.CreateDeviceAsync(new CreateDeviceCommand(rackId, kind, u, h, name, model, Inventory: new DeviceInventoryDto(manufacturer)));
            Assert.True(r.Succeeded, r.ErrorMessage);
        }

        await Device(DeviceKind.Switch, 20, 1, "SW-A", "Cisco", "C9300-24T");
        await Device(DeviceKind.Switch, 19, 1, "SW-B", "Aruba", "C9300-24T");
        await Device(DeviceKind.Switch, 18, 1, "SW-C", "Cisco", "C9300-24T");
        await Device(DeviceKind.PatchPanel, 16, 1, "PP-1", "Panduit", "CP24");
        await Device(DeviceKind.Server, 10, 2, "SRV-1", "Dell", "R650");

        var cat6a = new CableAttributes(Category: "Cat6A");
        var p1 = await commands.ConnectSwitchToPatchPanelAsync(await fx.PortAsync("SW-A", 1), await fx.PortAsync("PP-1", 1), cat6a);
        Assert.True(p1.Succeeded, p1.ErrorMessage);
        var p2 = await commands.ConnectSwitchToPatchPanelAsync(await fx.PortAsync("SW-B", 1), await fx.PortAsync("PP-1", 2), cat6a);
        Assert.True(p2.Succeeded, p2.ErrorMessage);
        var uplink = await commands.CreateConnectionAsync(new CreateConnectionCommand(
            TopologyConnectionKind.PatchCable,
            TopologyNodeRef.Port(await fx.PortAsync("SW-A", 25)),
            TopologyNodeRef.Port(await fx.PortAsync("SW-C", 25)),
            Attributes: new CableAttributes(Category: " ")));
        Assert.True(uplink.Succeeded, uplink.ErrorMessage);
        var outlet = await commands.CreateOutletAsync(new OutletDraft("R-BOM-01", "Puesto BOM"));
        Assert.True(outlet.Succeeded, outlet.ErrorMessage);
        var structured = await commands.ConnectPatchPanelToOutletAsync(await fx.PortAsync("PP-1", 1), outlet.Value!.Id, new CableAttributes(Category: "Cat6"));
        Assert.True(structured.Succeeded, structured.ErrorMessage);

        await using var db = fx.CreateDbContext();
        var ports = await db.Ports.AsNoTracking().Where(p => p.Device!.RackId == rackId.Value).Select(p => p.Medium).ToListAsync();
        return new BomRack(rackId, ports.Count, ports.Count(m => m == PortMedium.Rj45), ports.Count(m => m == PortMedium.SfpPlus));
    }

    private static async Task<SqliteTestFixture> SignedInFixtureAsync()
    {
        var fx = await SqliteTestFixture.CreateAsync();
        await fx.SwitchToAsync("Laura Gómez");
        return fx;
    }

    private static ServiceProvider MockProvider() => new ServiceCollection().AddMockData().BuildServiceProvider();

    private static async Task<int> SourceRowCountAsync(SqliteTestFixture fx, CsvExportEntityKind kind) => kind switch
    {
        CsvExportEntityKind.Resources => (await fx.Get<IResourceQueryService>().GetDeviceRowsAsync()).Count,
        CsvExportEntityKind.Racks => await CountAsync(fx, db => db.Racks.CountAsync()),
        CsvExportEntityKind.Vlans => (await fx.Get<INetworkService>().GetNetworksAsync()).Count,
        CsvExportEntityKind.Wlans => (await fx.Get<INetworkService>().GetWlansAsync()).Count,
        CsvExportEntityKind.Users => (await fx.Get<IUserDirectoryService>().GetUsersAsync()).Count,
        _ => Math.Min(CsvExportOptions.DefaultMaxRows, await ActivityCountAsync(fx)),
    };

    private static async Task<int> CountAsync(SqliteTestFixture fx, Func<RackPulse.Data.Persistence.RackPulseDbContext, Task<int>> query)
    {
        await using var db = fx.CreateDbContext();
        return await query(db);
    }

    private static Task<int> ActivityCountAsync(SqliteTestFixture fx) => CountAsync(fx, db => db.ActivityEntries.CountAsync());

    private static void AssertCsvShape(CsvExportResult result, CsvExportEntityKind kind, int expectedRows)
    {
        var (stem, firstHeader, columns) = Expected[kind];
        Assert.Equal(Utf8Bom, result.Content.Take(3).ToArray());
        Assert.Matches($"^rackpulse-{stem}-\\d{{8}}-\\d{{4}}\\.csv$", result.SuggestedFileName);
        Assert.Equal(expectedRows, result.RowCount);
        Assert.False(result.Truncated);
        Assert.True(expectedRows > 0, $"La semilla debería tener filas de {kind}.");

        var text = Encoding.UTF8.GetString(result.Content, 3, result.Content.Length - 3);
        Assert.EndsWith("\r\n", text, StringComparison.Ordinal);
        Assert.Equal(0, Encoding.UTF8.GetString(result.Content).Count(c => c == '﻿') - 1); // un único BOM, al principio

        var rows = ParseCsv(result);
        Assert.Equal(firstHeader, rows[0][0]);
        Assert.Equal(expectedRows + 1, rows.Count);
        Assert.All(rows, r => Assert.Equal(columns, r.Count));
        Assert.Equal(rows[0].Count, rows[0].Distinct().Count());
    }

    /// <summary>Parser RFC 4180 mínimo (<c>;</c>, comillas dobles, CRLF) para verificar lo que generan los servicios.</summary>
    internal static List<List<string?>> ParseCsv(CsvExportResult result, char delimiter = ';')
    {
        var bytes = result.Content;
        var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        var text = Encoding.UTF8.GetString(bytes, offset, bytes.Length - offset);
        var rows = new List<List<string?>>();
        var row = new List<string?>();
        var field = new StringBuilder();
        var quoted = false;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (quoted)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"')
                    {
                        field.Append('"');
                        i += 2;
                        continue;
                    }
                    quoted = false;
                    i++;
                    continue;
                }
                field.Append(c);
                i++;
                continue;
            }

            if (c == '"' && field.Length == 0)
            {
                quoted = true;
                i++;
            }
            else if (c == delimiter)
            {
                row.Add(field.Length == 0 ? null : field.ToString());
                field.Clear();
                i++;
            }
            else if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n')
            {
                row.Add(field.Length == 0 ? null : field.ToString());
                field.Clear();
                rows.Add(row);
                row = new List<string?>();
                i += 2;
            }
            else
            {
                field.Append(c);
                i++;
            }
        }
        Assert.False(quoted, "Campo entrecomillado sin cerrar.");
        Assert.True(row.Count == 0 && field.Length == 0, "La última fila del CSV debe terminar en CRLF.");
        return rows;
    }
}
