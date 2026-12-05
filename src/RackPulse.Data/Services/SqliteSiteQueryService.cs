using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Validation;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary><see cref="ISiteQueryService"/> sobre SQLite: locales, plantas y plano completo de una planta.</summary>
public sealed class SqliteSiteQueryService : ISiteQueryService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly IActiveOrganizationContext? _activeOrg;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="activeOrg">Organización activa (P3 · ORC-229); nulo = organización por defecto.</param>
    public SqliteSiteQueryService(IDbContextFactory<RackPulseDbContext> factory, IActiveOrganizationContext? activeOrg = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _activeOrg = activeOrg;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<SiteDto>> GetSitesAsync(CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync<IReadOnlyList<SiteDto>>(async (db, token) =>
        {
            var sites = await db.Sites.ForOrganization(scope).OrderBy(s => s.SortOrder).ToListAsync(token).ConfigureAwait(false);
            var floors = await db.Floors.ForOrganization(scope).Select(f => new { f.Id, f.SiteId }).ToListAsync(token).ConfigureAwait(false);
            var racks = await db.Racks
                .Where(r => r.FloorId != null && r.PlanX != null && r.PlanY != null)
                .GroupBy(r => r.FloorId!.Value)
                .Select(g => new { FloorId = g.Key, Count = g.Count() })
                .ToListAsync(token).ConfigureAwait(false);
            var outlets = await db.Outlets
                .Where(o => o.FloorId != null && o.PlanX != null && o.PlanY != null)
                .GroupBy(o => o.FloorId!.Value)
                .Select(g => new { FloorId = g.Key, Count = g.Count() })
                .ToListAsync(token).ConfigureAwait(false);

            var siteOfFloor = floors.ToDictionary(f => f.Id, f => f.SiteId);
            var rackCount = new Dictionary<Guid, int>();
            foreach (var r in racks) if (siteOfFloor.TryGetValue(r.FloorId, out var s)) rackCount[s] = rackCount.GetValueOrDefault(s) + r.Count;
            var outletCount = new Dictionary<Guid, int>();
            foreach (var o in outlets) if (siteOfFloor.TryGetValue(o.FloorId, out var s)) outletCount[s] = outletCount.GetValueOrDefault(s) + o.Count;
            var floorCount = floors.GroupBy(f => f.SiteId).ToDictionary(g => g.Key, g => g.Count());

            var tags = await TagLoader.ForSitesAsync(db, scope.Id, token).ConfigureAwait(false); // ORC-259: una sola consulta
            return sites.Select(s => ToSiteDto(s, floorCount.GetValueOrDefault(s.Id), rackCount.GetValueOrDefault(s.Id), outletCount.GetValueOrDefault(s.Id), TagLoader.Get(tags, s.Id))).ToArray();
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<FloorDto>> GetFloorsAsync(SiteId siteId, CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<FloorDto>>(async (db, token) =>
        {
            var floors = await db.Floors.Where(f => f.SiteId == siteId.Value).OrderBy(f => f.Level).ToListAsync(token).ConfigureAwait(false);
            return floors.Select(ToDto).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<FloorPlanDto?> GetFloorPlanAsync(FloorId floorId, CancellationToken ct = default)
        => _factory.ReadAsync((db, token) => BuildPlanAsync(db, floorId.Value, token), ct);

    /// <inheritdoc />
    /// <remarks>OPT-B1 (ORC-240): una sola consulta, filtrada por la organización activa (<c>ForOrganization</c>).</remarks>
    public async Task<IReadOnlyList<FloorDto>> GetAllFloorsAsync(CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync<IReadOnlyList<FloorDto>>(async (db, token) =>
        {
            var floors = await OrderedFloorsOf(db, scope).ToListAsync(token).ConfigureAwait(false);
            return floors.Select(ToDto).ToArray();
        }, ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    /// <remarks>
    /// OPT-B1 (ORC-240): dos consultas, ambas dentro de la organización activa: (1) las plantas visibles ordenadas (con, si
    /// se pide un rack, la marca de la planta donde está colocado) y (2) el local elegido con sus recuentos. Nunca carga
    /// un plano completo. Un rack o planta de otra organización no se encuentra (se devuelve la primera planta visible).
    /// </remarks>
    public async Task<PlanLocationDto?> LocatePlanAsync(FloorId? floorId, RackId? rackId, CancellationToken ct = default)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync<PlanLocationDto?>(async (db, token) =>
        {
            List<FloorEntity> floors;
            FloorEntity? target = null;
            if (floorId is null && rackId is { } rid)
            {
                var rack = rid.Value;
                var rows = await OrderedFloorsOf(db, scope)
                    .Select(f => new
                    {
                        Floor = f,
                        HasRack = db.Racks.Any(r => r.Id == rack && r.FloorId == f.Id && r.PlanX != null && r.PlanY != null),
                    })
                    .ToListAsync(token).ConfigureAwait(false);
                floors = rows.Select(r => r.Floor).ToList();
                target = rows.FirstOrDefault(r => r.HasRack)?.Floor;
            }
            else
            {
                floors = await OrderedFloorsOf(db, scope).ToListAsync(token).ConfigureAwait(false);
                if (floorId is { } fid)
                {
                    target = floors.FirstOrDefault(f => f.Id == fid.Value);
                }
            }

            target ??= floors.FirstOrDefault();
            if (target is null)
            {
                return null;
            }

            var siteId = target.SiteId;
            var site = await db.Sites.ForOrganization(scope)
                .Where(s => s.Id == siteId)
                .Select(s => new
                {
                    Site = s,
                    FloorCount = db.Floors.Count(f => f.SiteId == s.Id),
                    RackCount = db.Racks.Count(r => r.FloorId != null && r.PlanX != null && r.PlanY != null && r.Floor!.SiteId == s.Id),
                    OutletCount = db.Outlets.Count(o => o.FloorId != null && o.PlanX != null && o.PlanY != null && o.Floor!.SiteId == s.Id),
                })
                .FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (site is null)
            {
                return null;
            }

            var siteFloors = floors.Where(f => f.SiteId == siteId).Select(ToDto).ToArray();
            return new PlanLocationDto(ToDto(target), ToSiteDto(site.Site, site.FloorCount, site.RackCount, site.OutletCount), siteFloors);
        }, ct).ConfigureAwait(false);
    }

    /// <summary>Plantas de la organización ordenadas como los locales (<c>SortOrder</c>) y, en cada local, por nivel.</summary>
    private static IQueryable<FloorEntity> OrderedFloorsOf(RackPulseDbContext db, OrganizationScope scope) =>
        db.Floors.AsNoTracking().ForOrganization(scope)
            .OrderBy(f => f.Site!.SortOrder)
            .ThenBy(f => f.SiteId)
            .ThenBy(f => f.Level);

    /// <summary>Local → DTO con sus recuentos.</summary>
    private static SiteDto ToSiteDto(SiteEntity s, int floorCount, int rackCount, int outletCount, IReadOnlyList<Contracts.Tags.TagRefDto>? tags = null) => new(
        new SiteId(s.Id), s.Name, s.Address, s.City, s.Status, new GeoPoint(s.Latitude, s.Longitude),
        floorCount, rackCount, outletCount, s.Notes,
        new OrganizationId(s.OrganizationId), ResponsiblePersonResolver.Normalize(s.ResponsiblePerson), s.Category, s.HasLocation, tags);

    /// <summary>Construye el plano de una planta en el contexto dado (cinco consultas, sin N+1).</summary>
    /// <param name="db">Contexto.</param>
    /// <param name="floorId">Planta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El plano, o nulo si no existe la planta.</returns>
    internal static async Task<FloorPlanDto?> BuildPlanAsync(RackPulseDbContext db, Guid floorId, CancellationToken ct)
    {
        var floor = await db.Floors.Where(f => f.Id == floorId)
            // ORC-268: el mobiliario viaja en la misma consulta (un solo comando SQL) para no superar el presupuesto de consultas del plano.
            .Select(f => new { Floor = f, SiteName = f.Site!.Name, Furniture = db.Furniture.Where(x => x.FloorId == f.Id).ToList(), Walls = db.FloorPlanWalls.Where(x => x.FloorId == f.Id).ToList() })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (floor is null) return null;

        var rooms = await db.Rooms.Where(r => r.FloorId == floorId).OrderBy(r => r.SortOrder).ToListAsync(ct).ConfigureAwait(false);
        var racks = await db.Racks.Where(r => r.FloorId == floorId && r.PlanX != null && r.PlanY != null).ToListAsync(ct).ConfigureAwait(false);
        var outlets = await db.Outlets
            .Where(o => o.FloorId == floorId && o.PlanX != null && o.PlanY != null)
            .Select(o => new
            {
                o.Id,
                o.Code,
                o.PlanX,
                o.PlanY,
                o.RoomId,
                o.PinAngleDeg,
                EndpointName = db.Connections
                    .Where(c => c.Kind == ConnectionKind.UserDrop && c.FromOutletId == o.Id)
                    .Select(c => c.ToEndpoint!.Name)
                    .FirstOrDefault(),
                EndpointKind = db.Connections
                    .Where(c => c.Kind == ConnectionKind.UserDrop && c.FromOutletId == o.Id)
                    .Select(c => (EndpointKind?)c.ToEndpoint!.Kind)
                    .FirstOrDefault(),
            })
            .ToListAsync(ct).ConfigureAwait(false);
        var runs = await db.CableRuns.Where(r => r.FloorId == floorId).OrderBy(r => r.SortOrder).ToListAsync(ct).ConfigureAwait(false);
        var furniture = floor.Furniture;

        // ORC-218: el tendido se pinta con el tipo/color/estado de la conexión estructurada de su roseta.
        var runOutlets = runs.Where(r => r.ToOutletId != null).Select(r => r.ToOutletId!.Value).Distinct().ToList();
        var cableByOutlet = new Dictionary<Guid, CableVisualDto>();
        if (runOutlets.Count > 0)
        {
            var structured = await db.Connections
                .Where(c => c.Kind == ConnectionKind.StructuredCabling && c.ToOutletId != null && runOutlets.Contains(c.ToOutletId.Value))
                .OrderBy(c => c.Id)
                .Select(c => new { OutletId = c.ToOutletId!.Value, c.Color, c.Status })
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var c in structured)
            {
                cableByOutlet.TryAdd(c.OutletId, new CableVisualDto(TopologyConnectionKind.StructuredCabling, c.Color, ToCableStatus(c.Status)));
            }
        }

        var f = floor.Floor;
        return new FloorPlanDto(
            new FloorId(f.Id),
            floor.SiteName,
            f.Name,
            f.PlanWidthPx,
            f.PlanHeightPx,
            f.PxPerMeter,
            // La sala DEFAULT no tiene contorno: no se pinta y va aparte en DefaultRoomId.
            rooms.Where(r => !r.IsDefault).Select(r => ToDto(r, f.ResponsiblePerson)).ToArray(),
            racks.OrderBy(r => r.Name, StringComparer.Ordinal)
                .Select(r => new RackPlacementDto(new RackId(r.Id), r.Name, new PlanPoint(r.PlanX!.Value, r.PlanY!.Value), r.RotationDeg, r.FootprintWidthPx, r.FootprintDepthPx, r.RoomId is { } rackRoom ? new RoomId(rackRoom) : null))
                .ToArray(),
            outlets.OrderBy(o => o.Code, StringComparer.Ordinal)
                .Select(o => new OutletPlacementDto(new OutletId(o.Id), o.Code, new PlanPoint(o.PlanX!.Value, o.PlanY!.Value), o.RoomId is { } room ? new RoomId(room) : null, o.EndpointName, o.EndpointKind, o.PinAngleDeg))
                .ToArray(),
            runs.Select(r => ToDto(r) with { Cable = r.ToOutletId is { } o ? cableByOutlet.GetValueOrDefault(o) : null }).ToArray(),
            PlanImageOf(f),
            rooms.FirstOrDefault(r => r.IsDefault) is { } defaultRoom ? new RoomId(defaultRoom.Id) : null,
            f.Code, f.Notes, f.PlanOpacity, f.PlanContrast,
            furniture.OrderBy(x => x.ZOrder).ThenBy(x => x.Id).Select(ToDto).ToArray(),
            floor.Walls.OrderBy(x => x.SortOrder).ThenBy(x => x.Id).Select(ToDto).ToArray());
    }

    /// <summary>Mobiliario → DTO (ORC-268).</summary>
    internal static FurnitureDto ToDto(FurnitureEntity x)
        => new(new FurnitureId(x.Id), new FloorId(x.FloorId), x.RoomId is { } r ? new RoomId(r) : null, x.Kind, x.Label,
            new PlanPoint(x.X, x.Y), x.WidthPx, x.DepthPx, x.RotationDeg, x.FlipX, x.FlipY, x.ZOrder, x.IsLocked);

    /// <summary>Pared → DTO (editor de planos v2).</summary>
    internal static FloorPlanWallDto ToDto(FloorPlanWallEntity x)
        => new(new FloorPlanWallId(x.Id), new FloorId(x.FloorId), new PlanPoint(x.X1, x.Y1), new PlanPoint(x.X2, x.Y2),
            x.SweepDeg, x.ThicknessCm, x.HeightM, x.Kind, x.SortOrder, x.Label);

    /// <summary>Planta → DTO.</summary>
    internal static FloorDto ToDto(FloorEntity f)
        => new(new FloorId(f.Id), new SiteId(f.SiteId), f.Name, f.Level, f.PlanWidthPx, f.PlanHeightPx, f.PxPerMeter, PlanImageOf(f),
            ResponsiblePersonResolver.Normalize(f.ResponsiblePerson), f.Code, f.Notes, f.PlanOpacity, f.PlanContrast);

    /// <summary>Plano de fondo de una planta, o nulo.</summary>
    internal static FloorPlanImageDto? PlanImageOf(FloorEntity f)
        => string.IsNullOrWhiteSpace(f.FloorPlanImagePath)
            ? null
            : new FloorPlanImageDto(f.FloorPlanImagePath, f.FloorPlanSourceFileName, f.FloorPlanMediaType, f.FloorPlanWidthPx, f.FloorPlanHeightPx);

    /// <summary>Habitación → DTO, con el responsable efectivo resuelto contra el de su planta (P3 · ORC-228).</summary>
    /// <param name="r">Habitación.</param>
    /// <param name="floorResponsible">Responsable de la planta de la habitación (nulo si no tiene).</param>
    internal static RoomDto ToDto(RoomEntity r, string? floorResponsible)
    {
        var responsible = ResponsiblePersonResolver.Resolve(r.ResponsiblePerson, floorResponsible);
        return new(new RoomId(r.Id), new FloorId(r.FloorId), r.Name, r.Category, PlanGeometry.ToPoints(r.Outline), r.ShapeKind, r.IsDefault,
            responsible.Own, responsible.Effective, r.Code ?? string.Empty, r.Notes ?? string.Empty);
    }

    /// <summary>Estado de conexión persistido → estado del contrato.</summary>
    internal static CableStatus ToCableStatus(ConnectionStatus status) => status switch
    {
        ConnectionStatus.Planned => CableStatus.Planned,
        ConnectionStatus.Faulty => CableStatus.Faulty,
        _ => CableStatus.Active,
    };

    /// <summary>Tendido → DTO.</summary>
    internal static CableRunDto ToDto(CableRunEntity r) => new(
        new CableRunId(r.Id),
        r.FromPortId is { } p ? new PortId(p) : null,
        r.ToOutletId is { } o ? new OutletId(o) : null,
        PlanGeometry.ToPoints(r.Vertices),
        r.FirstBend,
        r.Label,
        r.Category,
        r.ColorTokenKey);
}
