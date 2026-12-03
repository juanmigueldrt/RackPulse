using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Services;
using RackPulse.Core.Sites;
using static RackPulse.Tests.P1TestHelpers;
using static RackPulse.Tests.P3TestHelpers;

namespace RackPulse.Tests;

/// <summary>ORC-253 — códigos de proyecto sin colisión, alcance por organización, exportación y plano de un local sin plantas.</summary>
public sealed class Orc253ProjectsTests
{
    private static ProjectDto Draft(string name, DateOnly created, string code = "", params SiteId[] sites)
        => new(new ProjectId(Guid.Empty), code, name, string.Empty, sites, Array.Empty<RackId>(), created, "Borrador");

    private static async Task<ProjectDto> SaveAsync(SqliteTestFixture fx, ProjectDto draft)
    {
        var result = await fx.Get<IProjectCommandService>().SaveProjectAsync(draft);
        Assert.True(result.Succeeded, result.ToString());
        return result.Value!;
    }

    [Fact]
    public async Task CreateProject_InSecondOrganization_DoesNotCollideWithGlobalCode()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var org = await fx.NewOrganizationAsync("Org B");
        await fx.SwitchOrganizationAsync(org.Id);

        // La semilla de la organización por defecto ya usa PRJ-2026-001: antes fallaba con UNIQUE constraint.
        var created = await SaveAsync(fx, Draft("Proyecto B", new DateOnly(2026, 12, 3)));

        Assert.StartsWith("PRJ-2026-", created.Code, StringComparison.Ordinal);
        Assert.NotEqual("PRJ-2026-001", created.Code);
        await using var db = fx.CreateDbContext();
        Assert.Equal(created.Code, db.Projects.Select(p => p.Code).ToList().Distinct().Single(c => c == created.Code));
    }

    [Fact]
    public async Task CreateProject_AfterDeletingAnother_DoesNotReuseExistingCode()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var a = await SaveAsync(fx, Draft("A", new DateOnly(2026, 5, 1)));
        var b = await SaveAsync(fx, Draft("B", new DateOnly(2026, 5, 1)));
        Assert.True((await fx.Get<IProjectCommandService>().DeleteProjectAsync(a.Id)).Succeeded);

        var c = await SaveAsync(fx, Draft("C", new DateOnly(2026, 5, 1)));

        Assert.NotEqual(b.Code, c.Code);
        Assert.True(string.CompareOrdinal(c.Code, b.Code) > 0, $"{c.Code} debe ir después de {b.Code}");
    }

    [Fact]
    public async Task CreateProject_NewYearWithSeed2027_GeneratesNextSuffix()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        // La semilla demo ya contiene PRJ-2027-001 (creado en 2026): el año del código sale del proyecto, no del recuento.
        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(new[] { "PRJ-2027-001" }, db.Projects.Select(p => p.Code).Where(c => c.StartsWith("PRJ-2027-")).ToList());
        }

        var created = await SaveAsync(fx, Draft("Siguiente 2027", new DateOnly(2027, 2, 1)));

        Assert.Equal("PRJ-2027-002", created.Code);
    }

    [Fact]
    public async Task EditProject_KeepsLinks_AndIsRejectedFromAnotherOrganization()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var site = await fx.SiteAsync(HqSiteName);
        var created = await SaveAsync(fx, Draft("Con vínculo", new DateOnly(2026, 6, 1), string.Empty, site));
        Assert.Equal(new[] { site }, created.SiteIds);

        var edited = await SaveAsync(fx, created with { Name = "Renombrado", Summary = "nota" });
        Assert.Equal("Renombrado", edited.Name);
        Assert.Equal(created.Code, edited.Code);
        Assert.Equal(new[] { site }, edited.SiteIds);

        var other = await fx.NewOrganizationAsync("Org B");
        await fx.SwitchOrganizationAsync(other.Id);
        var denied = await fx.Get<IProjectCommandService>().SaveProjectAsync(edited with { Name = "Intruso" });
        AssertFails(denied, CommandErrorCode.NotFound);

        await using var db = fx.CreateDbContext();
        Assert.Equal("Renombrado", db.Projects.Single(p => p.Id == edited.Id.Value).Name);
    }

    [Fact]
    public async Task DeleteProject_IsRejectedFromAnotherOrganization()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var created = await SaveAsync(fx, Draft("Ajeno", new DateOnly(2026, 6, 1)));
        var other = await fx.NewOrganizationAsync("Org B");
        await fx.SwitchOrganizationAsync(other.Id);

        AssertFails(await fx.Get<IProjectCommandService>().DeleteProjectAsync(created.Id), CommandErrorCode.NotFound);

        await using var db = fx.CreateDbContext();
        Assert.True(db.Projects.Any(p => p.Id == created.Id.Value));
    }

    [Fact]
    public async Task ExportProject_ProducesCsvJsonAndPdf_ForLinkedSite()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var site = await fx.SiteAsync(HqSiteName);
        var project = await SaveAsync(fx, Draft("Exportable", new DateOnly(2026, 6, 1), string.Empty, site));
        var export = fx.Get<IProjectExportService>();

        var csv = await export.ExportProjectAsync(project.Id, ProjectExportFormat.Csv, "es-ES");
        var rows = ParseCsv(csv.Content);
        Assert.True(rows.Count >= 3, "cabecera + proyecto + local");
        Assert.Contains(rows, r => r.Contains("Exportable"));

        var json = await export.ExportProjectAsync(project.Id, ProjectExportFormat.Json);
        Assert.Contains(project.Code, System.Text.Encoding.UTF8.GetString(json.Content), StringComparison.Ordinal);

        var pdf = await export.ExportProjectAsync(project.Id, ProjectExportFormat.Pdf, "en-US");
        Assert.StartsWith("%PDF", System.Text.Encoding.ASCII.GetString(pdf.Content, 0, 4), StringComparison.Ordinal);

        var list = await export.ExportListAsync(ProjectExportFormat.Csv);
        Assert.Contains(ParseCsv(list.Content), r => r.Contains(project.Code));
    }

    [Fact]
    public async Task CreateFloorForSiteWithoutFloors_PersistsAndResolvesWithoutFallingToAnotherSite()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var commands = fx.Get<ISiteCommandService>();
        var queries = fx.Get<ISiteQueryService>();
        var site = await commands.CreateSiteAsync(new SiteDraft("Local vacío", "Calle 1", "Madrid", "Operativo", new GeoPoint(40.4, -3.7)));
        Assert.True(site.Succeeded, site.ToString());

        // Sin plantas: el localizador devuelve nulo (antes abría la primera planta de otro local).
        Assert.Null(await PlanLocator.ResolveAsync(queries, site.Value!.Id, CancellationToken.None));

        var floor = await commands.CreateFloorAsync(new FloorDraft(site.Value.Id, "Planta baja", 0, 800, 600, 20));
        Assert.True(floor.Succeeded, floor.ToString());

        var located = await PlanLocator.ResolveAsync(queries, site.Value.Id, CancellationToken.None);
        Assert.NotNull(located);
        Assert.Equal(floor.Value!.Id, located!.Value.Floor.Id);
        Assert.Equal(site.Value.Id, located.Value.Site.Id);

        await using var db = fx.CreateDbContext();
        Assert.True(db.Floors.Any(f => f.Id == floor.Value.Id.Value && f.SiteId == site.Value.Id.Value));
    }
}
