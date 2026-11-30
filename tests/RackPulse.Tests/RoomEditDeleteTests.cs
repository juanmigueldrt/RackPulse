using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>
/// P1 · ORC-231: edición y borrado completo de salas. Renombrar conserva el contorno y deja actividad; el nombre
/// reservado <c>DEFAULT</c>, los duplicados y la propia sala DEFAULT se rechazan; al borrar una sala sus racks Y rosetas
/// pasan a la sala DEFAULT de la planta (nunca <c>RoomId</c> nulo); los permisos por ámbito se aplican.
/// </summary>
public sealed class RoomEditDeleteTests
{
    /// <summary>Contorno en L (6 vértices) dibujado en el editor: no debe perderse al renombrar.</summary>
    private static readonly IReadOnlyList<PlanPoint> LShape = new[]
    {
        new PlanPoint(0, 0), new PlanPoint(200, 0), new PlanPoint(200, 100),
        new PlanPoint(100, 100), new PlanPoint(100, 200), new PlanPoint(0, 200),
    };

    [Fact]
    public async Task UpdateRoom_RenamesAndRecategorizes_KeepsOutline_AndRecordsActivity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-231 Editar");
        var created = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Sala L", "Oficinas", LShape));
        Assert.True(created.Succeeded, created.ToString());
        var room = created.Value!;
        Assert.Equal(RoomShapeKind.Polygon, room.ShapeKind);

        var updated = await sites.UpdateRoomAsync(room.Id, new RoomDraft(floor.Id, "  Sala L renombrada  ", "CPD / Racks", room.Outline));
        Assert.True(updated.Succeeded, updated.ToString());
        Assert.Equal(room.Id, updated.Value!.Id);
        Assert.Equal("Sala L renombrada", updated.Value.Name);
        Assert.Equal("CPD / Racks", updated.Value.Category);
        Assert.Equal(LShape, updated.Value.Outline);
        Assert.Equal(RoomShapeKind.Polygon, updated.Value.ShapeKind);

        await using var db = fx.CreateDbContext();
        var entity = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == room.Id.Value);
        Assert.Equal("Sala L renombrada", entity.Name);
        Assert.Equal("CPD / Racks", entity.Category);
        Assert.Equal(floor.Id.Value, entity.FloorId);
        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        Assert.Equal(LShape, plan!.Rooms.Single(r => r.Id == room.Id).Outline);
        Assert.True(await db.ActivityEntries.AsNoTracking().AnyAsync(e => e.Message == "Habitación editada: Sala L renombrada"));
    }

    [Theory]
    [InlineData("DEFAULT")]
    [InlineData("default")]
    [InlineData("  Default ")]
    public async Task UpdateRoom_ToReservedDefaultName_IsRejected(string reserved)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-231 Reservado");
        var room = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Almacén", "Almacén", Rect(0, 0, 100, 100)))).Value!;

        var result = await sites.UpdateRoomAsync(room.Id, new RoomDraft(floor.Id, reserved, "Almacén", room.Outline));
        Assert.True(result.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, result.ErrorCode);

        await using var db = fx.CreateDbContext();
        Assert.Equal("Almacén", (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == room.Id.Value)).Name);
    }

    [Fact]
    public async Task UpdateRoom_ToDuplicateNameOnSameFloor_IsRejected_ButAllowedOnAnotherFloor()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (site, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-231 Duplicado");
        var a = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Sala A", "Oficinas", Rect(0, 0, 100, 100)))).Value!;
        var b = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Sala B", "Oficinas", Rect(200, 0, 100, 100)))).Value!;

        var duplicate = await sites.UpdateRoomAsync(b.Id, new RoomDraft(floor.Id, "Sala A", "Oficinas", b.Outline));
        Assert.True(duplicate.Failed);
        Assert.Equal(CommandErrorCode.Conflict, duplicate.ErrorCode);

        // Guardar la propia sala con su mismo nombre no es un duplicado.
        Assert.True((await sites.UpdateRoomAsync(a.Id, new RoomDraft(floor.Id, "Sala A", "Almacén", a.Outline))).Succeeded);

        // En otra planta el nombre está libre.
        var p1 = (await sites.CreateFloorAsync(new FloorDraft(site.Id, "P1", 1, 800, 600, 20))).Value!;
        var c = (await sites.CreateRoomAsync(new RoomDraft(p1.Id, "Sala C", "Oficinas", Rect(0, 0, 100, 100)))).Value!;
        Assert.True((await sites.UpdateRoomAsync(c.Id, new RoomDraft(p1.Id, "Sala A", "Oficinas", c.Outline))).Succeeded);

        await using var db = fx.CreateDbContext();
        Assert.Equal("Sala B", (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == b.Id.Value)).Name);
    }

    [Fact]
    public async Task UpdateRoom_OnDefaultRoom_IsRejected()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-231 Default Editar");
        var defaultRoom = (await sites.EnsureDefaultRoomAsync(floor.Id)).Value!;
        Assert.True(defaultRoom.IsDefault);

        var result = await sites.UpdateRoomAsync(defaultRoom.Id, new RoomDraft(floor.Id, "Sala libre", "Otros", Rect(0, 0, 100, 100)));
        Assert.True(result.Failed);
        Assert.Equal(CommandErrorCode.InvalidInput, result.ErrorCode);

        await using var db = fx.CreateDbContext();
        var entity = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == defaultRoom.Id.Value);
        Assert.True(entity.IsDefault);
        Assert.Equal(defaultRoom.Name, entity.Name);
    }

    [Fact]
    public async Task DeleteRoom_OnDefaultRoom_IsRejectedAsInUse()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-231 Default Borrar");
        var defaultRoom = (await sites.EnsureDefaultRoomAsync(floor.Id)).Value!;

        var result = await sites.DeleteRoomAsync(defaultRoom.Id);
        Assert.True(result.Failed);
        Assert.Equal(CommandErrorCode.InUse, result.ErrorCode);

        await using var db = fx.CreateDbContext();
        Assert.True(await db.Rooms.AsNoTracking().AnyAsync(r => r.Id == defaultRoom.Id.Value && r.IsDefault));
    }

    [Fact]
    public async Task DeleteRoom_WithRacksAndOutlets_MovesBothToFloorDefaultRoom_AndRecordsActivity()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-231 Borrar");
        var room = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "CPD efímero", "CPD / Racks", Rect(0, 0, 300, 300)))).Value!;
        var keeper = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Oficina", "Oficinas", Rect(400, 0, 200, 200)))).Value!;

        // Rack y roseta dentro de la sala que se va a borrar.
        var rack = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand("RACK-ORC231", "P0", 24))).Value!;
        var placed = await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rack.Id, rack.Name, new PlanPoint(100, 100), 0, 44, 56));
        Assert.True(placed.Succeeded, placed.ToString());
        Assert.Equal(room.Id, placed.Value!.RoomId);
        var outlet = await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-ORC231-1", "CPD", FloorId: floor.Id, PlanPosition: new PlanPoint(150, 150)));
        Assert.True(outlet.Succeeded, outlet.ToString());
        var outletPlaced = await sites.PlaceOutletAsync(floor.Id, outlet.Value!.Id, new PlanPoint(150, 150));
        Assert.True(outletPlaced.Succeeded, outletPlaced.ToString());
        Assert.Equal(room.Id, outletPlaced.Value!.RoomId);

        // Una roseta en otra sala no se toca.
        var other = await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft("RJ-ORC231-2", "Oficina", FloorId: floor.Id, PlanPosition: new PlanPoint(450, 50)));
        Assert.True(other.Succeeded, other.ToString());
        Assert.Equal(keeper.Id, (await sites.PlaceOutletAsync(floor.Id, other.Value!.Id, new PlanPoint(450, 50))).Value!.RoomId);

        var deleted = await sites.DeleteRoomAsync(room.Id);
        Assert.True(deleted.Succeeded, deleted.ToString());

        await using var db = fx.CreateDbContext();
        var defaultId = await db.Rooms.AsNoTracking().Where(r => r.FloorId == floor.Id.Value && r.IsDefault).Select(r => r.Id).SingleAsync();
        Assert.False(await db.Rooms.AsNoTracking().AnyAsync(r => r.Id == room.Id.Value));

        var rackRoom = await db.Racks.AsNoTracking().Where(r => r.Id == rack.Id.Value).Select(r => r.RoomId).SingleAsync();
        Assert.NotNull(rackRoom);
        Assert.Equal(defaultId, rackRoom);

        var outletRoom = await db.Outlets.AsNoTracking().Where(o => o.Id == outlet.Value.Id.Value).Select(o => o.RoomId).SingleAsync();
        Assert.NotNull(outletRoom);
        Assert.Equal(defaultId, outletRoom);

        Assert.Equal(keeper.Id.Value, await db.Outlets.AsNoTracking().Where(o => o.Id == other.Value.Id.Value).Select(o => o.RoomId).SingleAsync());
        Assert.False(await db.Racks.AsNoTracking().AnyAsync(r => r.RoomId == room.Id.Value));
        Assert.False(await db.Outlets.AsNoTracking().AnyAsync(o => o.RoomId == room.Id.Value));
        Assert.True(await db.ActivityEntries.AsNoTracking().AnyAsync(e => e.Message.StartsWith("Habitación eliminada: CPD efímero")));

        // El plano refleja la reasignación: nada desfasado y ambos elementos en DEFAULT.
        var plan = await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor.Id);
        Assert.Equal(new RoomId(defaultId), plan!.DefaultRoomId);
        Assert.Equal(new RoomId(defaultId), plan.Racks.Single(r => r.RackId == rack.Id).RoomId);
        Assert.Equal(new RoomId(defaultId), plan.Outlets.Single(o => o.OutletId == outlet.Value.Id).RoomId);
    }

    [Fact]
    public async Task DeleteRoom_Empty_SucceedsWithoutTouchingOtherElements()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteCommandService>();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede ORC-231 Vacía");
        var room = (await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Vacía", "Otros", Rect(0, 0, 100, 100)))).Value!;

        Assert.True((await sites.DeleteRoomAsync(room.Id)).Succeeded);

        await using var db = fx.CreateDbContext();
        Assert.False(await db.Rooms.AsNoTracking().AnyAsync(r => r.Id == room.Id.Value));
        Assert.True(await db.ActivityEntries.AsNoTracking().AnyAsync(e => e.Message == "Habitación eliminada: Vacía"));
    }

    [Fact]
    public async Task UpdateAndDeleteRoom_WithoutEditRacksOnRoomScope_AreForbidden()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var hqP0 = await fx.FloorAsync(HqSiteName, HqP0Name);
        var reception = await fx.RoomAsync(hqP0, "Recepción");

        // Hugo solo escribe en HQ · P1: en P0 se le deniega editar y borrar.
        await fx.SwitchToAsync("Hugo Medina");
        var sites = fx.Get<ISiteCommandService>();
        AssertDenied(await sites.UpdateRoomAsync(reception, new RoomDraft(hqP0, "Recepción Hugo", "x", Rect(200, 0, 215, 225))));
        AssertDenied(await sites.DeleteRoomAsync(reception));

        // Un lector no puede ni en su propio local.
        await fx.SwitchToAsync("Sara Benítez");
        AssertDenied(await sites.UpdateRoomAsync(reception, new RoomDraft(hqP0, "Recepción Sara", "x", Rect(200, 0, 215, 225))));
        AssertDenied(await sites.DeleteRoomAsync(reception));

        await using var db = fx.CreateDbContext();
        var entity = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == reception.Value);
        Assert.Equal("Recepción", entity.Name);
        Assert.False(await db.ActivityEntries.AsNoTracking().AnyAsync(e => e.Message.Contains("Recepción Hugo") || e.Message.Contains("Recepción Sara")));
    }
}
