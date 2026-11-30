using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Geometry;
using RackPulse.Core.Traceability;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>ORC-234 · <see cref="ISiteCommandService.RotateRoomsAsync"/> sobre SQLite real.</summary>
public sealed class RoomRotationCommandTests
{
    private sealed record Scene(FloorDto Floor, RoomDto Room, RackPlacementDto Rack, OutletPlacementDto Outlet, CableRunDto Cable);

    /// <summary>Sala 200×100 en (100,100) con un rack, una roseta y un cable rack → roseta.</summary>
    private static async Task<Scene> SceneAsync(SqliteTestFixture fx, string siteName, string suffix = "A")
    {
        var (_, floor) = await fx.NewSiteWithFloorAsync(siteName);
        return await AddRoomWithElementsAsync(fx, floor, suffix, new PlanRect(100, 100, 200, 100));
    }

    private static async Task<Scene> AddRoomWithElementsAsync(SqliteTestFixture fx, FloorDto floor, string suffix, PlanRect rect)
    {
        var sites = fx.Get<ISiteCommandService>();
        var room = await sites.CreateRoomAsync(new RoomDraft(floor.Id, $"Sala {suffix}", "Técnica", RoomGeometryHelper.RectToPolygon(rect)));
        Assert.True(room.Succeeded, room.ToString());
        var rackDto = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand($"RACK-ROT-{suffix}-{Guid.NewGuid():N}"[..20], "P0", 24))).Value!;
        var rackPos = new PlanPoint(rect.X + rect.Width * 0.25, rect.Y + rect.Height * 0.3);
        var rack = await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rackDto.Id, rackDto.Name, rackPos, 0));
        Assert.True(rack.Succeeded, rack.ToString());
        Assert.Equal(room.Value!.Id, rack.Value!.RoomId);
        var outletDto = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft($"RJ-ROT-{suffix}-{Guid.NewGuid():N}"[..16], "P0"))).Value!;
        var outlet = await sites.PlaceOutletAsync(floor.Id, outletDto.Id, new PlanPoint(rect.X + rect.Width * 0.8, rect.Y + rect.Height * 0.7));
        Assert.True(outlet.Succeeded, outlet.ToString());
        var cable = await sites.CreateCableRunAsync(floor.Id, new CableRunDraft(null, outletDto.Id, rackPos, outlet.Value!.Position, CableBendOrder.HorizontalFirst, $"UTP-{suffix}"));
        Assert.True(cable.Succeeded, cable.ToString());
        return new Scene(floor, room.Value, rack.Value, outlet.Value, cable.Value!);
    }

    [Fact]
    public async Task RotateSingleRoom30_RotatesOutlineRackOutletAndCable_LogsActivity_InvalidatesGraph()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Giro 30");
        var graph = fx.Get<ITraceabilityGraphService>();
        var invalidations = 0;
        graph.GraphInvalidated += (_, _) => invalidations++;

        var result = await fx.Get<ISiteCommandService>().RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { s.Room.Id }, 30));

        Assert.True(result.Succeeded, result.ToString());
        var dto = result.Value!;
        var pivot = new PlanPoint(200, 150); // centroide de la sala
        Assert.Equal(pivot.X, dto.Pivot.X, 9);
        Assert.Equal(pivot.Y, dto.Pivot.Y, 9);
        Assert.Equal(30, dto.AngleDeg);
        Assert.Equal((1, 1, 1), (dto.RacksMoved, dto.OutletsMoved, dto.CableRunsRerouted));
        Assert.Empty(dto.OverlappingRooms);
        Assert.Equal(1, invalidations);

        var expectedOutline = RoomRotationMath.RotatePolygon(s.Room.Outline, dto.Pivot, 30);
        var expectedRack = RoomRotationMath.RotatePoint(s.Rack.Position, dto.Pivot, 30);
        var expectedOutlet = RoomRotationMath.RotatePoint(s.Outlet.Position, dto.Pivot, 30);

        await using var db = fx.CreateDbContext();
        var room = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == s.Room.Id.Value);
        Assert.Equal(RoomShapeKind.Polygon, room.ShapeKind);
        Assert.Equal(4, room.Outline.Count);
        var outline = room.Outline.Select(v => new PlanPoint(v.X, v.Y)).ToArray();
        for (var i = 0; i < 4; i++)
        {
            Assert.Equal(expectedOutline[i].X, outline[i].X, 9);
            Assert.Equal(expectedOutline[i].Y, outline[i].Y, 9);
        }
        Assert.Equal(RoomGeometryHelper.Area(s.Room.Outline), RoomGeometryHelper.Area(outline), 6);

        var rack = await db.Racks.AsNoTracking().SingleAsync(r => r.Id == s.Rack.RackId.Value);
        Assert.Equal(expectedRack.X, rack.PlanX!.Value, 9);
        Assert.Equal(expectedRack.Y, rack.PlanY!.Value, 9);
        Assert.Equal(0, rack.RotationDeg);
        Assert.True(RoomGeometryHelper.PointInPolygon(outline, new PlanPoint(rack.PlanX.Value, rack.PlanY.Value)));
        Assert.Equal(s.Room.Id.Value, rack.RoomId);

        var outlet = await db.Outlets.AsNoTracking().SingleAsync(o => o.Id == s.Outlet.OutletId.Value);
        Assert.Equal(expectedOutlet.X, outlet.PlanX!.Value, 9);
        Assert.Equal(expectedOutlet.Y, outlet.PlanY!.Value, 9);
        Assert.True(RoomGeometryHelper.PointInPolygon(outline, new PlanPoint(outlet.PlanX.Value, outlet.PlanY.Value)));

        var run = await db.CableRuns.AsNoTracking().SingleAsync(c => c.Id == s.Cable.Id.Value);
        var vertices = run.Vertices.Select(v => new PlanPoint(v.X, v.Y)).ToArray();
        Assert.True(CableRouteBuilder.IsOrthogonal(vertices, out _));
        Assert.Equal(CableRouteBuilder.BuildL(expectedRack, expectedOutlet, CableBendOrder.HorizontalFirst).Count, vertices.Length);
        Assert.Equal(expectedRack.X, vertices[0].X, 9);
        Assert.Equal(expectedRack.Y, vertices[0].Y, 9);
        Assert.Equal(expectedOutlet.X, vertices[^1].X, 9);
        Assert.Equal(expectedOutlet.Y, vertices[^1].Y, 9);
        Assert.Equal(3, vertices.Length); // L con un único codo

        var messages = await db.ActivityEntries.AsNoTracking().Select(e => e.Message).ToListAsync();
        Assert.Contains(messages, m => m.StartsWith("Salas giradas +30° sobre (200, 150): Sala A", StringComparison.Ordinal)
            && m.Contains("1 rack(s), 1 roseta(s), 1 cable(s) recalculado(s)", StringComparison.Ordinal));
    }

    [Fact]
    public async Task RotateTwoRooms45_AroundCommonPivot_PreservesRelativeDistances_AndMovesBothRoomsElements()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Giro Grupo");
        var a = await AddRoomWithElementsAsync(fx, floor, "A", new PlanRect(100, 100, 200, 100));
        var b = await AddRoomWithElementsAsync(fx, floor, "B", new PlanRect(400, 100, 100, 200));
        var expectedPivot = RoomRotationMath.GroupPivot(new[] { a.Room, b.Room });
        var ca = RoomRotationMath.Centroid(a.Room.Outline);
        var cb = RoomRotationMath.Centroid(b.Room.Outline);

        var result = await fx.Get<ISiteCommandService>().RotateRoomsAsync(floor.Id, new RoomRotationDraft(new[] { a.Room.Id, b.Room.Id }, 45));

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(expectedPivot.X, result.Value!.Pivot.X, 9);
        Assert.Equal(expectedPivot.Y, result.Value.Pivot.Y, 9);
        Assert.Equal((2, 2, 2), (result.Value.RacksMoved, result.Value.OutletsMoved, result.Value.CableRunsRerouted));
        Assert.Equal(2, result.Value.Rooms.Count);

        await using var db = fx.CreateDbContext();
        async Task<IReadOnlyList<PlanPoint>> OutlineAsync(RoomId id)
            => (await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == id.Value)).Outline.Select(v => new PlanPoint(v.X, v.Y)).ToArray();
        var newCa = RoomRotationMath.Centroid(await OutlineAsync(a.Room.Id));
        var newCb = RoomRotationMath.Centroid(await OutlineAsync(b.Room.Id));
        Assert.Equal(RoomGeometryHelper.Distance(ca, cb), RoomGeometryHelper.Distance(newCa, newCb), 9);
        Assert.Equal(RoomRotationMath.RotatePoint(ca, expectedPivot, 45).X, newCa.X, 9);
        Assert.Equal(RoomRotationMath.RotatePoint(cb, expectedPivot, 45).Y, newCb.Y, 9);

        foreach (var scene in new[] { a, b })
        {
            var rack = await db.Racks.AsNoTracking().SingleAsync(r => r.Id == scene.Rack.RackId.Value);
            var expected = RoomRotationMath.RotatePoint(scene.Rack.Position, expectedPivot, 45);
            Assert.Equal(expected.X, rack.PlanX!.Value, 9);
            Assert.Equal(expected.Y, rack.PlanY!.Value, 9);
            var outlet = await db.Outlets.AsNoTracking().SingleAsync(o => o.Id == scene.Outlet.OutletId.Value);
            var expectedOutlet = RoomRotationMath.RotatePoint(scene.Outlet.Position, expectedPivot, 45);
            Assert.Equal(expectedOutlet.X, outlet.PlanX!.Value, 9);
            Assert.Equal(expectedOutlet.Y, outlet.PlanY!.Value, 9);
            // Distancia rack ↔ roseta conservada (giro solidario).
            Assert.Equal(RoomGeometryHelper.Distance(scene.Rack.Position, scene.Outlet.Position),
                RoomGeometryHelper.Distance(new PlanPoint(rack.PlanX.Value, rack.PlanY.Value), new PlanPoint(outlet.PlanX.Value, outlet.PlanY.Value)), 9);
            var run = await db.CableRuns.AsNoTracking().SingleAsync(c => c.Id == scene.Cable.Id.Value);
            Assert.True(CableRouteBuilder.IsOrthogonal(run.Vertices.Select(v => new PlanPoint(v.X, v.Y)).ToArray(), out _));
        }
    }

    [Theory]
    [InlineData(90)]
    [InlineData(180)]
    public async Task RectangularRoom_QuarterTurns_StaysRectangle(double deg)
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, $"Sede Giro {deg}");

        var result = await fx.Get<ISiteCommandService>().RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { s.Room.Id }, deg));

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(RoomShapeKind.Rectangle, result.Value!.Rooms.Single().ShapeKind);
        await using var db = fx.CreateDbContext();
        var room = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == s.Room.Id.Value);
        Assert.Equal(RoomShapeKind.Rectangle, room.ShapeKind);
        var rack = await db.Racks.AsNoTracking().SingleAsync(r => r.Id == s.Rack.RackId.Value);
        Assert.Equal(deg, rack.RotationDeg);
        var expectedRack = RoomRotationMath.RotatePoint(s.Rack.Position, new PlanPoint(200, 150), deg);
        Assert.Equal(expectedRack, new PlanPoint(rack.PlanX!.Value, rack.PlanY!.Value));
        // Ambos extremos se mueven y el giro es 90°·k: el cable gira entero y sigue ortogonal.
        var run = await db.CableRuns.AsNoTracking().SingleAsync(c => c.Id == s.Cable.Id.Value);
        var vertices = run.Vertices.Select(v => new PlanPoint(v.X, v.Y)).ToArray();
        Assert.Equal(RoomRotationMath.RotatePolygon(s.Cable.Vertices, new PlanPoint(200, 150), deg), vertices);
        Assert.True(CableRouteBuilder.IsOrthogonal(vertices, out _));
    }

    [Fact]
    public async Task Overlap_WithRejectOverlaps_FailsWithRoomOverlap_AndRollsBackEverything()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Giro Solape");
        var sites = fx.Get<ISiteCommandService>();
        // Sala vecina justo debajo: no solapa ahora, pero sí tras girar 90° (la sala pasa a ocupar y 50..250).
        var below = (await sites.CreateRoomAsync(new RoomDraft(s.Floor.Id, "Sala Debajo", "Oficina", Rect(150, 210, 100, 40)))).Value!;
        var before = await SnapshotAsync(fx, s.Floor.Id);
        var graph = fx.Get<ITraceabilityGraphService>();
        var invalidations = 0;
        graph.GraphInvalidated += (_, _) => invalidations++;

        var result = await sites.RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { s.Room.Id }, 90, RejectOverlaps: true));

        Assert.True(result.Failed);
        Assert.Equal("RoomOverlap", result.ErrorCode);
        Assert.Contains(result.Validation.Errors, i => i.Code == "RoomOverlap");
        Assert.Equal(before, await SnapshotAsync(fx, s.Floor.Id));
        Assert.Equal(0, invalidations);
        _ = below;
    }

    [Fact]
    public async Task Overlap_WithoutRejectOverlaps_PersistsAndReportsOverlappingRooms()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Giro Aviso");
        var sites = fx.Get<ISiteCommandService>();
        var below = (await sites.CreateRoomAsync(new RoomDraft(s.Floor.Id, "Sala Debajo", "Oficina", Rect(150, 210, 100, 40)))).Value!;

        var result = await sites.RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { s.Room.Id }, 90, RejectOverlaps: false));

        Assert.True(result.Succeeded, result.ToString());
        Assert.Equal(new[] { below.Id }, result.Value!.OverlappingRooms);
        Assert.True(result.Validation.HasWarnings);
        await using var db = fx.CreateDbContext();
        var room = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == s.Room.Id.Value);
        Assert.Equal(50, room.Outline.Min(v => v.Y), 9);
        Assert.Equal(250, room.Outline.Max(v => v.Y), 9);
    }

    [Fact]
    public async Task DefaultRoomAlone_IsInvalidInput()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var (_, floor) = await fx.NewSiteWithFloorAsync("Sede Giro DEFAULT");
        var sites = fx.Get<ISiteCommandService>();
        var dflt = (await sites.EnsureDefaultRoomAsync(floor.Id)).Value!;

        var result = await sites.RotateRoomsAsync(floor.Id, new RoomRotationDraft(new[] { dflt.Id }, 30));

        Assert.Equal(CommandErrorCode.InvalidInput, result.ErrorCode);
        Assert.Equal(CommandErrorCode.InvalidInput, (await sites.RotateRoomsAsync(floor.Id, new RoomRotationDraft(Array.Empty<RoomId>(), 30))).ErrorCode);
        Assert.Equal(CommandErrorCode.InvalidInput, (await sites.RotateRoomsAsync(floor.Id, new RoomRotationDraft(new[] { dflt.Id }, double.NaN))).ErrorCode);
        Assert.Equal(CommandErrorCode.NotFound, (await sites.RotateRoomsAsync(floor.Id, new RoomRotationDraft(new[] { new RoomId(Guid.NewGuid()) }, 30))).ErrorCode);
    }

    [Fact]
    public async Task Permissions_WithoutEditRacks_IsDenied_AndWithoutEditCabling_RollsBackAtomically()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Giro Permisos");
        var sites = fx.Get<ISiteCommandService>();
        // Sala vacía (sin rosetas ni cables) en otra zona.
        var empty = (await sites.CreateRoomAsync(new RoomDraft(s.Floor.Id, "Sala Vacía", "Almacén", Rect(600, 400, 100, 80)))).Value!;

        await SetPermissionsAsync(fx, "Laura Gómez", Permission.View);
        await fx.SwitchToAsync("Laura Gómez");
        var before = await SnapshotAsync(fx, s.Floor.Id); // tras el cambio de sesión (que también registra actividad)
        AssertDenied(await sites.RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { s.Room.Id }, 30)));
        Assert.Equal(before, await SnapshotAsync(fx, s.Floor.Id));

        await SetPermissionsAsync(fx, "Laura Gómez", Permission.View | Permission.EditRacks);
        await fx.SwitchToAsync("Laura Gómez");
        before = await SnapshotAsync(fx, s.Floor.Id);
        var denied = await sites.RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { s.Room.Id }, 30));
        AssertDenied(denied);
        Assert.Equal(before, await SnapshotAsync(fx, s.Floor.Id)); // sala y rack tampoco se movieron

        // Sin rosetas ni cables afectados basta con EditRacks.
        var ok = await sites.RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { empty.Id }, 30));
        Assert.True(ok.Succeeded, ok.ToString());
        Assert.Equal((0, 0), (ok.Value!.OutletsMoved, ok.Value.CableRunsRerouted));
    }

    private static async Task SetPermissionsAsync(SqliteTestFixture fx, string userName, Permission permissions)
    {
        await using var db = fx.CreateDbContext();
        var user = await db.Users.SingleAsync(u => u.Name == userName);
        user.Permissions = permissions;
        await db.SaveChangesAsync();
    }

    /// <summary>Huella serializada de salas, racks, rosetas y cables de la planta (para comprobar rollback).</summary>
    private static async Task<string> SnapshotAsync(SqliteTestFixture fx, FloorId floorId)
    {
        await using var db = fx.CreateDbContext();
        var rooms = await db.Rooms.AsNoTracking().Where(r => r.FloorId == floorId.Value).OrderBy(r => r.Id).ToListAsync();
        var racks = await db.Racks.AsNoTracking().Where(r => r.FloorId == floorId.Value).OrderBy(r => r.Id).ToListAsync();
        var outlets = await db.Outlets.AsNoTracking().Where(o => o.FloorId == floorId.Value).OrderBy(o => o.Id).ToListAsync();
        var runs = await db.CableRuns.AsNoTracking().Where(c => c.FloorId == floorId.Value).OrderBy(c => c.Id).ToListAsync();
        var activity = await db.ActivityEntries.AsNoTracking().CountAsync();
        return string.Join("|",
            string.Join(";", rooms.Select(r => $"{r.Id}:{r.ShapeKind}:{string.Join(",", r.Outline.Select(v => $"{v.X:R}/{v.Y:R}"))}")),
            string.Join(";", racks.Select(r => $"{r.Id}:{r.PlanX:R}/{r.PlanY:R}/{r.RotationDeg:R}/{r.RoomId}")),
            string.Join(";", outlets.Select(o => $"{o.Id}:{o.PlanX:R}/{o.PlanY:R}/{o.RoomId}")),
            string.Join(";", runs.Select(c => $"{c.Id}:{c.FirstBend}:{string.Join(",", c.Vertices.Select(v => $"{v.X:R}/{v.Y:R}"))}")),
            activity);
    }
}
