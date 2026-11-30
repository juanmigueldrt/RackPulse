using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Search;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Data.Entities;
using static RackPulse.Tests.P1TestHelpers;
using static RackPulse.Tests.P3TestHelpers;

namespace RackPulse.Tests;

/// <summary>P3 · ORC-229: organizaciones (CRUD, organización activa y aislamiento multi-tenant).</summary>
public sealed class P3OrganizationTests
{
    // =====================================================================================================
    // Semilla
    // =====================================================================================================

    [Fact]
    public async Task Seed_AcmeIndustrial_IsTheOnlyDefaultOrganization_AfterMigrationAndSeed()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        await using (var db = fx.CreateDbContext())
        {
            var org = Assert.Single(await db.Organizations.AsNoTracking().ToListAsync());
            Assert.Equal(OrganizationDefaults.DefaultOrganizationGuid, org.Id);
            Assert.Equal("Acme Industrial S.L.", org.Name);
            Assert.Equal(OrganizationDefaults.DefaultSlug, org.Slug);
            Assert.True(org.IsDefault);
            Assert.True(await db.Sites.AllAsync(s => s.OrganizationId == org.Id));
        }

        var orgs = fx.Get<IOrganizationService>();
        var def = await orgs.GetDefaultOrganizationAsync();
        Assert.Equal(OrganizationDefaults.DefaultOrganizationId, def.Id);
        Assert.True(def.IsDefault);
        Assert.Equal(OrganizationDefaults.DefaultOrganizationId, await orgs.GetPersistedActiveOrganizationIdAsync());

        // Sin contexto inicializado la organización activa es la por defecto.
        var active = fx.Get<IActiveOrganizationContext>();
        Assert.Null(active.Current);
        Assert.Equal(OrganizationDefaults.DefaultOrganizationId, active.CurrentId);
        Assert.Equal(def.Id, (await active.InitializeAsync()).Id);

        // Sin semilla demo la migración también deja «Acme Industrial S.L.».
        await using var empty = await SqliteTestFixture.CreateAsync(seed: false);
        await using var db2 = empty.CreateDbContext();
        Assert.Equal(OrganizationDefaults.DefaultName, (await db2.Organizations.SingleAsync(o => o.IsDefault)).Name);
    }

    // =====================================================================================================
    // Alta, edición, slug y validación
    // =====================================================================================================

    [Fact]
    public async Task Create_NormalizesNameAndSlug_DisambiguatesAutoSlug_AndRejectsDuplicates()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var orgs = fx.Get<IOrganizationService>();

        var beta = await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("  Beta   Logística  ", Description: "  Almacenes  "));
        Assert.True(beta.Succeeded, beta.ToString());
        Assert.Equal("Beta Logística", beta.Value!.Name);
        Assert.Equal("beta-logistica", beta.Value.Slug);
        Assert.Equal("Almacenes", beta.Value.Description);
        Assert.False(beta.Value.IsDefault);
        Assert.Equal("BL", beta.Value.Initials);

        // Mismo slug base con nombres distintos → -2, -3.
        var second = await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("Beta Logistica!"));
        Assert.True(second.Succeeded, second.ToString());
        Assert.Equal("beta-logistica-2", second.Value!.Slug);
        var third = await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("Beta-Logistica"));
        Assert.True(third.Succeeded, third.ToString());
        Assert.Equal("beta-logistica-3", third.Value!.Slug);

        // Slug explícito: se normaliza; si choca → Conflict.
        var explicitSlug = await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("Gamma", Slug: " Gamma Ñ Labs "));
        Assert.True(explicitSlug.Succeeded, explicitSlug.ToString());
        Assert.Equal("gamma-n-labs", explicitSlug.Value!.Slug);
        AssertFails(await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("Delta", Slug: "BETA-LOGISTICA")), CommandErrorCode.Conflict);

        // Nombre duplicado (sin distinguir mayúsculas ni espacios) → Conflict.
        AssertFails(await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("beta  LOGÍSTICA")), CommandErrorCode.Conflict);
        AssertFails(await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("acme industrial s.l.")), CommandErrorCode.Conflict);

        // Nombre vacío / demasiado largo / descripción demasiado larga → InvalidInput.
        AssertFails(await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("   ")), CommandErrorCode.InvalidInput);
        AssertFails(await orgs.CreateOrganizationAsync(new CreateOrganizationRequest(new string('x', OrganizationDefaults.NameMaxLength + 1))), CommandErrorCode.InvalidInput);
        AssertFails(await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("Epsilon", Description: new string('d', OrganizationDefaults.DescriptionMaxLength + 1))), CommandErrorCode.InvalidInput);

        var all = await orgs.GetOrganizationsAsync();
        Assert.Equal(5, all.Count);
        Assert.True(all[0].IsDefault); // la por defecto primero
        Assert.Equal(all.Count, all.Select(o => o.Slug).Distinct(StringComparer.OrdinalIgnoreCase).Count());

        var messages = await fx.ActivityMessagesAsync();
        Assert.Contains("Organización creada: Beta Logística", messages);
        Assert.Contains("Organización creada: Gamma", messages);
        Assert.DoesNotContain(messages, m => m.Contains("Epsilon", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Update_RenamesNormalizesSlug_ValidatesConflicts_AndRecordsActivity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var orgs = fx.Get<IOrganizationService>();
        var beta = await fx.NewOrganizationAsync("Beta");
        var gamma = await fx.NewOrganizationAsync("Gamma");

        var renamed = await orgs.UpdateOrganizationAsync(beta.Id, new UpdateOrganizationRequest(" Beta  Logistics ", Slug: "Beta Logistics!!", Description: "Nueva"));
        Assert.True(renamed.Succeeded, renamed.ToString());
        Assert.Equal("Beta Logistics", renamed.Value!.Name);
        Assert.Equal("beta-logistics", renamed.Value.Slug);
        Assert.Equal("Nueva", renamed.Value.Description);
        Assert.True(renamed.Value.UpdatedAtUtc >= beta.UpdatedAtUtc);

        // Slug nulo conserva; descripción vacía la quita.
        var kept = await orgs.UpdateOrganizationAsync(beta.Id, new UpdateOrganizationRequest("Beta Logistics", Description: ""));
        Assert.True(kept.Succeeded, kept.ToString());
        Assert.Equal("beta-logistics", kept.Value!.Slug);
        Assert.Null(kept.Value.Description);

        AssertFails(await orgs.UpdateOrganizationAsync(beta.Id, new UpdateOrganizationRequest("GAMMA")), CommandErrorCode.Conflict);
        AssertFails(await orgs.UpdateOrganizationAsync(beta.Id, new UpdateOrganizationRequest("Beta Logistics", Slug: gamma.Slug)), CommandErrorCode.Conflict);
        AssertFails(await orgs.UpdateOrganizationAsync(beta.Id, new UpdateOrganizationRequest("")), CommandErrorCode.InvalidInput);
        AssertFails(await orgs.UpdateOrganizationAsync(new OrganizationId(Guid.NewGuid()), new UpdateOrganizationRequest("X")), CommandErrorCode.NotFound);

        await using var db = fx.CreateDbContext();
        var stored = await db.Organizations.AsNoTracking().SingleAsync(o => o.Id == beta.Id.Value);
        Assert.Equal("Beta Logistics", stored.Name);
        Assert.Contains("Organización renombrada: Beta → Beta Logistics", await fx.ActivityMessagesAsync());
    }

    [Fact]
    public async Task MakeDefault_LeavesExactlyOneDefault_OnCreateAndOnUpdate()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var orgs = fx.Get<IOrganizationService>();

        var beta = await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("Beta", MakeDefault: true));
        Assert.True(beta.Succeeded, beta.ToString());
        Assert.True(beta.Value!.IsDefault);
        Assert.Equal(beta.Value.Id, (await orgs.GetDefaultOrganizationAsync()).Id);
        await AssertSingleDefaultAsync(fx, beta.Value.Id.Value);

        // Volver a hacer por defecto a Acme desde la edición.
        var acme = await orgs.UpdateOrganizationAsync(OrganizationDefaults.DefaultOrganizationId,
            new UpdateOrganizationRequest(OrganizationDefaults.DefaultName, MakeDefault: true));
        Assert.True(acme.Succeeded, acme.ToString());
        Assert.True(acme.Value!.IsDefault);
        await AssertSingleDefaultAsync(fx, OrganizationDefaults.DefaultOrganizationGuid);
        Assert.False((await orgs.GetOrganizationAsync(beta.Value.Id))!.IsDefault);

        // MakeDefault: false no «desmarca» la por defecto.
        var still = await orgs.UpdateOrganizationAsync(OrganizationDefaults.DefaultOrganizationId,
            new UpdateOrganizationRequest(OrganizationDefaults.DefaultName, MakeDefault: false));
        Assert.True(still.Value!.IsDefault);
        await AssertSingleDefaultAsync(fx, OrganizationDefaults.DefaultOrganizationGuid);

        var messages = await fx.ActivityMessagesAsync();
        Assert.Contains("Organización por defecto: Beta", messages);
        Assert.Contains($"Organización por defecto: {OrganizationDefaults.DefaultName}", messages);
    }

    // =====================================================================================================
    // Borrado protegido
    // =====================================================================================================

    [Fact]
    public async Task Delete_ProtectsDefaultActiveAndInUseOrganizations_AndDeletesEmptyOnes()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var orgs = fx.Get<IOrganizationService>();
        var active = fx.Get<IActiveOrganizationContext>();
        await active.InitializeAsync();

        // Por defecto → InvalidInput (aunque no fuera la activa).
        AssertFails(await orgs.DeleteOrganizationAsync(OrganizationDefaults.DefaultOrganizationId), CommandErrorCode.InvalidInput);
        AssertFails(await orgs.DeleteOrganizationAsync(new OrganizationId(Guid.NewGuid())), CommandErrorCode.NotFound);

        // Activa → InUse.
        var beta = await fx.NewOrganizationAsync("Beta");
        Assert.True((await active.SwitchAsync(beta.Id)).Succeeded);
        var activeDelete = await orgs.DeleteOrganizationAsync(beta.Id);
        AssertFails(activeDelete, CommandErrorCode.InUse);
        Assert.Contains("activa", activeDelete.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Con un sitio → InUse.
        var site = await fx.Get<ISiteCommandService>().CreateSiteAsync(new SiteDraft("Sede Beta", "C/ 1", "Valencia", "Operativo", new GeoPoint(39.4, -0.3)));
        Assert.True(site.Succeeded, site.ToString());
        Assert.True((await active.SwitchAsync(OrganizationDefaults.DefaultOrganizationId)).Succeeded);
        var withSite = await orgs.DeleteOrganizationAsync(beta.Id);
        AssertFails(withSite, CommandErrorCode.InUse);
        Assert.Contains("1 local", withSite.ErrorMessage, StringComparison.Ordinal);

        // Con un proyecto → InUse.
        var gamma = await fx.NewOrganizationAsync("Gamma");
        await using (var db = fx.CreateDbContext())
        {
            db.Projects.Add(new ProjectEntity { Id = Guid.NewGuid(), Code = "PRJ-G", Name = "Proyecto Gamma", Customer = "C", Status = "Activo", Created = new DateOnly(2026, 11, 1), OrganizationId = gamma.Id.Value });
            await db.SaveChangesAsync();
        }
        var withProject = await orgs.DeleteOrganizationAsync(gamma.Id);
        AssertFails(withProject, CommandErrorCode.InUse);
        Assert.Contains("1 proyecto", withProject.ErrorMessage, StringComparison.Ordinal);

        // Con un rack sin colocar → InUse.
        var delta = await fx.NewOrganizationAsync("Delta");
        await using (var db = fx.CreateDbContext())
        {
            db.Racks.Add(new RackEntity { Id = Guid.NewGuid(), Name = "RACK-DELTA", Location = "Almacén", HeightU = 12, OrganizationId = delta.Id.Value });
            await db.SaveChangesAsync();
        }
        var withRack = await orgs.DeleteOrganizationAsync(delta.Id);
        AssertFails(withRack, CommandErrorCode.InUse);
        Assert.Contains("1 rack sin colocar", withRack.ErrorMessage, StringComparison.Ordinal);

        // Vacía y no activa → se borra y deja Actividad.
        var empty = await fx.NewOrganizationAsync("Vacía");
        var deleted = await orgs.DeleteOrganizationAsync(empty.Id);
        Assert.True(deleted.Succeeded, deleted.ToString());
        Assert.Null(await orgs.GetOrganizationAsync(empty.Id));
        Assert.Contains("Organización eliminada: Vacía", await fx.ActivityMessagesAsync());

        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(4, await db.Organizations.CountAsync()); // Acme, Beta, Gamma, Delta
            Assert.Equal(1, await db.Organizations.CountAsync(o => o.IsDefault));
        }
    }

    // =====================================================================================================
    // Organización activa
    // =====================================================================================================

    [Fact]
    public async Task SwitchAsync_PersistsActiveOrganization_RaisesChanged_AndRecordsActivity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var beta = await fx.NewOrganizationAsync("Beta");
        var active = fx.Get<IActiveOrganizationContext>();
        var events = new List<ActiveOrganizationChangedEventArgs>();
        active.Changed += (_, e) => events.Add(e);

        var initial = await active.InitializeAsync();
        Assert.Equal(OrganizationDefaults.DefaultOrganizationId, initial.Id);
        Assert.Single(events);
        Assert.Null(events[0].Previous);
        Assert.Same(initial, await active.InitializeAsync()); // idempotente, sin evento nuevo
        Assert.Single(events);

        var switched = await active.SwitchAsync(beta.Id);
        Assert.True(switched.Succeeded, switched.ToString());
        Assert.Equal(beta.Id, active.CurrentId);
        Assert.Equal("Beta", active.Current!.Name);
        Assert.Equal(2, events.Count);
        Assert.Equal(OrganizationDefaults.DefaultOrganizationId, events[1].Previous!.Id);
        Assert.Equal(beta.Id, events[1].Current.Id);

        await using (var db = fx.CreateDbContext())
            Assert.Equal(beta.Id.Value, (await db.AppSettings.AsNoTracking().SingleAsync(s => s.Id == AppSettingsEntity.SingletonId)).ActiveOrganizationId);
        Assert.Equal(beta.Id, await fx.Get<IOrganizationService>().GetPersistedActiveOrganizationIdAsync());
        Assert.Contains("Organización activa: Beta", await fx.ActivityMessagesAsync());

        // Volver a la misma organización no dispara evento ni nueva Actividad.
        var before = await fx.ActivityCountAsync();
        Assert.True((await active.SwitchAsync(beta.Id)).Succeeded);
        Assert.Equal(2, events.Count);
        Assert.Equal(before, await fx.ActivityCountAsync());

        // Organización inexistente → NotFound y nada cambia.
        AssertFails(await active.SwitchAsync(new OrganizationId(Guid.NewGuid())), CommandErrorCode.NotFound);
        Assert.Equal(beta.Id, active.CurrentId);

        // Una sesión nueva (otro contexto sobre la misma base) arranca en la organización persistida.
        var fresh = new RackPulse.Data.Organizations.ActiveOrganizationContext(fx.Get<IOrganizationService>());
        Assert.Equal(beta.Id, (await fresh.InitializeAsync()).Id);
    }

    // =====================================================================================================
    // Aislamiento multi-tenant (OrganizationScope)
    // =====================================================================================================

    [Fact]
    public async Task OrganizationScope_IsolatesQueriesSearchProjectsCsvAndPdf()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var siteCmd = fx.Get<ISiteCommandService>();
        var rackCmd = fx.Get<IRackCommandService>();
        var sitesQuery = fx.Get<ISiteQueryService>();
        var resources = fx.Get<IResourceQueryService>();
        var search = fx.Get<IGlobalSearchService>();
        var projects = fx.Get<IProjectService>();
        var csv = fx.Get<ICsvExportService>();
        var pdf = fx.Get<IPdfReportService>();
        await fx.Get<IActiveOrganizationContext>().InitializeAsync();

        var hq = await fx.SiteAsync(HqSiteName);
        var acmeSites = await sitesQuery.GetSitesAsync();
        var acmeDevices = await resources.GetDeviceRowsAsync();
        var acmeProjects = await projects.GetProjectsAsync();
        Assert.NotEmpty(acmeProjects);

        // Datos de Beta, creados con Beta activa.
        var beta = await fx.NewOrganizationAsync("Beta Tenant");
        await fx.SwitchOrganizationAsync(beta.Id);
        Assert.Empty(await sitesQuery.GetSitesAsync());
        Assert.Empty(await resources.GetDeviceRowsAsync());
        Assert.Empty(await resources.GetFloorRowsAsync());
        Assert.Empty(await resources.GetRoomRowsAsync());
        Assert.Empty(await projects.GetProjectsAsync());

        var (betaSite, betaFloor) = await fx.NewSiteWithFloorAsync("Sede Beta Tenant");
        Assert.Equal(beta.Id, betaSite.OrganizationId);
        var betaRoom = (await siteCmd.CreateRoomAsync(new RoomDraft(betaFloor.Id, "Sala Beta", "Técnica", Rect(50, 50, 300, 300)))).Value!;
        var rack = await rackCmd.CreateRackAsync(new CreateRackCommand("RACK-ZBETA", "Beta", 24, betaFloor.Id, new PlanPoint(100, 100)));
        Assert.True(rack.Succeeded, rack.ToString());
        var device = await rackCmd.CreateDeviceAsync(new CreateDeviceCommand(rack.Value!.Id, DeviceKind.Switch, 1, Name: "SW-ZQXBETA-01"));
        Assert.True(device.Succeeded, device.ToString());
        var project = await projects.SaveProjectAsync(new ProjectDto(new ProjectId(Guid.Empty), "", "Proyecto Zeta Beta", "Cliente Beta",
            new[] { betaSite.Id }, Array.Empty<RackId>(), new DateOnly(2026, 11, 30), "Activo"));

        // En Beta: solo lo de Beta.
        Assert.Equal(betaSite.Id, Assert.Single(await sitesQuery.GetSitesAsync()).Id);
        Assert.Equal(betaFloor.Id, Assert.Single(await resources.GetFloorRowsAsync()).Id);
        Assert.Contains(await resources.GetRoomRowsAsync(), r => r.Id == betaRoom.Id);
        Assert.All(await resources.GetRoomRowsAsync(), r => Assert.Equal(betaFloor.Id, r.FloorId));
        Assert.Equal("SW-ZQXBETA-01", Assert.Single(await resources.GetDeviceRowsAsync()).Name);
        Assert.Equal(project.Id, Assert.Single(await projects.GetProjectsAsync()).Id);
        Assert.Contains(await search.SearchAsync("ZQXBETA"), g => g.Items.Any(i => i.Title.Contains("ZQXBETA", StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain((await search.SearchAsync("RACK-CPD")).SelectMany(g => g.Items), i => i.Title.Contains("RACK-CPD", StringComparison.OrdinalIgnoreCase));

        var betaCsv = ParseCsv((await csv.ExportAsync(CsvExportEntityKind.Racks)).Content);
        Assert.Equal("RACK-ZBETA", Assert.Single(betaCsv.Skip(1))[0]);

        var dir = NewTempDirectory("p3-org-pdf");
        try
        {
            var ownPdf = await pdf.GenerateReportAsync(new PdfReportRequest(PdfReportScopeKind.Site, betaSite.Id.Value, Path.Combine(dir, "beta.pdf")));
            Assert.True(ownPdf.Success, ownPdf.ErrorMessage);
            var foreignPdf = await pdf.GenerateReportAsync(new PdfReportRequest(PdfReportScopeKind.Site, hq.Value, Path.Combine(dir, "hq-desde-beta.pdf")));
            Assert.False(foreignPdf.Success);
            Assert.False(File.Exists(Path.Combine(dir, "hq-desde-beta.pdf")));

            // De vuelta en Acme: nada de Beta.
            await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
            var backSites = await sitesQuery.GetSitesAsync();
            Assert.Equal(acmeSites.Count, backSites.Count);
            Assert.DoesNotContain(backSites, s => s.Id == betaSite.Id);
            Assert.DoesNotContain(await resources.GetFloorRowsAsync(), f => f.Id == betaFloor.Id);
            Assert.DoesNotContain(await resources.GetRoomRowsAsync(), r => r.Id == betaRoom.Id);
            Assert.Equal(acmeDevices.Count, (await resources.GetDeviceRowsAsync()).Count);
            Assert.DoesNotContain(await projects.GetProjectsAsync(), p => p.Id == project.Id);
            Assert.Null(await projects.GetProjectAsync(project.Id));
            Assert.Empty((await search.SearchAsync("ZQXBETA")).SelectMany(g => g.Items));
            Assert.DoesNotContain(ParseCsv((await csv.ExportAsync(CsvExportEntityKind.Racks)).Content).Skip(1), r => r[0] == "RACK-ZBETA");

            var betaFromAcme = await pdf.GenerateReportAsync(new PdfReportRequest(PdfReportScopeKind.Site, betaSite.Id.Value, Path.Combine(dir, "beta-desde-acme.pdf")));
            Assert.False(betaFromAcme.Success);
            var hqPdf = await pdf.GenerateReportAsync(new PdfReportRequest(PdfReportScopeKind.Site, hq.Value, Path.Combine(dir, "hq.pdf")));
            Assert.True(hqPdf.Success, hqPdf.ErrorMessage);
        }
        finally
        {
            TryDelete(dir);
        }
    }

    [Fact]
    public async Task UnplacedRack_CreatedInActiveOrganization_BelongsToIt()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var beta = await fx.NewOrganizationAsync("Beta Racks");
        await fx.SwitchOrganizationAsync(beta.Id);

        var rack = await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-SUELTO-BETA", "Almacén Beta", 12));
        Assert.True(rack.Succeeded, rack.ToString());
        await using (var db = fx.CreateDbContext())
            Assert.Equal(beta.Id.Value, (await db.Racks.AsNoTracking().SingleAsync(r => r.Id == rack.Value!.Id.Value)).OrganizationId);
        Assert.Contains(await fx.Get<IRackQueryService>().GetRacksAsync(), r => r.Id == rack.Value!.Id);

        // Retirar del plano un rack de un sitio de Beta lo deja suelto… pero en Beta.
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Beta Racks");
        var placed = await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-PLANO-BETA", "P0", 24, floor.Id, new PlanPoint(100, 100)));
        Assert.True(placed.Succeeded, placed.ToString());
        await using (var db = fx.CreateDbContext())
            Assert.Null((await db.Racks.AsNoTracking().SingleAsync(r => r.Id == placed.Value!.Id.Value)).OrganizationId); // colocado: manda el sitio
        Assert.True((await fx.Get<ISiteCommandService>().RemoveRackFromPlanAsync(placed.Value!.Id)).Succeeded);
        await using (var db = fx.CreateDbContext())
        {
            var unplaced = await db.Racks.AsNoTracking().SingleAsync(r => r.Id == placed.Value.Id.Value);
            Assert.Null(unplaced.FloorId);
            Assert.Equal(beta.Id.Value, unplaced.OrganizationId);
        }
        Assert.Contains(await fx.Get<IRackQueryService>().GetRacksAsync(), r => r.Id == placed.Value.Id);

        // Con el rack, Beta queda «en uso» y no se puede borrar.
        await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        Assert.DoesNotContain(await fx.Get<IRackQueryService>().GetRacksAsync(), r => r.Id == rack.Value!.Id || r.Id == placed.Value.Id);
        AssertFails(await fx.Get<IOrganizationService>().DeleteOrganizationAsync(beta.Id), CommandErrorCode.InUse);
    }

    // =====================================================================================================
    // Permisos
    // =====================================================================================================

    [Fact]
    public async Task PermissionGate_ReadOnlyAndTechnicianUsers_CannotManageOrganizations_AndNothingIsWritten()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var orgs = fx.Get<IOrganizationService>();
        var beta = await fx.NewOrganizationAsync("Beta Permisos");

        foreach (var user in new[] { "Sara Benítez", "Carlos Méndez" })
        {
            await fx.SwitchToAsync(user);
            var before = await fx.ActivityCountAsync();
            AssertDenied(await orgs.CreateOrganizationAsync(new CreateOrganizationRequest("Intrusa " + user)));
            AssertDenied(await orgs.UpdateOrganizationAsync(beta.Id, new UpdateOrganizationRequest("Beta hackeada")));
            AssertDenied(await orgs.DeleteOrganizationAsync(beta.Id));
            AssertDenied(await orgs.UpdateOrganizationAsync(beta.Id, new UpdateOrganizationRequest("Beta Permisos", MakeDefault: true)));
            Assert.Equal(before, await fx.ActivityCountAsync());
        }

        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(2, await db.Organizations.CountAsync());
            Assert.Equal("Beta Permisos", (await db.Organizations.SingleAsync(o => o.Id == beta.Id.Value)).Name);
            Assert.Equal(OrganizationDefaults.DefaultOrganizationGuid, (await db.Organizations.SingleAsync(o => o.IsDefault)).Id);
        }

        // Un administrador sí puede; su nombre queda en la Actividad.
        await fx.SwitchToAsync("Laura Gómez");
        Assert.True((await orgs.UpdateOrganizationAsync(beta.Id, new UpdateOrganizationRequest("Beta Admin"))).Succeeded);
        await using var read = fx.CreateDbContext();
        var entry = await read.ActivityEntries.AsNoTracking().Where(e => e.Message == "Organización renombrada: Beta Permisos → Beta Admin").SingleAsync();
        Assert.Equal("Laura Gómez", entry.UserName);
        Assert.Equal(ActivityCategory.Settings, entry.Category);
    }

    private static async Task AssertSingleDefaultAsync(SqliteTestFixture fx, Guid expected)
    {
        await using var db = fx.CreateDbContext();
        var defaults = await db.Organizations.AsNoTracking().Where(o => o.IsDefault).Select(o => o.Id).ToListAsync();
        Assert.Equal(expected, Assert.Single(defaults));
    }
}
