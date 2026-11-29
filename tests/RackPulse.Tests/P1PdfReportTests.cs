using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Reports;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>P1 · ORC-209: exportación PDF real (QuestPDF + QRCoder) sobre la base SQLite sembrada.</summary>
public sealed class P1PdfReportTests
{
    [Theory]
    [InlineData(PdfReportScopeKind.Site)]
    [InlineData(PdfReportScopeKind.Floor)]
    [InlineData(PdfReportScopeKind.Room)]
    [InlineData(PdfReportScopeKind.Rack)]
    public async Task GenerateReport_ForEachScope_WritesAValidPdf(PdfReportScopeKind scope)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var hqP0 = await fx.FloorAsync(HqSiteName, HqP0Name);
        var resource = scope switch
        {
            PdfReportScopeKind.Site => (await fx.SiteAsync(HqSiteName)).Value,
            PdfReportScopeKind.Floor => hqP0.Value,
            PdfReportScopeKind.Room => (await fx.RoomAsync(hqP0, "CPD · MDF")).Value,
            _ => (await fx.RackAsync("RACK-CPD-01")).Value,
        };

        using var temp = new TempDir();
        var path = temp.File($"informe-{scope}.pdf");
        var result = await fx.Get<IPdfReportService>().GenerateReportAsync(new PdfReportRequest(scope, resource, path));

        AssertValidPdf(result, path);
    }

    [Fact]
    public async Task GenerateReport_UnknownResourceOrBadRequest_FailsWithClearMessage_WithoutThrowing()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var pdf = fx.Get<IPdfReportService>();
        using var temp = new TempDir();

        foreach (var scope in Enum.GetValues<PdfReportScopeKind>())
        {
            var path = temp.File($"inexistente-{scope}.pdf");
            var result = await pdf.GenerateReportAsync(new PdfReportRequest(scope, Guid.NewGuid(), path));
            Assert.False(result.Success);
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
            Assert.Null(result.OutputFilePath);
            Assert.False(File.Exists(path));
        }

        var rack = (await fx.RackAsync("RACK-CPD-01")).Value;
        var emptyId = await pdf.GenerateReportAsync(new PdfReportRequest(PdfReportScopeKind.Rack, Guid.Empty, temp.File("vacio.pdf")));
        Assert.False(emptyId.Success);
        Assert.Contains("recurso", emptyId.ErrorMessage);
        var noPath = await pdf.GenerateReportAsync(new PdfReportRequest(PdfReportScopeKind.Rack, rack, "  "));
        Assert.False(noPath.Success);
        Assert.Contains("ruta", noPath.ErrorMessage);
        var badScope = await pdf.GenerateReportAsync(new PdfReportRequest((PdfReportScopeKind)99, rack, temp.File("x.pdf")));
        Assert.False(badScope.Success);
        Assert.False(string.IsNullOrWhiteSpace(badScope.ErrorMessage));
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, false, true)]
    public async Task GenerateReport_EmptyRackWithSpanishUnicode_AndOptionCombinations_IsValid(bool views, bool traces, bool vlan, bool qr)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (site, floor) = await fx.NewSiteWithFloorAsync("Sede Señorío de Logroño · áéíóú ÁÉÍÓÚ ñÑ ü");
        var room = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Sala Pequeña · Técnica", "Almacén ñ", Rect(0, 0, 300, 300)))).Value!;
        var rack = await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-ÑANDÚ-áéíóú", "Cuarto de máquinas · España", 12));
        Assert.True(rack.Succeeded, rack.ToString());
        Assert.True((await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rack.Value!.Id, rack.Value.Name, new PlanPoint(100, 100), 0))).Succeeded);

        using var temp = new TempDir();
        var pdf = fx.Get<IPdfReportService>();
        var targets = new (PdfReportScopeKind Scope, Guid Id)[]
        {
            (PdfReportScopeKind.Rack, rack.Value.Id.Value),
            (PdfReportScopeKind.Room, room.Id.Value),
            (PdfReportScopeKind.Floor, floor.Id.Value),
            (PdfReportScopeKind.Site, site.Id.Value),
        };
        foreach (var (scope, id) in targets)
        {
            var path = temp.File($"unicode-{scope}-ñ-á.pdf");
            var result = await pdf.GenerateReportAsync(new PdfReportRequest(scope, id, path, views, traces, vlan, qr, "Íñigo Núñez"));
            AssertValidPdf(result, path);
        }
    }

    private static void AssertValidPdf(PdfReportResult result, string path)
    {
        Assert.True(result.Success, result.ErrorMessage);
        Assert.Null(result.ErrorMessage);
        Assert.Equal(Path.GetFullPath(path), result.OutputFilePath);
        Assert.True(File.Exists(path));
        Assert.True(result.FileSizeBytes > 1000, $"PDF demasiado pequeño: {result.FileSizeBytes} bytes");
        Assert.Equal(new FileInfo(path).Length, result.FileSizeBytes);
        Assert.True(result.PageCount >= 1);
        var header = new byte[5];
        using (var stream = File.OpenRead(path))
            Assert.Equal(5, stream.Read(header, 0, 5));
        Assert.Equal("%PDF-", System.Text.Encoding.ASCII.GetString(header));
    }

    /// <summary>Directorio temporal propio del test que se borra (con sus PDF) al liberarse.</summary>
    private sealed class TempDir : IDisposable
    {
        public TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "rackpulse-tests", $"pdf-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public string File(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Path)) Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
