using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Services;
using RackPulse.Core.Geometry;
using RackPulse.Core.Sites;
using RackPulse.Data.Persistence;

namespace RackPulse.Tests;

/// <summary>
/// OPT-B1 (ORC-240) · Exactitud de las optimizaciones del editor de planos: <see cref="RoomGeometryHelper.FindOverlaps"/>,
/// <see cref="RoomOverlapIndex"/>, <see cref="RoomRotationPlanner.Preview"/> / <see cref="RoomRotationSession"/> y
/// <see cref="PlanLocator"/> (por planta, por rack y aislamiento entre organizaciones). Cada optimización se compara con
/// una copia literal del algoritmo anterior (<see cref="Legacy"/>) sobre entradas deterministas.
/// </summary>
public sealed class OptB1EditorCanvasPerfTests
{
    // =====================================================================================================
    // Geometría pura
    // =====================================================================================================

    [Fact]
    public void FindOverlaps_MatchesLegacy_OnGridAndRandomPolygons()
    {
        var rooms = GridRooms(columns: 20, rows: 10, cell: 100, size: 120);
        rooms.Add(rooms[3] with { Id = new RoomId(Guid.NewGuid()), IsDefault = true, Name = "DEFAULT" });
        var random = new Random(240);
        var candidates = new List<IReadOnlyList<PlanPoint>>
        {
            RoomGeometryHelper.RectToPolygon(new PlanRect(905, 405, 290, 290)),
            RoomGeometryHelper.RectToPolygon(new PlanRect(120, 0, 100, 120)),   // solo comparte borde con la sala 1
            RoomGeometryHelper.RectToPolygon(new PlanRect(-500, -500, 50, 50)), // fuera de todo
            rooms[42].Outline,                                                   // idéntico a una sala
            RoomGeometryHelper.RectToPolygon(new PlanRect(510, 210, 20, 20)),   // contenido en una sala
        };
        for (var i = 0; i < 60; i++)
        {
            candidates.Add(RandomPolygon(random, 2000, 1000, 40, 260));
        }

        foreach (var candidate in candidates)
        {
            var expected = Legacy.FindOverlaps(candidate, rooms);
            var actual = RoomGeometryHelper.FindOverlaps(candidate, rooms);
            Assert.Equal(expected.Select(r => r.Id), actual.Select(r => r.Id));

            // Enumerables no indexables (p. ej. Where de los llamadores) dan el mismo resultado.
            var lazy = RoomGeometryHelper.FindOverlaps(candidate, rooms.Where(_ => true));
            Assert.Equal(expected.Select(r => r.Id), lazy.Select(r => r.Id));

            // Índice precalculado (arrastres), con y sin sala excluida.
            var index = new RoomOverlapIndex(rooms);
            Assert.Equal(expected.Select(r => r.Id), index.FindOverlaps(candidate).Select(r => r.Id));
            Assert.Equal(expected.Count > 0, index.AnyOverlap(candidate));
            var excluded = rooms[42].Id;
            var withoutExcluded = Legacy.FindOverlaps(candidate, rooms.Where(r => r.Id != excluded));
            Assert.Equal(withoutExcluded.Select(r => r.Id), new RoomOverlapIndex(rooms, excluded).FindOverlaps(candidate).Select(r => r.Id));
        }
    }

    [Fact]
    public void FindOverlaps_DegenerateInputs_AreEmpty()
    {
        var rooms = GridRooms(columns: 3, rows: 1, cell: 100, size: 100);
        Assert.Empty(RoomGeometryHelper.FindOverlaps(null!, rooms));
        Assert.Empty(RoomGeometryHelper.FindOverlaps(new[] { new PlanPoint(0, 0), new PlanPoint(10, 10) }, rooms));
        Assert.Empty(RoomOverlapIndex.Empty.FindOverlaps(RoomGeometryHelper.RectToPolygon(new PlanRect(0, 0, 50, 50))));
        Assert.Throws<ArgumentNullException>(() => RoomGeometryHelper.FindOverlaps(rooms[0].Outline, null!));
    }

    [Fact]
    public void PolygonIntersects_InteriorPoint_And_Rectangle_MatchLegacy()
    {
        var random = new Random(1240);
        for (var i = 0; i < 400; i++)
        {
            var a = RandomPolygon(random, 600, 600, 20, 200);
            var b = i % 7 == 0 ? a : RandomPolygon(random, 600, 600, 20, 200);
            Assert.Equal(Legacy.PolygonIntersects(a, b), RoomGeometryHelper.PolygonIntersects(a, b));
            Assert.Equal(Legacy.InteriorPoint(a), RoomGeometryHelper.InteriorPoint(a));
            Assert.Equal(Legacy.IsAxisAlignedRectangle(a), RoomGeometryHelper.IsAxisAlignedRectangle(a));
        }

        var rect = RoomGeometryHelper.RectToPolygon(new PlanRect(10, 20, 30, 40));
        Assert.True(RoomGeometryHelper.IsAxisAlignedRectangle(rect));
        Assert.True(RoomGeometryHelper.IsAxisAlignedRectangle(new[] { rect[2], rect[0], rect[3], rect[1] }));
        Assert.False(RoomGeometryHelper.IsAxisAlignedRectangle(RoomRotationMath.RotatePolygon(rect, new PlanPoint(0, 0), 30)));
        Assert.Equal(RoomShapeKind.Rectangle, RoomGeometryHelper.ShapeOf(rect));
    }

    [Fact]
    public void IsMember_MatchesLegacy_IncludingBoundaryPoints()
    {
        var rooms = GridRooms(columns: 4, rows: 3, cell: 100, size: 100);
        var selected = rooms.Take(5).Select(r => new RotationOutline(r.Id.Value, r.Outline)).ToArray();
        var unselected = rooms.Skip(5).Select(r => new RotationOutline(r.Id.Value, r.Outline)).ToArray();
        var membership = new RotationMembership(selected, unselected);
        var roomIds = new Guid?[] { null, rooms[0].Id.Value, rooms[7].Id.Value, Guid.NewGuid() };
        for (var x = -20.0; x <= 420; x += 12.5)
        {
            for (var y = -20.0; y <= 320; y += 12.5)
            {
                var p = new PlanPoint(x, y);
                foreach (var roomId in roomIds)
                {
                    var expected = Legacy.IsMember(p, roomId, selected, unselected);
                    Assert.Equal(expected, RoomRotationPlanner.IsMember(p, roomId, selected, unselected));
                    Assert.Equal(expected, RoomRotationPlanner.IsMember(p, roomId, membership));
                }
            }
        }

        // Exactamente sobre bordes y vértices compartidos.
        foreach (var p in new[] { new PlanPoint(100, 50), new PlanPoint(100, 100), new PlanPoint(0, 0), new PlanPoint(400, 300), new PlanPoint(100 + 1e-7, 50) })
        {
            foreach (var roomId in roomIds)
            {
                Assert.Equal(Legacy.IsMember(p, roomId, selected, unselected), membership.IsMember(p, roomId));
            }
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(-45)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(-270)]
    [InlineData(7.5)]
    [InlineData(0)]
    [InlineData(360)]
    public void Preview_MatchesLegacy_WithOverlapsMembersAndCables(double deg)
    {
        var plan = SyntheticPlan();
        var selected = plan.Rooms.Skip(20).Take(5).Select(r => r.Id).ToArray();
        var pivot = RoomRotationMath.GroupPivot(plan.Rooms.Skip(20).Take(5).ToArray());

        var expected = Legacy.Preview(plan, selected, deg, pivot);
        var actual = RoomRotationPlanner.Preview(plan, selected, deg, pivot);
        AssertSamePlan(expected, actual);

        // La sesión reutilizada en varios fotogramas da lo mismo que el cálculo aislado (y no muta el plano).
        var session = new RoomRotationSession(plan, selected);
        foreach (var d in new[] { 0.0, deg, deg / 2, -deg, deg })
        {
            AssertSamePlan(Legacy.Preview(plan, selected, d, pivot), session.Preview(d, pivot));
        }

        Assert.Same(plan, session.Plan);

        // Predicción de solapes (usa Preview) idéntica.
        var legacyNames = Legacy.Preview(plan, selected, deg, pivot).Rooms
            .Where(r => selected.Contains(r.Id))
            .SelectMany(r => Legacy.FindOverlaps(r.Outline, plan.Rooms.Where(o => !selected.Contains(o.Id))))
            .Select(r => r.Name).Distinct().OrderBy(n => n, StringComparer.Ordinal).ToArray();
        var names = RoomOverlapLabels.PredictRotationOverlapNames(plan, selected, deg, pivot).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(legacyNames, names);
    }

    [Fact]
    public void Preview_EdgeCases_MatchLegacy()
    {
        var plan = SyntheticPlan();
        var pivot = new PlanPoint(1234, 567);

        // Selección vacía, sala inexistente, sala DEFAULT y selección completa.
        var defaultRoom = plan.Rooms[0] with { Id = new RoomId(Guid.NewGuid()), IsDefault = true };
        var withDefault = plan with { Rooms = plan.Rooms.Append(defaultRoom).ToArray() };
        var selections = new[]
        {
            Array.Empty<RoomId>(),
            new[] { new RoomId(Guid.NewGuid()) },
            new[] { defaultRoom.Id },
            withDefault.Rooms.Select(r => r.Id).ToArray(),
            new[] { plan.Rooms[0].Id, plan.Rooms[1].Id, plan.Rooms[0].Id },
        };
        foreach (var ids in selections)
        {
            AssertSamePlan(Legacy.Preview(withDefault, ids, 33, pivot), RoomRotationPlanner.Preview(withDefault, ids, 33, pivot));
        }

        // Cables sin vértices o con un solo vértice y rosetas sin cable.
        var odd = plan with
        {
            CableRuns = plan.CableRuns.Take(3)
                .Append(new CableRunDto(new CableRunId(Guid.NewGuid()), null, null, Array.Empty<PlanPoint>(), CableBendOrder.HorizontalFirst, "VACIO"))
                .Append(new CableRunDto(new CableRunId(Guid.NewGuid()), null, null, new[] { plan.Racks[40].Position }, CableBendOrder.VerticalFirst, "UNO"))
                .ToArray(),
        };
        var sel = odd.Rooms.Skip(20).Take(5).Select(r => r.Id).ToArray();
        AssertSamePlan(Legacy.Preview(odd, sel, -60, pivot), RoomRotationPlanner.Preview(odd, sel, -60, pivot));
    }

    // =====================================================================================================
    // PlanLocator (SQLite)
    // =====================================================================================================

    [Fact]
    public async Task PlanLocator_ByFloorId_ByRackId_AndNone_MatchLegacyAlgorithm_WithFewQueries()
    {
        await using var fx = await BenchFixture.CreateAsync();
        var sites = fx.Get<ISiteQueryService>();
        var legacy = new LegacySiteQuery(sites);
        _ = await sites.GetSitesAsync(); // inicializa la organización activa fuera de la medición.

        var floors = await sites.GetAllFloorsAsync();
        Assert.NotEmpty(floors);
        var expectedFloors = new List<FloorDto>();
        foreach (var site in await sites.GetSitesAsync())
        {
            expectedFloors.AddRange((await sites.GetFloorsAsync(site.Id)).OrderBy(f => f.Level));
        }

        Assert.Equal(expectedFloors.Select(f => f.Id), floors.Select(f => f.Id));

        foreach (var floor in floors)
        {
            fx.Counter.Reset();
            var located = await PlanLocator.ResolveAsync(sites, floor.Id, CancellationToken.None);
            Assert.True(fx.Counter.Count <= 2, $"byFloorId ejecutó {fx.Counter.Count} SQL");
            AssertSameLocation(await PlanLocator.ResolveAsync(legacy, floor.Id, CancellationToken.None), located);
            Assert.Equal(floor.Id, located!.Value.Floor.Id);
        }

        await using (var db = fx.Get<IDbContextFactory<RackPulseDbContext>>().CreateDbContext())
        {
            var placed = await db.Racks.AsNoTracking().Where(r => r.FloorId != null && r.PlanX != null && r.PlanY != null).Select(r => r.Id).ToListAsync();
            var unplaced = await db.Racks.AsNoTracking().Where(r => r.FloorId == null || r.PlanX == null).Select(r => r.Id).ToListAsync();
            Assert.NotEmpty(placed);
            foreach (var rackId in placed.Concat(unplaced).Append(Guid.NewGuid()).Select(id => new RackId(id)))
            {
                fx.Counter.Reset();
                var located = await PlanLocator.ResolveAsync(sites, rackId, CancellationToken.None);
                Assert.True(fx.Counter.Count <= 2, $"byRackId ejecutó {fx.Counter.Count} SQL");
                AssertSameLocation(await PlanLocator.ResolveAsync(legacy, rackId, CancellationToken.None), located);
            }
        }

        AssertSameLocation(await PlanLocator.ResolveAsync(legacy, null, CancellationToken.None), await PlanLocator.ResolveAsync(sites, null, CancellationToken.None));
        AssertSameLocation(await PlanLocator.ResolveAsync(legacy, new FloorId(Guid.NewGuid()), CancellationToken.None), await PlanLocator.ResolveAsync(sites, new FloorId(Guid.NewGuid()), CancellationToken.None));
    }

    [Fact]
    public async Task PlanLocator_RespectsActiveOrganization()
    {
        await using var fx = await SqliteTestFixture.CreateAsync();
        var sites = fx.Get<ISiteQueryService>();
        var floor = (await sites.GetAllFloorsAsync()).First();
        var located = await PlanLocator.ResolveAsync(sites, floor.Id, CancellationToken.None);
        Assert.NotNull(located);
        var plan = await sites.GetFloorPlanAsync(floor.Id);
        var rackId = plan!.Racks.FirstOrDefault()?.RackId;

        // Otra organización (sin locales): no ve ni la planta ni el rack de la organización por defecto.
        var beta = await fx.NewOrganizationAsync("Beta OPT-B1");
        await fx.SwitchOrganizationAsync(beta.Id);
        Assert.Empty(await sites.GetAllFloorsAsync());
        Assert.Null(await PlanLocator.ResolveAsync(sites, floor.Id, CancellationToken.None));
        Assert.Null(await sites.LocatePlanAsync(null, null));
        if (rackId is { } rid)
        {
            Assert.Null(await PlanLocator.ResolveAsync(sites, rid, CancellationToken.None));
        }

        // De vuelta a la organización por defecto se resuelve igual que antes.
        await fx.SwitchOrganizationAsync(OrganizationDefaults.DefaultOrganizationId);
        AssertSameLocation(located, await PlanLocator.ResolveAsync(sites, floor.Id, CancellationToken.None));
    }

    // =====================================================================================================
    // Utilidades
    // =====================================================================================================

    private static void AssertSameLocation(
        (FloorDto Floor, SiteDto Site, IReadOnlyList<FloorDto> SiteFloors)? expected,
        (FloorDto Floor, SiteDto Site, IReadOnlyList<FloorDto> SiteFloors)? actual)
    {
        Assert.Equal(expected is null, actual is null);
        if (expected is not { } e || actual is not { } a)
        {
            return;
        }

        Assert.Equal(e.Floor, a.Floor);
        Assert.Equal(e.Site, a.Site);
        Assert.Equal(e.SiteFloors, a.SiteFloors);
    }

    private static void AssertSamePlan(FloorPlanDto expected, FloorPlanDto actual)
    {
        Assert.Equal(expected.FloorId, actual.FloorId);
        Assert.Equal(expected.Rooms.Count, actual.Rooms.Count);
        for (var i = 0; i < expected.Rooms.Count; i++)
        {
            var e = expected.Rooms[i];
            var a = actual.Rooms[i];
            Assert.Equal(e with { Outline = Array.Empty<PlanPoint>() }, a with { Outline = Array.Empty<PlanPoint>() });
            Assert.Equal(e.Outline, a.Outline);
        }

        Assert.Equal(expected.Racks, actual.Racks);
        Assert.Equal(expected.Outlets, actual.Outlets);
        Assert.Equal(expected.CableRuns.Count, actual.CableRuns.Count);
        for (var i = 0; i < expected.CableRuns.Count; i++)
        {
            var e = expected.CableRuns[i];
            var a = actual.CableRuns[i];
            Assert.Equal(e with { Vertices = Array.Empty<PlanPoint>() }, a with { Vertices = Array.Empty<PlanPoint>() });
            Assert.Equal(e.Vertices, a.Vertices);
        }
    }

    private static List<RoomDto> GridRooms(int columns, int rows, double cell, double size)
    {
        var floorId = new FloorId(new Guid(1, 1, 0, new byte[8]));
        var rooms = new List<RoomDto>();
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < columns; c++)
            {
                var index = (r * columns) + c;
                var outline = RoomGeometryHelper.RectToPolygon(new PlanRect(c * cell, r * cell, size, size));
                rooms.Add(new RoomDto(new RoomId(new Guid(index, 2, 0, new byte[8])), floorId, $"S-{index:000}", "Oficina", outline, RoomShapeKind.Rectangle));
            }
        }

        return rooms;
    }

    private static IReadOnlyList<PlanPoint> RandomPolygon(Random random, double width, double height, double minSize, double maxSize)
    {
        var cx = random.NextDouble() * width;
        var cy = random.NextDouble() * height;
        var n = random.Next(3, 9);
        var radius = minSize + (random.NextDouble() * (maxSize - minSize));
        if (random.Next(4) == 0)
        {
            // Rectángulos alineados (con coordenadas enteras para provocar bordes compartidos).
            return RoomGeometryHelper.RectToPolygon(new PlanRect(Math.Round(cx), Math.Round(cy), Math.Round(radius), Math.Round(radius * 0.7)));
        }

        var points = new PlanPoint[n];
        for (var i = 0; i < n; i++)
        {
            var angle = (2 * Math.PI * i / n) + (random.NextDouble() * 0.3);
            var r = radius * (0.6 + (random.NextDouble() * 0.4));
            points[i] = new PlanPoint(cx + (Math.Cos(angle) * r), cy + (Math.Sin(angle) * r));
        }

        return points;
    }

    /// <summary>Plano sintético de Bench07: 50 salas, 100 racks, 200 rosetas y 200 cables (más racks/rosetas sin sala).</summary>
    private static FloorPlanDto SyntheticPlan()
    {
        var floorId = new FloorId(new Guid(2, 0, 0, new byte[8]));
        var rooms = new List<RoomDto>();
        for (var r = 0; r < 5; r++)
        {
            for (var c = 0; c < 10; c++)
            {
                var index = (r * 10) + c;
                // Salas solapadas en la fila 2 (260 de lado en celdas de 250) para tener solapes reales tras girar.
                var size = r == 2 ? 270 : 260;
                var outline = RoomGeometryHelper.RectToPolygon(new PlanRect(c * 300, r * 300, size, size));
                rooms.Add(new RoomDto(new RoomId(new Guid(index, 3, 0, new byte[8])), floorId, $"R-{index:00}", "Oficina", outline, RoomShapeKind.Rectangle));
            }
        }

        var racks = new List<RackPlacementDto>();
        var outlets = new List<OutletPlacementDto>();
        var cables = new List<CableRunDto>();
        for (var i = 0; i < rooms.Count; i++)
        {
            var b = RoomGeometryHelper.ComputeBoundingBox(rooms[i].Outline);
            for (var k = 0; k < 2; k++)
            {
                // Uno con sala asignada y otro solo por geometría (RoomId nulo) o asignado a otra sala.
                RoomId? roomId = k == 0 ? rooms[i].Id : (i % 3 == 0 ? null : rooms[(i + 1) % rooms.Count].Id);
                racks.Add(new RackPlacementDto(new RackId(new Guid((i * 2) + k, 4, 0, new byte[8])), $"RK-{i:00}-{k}",
                    new PlanPoint(b.X + 40 + (k * 60), b.Y + 50), (k % 2) * 90, RoomId: roomId));
            }

            for (var k = 0; k < 4; k++)
            {
                // Una roseta exactamente en el borde de la sala (pertenencia con OnSegment).
                var position = k == 3 ? new PlanPoint(b.X, b.Y + 200) : new PlanPoint(b.X + 30 + (k * 50), b.Y + 200);
                var outlet = new OutletPlacementDto(new OutletId(new Guid((i * 4) + k, 5, 0, new byte[8])), $"RJ-{i:00}-{k}", position, k == 2 ? null : rooms[i].Id);
                outlets.Add(outlet);
                var from = racks[(i * 2) + (k % 2)].Position;
                cables.Add(new CableRunDto(new CableRunId(new Guid((i * 4) + k, 6, 0, new byte[8])), null, k == 1 ? null : outlet.OutletId,
                    CableRouteBuilder.BuildL(from, outlet.Position, CableBendOrder.HorizontalFirst), CableBendOrder.HorizontalFirst, $"C-{i:00}-{k}"));
            }
        }

        // Elementos fuera de cualquier sala y un cable entre dos salas distintas.
        racks.Add(new RackPlacementDto(new RackId(Guid.NewGuid()), "RK-FUERA", new PlanPoint(-100, -100), 0));
        outlets.Add(new OutletPlacementDto(new OutletId(Guid.NewGuid()), "RJ-FUERA", new PlanPoint(3500, 1700), null));
        cables.Add(new CableRunDto(new CableRunId(Guid.NewGuid()), null, null,
            CableRouteBuilder.BuildL(racks[40].Position, racks[2].Position, CableBendOrder.VerticalFirst), CableBendOrder.VerticalFirst, "C-CRUZADO"));
        return new FloorPlanDto(floorId, "Sede", "P0", 3200, 1600, 40, rooms, racks, outlets, cables);
    }

    /// <summary>Envuelve un servicio real usando solo sus tres consultas base: ejecuta los algoritmos por defecto (anteriores).</summary>
    private sealed class LegacySiteQuery : ISiteQueryService
    {
        private readonly ISiteQueryService _inner;

        public LegacySiteQuery(ISiteQueryService inner) => _inner = inner;

        public Task<IReadOnlyList<SiteDto>> GetSitesAsync(CancellationToken ct = default) => _inner.GetSitesAsync(ct);

        public Task<IReadOnlyList<FloorDto>> GetFloorsAsync(SiteId siteId, CancellationToken ct = default) => _inner.GetFloorsAsync(siteId, ct);

        public Task<FloorPlanDto?> GetFloorPlanAsync(FloorId floorId, CancellationToken ct = default) => _inner.GetFloorPlanAsync(floorId, ct);
    }

    /// <summary>Copia literal de los algoritmos anteriores a OPT-B1 (referencia de exactitud).</summary>
    private static class Legacy
    {
        private const double Epsilon = RoomGeometryHelper.Epsilon;

        public static IReadOnlyList<RoomDto> FindOverlaps(IReadOnlyList<PlanPoint> polygon, IEnumerable<RoomDto> others)
            => others.Where(r => !r.IsDefault && PolygonIntersects(polygon, r.Outline)).ToArray();

        public static bool PolygonIntersects(IReadOnlyList<PlanPoint> a, IReadOnlyList<PlanPoint> b)
        {
            if (a is null || b is null || a.Count < 3 || b.Count < 3) return false;
            var ba = Box(a);
            var bb = Box(b);
            if (ba.Right <= bb.X + Epsilon || bb.Right <= ba.X + Epsilon || ba.Bottom <= bb.Y + Epsilon || bb.Bottom <= ba.Y + Epsilon)
                return false;
            for (int i = 0, j = a.Count - 1; i < a.Count; j = i++)
            {
                for (int k = 0, l = b.Count - 1; k < b.Count; l = k++)
                {
                    if (SegmentsProperlyCross(a[j], a[i], b[l], b[k])) return true;
                }
            }

            return AnyProbeInside(a, b) || AnyProbeInside(b, a);
        }

        public static PlanPoint? InteriorPoint(IReadOnlyList<PlanPoint> polygon)
        {
            if (polygon is null || polygon.Count < 3) return null;
            var box = Box(polygon);
            if (box.IsEmpty) return null;
            foreach (var t in new[] { 0.5, 0.37, 0.63, 0.21, 0.79, 0.11, 0.89 })
            {
                var y = box.Y + box.Height * t;
                if (polygon.Any(p => Math.Abs(p.Y - y) < Epsilon)) y += box.Height * 0.0013;
                var xs = new List<double>();
                for (int i = 0, j = polygon.Count - 1; i < polygon.Count; j = i++)
                {
                    var a = polygon[i];
                    var b = polygon[j];
                    if ((a.Y > y) != (b.Y > y)) xs.Add((b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X);
                }

                xs.Sort();
                for (var k = 0; k + 1 < xs.Count; k += 2)
                {
                    if (xs[k + 1] - xs[k] > Epsilon * 10)
                    {
                        var candidate = new PlanPoint((xs[k] + xs[k + 1]) / 2, y);
                        if (RoomGeometryHelper.PointStrictlyInPolygon(polygon, candidate)) return candidate;
                    }
                }
            }

            return null;
        }

        public static bool IsAxisAlignedRectangle(IReadOnlyList<PlanPoint> polygon)
        {
            if (polygon is null || polygon.Count != 4) return false;
            var box = Box(polygon);
            if (box.IsEmpty) return false;
            var corners = RoomGeometryHelper.RectToPolygon(box);
            return polygon.All(p => corners.Any(c => Math.Abs(c.X - p.X) < Epsilon && Math.Abs(c.Y - p.Y) < Epsilon))
                && corners.All(c => polygon.Any(p => Math.Abs(c.X - p.X) < Epsilon && Math.Abs(c.Y - p.Y) < Epsilon));
        }

        public static bool IsMember(PlanPoint p, Guid? roomId, IReadOnlyList<RotationOutline> selected, IReadOnlyList<RotationOutline> unselected)
        {
            if (!selected.Any(s => RoomGeometryHelper.PointInPolygon(s.Outline, p))) return false;
            if (roomId is null) return true;
            if (selected.Any(s => s.RoomId == roomId.Value)) return true;
            return !unselected.Any(u => RoomGeometryHelper.PointInPolygon(u.Outline, p));
        }

        public static FloorPlanDto Preview(FloorPlanDto plan, IReadOnlyCollection<RoomId> roomIds, double deg, PlanPoint pivot)
        {
            deg = RoomRotationMath.NormalizeSigned(deg);
            var ids = roomIds.ToHashSet();
            var rotatable = plan.Rooms.Where(r => r is not null && !r.IsDefault && r.Outline is { Count: >= 3 }).ToArray();
            var selectedRooms = rotatable.Where(r => ids.Contains(r.Id)).ToArray();
            if (selectedRooms.Length == 0 || Math.Abs(deg) < RoomRotationMath.AngleEpsilon) return plan with { };

            var selected = selectedRooms.Select(r => new RotationOutline(r.Id.Value, r.Outline)).ToArray();
            var unselected = rotatable.Where(r => !ids.Contains(r.Id)).Select(r => new RotationOutline(r.Id.Value, r.Outline)).ToArray();
            var rotatingIds = selectedRooms.Select(r => r.Id).ToHashSet();
            var rooms = plan.Rooms.Select(r =>
            {
                if (!rotatingIds.Contains(r.Id)) return r;
                var outline = RoomRotationMath.RotatePolygon(r.Outline, pivot, deg);
                return r with { Outline = outline, ShapeKind = IsAxisAlignedRectangle(outline) ? RoomShapeKind.Rectangle : RoomShapeKind.Polygon };
            }).ToArray();

            var racks = plan.Racks.Select(r =>
            {
                if (!IsMember(r.Position, r.RoomId?.Value, selected, unselected)) return r;
                return r with
                {
                    Position = RoomRotationMath.RotatePoint(r.Position, pivot, deg),
                    RotationDeg = RoomRotationMath.RackOrientationAfter(r.RotationDeg, deg),
                };
            }).ToArray();

            var outletMoved = new Dictionary<OutletId, bool>();
            var outlets = plan.Outlets.Select(o =>
            {
                var member = IsMember(o.Position, o.RoomId?.Value, selected, unselected);
                outletMoved[o.OutletId] = member;
                return member ? o with { Position = RoomRotationMath.RotatePoint(o.Position, pivot, deg) } : o;
            }).ToArray();

            var cables = plan.CableRuns.Select(c =>
            {
                if (c.Vertices is not { Count: >= 1 }) return c;
                var startMoved = IsMember(c.Vertices[0], null, selected, unselected);
                var endMoved = c.ToOutlet is { } outlet && outletMoved.TryGetValue(outlet, out var moved)
                    ? moved
                    : IsMember(c.Vertices[^1], null, selected, unselected);
                if (!startMoved && !endMoved) return c;
                var vertices = RoomRotationPlanner.RerouteCable(c.Vertices, c.FirstBend, startMoved, endMoved, pivot, deg, out var bend);
                return c with { Vertices = vertices, FirstBend = bend };
            }).ToArray();

            return plan with { Rooms = rooms, Racks = racks, Outlets = outlets, CableRuns = cables };
        }

        private static PlanRect Box(IReadOnlyList<PlanPoint> points)
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            foreach (var p in points)
            {
                minX = Math.Min(minX, p.X);
                minY = Math.Min(minY, p.Y);
                maxX = Math.Max(maxX, p.X);
                maxY = Math.Max(maxY, p.Y);
            }

            return new PlanRect(minX, minY, maxX - minX, maxY - minY);
        }

        private static bool AnyProbeInside(IReadOnlyList<PlanPoint> probe, IReadOnlyList<PlanPoint> container)
        {
            for (int i = 0, j = probe.Count - 1; i < probe.Count; j = i++)
            {
                if (RoomGeometryHelper.PointStrictlyInPolygon(container, probe[i])) return true;
                var mid = new PlanPoint((probe[i].X + probe[j].X) / 2, (probe[i].Y + probe[j].Y) / 2);
                if (RoomGeometryHelper.PointStrictlyInPolygon(container, mid)) return true;
            }

            return InteriorPoint(probe) is { } inner && RoomGeometryHelper.PointStrictlyInPolygon(container, inner);
        }

        private static double Cross(PlanPoint o, PlanPoint a, PlanPoint b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);

        private static bool SegmentsProperlyCross(PlanPoint p1, PlanPoint p2, PlanPoint q1, PlanPoint q2)
        {
            var d1 = Cross(q1, q2, p1);
            var d2 = Cross(q1, q2, p2);
            var d3 = Cross(p1, p2, q1);
            var d4 = Cross(p1, p2, q2);
            return ((d1 > Epsilon && d2 < -Epsilon) || (d1 < -Epsilon && d2 > Epsilon))
                && ((d3 > Epsilon && d4 < -Epsilon) || (d3 < -Epsilon && d4 > Epsilon));
        }
    }
}
