using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>ORC-267 · <see cref="ISiteCommandService.MergeRoomsAsync"/> sobre SQLite real.</summary>
public sealed class Orc267RoomMergeCommandTests
{
    private sealed record Scene(FloorDto Floor, RoomDto A, RoomDto B, RoomDto C, RackId Rack, OutletId Outlet, FurnitureDto Table);

    /// <summary>A(0,0,100,100), B(100,0,100,100), C(200,0,100,100) contiguas; rack en A, roseta y mesa en B.</summary>
    private static async Task<Scene> SceneAsync(SqliteTestFixture fx, string siteName)
    {
        var (_, floor) = await fx.NewSiteWithFloorAsync(siteName);
        var sites = fx.Get<ISiteCommandService>();
        async Task<RoomDto> Room(string n, double x, string code = "", string notes = "")
        {
            var r = await sites.CreateRoomAsync(new RoomDraft(floor.Id, n, "Oficina", Rect(x, 0, 100, 100), null, code, notes));
            Assert.True(r.Succeeded, r.ToString());
            return r.Value!;
        }
        var a = await Room("Sala A", 0, "CA", "Notas A");
        var b = await Room("Sala B", 100, "CB", "Notas B");
        var c = await Room("Sala C", 200);

        var rackDto = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand($"RACK-MG-{Guid.NewGuid():N}"[..20], "P0", 24))).Value!;
        Assert.True((await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rackDto.Id, rackDto.Name, new PlanPoint(30, 30), 0))).Succeeded);
        var outletDto = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft($"RJ-MG-{Guid.NewGuid():N}"[..16], "P0"))).Value!;
        Assert.True((await sites.PlaceOutletAsync(floor.Id, outletDto.Id, new PlanPoint(150, 50))).Succeeded);
        var table = await sites.CreateFurnitureAsync(floor.Id, new FurnitureDraft(FurnitureKind.TableRect4, "Mesa", new PlanPoint(160, 60), 24, 16));
        Assert.True(table.Succeeded, table.ToString());
        return new Scene(floor, a, b, c, rackDto.Id, outletDto.Id, table.Value!);
    }

    private static RoomMergeDraft Draft(Scene s, IReadOnlyList<RoomId>? ids = null, string name = "Sala AB", RoomId? target = null)
        => new(ids ?? new[] { s.A.Id, s.B.Id }, target ?? s.A.Id, name, "AB-01", "Hostelería", "Notas fusionadas", "Ana");

    private static async Task<FloorPlanSnapshotDto> SnapAsync(SqliteTestFixture fx, FloorId floor)
        => (await fx.Get<ISiteCommandService>().CaptureFloorPlanSnapshotAsync(floor)).Value!;

    private static async Task<string> HashAsync(SqliteTestFixture fx, FloorId floor) => FloorPlanSnapshotHasher.Compute(await SnapAsync(fx, floor));

    [Fact]
    public async Task Merge_TwoRooms_ReassignsEverythingAndDeletesAbsorbed()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-267 Dos");
        var result = await fx.Get<ISiteCommandService>().MergeRoomsAsync(s.Floor.Id, Draft(s));
        Assert.True(result.Succeeded, result.ToString());
        var v = result.Value!;
        Assert.Equal(s.A.Id, v.Merged.Id);
        Assert.Equal(new[] { s.B.Id }, v.RemovedRoomIds);
        Assert.Equal((1, 1), (v.OutletsMoved, v.FurnitureMoved)); // rack ya estaba en A
        Assert.Equal(0, v.RacksMoved);
        Assert.Equal("Sala AB", v.Merged.Name);
        Assert.Equal("AB-01", v.Merged.Code);
        Assert.Equal("Hostelería", v.Merged.Category);
        Assert.Equal("Notas fusionadas", v.Merged.Notes);
        Assert.Equal("Ana", v.Merged.ResponsiblePerson);
        Assert.Equal(20000, RoomGeometryHelper.Area(v.Merged.Outline), 3);
        Assert.Equal(4, v.Merged.Outline.Count);

        await using var db = fx.CreateDbContext();
        Assert.False(await db.Rooms.AnyAsync(r => r.Id == s.B.Id.Value));
        Assert.Equal(s.A.Id.Value, (await db.Outlets.SingleAsync(o => o.Id == s.Outlet.Value)).RoomId);
        Assert.Equal(s.A.Id.Value, (await db.Furniture.SingleAsync(f => f.Id == s.Table.Id.Value)).RoomId);
        Assert.Equal(s.A.Id.Value, (await db.Racks.SingleAsync(r => r.Id == s.Rack.Value)).RoomId);
        Assert.True(await db.ActivityEntries.AnyAsync(e => e.Message.Contains("Salas fusionadas")));
    }

    [Fact]
    public async Task Merge_ThreeRooms_WithAbsorbedTargetKeepsTargetId()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-267 Tres");
        var result = await fx.Get<ISiteCommandService>().MergeRoomsAsync(s.Floor.Id, Draft(s, new[] { s.A.Id, s.B.Id, s.C.Id }, "Gran sala", s.B.Id));
        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(s.B.Id, result.Value!.Merged.Id);
        Assert.Equal(2, result.Value.RemovedRoomIds.Count);
        Assert.Equal(1, result.Value.RacksMoved);
        Assert.Equal(30000, RoomGeometryHelper.Area(result.Value.Merged.Outline), 3);
        await using var db = fx.CreateDbContext();
        Assert.Equal(1, await db.Rooms.CountAsync(r => r.FloorId == s.Floor.Id.Value && !r.IsDefault));
        Assert.Equal(s.B.Id.Value, (await db.Racks.SingleAsync(r => r.Id == s.Rack.Value)).RoomId);
    }

    [Fact]
    public async Task Merge_DefaultRoom_IsInUse_AndNothingChanges()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-267 Default");
        Guid def;
        await using (var db = fx.CreateDbContext())
        {
            def = await db.Rooms.Where(r => r.FloorId == s.Floor.Id.Value && r.IsDefault).Select(r => r.Id).SingleAsync();
        }
        var before = await HashAsync(fx, s.Floor.Id);
        var r = await fx.Get<ISiteCommandService>().MergeRoomsAsync(s.Floor.Id, Draft(s, new[] { s.A.Id, new RoomId(def) }));
        Assert.True(r.Failed);
        Assert.Equal(CommandErrorCode.InUse, r.ErrorCode);
        await using var db2 = fx.CreateDbContext();
        Assert.True(await db2.Rooms.AnyAsync(x => x.Id == def && x.IsDefault));
        Assert.Equal(before, await HashAsync(fx, s.Floor.Id));
    }

    [Fact]
    public async Task Merge_RoomOfAnotherFloor_IsNotFound()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-267 Planta");
        var (_, other) = await fx.NewSiteWithFloorAsync("Sede ORC-267 Otra");
        var foreign = (await fx.Get<ISiteCommandService>().CreateRoomAsync(new RoomDraft(other.Id, "Ajena", "Oficina", Rect(100, 0, 100, 100)))).Value!;
        var r = await fx.Get<ISiteCommandService>().MergeRoomsAsync(s.Floor.Id, Draft(s, new[] { s.A.Id, foreign.Id }));
        Assert.True(r.Failed);
        Assert.Equal(CommandErrorCode.NotFound, r.ErrorCode);
    }

    [Fact]
    public async Task Merge_Disjoint_And_Holes_FailTypedWithoutChanges()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-267 Fallos");
        var sites = fx.Get<ISiteCommandService>();
        var far = (await sites.CreateRoomAsync(new RoomDraft(s.Floor.Id, "Lejos", "Oficina", Rect(600, 400, 50, 50)))).Value!;
        var before = await HashAsync(fx, s.Floor.Id);
        var d = await sites.MergeRoomsAsync(s.Floor.Id, Draft(s, new[] { s.A.Id, far.Id }));
        Assert.Equal(RoomMergeDraft.RoomMergeDisjoint, d.ErrorCode);

        // Anillo con patio: A(0..100 x 0..100) + B + C en fila superior, y dos salas que cierran el anillo por debajo.
        var d1 = (await sites.CreateRoomAsync(new RoomDraft(s.Floor.Id, "Pie izq", "Oficina", Rect(0, 100, 100, 100)))).Value!;
        var d2 = (await sites.CreateRoomAsync(new RoomDraft(s.Floor.Id, "Pie dcha", "Oficina", Rect(200, 100, 100, 100)))).Value!;
        var d3 = (await sites.CreateRoomAsync(new RoomDraft(s.Floor.Id, "Base", "Oficina", Rect(0, 200, 300, 100)))).Value!;
        var before2 = await HashAsync(fx, s.Floor.Id);
        var h = await sites.MergeRoomsAsync(s.Floor.Id, Draft(s, new[] { s.A.Id, s.B.Id, s.C.Id, d1.Id, d2.Id, d3.Id }));
        Assert.Equal(RoomMergeDraft.RoomMergeHoles, h.ErrorCode);
        Assert.Equal(before2, await HashAsync(fx, s.Floor.Id));
        Assert.NotEqual(before, before2);
    }

    [Fact]
    public async Task Merge_InvalidDrafts_AreRejected()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-267 Validación");
        var sites = fx.Get<ISiteCommandService>();
        Assert.Equal(CommandErrorCode.InvalidInput, (await sites.MergeRoomsAsync(s.Floor.Id, Draft(s, new[] { s.A.Id }))).ErrorCode);
        Assert.Equal(CommandErrorCode.InvalidInput, (await sites.MergeRoomsAsync(s.Floor.Id, Draft(s, new[] { s.A.Id, s.B.Id }, target: s.C.Id))).ErrorCode);
        Assert.True((await sites.MergeRoomsAsync(s.Floor.Id, Draft(s, name: "  "))).Failed);
        Assert.True((await sites.MergeRoomsAsync(s.Floor.Id, Draft(s, name: "DEFAULT"))).Failed);
        Assert.True((await sites.MergeRoomsAsync(s.Floor.Id, Draft(s) with { Code = new string('x', 33) })).Failed);
        Assert.True((await sites.MergeRoomsAsync(s.Floor.Id, Draft(s) with { Category = new string('x', 65) })).Failed);
        Assert.True((await sites.MergeRoomsAsync(s.Floor.Id, Draft(s) with { Notes = new string('x', 1001) })).Failed);
        // Nombre de otra sala no fusionada = conflicto; el nombre de una fusionada sí se admite.
        Assert.Equal(CommandErrorCode.Conflict, (await sites.MergeRoomsAsync(s.Floor.Id, Draft(s, name: "Sala C"))).ErrorCode);
        Assert.True((await sites.MergeRoomsAsync(s.Floor.Id, Draft(s, name: "Sala B"))).Succeeded);
    }

    [Fact]
    public async Task Merge_ViewerDenied_And_ForeignOrganization()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-267 Permisos");
        var before = await HashAsync(fx, s.Floor.Id);
        await fx.SwitchToAsync("Sara Benítez");
        AssertDenied(await fx.Get<ISiteCommandService>().MergeRoomsAsync(s.Floor.Id, Draft(s)));
        Assert.Equal(before, await HashAsync(fx, s.Floor.Id));
    }

    [Fact]
    public async Task Merge_FloorOfAnotherOrganization_IsNotFoundOrForbidden()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var beta = await fx.NewOrganizationAsync("Beta Fusiones");
        var siteId = Guid.NewGuid();
        var floorId = Guid.NewGuid();
        await using (var db = fx.CreateDbContext())
        {
            db.Sites.Add(new RackPulse.Data.Entities.SiteEntity { Id = siteId, Name = "Sede Beta Fusión", Address = "C/ Beta 3", City = "Sevilla", Status = "Operativo", Latitude = 37.38, Longitude = -5.98, SortOrder = 997, OrganizationId = beta.Id.Value });
            db.Floors.Add(new RackPulse.Data.Entities.FloorEntity { Id = floorId, SiteId = siteId, Name = "P0", PlanWidthPx = 800, PlanHeightPx = 600, PxPerMeter = 20 });
            var ra = new RackPulse.Data.Entities.RoomEntity { Id = Guid.NewGuid(), FloorId = floorId, Name = "X", Outline = RackPulse.Data.Services.PlanGeometry.ToVertices(Rect(0, 0, 100, 100)) };
            var rb = new RackPulse.Data.Entities.RoomEntity { Id = Guid.NewGuid(), FloorId = floorId, Name = "Y", Outline = RackPulse.Data.Services.PlanGeometry.ToVertices(Rect(100, 0, 100, 100)), SortOrder = 1 };
            db.Rooms.AddRange(ra, rb);
            await db.SaveChangesAsync();
            var r = await fx.Get<ISiteCommandService>().MergeRoomsAsync(new FloorId(floorId), new RoomMergeDraft(new[] { new RoomId(ra.Id), new RoomId(rb.Id) }, new RoomId(ra.Id), "XY", "", "", "", null));
            Assert.True(r.Failed);
            Assert.Contains(r.ErrorCode, new[] { CommandErrorCode.NotFound, PermissionErrorCode.Forbidden });
            Assert.Equal(2, await db.Rooms.CountAsync(x => x.FloorId == floorId));
        }
    }

    [Fact]
    public async Task Undo_Redo_RestoreRoomsIdsAndForeignKeysAtomically()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-267 Undo");
        var sites = fx.Get<ISiteCommandService>();
        var before = await SnapAsync(fx, s.Floor.Id);
        Assert.True((await sites.MergeRoomsAsync(s.Floor.Id, Draft(s))).Succeeded);
        var after = await SnapAsync(fx, s.Floor.Id);
        var hAfter = FloorPlanSnapshotHasher.Compute(after);
        Assert.NotEqual(FloorPlanSnapshotHasher.Compute(before), hAfter);

        var undo = await sites.RestoreFloorPlanSnapshotAsync(s.Floor.Id, before, hAfter, "Deshacer");
        Assert.True(undo.Succeeded, undo.ToString());
        Assert.Equal(FloorPlanSnapshotHasher.Compute(before), await HashAsync(fx, s.Floor.Id));
        await using (var db = fx.CreateDbContext())
        {
            var b = await db.Rooms.SingleAsync(r => r.Id == s.B.Id.Value);
            Assert.Equal("Sala B", b.Name);
            Assert.Equal("CB", b.Code);
            Assert.Equal("Notas B", b.Notes);
            var a = await db.Rooms.SingleAsync(r => r.Id == s.A.Id.Value);
            Assert.Equal("Sala A", a.Name);
            Assert.Equal(s.B.Id.Value, (await db.Outlets.SingleAsync(o => o.Id == s.Outlet.Value)).RoomId);
            Assert.Equal(s.B.Id.Value, (await db.Furniture.SingleAsync(f => f.Id == s.Table.Id.Value)).RoomId);
        }

        var redo = await sites.RestoreFloorPlanSnapshotAsync(s.Floor.Id, after, FloorPlanSnapshotHasher.Compute(before), "Rehacer");
        Assert.True(redo.Succeeded, redo.ToString());
        Assert.Equal(hAfter, await HashAsync(fx, s.Floor.Id));
    }

    [Fact]
    public async Task MergedRoom_RemainsFullyEditable()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-267 Editable");
        var sites = fx.Get<ISiteCommandService>();
        var merged = (await sites.MergeRoomsAsync(s.Floor.Id, Draft(s))).Value!.Merged;

        // Editar nombre sin tocar Code/Notes (nulos = conservar) y luego cambiarlos.
        var keep = await sites.UpdateRoomAsync(merged.Id, new RoomDraft(s.Floor.Id, "Renombrada", merged.Category, merged.Outline));
        Assert.True(keep.Succeeded, keep.ToString());
        Assert.Equal("AB-01", keep.Value!.Code);
        Assert.Equal("Notas fusionadas", keep.Value.Notes);
        var edit = await sites.UpdateRoomAsync(merged.Id, new RoomDraft(s.Floor.Id, "Renombrada", merged.Category, merged.Outline, null, "NUEVO", "n2"));
        Assert.Equal(("NUEVO", "n2"), (edit.Value!.Code, edit.Value.Notes));

        // Mover geometría.
        var moved = RoomGeometryHelper.Translate(merged.Outline, 0, 300);
        Assert.True((await sites.UpdateRoomGeometryAsync(merged.Id, new RoomGeometryDraft(RoomShapeKind.Polygon, Polygon: moved, ReassignElements: false))).Succeeded);
        // Rotar.
        Assert.True((await sites.RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { merged.Id }, 30))).Succeeded);
        // Duplicar.
        var plan = (await fx.Get<ISiteQueryService>().GetFloorPlanAsync(s.Floor.Id))!;
        var cur = plan.Rooms.Single(r => r.Id == merged.Id);
        var clone = await sites.CloneRoomsAsync(s.Floor.Id, new RoomCloneDraft(new[] { new RoomCloneItem(merged.Id, cur.Name, cur.Category, cur.ShapeKind, RoomGeometryHelper.Translate(cur.Outline, 700, 0)) }, RejectOverlaps: false));
        Assert.True(clone.Succeeded, clone.ToString());
        // Borrar.
        Assert.True((await sites.DeleteRoomAsync(merged.Id)).Succeeded);
    }
}
