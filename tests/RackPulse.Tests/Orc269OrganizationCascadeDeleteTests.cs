using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Discovery;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Services;
using RackPulse.Data.Entities;
using static RackPulse.Tests.P1TestHelpers;
using static RackPulse.Tests.P3TestHelpers;

namespace RackPulse.Tests;

/// <summary>ORC-269 · Borrado en cascada de organización sin traspaso previo.</summary>
public sealed class Orc269OrganizationCascadeDeleteTests
{
    // =========================================================================
    // Protección de la última organización
    // =========================================================================

    [Fact]
    public async Task DeleteOrganization_BlocksLastRemainingOrganization_ReturnsInvalidInput()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var orgs = fx.Get<IOrganizationService>();

        // Con la semilla vacía solo existe la organización por defecto.
        AssertFails(await orgs.DeleteOrganizationAsync(OrganizationDefaults.DefaultOrganizationId), CommandErrorCode.InvalidInput);

        // Crear una segunda organización hace que la primera ya no sea la última.
        var second = await fx.NewOrganizationAsync("Segunda");
        Assert.True((await orgs.DeleteOrganizationAsync(OrganizationDefaults.DefaultOrganizationId)).Succeeded);

        // Ahora Segunda es la única → vuelve a bloquearse.
        AssertFails(await orgs.DeleteOrganizationAsync(second.Id), CommandErrorCode.InvalidInput);
    }

    // =========================================================================
    // Borrado de organización activa
    // =========================================================================

    [Fact]
    public async Task DeleteOrganization_AllowsActiveOrganization_UpdatesAppSettings()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var orgs = fx.Get<IOrganizationService>();
        var active = fx.Get<IActiveOrganizationContext>();
        var beta = await fx.NewOrganizationAsync("Beta Activa");

        // Activar Beta.
        await active.InitializeAsync();
        Assert.True((await active.SwitchAsync(beta.Id)).Succeeded);
        Assert.Equal(beta.Id, active.CurrentId);

        // Volver a Acme y borrar Beta (que era la activa persistida).
        Assert.True((await active.SwitchAsync(OrganizationDefaults.DefaultOrganizationId)).Succeeded);
        // Forzar AppSettings para que apunte a Beta.
        await using (var db = fx.CreateDbContext())
        {
            var settings = await db.AppSettings.FirstOrDefaultAsync(s => s.Id == AppSettingsEntity.SingletonId);
            if (settings is not null)
            {
                settings.ActiveOrganizationId = beta.Id.Value;
                await db.SaveChangesAsync();
            }
        }

        var result = await orgs.DeleteOrganizationAsync(beta.Id);
        Assert.True(result.Succeeded, result.ToString());

        await using (var db = fx.CreateDbContext())
        {
            var settings = await db.AppSettings.FirstOrDefaultAsync(s => s.Id == AppSettingsEntity.SingletonId);
            // AppSettings ya no apunta a la organización borrada.
            Assert.NotEqual(beta.Id.Value, settings?.ActiveOrganizationId);
            Assert.Null(await db.Organizations.FirstOrDefaultAsync(o => o.Id == beta.Id.Value));
        }
    }

    // =========================================================================
    // Borrado de organización por defecto con promoción
    // =========================================================================

    [Fact]
    public async Task DeleteOrganization_AllowsDefaultOrganization_PromotesAnotherAsDefault()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var orgs = fx.Get<IOrganizationService>();
        var gamma = await fx.NewOrganizationAsync("Gamma");

        // Borrar la organización por defecto (Acme) teniendo Gamma como alternativa.
        Assert.True(OrganizationDefaults.DefaultOrganizationId ==
            (await orgs.GetDefaultOrganizationAsync()).Id);
        var result = await orgs.DeleteOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        Assert.True(result.Succeeded, result.ToString());

        await using (var db = fx.CreateDbContext())
        {
            Assert.Equal(1, await db.Organizations.CountAsync());
            Assert.True(await db.Organizations.AnyAsync(o => o.IsDefault));
            Assert.Equal(gamma.Id.Value, (await db.Organizations.SingleAsync(o => o.IsDefault)).Id);
        }

        Assert.Contains("Organización por defecto: Gamma", await fx.ActivityMessagesAsync());
    }

    // =========================================================================
    // Borrado en cascada de locales, plantas, equipos
    // =========================================================================

    [Fact]
    public async Task DeleteOrganization_CascadeDeletesSites_FloorsRoomsAndRacks()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var orgs = fx.Get<IOrganizationService>();
        var acme = OrganizationDefaults.DefaultOrganizationId;
        var beta = await fx.NewOrganizationAsync("Beta Cascade");
        await fx.SwitchOrganizationAsync(beta.Id);

        var (site, floor) = await fx.NewSiteWithFloorAsync("Sede Beta Cascade");
        var room = await fx.Get<ISiteCommandService>().CreateRoomAsync(
            new RoomDraft(floor.Id, "Sala Beta", "Técnica", Rect(10, 10, 200, 200)));
        Assert.True(room.Succeeded, room.ToString());

        // Rack colocado en el plano.
        var rackCmd = fx.Get<IRackCommandService>();
        var placed = await rackCmd.CreateRackAsync(new CreateRackCommand("RACK-CASC-P", "P0", 12, floor.Id, new PlanPoint(50, 50)));
        Assert.True(placed.Succeeded, placed.ToString());
        var device = await rackCmd.CreateDeviceAsync(new CreateDeviceCommand(placed.Value!.Id, DeviceKind.Switch, 1, Name: "SW-CASC-01"));
        Assert.True(device.Succeeded, device.ToString());

        await fx.SwitchOrganizationAsync(acme);

        var result = await orgs.DeleteOrganizationAsync(beta.Id);
        Assert.True(result.Succeeded, result.ToString());

        await using var db = fx.CreateDbContext();
        Assert.False(await db.Organizations.AnyAsync(o => o.Id == beta.Id.Value));
        Assert.False(await db.Sites.AnyAsync(s => s.Id == site.Id.Value));
        Assert.False(await db.Floors.AnyAsync(f => f.Id == floor.Id.Value));
        Assert.False(await db.Rooms.AnyAsync(r => r.Id == room.Value!.Id.Value));
        Assert.False(await db.Racks.AnyAsync(r => r.Id == placed.Value.Id.Value));
        Assert.False(await db.Devices.AnyAsync(d => d.Id == device.Value!.Id.Value));
    }

    // =========================================================================
    // Borrado en cascada de racks sin colocar
    // =========================================================================

    [Fact]
    public async Task DeleteOrganization_CascadeDeletesUnplacedRacks()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var orgs = fx.Get<IOrganizationService>();
        var beta = await fx.NewOrganizationAsync("Beta Sueltos");
        await fx.SwitchOrganizationAsync(beta.Id);

        Guid rackId;
        await using (var db = fx.CreateDbContext())
        {
            rackId = Guid.NewGuid();
            db.Racks.Add(new RackEntity { Id = rackId, Name = "RACK-SUELTO-C269", Location = "Almacén", HeightU = 12, OrganizationId = beta.Id.Value });
            await db.SaveChangesAsync();
        }

        await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        Assert.True((await orgs.DeleteOrganizationAsync(beta.Id)).Succeeded);

        await using var db2 = fx.CreateDbContext();
        Assert.False(await db2.Racks.AnyAsync(r => r.Id == rackId));
    }

    // =========================================================================
    // Borrado en cascada de proyectos
    // =========================================================================

    [Fact]
    public async Task DeleteOrganization_CascadeDeletesProjects()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var orgs = fx.Get<IOrganizationService>();
        var beta = await fx.NewOrganizationAsync("Beta Proyectos");

        Guid projectId;
        await using (var db = fx.CreateDbContext())
        {
            projectId = Guid.NewGuid();
            db.Projects.Add(new ProjectEntity
            {
                Id = projectId,
                Code = "PRJ-C269",
                Name = "Proyecto C269",
                Customer = "Cliente",
                Status = "Activo",
                Created = new DateOnly(2026, 12, 1),
                OrganizationId = beta.Id.Value,
            });
            await db.SaveChangesAsync();
        }

        Assert.True((await orgs.DeleteOrganizationAsync(beta.Id)).Succeeded);

        await using var db2 = fx.CreateDbContext();
        Assert.False(await db2.Projects.AnyAsync(p => p.Id == projectId));
    }

    // =========================================================================
    // Borrado en cascada de perfiles SNMP y ejecuciones de descubrimiento
    // =========================================================================

    [Fact]
    public async Task DeleteOrganization_CascadeDeletesSnmpProfilesAndDiscoveryRuns()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var orgs = fx.Get<IOrganizationService>();
        var beta = await fx.NewOrganizationAsync("Beta SNMP");

        Guid snmpId, runId, proposalId;
        await using (var db = fx.CreateDbContext())
        {
            snmpId = Guid.NewGuid();
            db.SnmpProfiles.Add(new SnmpProfileEntity
            {
                Id = snmpId,
                OrganizationId = beta.Id.Value,
                Name = "Perfil-C269",
                Version = 2,
                Port = 161,
                TimeoutMs = 2000,
                Retries = 2,
                CommunityProtected = string.Empty,
            });
            runId = Guid.NewGuid();
            db.DiscoveryScanRuns.Add(new DiscoveryScanRunEntity
            {
                Id = runId,
                OrganizationId = beta.Id.Value,
                Source = DiscoverySource.ArpPing,
                Target = "192.168.1.0/24",
                StartedAt = DateTimeOffset.UtcNow,
                Status = DiscoveryRunStatus.Completed,
                StartedBy = "sistema",
            });
            proposalId = Guid.NewGuid();
            db.DiscoveryProposals.Add(new DiscoveryProposalEntity
            {
                Id = proposalId,
                ScanRunId = runId,
                OrganizationId = beta.Id.Value,
                Kind = RackPulse.Contracts.Discovery.DiscoveryProposalKind.NewEndpoint,
                Status = RackPulse.Contracts.Discovery.DiscoveryProposalStatus.Pending,
                Fingerprint = "fp-c269",
                FirstSeenAt = DateTimeOffset.UtcNow,
                LastSeenAt = DateTimeOffset.UtcNow,
            });
            await db.SaveChangesAsync();
        }

        Assert.True((await orgs.DeleteOrganizationAsync(beta.Id)).Succeeded);

        await using var db2 = fx.CreateDbContext();
        Assert.False(await db2.SnmpProfiles.AnyAsync(p => p.Id == snmpId));
        Assert.False(await db2.DiscoveryScanRuns.AnyAsync(r => r.Id == runId));
        Assert.False(await db2.DiscoveryProposals.AnyAsync(p => p.Id == proposalId));
    }

    // =========================================================================
    // GetDeleteSummaryAsync
    // =========================================================================

    [Fact]
    public async Task GetDeleteSummaryAsync_ReturnsAccurateCounts()
    {
        await using var fx = await SqliteTestFixture.CreateAsync(seed: false);
        var orgs = fx.Get<IOrganizationService>();
        var beta = await fx.NewOrganizationAsync("Beta Summary");
        await fx.SwitchOrganizationAsync(beta.Id);

        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Beta Summary");
        var rackCmd = fx.Get<IRackCommandService>();
        var rack = await rackCmd.CreateRackAsync(new CreateRackCommand("RACK-SUM-C269", "P0", 12, floor.Id, new PlanPoint(50, 50)));
        Assert.True(rack.Succeeded, rack.ToString());
        var device = await rackCmd.CreateDeviceAsync(new CreateDeviceCommand(rack.Value!.Id, DeviceKind.Switch, 1, Name: "SW-SUM-01"));
        Assert.True(device.Succeeded, device.ToString());

        await using (var db = fx.CreateDbContext())
        {
            db.Projects.Add(new ProjectEntity
            {
                Id = Guid.NewGuid(), Code = "PRJ-SUM", Name = "Proyecto Summary",
                Customer = "C", Status = "Activo", Created = new DateOnly(2026, 12, 1),
                OrganizationId = beta.Id.Value,
            });
            await db.SaveChangesAsync();
        }

        var summary = await orgs.GetDeleteSummaryAsync(beta.Id);
        Assert.NotNull(summary);
        Assert.Equal(1, summary!.Sites);
        Assert.Equal(1, summary.Floors);
        Assert.Equal(1, summary.Racks); // el rack colocado cuenta
        Assert.Equal(1, summary.Devices);
        Assert.Equal(1, summary.Projects);

        // Inexistente → nulo.
        Assert.Null(await orgs.GetDeleteSummaryAsync(new OrganizationId(Guid.NewGuid())));
    }
}
