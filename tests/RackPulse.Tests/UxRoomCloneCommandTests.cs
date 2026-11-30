using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Geometry;
using RackPulse.Core.Traceability;
using RackPulse.Data.Entities;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>ORC-237 · <see cref="ISiteCommandService.CloneRoomsAsync"/> sobre SQLite real.</summary>
public sealed class UxRoomCloneCommandTests
{
    private sealed record Scene(FloorDto Floor, RoomDto Room);

    /// <summary>Sala «Barra» 100×60 en (100,100) con un rack, una roseta y un cable.</summary>
    private static async Task<Scene> SceneAsync(SqliteTestFixture fx, string siteName)
    {
        var (_, floor) = await fx.NewSiteWithFloorAsync(siteName);
        var sites = fx.Get<ISiteCommandService>();
        var room = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Barra", "Hostelería", Rect(100, 100, 100, 60)));
        Assert.True(room.Succeeded, room.ToString());

        var rackDto = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand($"RACK-CL-{Guid.NewGuid():N}"[..20], "P0", 24))).Value!;
        var rackPos = new PlanPoint(130, 120);
        var rack = await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rackDto.Id, rackDto.Name, rackPos, 0));
        Assert.True(rack.Succeeded, rack.ToString());
        var outletDto = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft($"RJ-CL-{Guid.NewGuid():N}"[..16], "P0"))).Value!;
        var outlet = await sites.PlaceOutletAsync(floor.Id, outletDto.Id, new PlanPoint(180, 150));
        Assert.True(outlet.Succeeded, outlet.ToString());
        var cable = await sites.CreateCableRunAsync(floor.Id, new CableRunDraft(null, outletDto.Id, rackPos, outlet.Value!.Position, CableBendOrder.HorizontalFirst, "UTP-CL"));
        Assert.True(cable.Succeeded, cable.ToString());
        return new Scene(floor, room.Value!);
    }

    private static RoomCloneItem Copy(Scene s, double dx, double dy, string? baseName = null)
        => new(s.Room.Id, baseName ?? s.Room.Name, s.Room.Category, s.Room.ShapeKind, RoomGeometryHelper.Translate(s.Room.Outline, dx, dy));

    private static async Task<(int Rooms, int Racks, int Outlets, int Cables, int Activity)> CountsAsync(SqliteTestFixture fx, FloorId floor)
    {
        await using var db = fx.CreateDbContext();
        return (
            await db.Rooms.CountAsync(r => r.FloorId == floor.Value),
            await db.Racks.CountAsync(r => r.FloorId == floor.Value),
            await db.Outlets.CountAsync(o => o.FloorId == floor.Value),
            await db.CableRuns.CountAsync(c => c.FloorId == floor.Value),
            await db.ActivityEntries.CountAsync());
    }

    [Fact]
    public async Task Clone_CreatesIncrementalUniqueNames_NewIds_LogsActivity_AndCopiesNoElements()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Clon OK");
        var before = await CountsAsync(fx, s.Floor.Id);
        var graph = fx.Get<ITraceabilityGraphService>();
        var invalidations = 0;
        graph.GraphInvalidated += (_, _) => invalidations++;

        var result = await fx.Get<ISiteCommandService>().CloneRoomsAsync(s.Floor.Id,
            new RoomCloneDraft(new[] { Copy(s, 200, 0), Copy(s, 400, 0) }));

        Assert.True(result.Succeeded, result.ToString());
        var dto = result.Value!;
        Assert.Equal(s.Floor.Id, dto.FloorId);
        Assert.Empty(dto.OverlappingRooms);
        Assert.Equal(new[] { "Barra 2", "Barra 3" }, dto.Created.Select(r => r.Name));
        Assert.All(dto.Created, r =>
        {
            Assert.NotEqual(s.Room.Id, r.Id);
            Assert.False(r.IsDefault);
            Assert.Equal("Hostelería", r.Category);
            Assert.Equal(RoomShapeKind.Rectangle, r.ShapeKind);
        });
        Assert.NotEqual(dto.Created[0].Id, dto.Created[1].Id);
        Assert.Equal(1, invalidations);

        var after = await CountsAsync(fx, s.Floor.Id);
        Assert.Equal(before.Rooms + 2, after.Rooms);
        Assert.Equal((before.Racks, before.Outlets, before.Cables), (after.Racks, after.Outlets, after.Cables));

        await using var db = fx.CreateDbContext();
        var createdIds = dto.Created.Select(r => r.Id.Value).ToArray();
        Assert.False(await db.Racks.AnyAsync(r => r.RoomId != null && createdIds.Contains(r.RoomId.Value)));
        Assert.False(await db.Outlets.AnyAsync(o => o.RoomId != null && createdIds.Contains(o.RoomId.Value)));
        var stored = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == createdIds[0]);
        Assert.Equal(300, stored.Outline.Min(v => v.X), 9);
        Assert.Equal(100, stored.Outline.Min(v => v.Y), 9);
        var maxOrder = await db.Rooms.Where(r => r.FloorId == s.Floor.Id.Value && !createdIds.Contains(r.Id)).MaxAsync(r => r.SortOrder);
        Assert.True(stored.SortOrder > maxOrder);
        var messages = await db.ActivityEntries.AsNoTracking().Select(e => e.Message).ToListAsync();
        Assert.Contains("Salas duplicadas: Barra 2, Barra 3", messages);

        // Un segundo duplicado continúa la numeración.
        var again = await fx.Get<ISiteCommandService>().CloneRoomsAsync(s.Floor.Id, new RoomCloneDraft(new[] { Copy(s, 0, 200) }));
        Assert.True(again.Succeeded, again.ToString());
        Assert.Equal("Barra 4", Assert.Single(again.Value!.Created).Name);
    }

    [Fact]
    public async Task Clone_RejectsDefault_ByName()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Clon Default Nombre");
        var before = await CountsAsync(fx, s.Floor.Id);

        var result = await fx.Get<ISiteCommandService>().CloneRoomsAsync(s.Floor.Id,
            new RoomCloneDraft(new[] { Copy(s, 200, 0, baseName: "default") with { SourceRoomId = null } }));

        Assert.True(result.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, result.ErrorCode);
        Assert.Equal(before, await CountsAsync(fx, s.Floor.Id));
    }

    [Fact]
    public async Task Clone_RejectsDefault_BySourceRoomId()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Clon Default Id");
        Guid defaultId;
        await using (var db = fx.CreateDbContext())
            defaultId = await db.Rooms.Where(r => r.FloorId == s.Floor.Id.Value && r.IsDefault).Select(r => r.Id).SingleAsync();
        var before = await CountsAsync(fx, s.Floor.Id);

        var result = await fx.Get<ISiteCommandService>().CloneRoomsAsync(s.Floor.Id,
            new RoomCloneDraft(new[] { Copy(s, 200, 0, baseName: "Sala nueva") with { SourceRoomId = new RoomId(defaultId) } }));

        Assert.True(result.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, result.ErrorCode);
        Assert.Equal(before, await CountsAsync(fx, s.Floor.Id));
    }

    [Fact]
    public async Task Clone_Overlap_WithRejectOverlaps_FailsAndRollsBack()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Clon Solape");
        var before = await CountsAsync(fx, s.Floor.Id);
        var graph = fx.Get<ITraceabilityGraphService>();
        var invalidations = 0;
        graph.GraphInvalidated += (_, _) => invalidations++;

        var result = await fx.Get<ISiteCommandService>().CloneRoomsAsync(s.Floor.Id,
            new RoomCloneDraft(new[] { Copy(s, 400, 0), Copy(s, 50, 20) }, RejectOverlaps: true));

        Assert.True(result.Failed);
        Assert.Equal("RoomOverlap", result.ErrorCode);
        Assert.Contains(result.Validation.Errors, i => i.Code == "RoomOverlap");
        Assert.Equal(before, await CountsAsync(fx, s.Floor.Id)); // ni siquiera la primera copia (válida) se crea
        Assert.Equal(0, invalidations);
    }

    [Fact]
    public async Task Clone_OverlapBetweenCopies_IsRejectedToo()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Clon Solape Lote");
        var before = await CountsAsync(fx, s.Floor.Id);

        var result = await fx.Get<ISiteCommandService>().CloneRoomsAsync(s.Floor.Id,
            new RoomCloneDraft(new[] { Copy(s, 300, 0), Copy(s, 330, 10) }));

        Assert.True(result.Failed);
        Assert.Equal("RoomOverlap", result.ErrorCode);
        Assert.Equal(before, await CountsAsync(fx, s.Floor.Id));
    }

    [Fact]
    public async Task Clone_Overlap_WithoutRejectOverlaps_PersistsAndReportsOverlappingRooms()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Clon Aviso");
        var before = await CountsAsync(fx, s.Floor.Id);

        var result = await fx.Get<ISiteCommandService>().CloneRoomsAsync(s.Floor.Id,
            new RoomCloneDraft(new[] { Copy(s, 50, 20) }, RejectOverlaps: false, ReassignElements: true));

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(new[] { s.Room.Id }, result.Value!.OverlappingRooms);
        Assert.True(result.Validation.HasWarnings);
        Assert.Equal("Barra 2", Assert.Single(result.Value.Created).Name);
        Assert.Equal(before.Rooms + 1, (await CountsAsync(fx, s.Floor.Id)).Rooms);
    }

    [Fact]
    public async Task Clone_IsAtomic_WhenSecondItemIsInvalid()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Clon Atómico");
        var before = await CountsAsync(fx, s.Floor.Id);
        var sites = fx.Get<ISiteCommandService>();

        // Contorno con 2 vértices.
        var twoVertices = Copy(s, 400, 0) with { Outline = new[] { new PlanPoint(0, 0), new PlanPoint(10, 0) } };
        var r1 = await sites.CloneRoomsAsync(s.Floor.Id, new RoomCloneDraft(new[] { Copy(s, 200, 0), twoVertices }));
        Assert.True(r1.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, r1.ErrorCode);

        // Contorno en «8».
        var bowtie = Copy(s, 400, 0) with { Outline = new[] { new PlanPoint(500, 0), new PlanPoint(600, 100), new PlanPoint(600, 0), new PlanPoint(500, 100) } };
        var r2 = await sites.CloneRoomsAsync(s.Floor.Id, new RoomCloneDraft(new[] { Copy(s, 200, 0), bowtie }));
        Assert.True(r2.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, r2.ErrorCode);

        // Coordenadas no válidas.
        var nan = Copy(s, 400, 0) with { Outline = new[] { new PlanPoint(0, 0), new PlanPoint(double.NaN, 0), new PlanPoint(0, 10) } };
        var r3 = await sites.CloneRoomsAsync(s.Floor.Id, new RoomCloneDraft(new[] { Copy(s, 200, 0), nan }));
        Assert.True(r3.Failed);

        // Sala de origen inexistente (falla dentro de la transacción).
        var ghost = Copy(s, 400, 0) with { SourceRoomId = new RoomId(Guid.NewGuid()) };
        var r4 = await sites.CloneRoomsAsync(s.Floor.Id, new RoomCloneDraft(new[] { Copy(s, 200, 0), ghost }));
        Assert.True(r4.Failed);
        Assert.Contains(r4.ErrorCode, new[] { CommandErrorCode.NotFound, PermissionErrorCode.Forbidden });

        // Lote vacío.
        var r5 = await sites.CloneRoomsAsync(s.Floor.Id, new RoomCloneDraft(Array.Empty<RoomCloneItem>()));
        Assert.True(r5.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, r5.ErrorCode);

        Assert.Equal(before, await CountsAsync(fx, s.Floor.Id));
    }

    [Fact]
    public async Task Clone_Viewer_IsForbidden_AndDatabaseUntouched()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Clon Viewer");
        await fx.SwitchToAsync("Sara Benítez"); // rol Viewer de la semilla
        var before = await CountsAsync(fx, s.Floor.Id);

        var result = await fx.Get<ISiteCommandService>().CloneRoomsAsync(s.Floor.Id, new RoomCloneDraft(new[] { Copy(s, 200, 0) }));

        AssertDenied(result);
        Assert.Equal(before, await CountsAsync(fx, s.Floor.Id));
    }

    [Fact]
    public async Task Clone_FloorOfAnotherOrganization_IsNotFoundOrForbidden()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var beta = await fx.NewOrganizationAsync("Beta Clones");
        var siteId = Guid.NewGuid();
        var floorId = Guid.NewGuid();
        await using (var db = fx.CreateDbContext())
        {
            db.Sites.Add(new SiteEntity
            {
                Id = siteId,
                Name = "Sede Beta Clon",
                Address = "C/ Beta 2",
                City = "Sevilla",
                Status = "Operativo",
                Latitude = 37.38,
                Longitude = -5.98,
                SortOrder = 998,
                OrganizationId = beta.Id.Value,
            });
            db.Floors.Add(new FloorEntity { Id = floorId, SiteId = siteId, Name = "P0", PlanWidthPx = 800, PlanHeightPx = 600, PxPerMeter = 20 });
            await db.SaveChangesAsync();
        }

        var item = new RoomCloneItem(null, "Barra", "Hostelería", RoomShapeKind.Rectangle, Rect(100, 100, 100, 60));
        var result = await fx.Get<ISiteCommandService>().CloneRoomsAsync(new FloorId(floorId), new RoomCloneDraft(new[] { item }));

        Assert.True(result.Failed, "No se deben poder duplicar salas en una planta de otra organización.");
        Assert.Contains(result.ErrorCode, new[] { CommandErrorCode.NotFound, PermissionErrorCode.Forbidden });
        await using var check = fx.CreateDbContext();
        Assert.False(await check.Rooms.AnyAsync(r => r.FloorId == floorId && !r.IsDefault));
    }
}
