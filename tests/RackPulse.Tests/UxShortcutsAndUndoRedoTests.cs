using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;
using RackPulse.Data.Entities;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>ORC-238 · atajos del editor, pila Deshacer/Rehacer, huella de instantáneas y restauración transaccional.</summary>
public sealed class UxShortcutsAndUndoRedoTests
{
    // =============================================================================================== EditorShortcutMap

    [Theory]
    [InlineData(0x20, false, false, false, EditorShortcut.HandTool)]
    [InlineData(0x41, false, false, false, EditorShortcut.SelectTool)]
    [InlineData(0x57, false, false, false, EditorShortcut.WallTool)]
    [InlineData(0x43, false, false, false, EditorShortcut.ArcWallTool)]
    [InlineData(0x5A, true, false, false, EditorShortcut.Undo)]
    [InlineData(0x5A, true, true, false, EditorShortcut.Redo)]
    [InlineData(0x59, true, false, false, EditorShortcut.Redo)]
    [InlineData(0x44, true, false, false, EditorShortcut.Duplicate)]
    [InlineData(0x43, true, false, false, EditorShortcut.Copy)]
    [InlineData(0x56, true, false, false, EditorShortcut.Paste)]
    public void ShortcutMap_ResolvesKnownShortcuts(int key, bool ctrl, bool shift, bool alt, EditorShortcut expected)
        => Assert.Equal(expected, EditorShortcutMap.Resolve(key, ctrl, shift, alt));

    [Theory]
    [InlineData(0x20, false, false)]
    [InlineData(0x41, false, false)]
    [InlineData(0x57, false, false)]
    [InlineData(0x43, false, false)]
    [InlineData(0x5A, true, false)]
    [InlineData(0x5A, true, true)]
    [InlineData(0x59, true, false)]
    [InlineData(0x44, true, false)]
    [InlineData(0x43, true, false)]
    [InlineData(0x56, true, false)]
    public void ShortcutMap_Alt_AlwaysNone(int key, bool ctrl, bool shift)
        => Assert.Equal(EditorShortcut.None, EditorShortcutMap.Resolve(key, ctrl, shift, alt: true));

    [Theory]
    [InlineData(0x41, true, false)]   // Ctrl+A
    [InlineData(0x41, false, true)]   // Shift+A
    [InlineData(0x20, true, false)]   // Ctrl+Espacio
    [InlineData(0x20, false, true)]   // Shift+Espacio
    [InlineData(0x5A, false, false)]  // Z sola
    [InlineData(0x59, true, true)]    // Ctrl+Shift+Y
    [InlineData(0x44, true, true)]    // Ctrl+Shift+D
    [InlineData(0x43, false, true)]   // Shift+C
    [InlineData(0x57, true, false)]   // Ctrl+W
    [InlineData(0x56, false, false)]  // V sola
    [InlineData(0x42, false, false)]  // B
    [InlineData(0x0D, false, false)]  // Intro
    [InlineData(0x1B, false, false)]  // Esc
    public void ShortcutMap_OtherKeys_AreNone(int key, bool ctrl, bool shift)
        => Assert.Equal(EditorShortcut.None, EditorShortcutMap.Resolve(key, ctrl, shift, alt: false));

    // =============================================================================================== PlanUndoRedoStack

    private static PlanUndoEntry<int> E(int n) => new("Key", n.ToString(System.Globalization.CultureInfo.InvariantCulture), n - 1, n);

    [Fact]
    public void Stack_Capacity50_DiscardsOldest()
    {
        var stack = new PlanUndoRedoStack<int>(50);
        for (var i = 1; i <= 55; i++) stack.Push(E(i));
        Assert.Equal(50, stack.UndoCount);
        Assert.Equal(55, stack.PeekUndo()!.After);
        var last = 0;
        while (stack.CanUndo) last = stack.Undo()!.After;
        Assert.Equal(6, last); // las 5 más antiguas se descartaron
        Assert.Equal(50, stack.RedoCount);
    }

    [Fact]
    public void Stack_Push_ClearsRedo()
    {
        var stack = new PlanUndoRedoStack<int>();
        stack.Push(E(1));
        stack.Push(E(2));
        stack.Undo();
        Assert.True(stack.CanRedo);
        stack.Push(E(3));
        Assert.False(stack.CanRedo);
        Assert.Equal(0, stack.RedoCount);
        Assert.Equal(2, stack.UndoCount);
        Assert.Null(stack.PeekRedo());
    }

    [Fact]
    public void Stack_UndoRedo_AreSequential()
    {
        var stack = new PlanUndoRedoStack<int>();
        Assert.False(stack.CanUndo);
        Assert.Null(stack.Undo());
        Assert.Null(stack.Redo());
        stack.Push(E(1));
        stack.Push(E(2));
        stack.Push(E(3));
        Assert.Equal(3, stack.Undo()!.After);
        Assert.Equal(2, stack.Undo()!.After);
        Assert.Equal(2, stack.PeekRedo()!.After);
        Assert.Equal(2, stack.Redo()!.After);
        Assert.Equal(3, stack.Redo()!.After);
        Assert.False(stack.CanRedo);
        Assert.Equal(3, stack.UndoCount);
    }

    [Fact]
    public void Stack_Clear_And_ChangedEvent()
    {
        var stack = new PlanUndoRedoStack<int>();
        var changes = 0;
        stack.Changed += (_, _) => changes++;
        stack.Push(E(1));
        stack.Push(E(2));
        stack.Undo();
        stack.Redo();
        Assert.Equal(4, changes);
        stack.Clear();
        Assert.Equal(5, changes);
        Assert.False(stack.CanUndo);
        Assert.False(stack.CanRedo);
        stack.Clear(); // vacía: no notifica
        Assert.Equal(5, changes);
        Assert.Null(stack.Undo()); // nada que deshacer: no notifica
        Assert.Equal(5, changes);
    }

    // =============================================================================================== FloorPlanSnapshotHasher

    private static FloorPlanSnapshotDto SampleSnapshot(double jitter = 0, bool reverse = false)
    {
        var floor = new FloorId(Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var roomA = new RoomSnapshotDto(new RoomId(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001")), "Barra", "Hostelería", RoomShapeKind.Rectangle,
            new[] { new PlanPoint(0 + jitter, 0), new PlanPoint(100, 0), new PlanPoint(100, 50), new PlanPoint(0, 50) }, 1, false, null);
        var roomB = new RoomSnapshotDto(new RoomId(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002")), "Cocina", "Hostelería", RoomShapeKind.Rectangle,
            new[] { new PlanPoint(200, 0), new PlanPoint(300, 0), new PlanPoint(300, 50), new PlanPoint(200, 50) }, 2, false, "Ana");
        var rackA = new RackPlanSnapshotDto(new RackId(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001")), floor, 10.1234567 + jitter, 20, 90, roomA.Id);
        var rackB = new RackPlanSnapshotDto(new RackId(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000002")), floor, 210, 20, 0, roomB.Id);
        var outletA = new OutletPlanSnapshotDto(new OutletId(Guid.Parse("cccccccc-0000-0000-0000-000000000001")), floor, 50, 40, roomA.Id);
        var outletB = new OutletPlanSnapshotDto(new OutletId(Guid.Parse("cccccccc-0000-0000-0000-000000000002")), floor, 250, 40, roomB.Id);
        var asgA = new AssignmentPlanSnapshotDto(Guid.Parse("dddddddd-0000-0000-0000-000000000001"), 1, 2);
        var asgB = new AssignmentPlanSnapshotDto(Guid.Parse("dddddddd-0000-0000-0000-000000000002"), null, null);
        var cableA = new CableRunSnapshotDto(new CableRunId(Guid.Parse("eeeeeeee-0000-0000-0000-000000000001")), null, outletA.OutletId,
            new[] { new PlanPoint(10, 20), new PlanPoint(50, 20), new PlanPoint(50, 40) }, CableBendOrder.HorizontalFirst, "UTP-1", "Cat6A", null, 1);
        var cableB = new CableRunSnapshotDto(new CableRunId(Guid.Parse("eeeeeeee-0000-0000-0000-000000000002")), null, outletB.OutletId,
            new[] { new PlanPoint(210, 20), new PlanPoint(250, 20), new PlanPoint(250, 40) }, CableBendOrder.VerticalFirst, "UTP-2", "Cat6", "Vlan10", 2);

        static T[] Order<T>(bool rev, params T[] items) => rev ? items.Reverse().ToArray() : items;
        return new FloorPlanSnapshotDto(floor,
            Order(reverse, roomA, roomB), Order(reverse, rackA, rackB), Order(reverse, outletA, outletB),
            Order(reverse, asgA, asgB), Order(reverse, cableA, cableB));
    }

    [Fact]
    public void Hasher_IsDeterministic_RegardlessOfCollectionOrder()
    {
        var a = FloorPlanSnapshotHasher.Compute(SampleSnapshot());
        var b = FloorPlanSnapshotHasher.Compute(SampleSnapshot(reverse: true));
        Assert.Equal(a, b);
        Assert.Equal(64, a.Length);
        Assert.Matches("^[0-9a-f]{64}$", a);
        Assert.Equal(a, FloorPlanSnapshotHasher.Compute(SampleSnapshot()));
    }

    [Fact]
    public void Hasher_IsStable_WithinOneMicroPixel_AndSensitiveAboveIt()
    {
        var baseHash = FloorPlanSnapshotHasher.Compute(SampleSnapshot());
        Assert.Equal(baseHash, FloorPlanSnapshotHasher.Compute(SampleSnapshot(jitter: 1e-9)));
        Assert.Equal(baseHash, FloorPlanSnapshotHasher.Compute(SampleSnapshot(jitter: -1e-8)));
        Assert.NotEqual(baseHash, FloorPlanSnapshotHasher.Compute(SampleSnapshot(jitter: 1e-4)));

        var renamed = SampleSnapshot() is var s ? s with { Rooms = s.Rooms.Select(r => r with { Name = r.Name + "!" }).ToArray() } : null!;
        Assert.NotEqual(baseHash, FloorPlanSnapshotHasher.Compute(renamed));
        Assert.Equal(0d, FloorPlanSnapshotHasher.Round(-1e-9));
    }

    [Fact]
    public void Hasher_IgnoresDefaultRoom()
    {
        var s = SampleSnapshot();
        var withDefault = s with
        {
            Rooms = s.Rooms.Append(new RoomSnapshotDto(new RoomId(Guid.NewGuid()), "DEFAULT", string.Empty, RoomShapeKind.Rectangle, Array.Empty<PlanPoint>(), 0, true, null)).ToArray(),
        };
        Assert.Equal(FloorPlanSnapshotHasher.Compute(s), FloorPlanSnapshotHasher.Compute(withDefault));
    }

    // =============================================================================================== Capture / Restore (SQLite)

    private sealed record Scene(FloorDto Floor, RoomDto Room, RackId Rack, OutletId Outlet);

    /// <summary>Sala «Barra» 100×60 en (100,100) con un rack, una roseta y un cable.</summary>
    private static async Task<Scene> SceneAsync(SqliteTestFixture fx, string siteName)
    {
        var (_, floor) = await fx.NewSiteWithFloorAsync(siteName);
        var sites = fx.Get<ISiteCommandService>();
        var room = await sites.CreateRoomAsync(new RoomDraft(floor.Id, "Barra", "Hostelería", Rect(100, 100, 100, 60)));
        Assert.True(room.Succeeded, room.ToString());

        var rackDto = (await fx.Get<IRackCommandService>().CreateRackAsync(new CreateRackCommand($"RACK-UR-{Guid.NewGuid():N}"[..20], "P0", 24))).Value!;
        var rackPos = new PlanPoint(130, 120);
        var rack = await sites.PlaceRackAsync(floor.Id, new RackPlacementDto(rackDto.Id, rackDto.Name, rackPos, 0));
        Assert.True(rack.Succeeded, rack.ToString());
        var outletDto = (await fx.Get<IOutletEndpointCommandService>().CreateOutletAsync(new OutletDraft($"RJ-UR-{Guid.NewGuid():N}"[..16], "P0"))).Value!;
        var outlet = await sites.PlaceOutletAsync(floor.Id, outletDto.Id, new PlanPoint(180, 150));
        Assert.True(outlet.Succeeded, outlet.ToString());
        var cable = await sites.CreateCableRunAsync(floor.Id, new CableRunDraft(null, outletDto.Id, rackPos, outlet.Value!.Position, CableBendOrder.HorizontalFirst, "UTP-UR"));
        Assert.True(cable.Succeeded, cable.ToString());
        return new Scene(floor, room.Value!, rackDto.Id, outletDto.Id);
    }

    private static async Task<FloorPlanSnapshotDto> CaptureAsync(SqliteTestFixture fx, FloorId floor)
    {
        var r = await fx.Get<ISiteCommandService>().CaptureFloorPlanSnapshotAsync(floor);
        Assert.True(r.Succeeded, r.ToString());
        return r.Value!;
    }

    private static string H(FloorPlanSnapshotDto s) => FloorPlanSnapshotHasher.Compute(s);

    /// <summary>Deshace: restaura <c>before</c> esperando el estado <c>after</c>.</summary>
    private static Task<CommandResult<FloorPlanSnapshotDto>> RestoreAsync(SqliteTestFixture fx, FloorId floor, FloorPlanSnapshotDto target, FloorPlanSnapshotDto expected)
        => fx.Get<ISiteCommandService>().RestoreFloorPlanSnapshotAsync(floor, target, H(expected), "Deshacer (test)");

    [Fact]
    public async Task Rotate_Undo_RestoresEverythingByteIdentical_ThenRedoReapplies()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Undo Giro");
        var sites = fx.Get<ISiteCommandService>();
        var before = await CaptureAsync(fx, s.Floor.Id);
        var graph = fx.Get<RackPulse.Core.Traceability.ITraceabilityGraphService>();
        var invalidations = 0;
        graph.GraphInvalidated += (_, _) => invalidations++;

        var rotated = await sites.RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { s.Room.Id }, 30));
        Assert.True(rotated.Succeeded, rotated.ToString());
        Assert.Equal(1, rotated.Value!.RacksMoved);
        var after = await CaptureAsync(fx, s.Floor.Id);
        Assert.NotEqual(H(before), H(after));

        // Deshacer.
        var undo = await RestoreAsync(fx, s.Floor.Id, before, after);
        Assert.True(undo.Succeeded, undo.ToString());
        var restored = await CaptureAsync(fx, s.Floor.Id);
        Assert.Equal(H(before), H(restored));
        Assert.Equal(H(before), H(undo.Value!));
        Assert.Equal(before.Rooms.Single(r => r.Id == s.Room.Id).Outline, restored.Rooms.Single(r => r.Id == s.Room.Id).Outline);
        Assert.Equal(before.Racks.Single().PlanX, restored.Racks.Single().PlanX);
        Assert.Equal(before.Racks.Single().RotationDeg, restored.Racks.Single().RotationDeg);
        Assert.Equal(before.Outlets.Single().PlanY, restored.Outlets.Single().PlanY);
        Assert.Equal(before.CableRuns.Single().Vertices, restored.CableRuns.Single().Vertices);
        Assert.True(invalidations >= 1);

        // Rehacer.
        var redo = await RestoreAsync(fx, s.Floor.Id, after, before);
        Assert.True(redo.Succeeded, redo.ToString());
        Assert.Equal(H(after), H(await CaptureAsync(fx, s.Floor.Id)));

        await using var db = fx.CreateDbContext();
        Assert.Contains("Deshacer (test)", await db.ActivityEntries.AsNoTracking().Select(e => e.Message).ToListAsync());
    }

    [Fact]
    public async Task DeleteRoom_Undo_RecreatesSameId_AndRelinksOutlets()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Undo Borrar");
        var sites = fx.Get<ISiteCommandService>();
        var before = await CaptureAsync(fx, s.Floor.Id);
        Assert.Equal(s.Room.Id, before.Outlets.Single().RoomId);

        var deleted = await sites.DeleteRoomAsync(s.Room.Id);
        Assert.True(deleted.Succeeded, deleted.ToString());
        var after = await CaptureAsync(fx, s.Floor.Id);
        Assert.DoesNotContain(after.Rooms, r => r.Id == s.Room.Id);

        var undo = await RestoreAsync(fx, s.Floor.Id, before, after);
        Assert.True(undo.Succeeded, undo.ToString());

        await using var db = fx.CreateDbContext();
        var room = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == s.Room.Id.Value);
        Assert.Equal("Barra", room.Name);
        Assert.False(room.IsDefault);
        var outlet = await db.Outlets.AsNoTracking().SingleAsync(o => o.Id == s.Outlet.Value);
        Assert.Equal(s.Room.Id.Value, outlet.RoomId);
        var rack = await db.Racks.AsNoTracking().SingleAsync(r => r.Id == s.Rack.Value);
        Assert.Equal(s.Room.Id.Value, rack.RoomId);
        Assert.Equal(H(before), H(await CaptureAsync(fx, s.Floor.Id)));

        // Rehacer: la sala vuelve a desaparecer y la DEFAULT sigue ahí.
        var redo = await RestoreAsync(fx, s.Floor.Id, after, before);
        Assert.True(redo.Succeeded, redo.ToString());
        await using var db2 = fx.CreateDbContext();
        Assert.False(await db2.Rooms.AnyAsync(r => r.Id == s.Room.Id.Value));
        Assert.True(await db2.Rooms.AnyAsync(r => r.FloorId == s.Floor.Id.Value && r.IsDefault));
    }

    [Fact]
    public async Task CloneRooms_Undo_RemovesTheCopy()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Undo Clon");
        var sites = fx.Get<ISiteCommandService>();
        var before = await CaptureAsync(fx, s.Floor.Id);

        var clone = await sites.CloneRoomsAsync(s.Floor.Id, new RoomCloneDraft(new[]
        {
            new RoomCloneItem(s.Room.Id, s.Room.Name, s.Room.Category, s.Room.ShapeKind, RoomGeometryHelper.Translate(s.Room.Outline, 300, 0)),
        }));
        Assert.True(clone.Succeeded, clone.ToString());
        var copyId = Assert.Single(clone.Value!.Created).Id;
        var after = await CaptureAsync(fx, s.Floor.Id);

        var undo = await RestoreAsync(fx, s.Floor.Id, before, after);
        Assert.True(undo.Succeeded, undo.ToString());
        await using var db = fx.CreateDbContext();
        Assert.False(await db.Rooms.AnyAsync(r => r.Id == copyId.Value));
        Assert.True(await db.Rooms.AnyAsync(r => r.Id == s.Room.Id.Value));
        Assert.Equal(H(before), H(await CaptureAsync(fx, s.Floor.Id)));

        var redo = await RestoreAsync(fx, s.Floor.Id, after, before);
        Assert.True(redo.Succeeded, redo.ToString());
        await using var db2 = fx.CreateDbContext();
        Assert.True(await db2.Rooms.AnyAsync(r => r.Id == copyId.Value));
    }

    [Fact]
    public async Task ResizeRoom_Undo_RestoresOriginalOutline()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Undo Tamaño");
        var sites = fx.Get<ISiteCommandService>();
        var before = await CaptureAsync(fx, s.Floor.Id);

        var resized = await sites.UpdateRoomGeometryAsync(s.Room.Id, new RoomGeometryDraft(RoomShapeKind.Rectangle, new PlanRect(100, 100, 220, 140)));
        Assert.True(resized.Succeeded, resized.ToString());
        var after = await CaptureAsync(fx, s.Floor.Id);
        Assert.NotEqual(H(before), H(after));

        var undo = await RestoreAsync(fx, s.Floor.Id, before, after);
        Assert.True(undo.Succeeded, undo.ToString());
        await using var db = fx.CreateDbContext();
        var room = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == s.Room.Id.Value);
        Assert.Equal(200, room.Outline.Max(v => v.X), 9);
        Assert.Equal(160, room.Outline.Max(v => v.Y), 9);
        Assert.Equal(H(before), H(await CaptureAsync(fx, s.Floor.Id)));
    }

    [Fact]
    public async Task ExternalChange_ReturnsConflict_AndLeavesDatabaseUntouched()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Undo Conflicto");
        var sites = fx.Get<ISiteCommandService>();
        var before = await CaptureAsync(fx, s.Floor.Id);
        Assert.True((await sites.RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { s.Room.Id }, 30))).Succeeded);
        var after = await CaptureAsync(fx, s.Floor.Id);

        // Cambio fuera del historial.
        Assert.True((await sites.RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { s.Room.Id }, 15))).Succeeded);
        var external = await CaptureAsync(fx, s.Floor.Id);
        int activity;
        await using (var db = fx.CreateDbContext()) activity = await db.ActivityEntries.CountAsync();

        var undo = await RestoreAsync(fx, s.Floor.Id, before, after);
        Assert.True(undo.Failed);
        Assert.Equal("PlanUndoConflict", undo.ErrorCode);
        Assert.Equal(H(external), H(await CaptureAsync(fx, s.Floor.Id)));
        await using var check = fx.CreateDbContext();
        Assert.Equal(activity, await check.ActivityEntries.CountAsync());
    }

    [Fact]
    public async Task Viewer_IsForbidden_AndDatabaseUntouched()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Undo Viewer");
        var sites = fx.Get<ISiteCommandService>();
        var before = await CaptureAsync(fx, s.Floor.Id);
        Assert.True((await sites.RotateRoomsAsync(s.Floor.Id, new RoomRotationDraft(new[] { s.Room.Id }, 30))).Succeeded);
        var after = await CaptureAsync(fx, s.Floor.Id);

        await fx.SwitchToAsync("Sara Benítez"); // rol Viewer de la semilla
        var undo = await RestoreAsync(fx, s.Floor.Id, before, after);
        AssertDenied(undo);
        Assert.Equal(H(after), H(await CaptureAsync(fx, s.Floor.Id)));
    }

    [Fact]
    public async Task FloorOfAnotherOrganization_IsNotFound()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var beta = await fx.NewOrganizationAsync("Beta Undo");
        var siteId = Guid.NewGuid();
        var floorId = Guid.NewGuid();
        var roomId = Guid.NewGuid();
        await using (var db = fx.CreateDbContext())
        {
            db.Sites.Add(new SiteEntity
            {
                Id = siteId,
                Name = "Sede Beta Undo",
                Address = "C/ Beta 3",
                City = "Sevilla",
                Status = "Operativo",
                Latitude = 37.38,
                Longitude = -5.98,
                SortOrder = 997,
                OrganizationId = beta.Id.Value,
            });
            db.Floors.Add(new FloorEntity { Id = floorId, SiteId = siteId, Name = "P0", PlanWidthPx = 800, PlanHeightPx = 600, PxPerMeter = 20 });
            db.Rooms.Add(new RoomEntity { Id = roomId, FloorId = floorId, Name = "Beta", Category = "Oficina", Outline = PlanGeometryVertices(Rect(0, 0, 50, 50)), SortOrder = 1 });
            await db.SaveChangesAsync();
        }

        var sites = fx.Get<ISiteCommandService>();
        var capture = await sites.CaptureFloorPlanSnapshotAsync(new FloorId(floorId));
        Assert.True(capture.Failed);
        Assert.Equal(CommandErrorCode.NotFound, capture.ErrorCode);

        var empty = new FloorPlanSnapshotDto(new FloorId(floorId), Array.Empty<RoomSnapshotDto>(), Array.Empty<RackPlanSnapshotDto>(),
            Array.Empty<OutletPlanSnapshotDto>(), Array.Empty<AssignmentPlanSnapshotDto>(), Array.Empty<CableRunSnapshotDto>());
        var restore = await sites.RestoreFloorPlanSnapshotAsync(new FloorId(floorId), empty, new string('0', 64), "Deshacer (test)");
        Assert.True(restore.Failed);
        Assert.Equal(CommandErrorCode.NotFound, restore.ErrorCode);
        await using var check = fx.CreateDbContext();
        Assert.True(await check.Rooms.AnyAsync(r => r.Id == roomId));
    }

    [Fact]
    public async Task Restore_NeverDeletesOrOverwritesDefaultRoom()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede Undo Default");
        var current = await CaptureAsync(fx, s.Floor.Id);
        var defaultRoom = Assert.Single(current.Rooms, r => r.IsDefault);

        // Objetivo sin ninguna sala, y otro que intenta renombrar la DEFAULT.
        var noRooms = current with { Rooms = Array.Empty<RoomSnapshotDto>() };
        var r1 = await RestoreAsync(fx, s.Floor.Id, noRooms, current);
        Assert.True(r1.Succeeded, r1.ToString());
        var afterNoRooms = await CaptureAsync(fx, s.Floor.Id);
        var stillDefault = Assert.Single(afterNoRooms.Rooms);
        Assert.Equal(defaultRoom, stillDefault);

        var renamedDefault = afterNoRooms with { Rooms = new[] { defaultRoom with { Name = "Hackeada", IsDefault = false } } };
        var r2 = await RestoreAsync(fx, s.Floor.Id, renamedDefault, afterNoRooms);
        Assert.True(r2.Succeeded, r2.ToString());
        await using var db = fx.CreateDbContext();
        var stored = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == defaultRoom.Id.Value);
        Assert.True(stored.IsDefault);
        Assert.Equal(defaultRoom.Name, stored.Name);
    }

    private static List<PlanVertex> PlanGeometryVertices(IReadOnlyList<PlanPoint> points) => points.Select(p => new PlanVertex(p.X, p.Y)).ToList();
}
