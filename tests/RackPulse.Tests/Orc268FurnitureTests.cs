using System.Xml.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Services;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;
using RackPulse.Data.Persistence;
using static RackPulse.Tests.P1TestHelpers;

namespace RackPulse.Tests;

/// <summary>ORC-268 — catálogo y colocación de mobiliario y elementos arquitectónicos en el plano.</summary>
public sealed class Orc268FurnitureTests
{
    private static FurnitureDraft Table(double x, double y, string label = "") => new(FurnitureKind.TableRect4, label, new PlanPoint(x, y), 24, 16);

    private sealed record Scene(FloorDto Floor, RoomDto Room, Guid DefaultRoomId);

    /// <summary>Planta con sala «Barra» en (100,100) de 200×100 px.</summary>
    private static async Task<Scene> SceneAsync(SqliteTestFixture fx, string siteName)
    {
        var (_, floor) = await fx.NewSiteWithFloorAsync(siteName);
        var room = await fx.Get<ISiteCommandService>().CreateRoomAsync(new RoomDraft(floor.Id, "Barra", "Hostelería", Rect(100, 100, 200, 100)));
        Assert.True(room.Succeeded, room.ToString());
        await using var db = fx.CreateDbContext();
        var def = await db.Rooms.AsNoTracking().Where(r => r.FloorId == floor.Id.Value && r.IsDefault).Select(r => r.Id).SingleAsync();
        return new Scene(floor, room.Value!, def);
    }

    private static async Task<IReadOnlyList<FurnitureDto>> FurnitureAsync(SqliteTestFixture fx, FloorId floor)
        => (await fx.Get<ISiteQueryService>().GetFloorPlanAsync(floor))!.Furniture ?? Array.Empty<FurnitureDto>();

    private static async Task<FurnitureDto> AddAsync(SqliteTestFixture fx, FloorId floor, FurnitureDraft draft)
    {
        var r = await fx.Get<ISiteCommandService>().CreateFurnitureAsync(floor, draft);
        Assert.True(r.Succeeded, r.ToString());
        return r.Value!;
    }

    // ------------------------------------------------------------------ catálogo y geometría

    [Fact]
    public void Catalog_Has26UniqueKinds_InThreeCategories()
    {
        Assert.Equal(26, FurnitureCatalog.All.Count);
        Assert.Equal(Enum.GetValues<FurnitureKind>().Length, FurnitureCatalog.All.Count);
        Assert.Equal(FurnitureCatalog.All.Count, FurnitureCatalog.All.Select(i => i.Key).Distinct().Count());
        Assert.Equal(7, FurnitureCatalog.InCategory(FurnitureCategory.Architecture).Count);
        Assert.Equal(12, FurnitureCatalog.InCategory(FurnitureCategory.Hospitality).Count);
        Assert.Equal(7, FurnitureCatalog.InCategory(FurnitureCategory.Office).Count);
        Assert.All(FurnitureCatalog.All, i =>
        {
            Assert.True(i.WidthM > 0 && i.DepthM > 0);
            Assert.StartsWith("Furniture_Kind_", i.ResourceKey);
            var (w, d) = FurnitureCatalog.DefaultSizePx(i.Kind, 40);
            Assert.Equal(i.WidthM * 40, w, 6);
            Assert.Equal(i.DepthM * 40, d, 6);
        });
        Assert.Equal(0.9 * FurnitureCatalog.FallbackPxPerMeter, FurnitureCatalog.DefaultSizePx(FurnitureKind.DoorSingle, 0).WidthPx, 6);
        Assert.True(FurnitureCatalog.Matches(FurnitureCatalog.Get(FurnitureKind.TableRound), "mesa"));
        Assert.False(FurnitureCatalog.Matches(FurnitureCatalog.Get(FurnitureKind.Plant), "mesa"));
    }

    [Fact]
    public void Geometry_PrimitivesStayInsideUnitSquare_ForEveryKind()
    {
        foreach (var kind in Enum.GetValues<FurnitureKind>())
        {
            var prims = FurnitureGeometry.For(kind);
            Assert.NotEmpty(prims);
            foreach (var p in prims)
            {
                var (minX, minY, maxX, maxY) = p.Bounds();
                const double eps = 1e-9;
                Assert.True(minX >= -eps && minY >= -eps && maxX <= 1 + eps && maxY <= 1 + eps, $"{kind} {p.Kind}: ({minX},{minY})-({maxX},{maxY})");
            }
        }
    }

    [Fact]
    public void Geometry_ToLocalUnit_UndoesRotationAndFlip()
    {
        var f = new FurnitureDto(new FurnitureId(Guid.NewGuid()), new FloorId(Guid.NewGuid()), null, FurnitureKind.Desk, "", new PlanPoint(100, 100), 60, 20, 90, false, false, 0, false);
        // Girado 90°, el eje largo queda vertical: (100, 120) está dentro y (120, 100) fuera.
        Assert.True(FurnitureGeometry.Contains(new PlanPoint(100, 120), f));
        Assert.False(FurnitureGeometry.Contains(new PlanPoint(120, 100), f));
        var flipped = FurnitureGeometry.ToLocalUnit(new PlanPoint(110, 100), new PlanPoint(100, 100), 40, 20, 0, true, false);
        Assert.Equal(0.25, flipped.X, 9);
        Assert.Equal(0.0, FurnitureGeometry.NormalizeDegrees(360));
        Assert.Equal(350.0, FurnitureGeometry.NormalizeDegrees(-10), 9);
    }

    // ------------------------------------------------------------------ CRUD

    [Fact]
    public async Task Create_AssignsRoomByCenter_OrDefault_AndUpdateFollowsMovement()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 CRUD");
        var inside = await AddAsync(fx, s.Floor.Id, Table(150, 150, "Mesa 1"));
        var outside = await AddAsync(fx, s.Floor.Id, Table(600, 500));
        Assert.Equal(s.Room.Id, inside.RoomId);
        Assert.Equal(new RoomId(s.DefaultRoomId), outside.RoomId);
        Assert.Equal("Mesa 1", inside.Label);
        Assert.True(outside.ZOrder > inside.ZOrder);

        var moved = await fx.Get<ISiteCommandService>().UpdateFurnitureAsync(outside.Id, FurnitureDraft.From(outside) with { Center = new PlanPoint(200, 120), Label = "  Mesa 2  " });
        Assert.True(moved.Succeeded, moved.ToString());
        Assert.Equal(s.Room.Id, moved.Value!.RoomId);
        Assert.Equal("Mesa 2", moved.Value.Label);
        Assert.Equal(2, (await FurnitureAsync(fx, s.Floor.Id)).Count);
        Assert.Contains(await fx.ActivityMessagesAsync(), m => m.StartsWith("Mobiliario añadido"));
    }

    [Fact]
    public async Task Create_RejectsInvalidDrafts_WithoutTouchingTheDatabase()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 Invalid");
        var sites = fx.Get<ISiteCommandService>();
        foreach (var bad in new[]
        {
            Table(10, 10) with { WidthPx = 0 },
            Table(10, 10) with { DepthPx = -1 },
            Table(10, 10) with { WidthPx = double.NaN },
            Table(double.PositiveInfinity, 0),
            Table(10, 10) with { Kind = (FurnitureKind)999 },
            Table(10, 10, new string('x', 129)),
            Table(10, 10) with { RotationDeg = double.NaN },
        })
        {
            var r = await sites.CreateFurnitureAsync(s.Floor.Id, bad);
            Assert.True(r.Failed);
            Assert.Equal(CommandErrorCode.InvalidInput, r.ErrorCode);
        }
        Assert.Empty(await FurnitureAsync(fx, s.Floor.Id));
        Assert.True((await sites.CreateFurnitureBatchAsync(s.Floor.Id, Array.Empty<FurnitureDraft>())).Failed);
    }

    [Fact]
    public async Task Update_RotationFlipResize_ArePersisted_AndRotationIsNormalized()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 Transform");
        var door = await AddAsync(fx, s.Floor.Id, new FurnitureDraft(FurnitureKind.DoorSingle, "", new PlanPoint(110, 110), 18, 18));
        var r = await fx.Get<ISiteCommandService>().UpdateFurnitureAsync(door.Id,
            FurnitureDraft.From(door) with { RotationDeg = -45, FlipX = true, FlipY = true, WidthPx = 30, DepthPx = 12 });
        Assert.True(r.Succeeded, r.ToString());
        var stored = (await FurnitureAsync(fx, s.Floor.Id)).Single();
        Assert.Equal(315, stored.RotationDeg, 6);
        Assert.True(stored.FlipX && stored.FlipY);
        Assert.Equal((30d, 12d), (stored.WidthPx, stored.DepthPx));
    }

    [Fact]
    public async Task Lock_BlocksGeometryChanges_ButNotLabelUnlockOrDelete()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 Lock");
        var sites = fx.Get<ISiteCommandService>();
        var item = await AddAsync(fx, s.Floor.Id, Table(150, 150));
        Assert.True((await sites.UpdateFurnitureAsync(item.Id, FurnitureDraft.From(item) with { IsLocked = true })).Succeeded);

        var locked = (await FurnitureAsync(fx, s.Floor.Id)).Single();
        var move = await sites.UpdateFurnitureAsync(locked.Id, FurnitureDraft.From(locked) with { Center = new PlanPoint(300, 300) });
        Assert.Equal(CommandErrorCode.InvalidInput, move.ErrorCode);
        Assert.Equal(CommandErrorCode.InvalidInput, (await sites.UpdateFurnitureAsync(locked.Id, FurnitureDraft.From(locked) with { RotationDeg = 10 })).ErrorCode);
        Assert.True((await sites.UpdateFurnitureAsync(locked.Id, FurnitureDraft.From(locked) with { Label = "Fija" })).Succeeded);
        Assert.Equal(new PlanPoint(150, 150), (await FurnitureAsync(fx, s.Floor.Id)).Single().Center);

        // Desbloquear y mover en la misma edición es válido.
        Assert.True((await sites.UpdateFurnitureAsync(locked.Id, FurnitureDraft.From(locked) with { IsLocked = false, Center = new PlanPoint(160, 150) })).Succeeded);
        Assert.True((await sites.UpdateFurnitureAsync(locked.Id, FurnitureDraft.From(locked) with { IsLocked = true })).Succeeded);
        Assert.True((await sites.DeleteFurnitureAsync(new[] { locked.Id })).Succeeded);
        Assert.Empty(await FurnitureAsync(fx, s.Floor.Id));
    }

    [Fact]
    public async Task Reorder_FrontAndBack_RenumberFromZero()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 Z");
        var sites = fx.Get<ISiteCommandService>();
        var batch = await sites.CreateFurnitureBatchAsync(s.Floor.Id, new[] { Table(120, 120, "A"), Table(140, 120, "B"), Table(160, 120, "C") });
        Assert.True(batch.Succeeded, batch.ToString());
        var (a, b, c) = (batch.Value![0], batch.Value[1], batch.Value[2]);
        Assert.Equal(new[] { 0, 1, 2 }, batch.Value.Select(x => x.ZOrder));

        Assert.True((await sites.ReorderFurnitureAsync(a.Id, FurnitureZMove.Front)).Succeeded);
        Assert.Equal(new[] { "B", "C", "A" }, (await FurnitureAsync(fx, s.Floor.Id)).Select(x => x.Label));
        Assert.Equal(new[] { 0, 1, 2 }, (await FurnitureAsync(fx, s.Floor.Id)).Select(x => x.ZOrder));

        Assert.True((await sites.ReorderFurnitureAsync(c.Id, FurnitureZMove.Back)).Succeeded);
        Assert.Equal(new[] { "C", "B", "A" }, (await FurnitureAsync(fx, s.Floor.Id)).Select(x => x.Label));
        Assert.Equal(CommandErrorCode.InvalidInput, (await sites.ReorderFurnitureAsync(b.Id, (FurnitureZMove)9)).ErrorCode);
    }

    // ------------------------------------------------------------------ aislamiento y permisos

    [Fact]
    public async Task OtherOrganization_SeesFurnitureAsNotFound()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 Org");
        var item = await AddAsync(fx, s.Floor.Id, Table(150, 150));
        var org = await fx.NewOrganizationAsync("Org ajena 268");
        await fx.SwitchOrganizationAsync(org.Id);

        var sites = fx.Get<ISiteCommandService>();
        Assert.Equal(CommandErrorCode.NotFound, (await sites.CreateFurnitureAsync(s.Floor.Id, Table(1, 1))).ErrorCode);
        Assert.Equal(CommandErrorCode.NotFound, (await sites.UpdateFurnitureAsync(item.Id, FurnitureDraft.From(item))).ErrorCode);
        Assert.Equal(CommandErrorCode.NotFound, (await sites.DeleteFurnitureAsync(new[] { item.Id })).ErrorCode);
        Assert.Equal(CommandErrorCode.NotFound, (await sites.ReorderFurnitureAsync(item.Id, FurnitureZMove.Front)).ErrorCode);
    }

    [Fact]
    public async Task Viewer_IsDenied_OnEveryFurnitureCommand()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 Permisos");
        var item = await AddAsync(fx, s.Floor.Id, Table(150, 150));
        await fx.SwitchToAsync("Sara Benítez");

        var sites = fx.Get<ISiteCommandService>();
        AssertDenied(await sites.CreateFurnitureAsync(s.Floor.Id, Table(1, 1)));
        AssertDenied(await sites.CreateFurnitureBatchAsync(s.Floor.Id, new[] { Table(1, 1) }));
        AssertDenied(await sites.UpdateFurnitureAsync(item.Id, FurnitureDraft.From(item) with { Label = "x" }));
        AssertDenied(await sites.DeleteFurnitureAsync(new[] { item.Id }));
        AssertDenied(await sites.ReorderFurnitureAsync(item.Id, FurnitureZMove.Back));
        Assert.Single(await FurnitureAsync(fx, s.Floor.Id));
    }

    // ------------------------------------------------------------------ integraciones

    [Fact]
    public async Task DeleteRoom_MovesItsFurnitureToDefault()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 DelRoom");
        await AddAsync(fx, s.Floor.Id, Table(150, 150));
        Assert.True((await fx.Get<ISiteCommandService>().DeleteRoomAsync(s.Room.Id)).Succeeded);
        var item = (await FurnitureAsync(fx, s.Floor.Id)).Single();
        Assert.Equal(new RoomId(s.DefaultRoomId), item.RoomId);
    }

    [Fact]
    public async Task DeleteFloor_CascadesFurniture()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 DelFloor");
        await AddAsync(fx, s.Floor.Id, Table(150, 150));
        await using (var db = fx.CreateDbContext()) Assert.Equal(1, await db.Furniture.CountAsync(x => x.FloorId == s.Floor.Id.Value));
        var del = await fx.Get<ISiteCommandService>().DeleteFloorAsync(s.Floor.Id, force: true);
        Assert.True(del.Succeeded, del.ToString());
        await using var db2 = fx.CreateDbContext();
        Assert.Equal(0, await db2.Furniture.CountAsync(x => x.FloorId == s.Floor.Id.Value));
    }

    [Fact]
    public async Task MovingRoomToAnotherFloor_DragsItsFurniture()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 MoveRoom");
        var sites = fx.Get<ISiteCommandService>();
        var floor2 = await sites.CreateFloorAsync(new FloorDraft(s.Floor.SiteId, "P1", 1, 800, 600, 20));
        Assert.True(floor2.Succeeded, floor2.ToString());
        await AddAsync(fx, s.Floor.Id, Table(150, 150, "Dentro"));
        await AddAsync(fx, s.Floor.Id, Table(600, 500, "Fuera"));

        var move = await fx.Get<IHierarchyMoveService>().MoveRoomToFloorAsync(s.Room.Id, floor2.Value!.Id);
        Assert.True(move.Succeeded, move.ToString());

        Assert.Equal(new[] { "Fuera" }, (await FurnitureAsync(fx, s.Floor.Id)).Select(x => x.Label));
        var moved = (await FurnitureAsync(fx, floor2.Value.Id)).Single();
        Assert.Equal("Dentro", moved.Label);
        Assert.Equal(s.Room.Id, moved.RoomId);
    }

    [Fact]
    public async Task RoomCodeAndNotes_DefaultToEmpty_AndTravelInSnapshot()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 Room");
        Assert.Equal(string.Empty, s.Room.Code);
        Assert.Equal(string.Empty, s.Room.Notes);
        var snap = (await fx.Get<ISiteCommandService>().CaptureFloorPlanSnapshotAsync(s.Floor.Id)).Value!;
        Assert.All(snap.Rooms, r => Assert.Equal((string.Empty, string.Empty), (r.Code, r.Notes)));
    }

    // ------------------------------------------------------------------ Deshacer / Rehacer

    [Fact]
    public async Task Undo_Redo_RestoreCreateMoveReorderAndDeleteExactly()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 Undo");
        var sites = fx.Get<ISiteCommandService>();
        var empty = (await sites.CaptureFloorPlanSnapshotAsync(s.Floor.Id)).Value!;

        async Task<(FloorPlanSnapshotDto Before, FloorPlanSnapshotDto After)> Step(Func<Task> op)
        {
            var before = (await sites.CaptureFloorPlanSnapshotAsync(s.Floor.Id)).Value!;
            await op();
            return (before, (await sites.CaptureFloorPlanSnapshotAsync(s.Floor.Id)).Value!);
        }

        async Task AssertUndoRedo((FloorPlanSnapshotDto Before, FloorPlanSnapshotDto After) step)
        {
            var hb = FloorPlanSnapshotHasher.Compute(step.Before);
            var ha = FloorPlanSnapshotHasher.Compute(step.After);
            Assert.NotEqual(hb, ha);
            var undo = await sites.RestoreFloorPlanSnapshotAsync(s.Floor.Id, step.Before, ha, "Deshacer");
            Assert.True(undo.Succeeded, undo.ToString());
            Assert.Equal(hb, FloorPlanSnapshotHasher.Compute(undo.Value!));
            var redo = await sites.RestoreFloorPlanSnapshotAsync(s.Floor.Id, step.After, hb, "Rehacer");
            Assert.True(redo.Succeeded, redo.ToString());
            Assert.Equal(ha, FloorPlanSnapshotHasher.Compute(redo.Value!));
        }

        FurnitureDto a = null!;
        var create = await Step(async () => a = await AddAsync(fx, s.Floor.Id, Table(150, 150, "A")));
        await AssertUndoRedo(create);
        Assert.Single((await FurnitureAsync(fx, s.Floor.Id)));

        var move = await Step(async () => Assert.True((await sites.UpdateFurnitureAsync(a.Id, FurnitureDraft.From(a) with { Center = new PlanPoint(600, 400), RotationDeg = 30, FlipX = true })).Succeeded));
        await AssertUndoRedo(move);

        var b = await AddAsync(fx, s.Floor.Id, Table(200, 150, "B"));
        var reorder = await Step(async () => Assert.True((await sites.ReorderFurnitureAsync(a.Id, FurnitureZMove.Front)).Succeeded));
        await AssertUndoRedo(reorder);

        var delete = await Step(async () => Assert.True((await sites.DeleteFurnitureAsync(new[] { a.Id, b.Id })).Succeeded));
        await AssertUndoRedo(delete);
        Assert.Empty(await FurnitureAsync(fx, s.Floor.Id)); // tras Rehacer vuelve el estado «después» (borrado)
        var restore = (await sites.CaptureFloorPlanSnapshotAsync(s.Floor.Id)).Value!;
        Assert.True((await sites.RestoreFloorPlanSnapshotAsync(s.Floor.Id, delete.Before, FloorPlanSnapshotHasher.Compute(restore), "Deshacer")).Succeeded);
        Assert.Equal(2, (await FurnitureAsync(fx, s.Floor.Id)).Count);

        // Deshacer hasta el principio deja la planta como la primera instantánea.
        var now = (await sites.CaptureFloorPlanSnapshotAsync(s.Floor.Id)).Value!;
        var all = await sites.RestoreFloorPlanSnapshotAsync(s.Floor.Id, empty, FloorPlanSnapshotHasher.Compute(now), "Deshacer todo");
        Assert.True(all.Succeeded, all.ToString());
        Assert.Empty(await FurnitureAsync(fx, s.Floor.Id));
    }

    [Fact]
    public async Task Undo_WithStaleHash_ConflictsAndLeavesFurnitureUntouched()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 Conflict");
        var sites = fx.Get<ISiteCommandService>();
        var before = (await sites.CaptureFloorPlanSnapshotAsync(s.Floor.Id)).Value!;
        await AddAsync(fx, s.Floor.Id, Table(150, 150));
        var r = await sites.RestoreFloorPlanSnapshotAsync(s.Floor.Id, before, "no-coincide", "Deshacer");
        Assert.Equal(RackPulse.Data.Commands.SqliteWorkspaceCommandService.PlanUndoConflictCode, r.ErrorCode);
        Assert.Single(await FurnitureAsync(fx, s.Floor.Id));
    }

    [Fact]
    public void Hasher_FloorWithoutFurniture_IsUnchanged_AndFurnitureChangesIt()
    {
        var floor = new FloorId(Guid.Parse("11111111-1111-1111-1111-111111111111"));
        var room = new RoomSnapshotDto(new RoomId(Guid.Parse("22222222-2222-2222-2222-222222222222")), "A", "Oficinas", RoomShapeKind.Rectangle, Rect(0, 0, 10, 10), 0, false, null);
        var plain = new FloorPlanSnapshotDto(floor, new[] { room }, Array.Empty<RackPlanSnapshotDto>(), Array.Empty<OutletPlanSnapshotDto>(), Array.Empty<AssignmentPlanSnapshotDto>(), Array.Empty<CableRunSnapshotDto>());
        var baseline = FloorPlanSnapshotHasher.Compute(plain);

        Assert.Equal(baseline, FloorPlanSnapshotHasher.Compute(plain with { Furniture = Array.Empty<FurniturePlanSnapshotDto>() }));
        Assert.Equal(baseline, FloorPlanSnapshotHasher.Compute(plain with { Furniture = null }));
        Assert.Equal(baseline, FloorPlanSnapshotHasher.Compute(plain with { Rooms = new[] { room with { Code = string.Empty, Notes = string.Empty } } }));
        Assert.NotEqual(baseline, FloorPlanSnapshotHasher.Compute(plain with { Rooms = new[] { room with { Code = "S1" } } }));

        var f = new FurniturePlanSnapshotDto(new FurnitureId(Guid.NewGuid()), null, FurnitureKind.Chair, "", 1, 2, 3, 4, 0, false, false, 0, false);
        var withOne = FloorPlanSnapshotHasher.Compute(plain with { Furniture = new[] { f } });
        Assert.NotEqual(baseline, withOne);
        Assert.NotEqual(withOne, FloorPlanSnapshotHasher.Compute(plain with { Furniture = new[] { f with { FlipX = true } } }));
        Assert.NotEqual(withOne, FloorPlanSnapshotHasher.Compute(plain with { Furniture = new[] { f with { IsLocked = true } } }));
    }

    // ------------------------------------------------------------------ JSON y PDF

    [Fact]
    public async Task Json_RoundTrip_PreservesFurniture_ForMergeAndReplaceAll()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 Json");
        var a = await AddAsync(fx, s.Floor.Id, new FurnitureDraft(FurnitureKind.DoorDouble, "Entrada", new PlanPoint(150, 120), 40, 20, 90, true, false, true));
        var port = fx.Get<IInfrastructureJsonPortService>();
        var json = await port.ExportAllToJsonAsync();
        Assert.Contains("\"furniture\"", json);

        var sites = fx.Get<ISiteCommandService>();
        Assert.True((await sites.DeleteFurnitureAsync(new[] { a.Id })).Succeeded);
        Assert.Empty(await FurnitureAsync(fx, s.Floor.Id));

        var preview = await port.PreviewImportFromJsonAsync(json);
        Assert.Contains(preview.Changes, c => c.Entity == "Mobiliario" && c.ToCreate == 1);
        var merge = await port.ApplyImportFromJsonAsync(json);
        Assert.True(merge.Succeeded, merge.ErrorMessage);
        var restored = Assert.Single(await FurnitureAsync(fx, s.Floor.Id));
        Assert.Equal(a with { }, restored);

        var replace = await port.ApplyImportFromJsonAsync(json, InfrastructureImportMode.ReplaceAll);
        Assert.True(replace.Succeeded, replace.ErrorMessage);
        Assert.Equal(a, Assert.Single(await FurnitureAsync(fx, s.Floor.Id)));
    }

    [Fact]
    public async Task Json_PackageWithoutFurniture_StillImports()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var port = fx.Get<IInfrastructureJsonPortService>();
        var json = await port.ExportAllToJsonAsync();
        var legacy = System.Text.RegularExpressions.Regex.Replace(json, "\"furniture\"\\s*:\\s*\\[\\s*\\]\\s*,?", string.Empty);
        var r = await port.ApplyImportFromJsonAsync(legacy, InfrastructureImportMode.ReplaceAll);
        Assert.True(r.Succeeded, r.ErrorMessage);
    }

    [Fact]
    public async Task Pdf_FloorReport_IncludesFurnitureTable_OnlyWhenThereIsFurnitureAndRequested()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var s = await SceneAsync(fx, "Sede ORC-268 Pdf");
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests", $"orc268-pdf-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var pdf = fx.Get<IPdfReportService>();
            async Task<long> Generate(string file, bool include)
            {
                var path = Path.Combine(dir, file);
                var r = await pdf.GenerateReportAsync(new PdfReportRequest(PdfReportScopeKind.Floor, s.Floor.Id.Value, path, IncludeFurniture: include));
                Assert.True(r.Success, r.ErrorMessage);
                return new FileInfo(path).Length;
            }

            var withoutFurniture = await Generate("a.pdf", true);
            await fx.Get<ISiteCommandService>().CreateFurnitureBatchAsync(s.Floor.Id, Enumerable.Range(0, 12).Select(i => Table(110 + (i * 10), 150, $"M{i}")).ToArray());
            var withTable = await Generate("b.pdf", true);
            var hidden = await Generate("c.pdf", false);
            Assert.True(withTable > withoutFurniture);
            Assert.True(hidden <= withoutFurniture + 64);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    // ------------------------------------------------------------------ migración

    private static async Task InsertAsync(System.Data.Common.DbConnection connection, string table, params (string Column, object Value)[] values)
    {
        var given = values.ToDictionary(v => v.Column, v => v.Value);
        await using (var info = connection.CreateCommand())
        {
            info.CommandText = $"SELECT name, type, \"notnull\", dflt_value FROM pragma_table_info('{table}')";
            await using var r = await info.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var name = r.GetString(0);
                if (given.ContainsKey(name) || r.GetInt32(2) == 0 || !r.IsDBNull(3)) continue;
                given[name] = r.GetString(1).ToUpperInvariant() is "INTEGER" or "REAL" ? 0 : "x";
            }
        }

        await using var cmd = connection.CreateCommand();
        cmd.CommandText = $"INSERT INTO {table} ({string.Join(", ", given.Keys.Select(k => $"\"{k}\""))}) VALUES ({string.Join(", ", given.Keys.Select((_, i) => $"$p{i}"))})";
        var n = 0;
        foreach (var v in given.Values) cmd.Parameters.Add(new SqliteParameter($"$p{n++}", v));
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task Migration_UpgradeFromOrc259_KeepsData_AddsFurniture_AndIsHealthy()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rackpulse-tests");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"orc268-furniture-{Guid.NewGuid():N}.db");
        const string previous = "20261204113901_Orc259Tags";
        static string G() => Guid.NewGuid().ToString().ToUpperInvariant();
        string site = G(), floor = G(), room = G(), rack = G();
        try
        {
            var options = RackPulseDbPaths.CreateOptions(path);
            await using (var db = new RackPulseDbContext(options))
            {
                await db.GetService<IMigrator>().MigrateAsync(previous);
                Assert.EndsWith("_Orc268FloorPlanFurniture", (await db.Database.GetPendingMigrationsAsync()).Single());
                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await InsertAsync(connection, "Sites", ("Id", site), ("Name", "S-UP"));
                await InsertAsync(connection, "Floors", ("Id", floor), ("SiteId", site), ("Name", "P0"), ("Level", 0));
                await InsertAsync(connection, "Rooms", ("Id", room), ("FloorId", floor), ("Name", "Sala-UP"), ("OutlineJson", "[]"));
                await InsertAsync(connection, "Racks", ("Id", rack), ("Name", "R-UP"), ("HeightU", 42));
            }

            await using (var db = new RackPulseDbContext(options))
            {
                await db.Database.MigrateAsync();
                Assert.Empty(await db.Database.GetPendingMigrationsAsync());
                var upgraded = await db.Rooms.AsNoTracking().SingleAsync(r => r.Id == Guid.Parse(room));
                Assert.Equal((string.Empty, string.Empty), (upgraded.Code, upgraded.Notes));
                Assert.Equal("R-UP", (await db.Racks.AsNoTracking().SingleAsync(r => r.Id == Guid.Parse(rack))).Name);
                Assert.Equal(0, await db.Furniture.CountAsync());

                db.Furniture.Add(new RackPulse.Data.Entities.FurnitureEntity
                {
                    Id = Guid.NewGuid(), FloorId = Guid.Parse(floor), RoomId = Guid.Parse(room), Kind = FurnitureKind.Sofa,
                    WidthPx = 10, DepthPx = 5, CreatedAtUtc = DateTimeOffset.UtcNow, UpdatedAtUtc = DateTimeOffset.UtcNow,
                });
                await db.SaveChangesAsync();

                var connection = db.Database.GetDbConnection();
                await connection.OpenAsync();
                await using var integrity = connection.CreateCommand();
                integrity.CommandText = "PRAGMA integrity_check";
                Assert.Equal("ok", (string)(await integrity.ExecuteScalarAsync())!);
                await using var fk = connection.CreateCommand();
                fk.CommandText = "PRAGMA foreign_key_check";
                await using var reader = await fk.ExecuteReaderAsync();
                Assert.False(await reader.ReadAsync(), "foreign_key_check debe estar vacío");
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (File.Exists(path)) File.Delete(path);
        }
    }

    // ------------------------------------------------------------------ .resw y tokens

    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "RackPulse.sln"))) dir = dir.Parent;
        return Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray());
    }

    private static HashSet<string> ReswKeys(string language)
        => XDocument.Load(RepoFile("src", "RackPulse.App", "Strings", language, "Resources.resw")).Root!.Elements("data")
            .Select(e => (string)e.Attribute("name")!).ToHashSet(StringComparer.Ordinal);

    [Fact]
    public void Resw_FurnitureKeys_ExistWithExactParityInBothLanguages()
    {
        var es = ReswKeys("es-ES");
        var en = ReswKeys("en-US");
        Assert.Equal(es.OrderBy(k => k, StringComparer.Ordinal), en.OrderBy(k => k, StringComparer.Ordinal));
        foreach (var info in FurnitureCatalog.All) Assert.Contains(info.ResourceKey, es);
        Assert.Contains("FloorPlanEditor_LayerFurniture.Text", es);
        Assert.Contains("FloorPlanEditor_LibraryModeFurniture.Text", es);
        Assert.Contains("FloorPlanEditor_History_AddFurniture", es);
    }

    [Fact]
    public void Theme_FurnitureTokens_ExistInAllFourDictionaries()
    {
        var xaml = File.ReadAllText(RepoFile("src", "RackPulse.App", "Themes", "Colors.xaml"));
        foreach (var token in new[] { "Fill", "Stroke", "Detail", "Architecture", "Label" })
        {
            Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(xaml, $"x:Key=\"RpPlanFurniture{token}Color\"").Count);
            Assert.Equal(4, System.Text.RegularExpressions.Regex.Matches(xaml, $"x:Key=\"RpPlanFurniture{token}Brush\"").Count);
        }
    }
}
