using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Consulta en memoria de locales, plantas y planos sobre <see cref="MockWorkspaceStore"/>.</summary>
public sealed class MockSiteService : ISiteQueryService
{
    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockSiteService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task<IReadOnlyList<SiteDto>> GetSitesAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            IReadOnlyList<SiteDto> result = _store.Sites.Select(s =>
            {
                var floors = _store.Floors.Where(f => f.SiteId == s.Id).Select(f => f.Id).ToHashSet();
                var racks = _store.RackPlacements.Where(kv => floors.Contains(kv.Key)).Sum(kv => kv.Value.Count);
                var outlets = _store.OutletPlacements.Where(kv => floors.Contains(kv.Key)).Sum(kv => kv.Value.Count);
                return new SiteDto(s.Id, s.Name, s.Address, s.City, s.Status, s.Location, floors.Count, racks, outlets, s.Notes);
            }).ToArray();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<FloorDto>> GetFloorsAsync(SiteId siteId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            IReadOnlyList<FloorDto> result = _store.Floors.Where(f => f.SiteId == siteId).OrderBy(f => f.Level).ToArray();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<FloorPlanDto?> GetFloorPlanAsync(FloorId floorId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult(BuildPlan(_store, floorId));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<FloorDto>> GetAllFloorsAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult<IReadOnlyList<FloorDto>>(OrderedFloors(_store));
        }
    }

    /// <inheritdoc />
    /// <remarks>OPT-B1 (ORC-240): misma semántica que SQLite, sin construir ningún plano completo.</remarks>
    public Task<PlanLocationDto?> LocatePlanAsync(FloorId? floorId, RackId? rackId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var floors = OrderedFloors(_store);
            FloorDto? target = null;
            if (floorId is { } fid)
            {
                target = floors.FirstOrDefault(f => f.Id == fid);
            }
            else if (rackId is { } rid)
            {
                target = floors.FirstOrDefault(f =>
                    _store.RackPlacements.TryGetValue(f.Id, out var racks) && racks.Any(r => r.RackId == rid));
            }

            target ??= floors.FirstOrDefault();
            if (target is null)
            {
                return Task.FromResult<PlanLocationDto?>(null);
            }

            var s = _store.Sites.First(x => x.Id == target.SiteId);
            var siteFloors = floors.Where(f => f.SiteId == target.SiteId).ToArray();
            var siteFloorIds = siteFloors.Select(f => f.Id).ToHashSet();
            var rackCount = _store.RackPlacements.Where(kv => siteFloorIds.Contains(kv.Key)).Sum(kv => kv.Value.Count);
            var outletCount = _store.OutletPlacements.Where(kv => siteFloorIds.Contains(kv.Key)).Sum(kv => kv.Value.Count);
            var site = new SiteDto(s.Id, s.Name, s.Address, s.City, s.Status, s.Location, siteFloors.Length, rackCount, outletCount, s.Notes);
            return Task.FromResult<PlanLocationDto?>(new PlanLocationDto(target, site, siteFloors));
        }
    }

    /// <summary>Plantas en el orden de los locales y, en cada local, por nivel. Llamar dentro del cerrojo.</summary>
    private static FloorDto[] OrderedFloors(MockWorkspaceStore store)
    {
        var result = new List<FloorDto>(store.Floors.Count);
        foreach (var site in store.Sites)
        {
            result.AddRange(store.Floors.Where(f => f.SiteId == site.Id).OrderBy(f => f.Level));
        }

        return result.ToArray();
    }

    /// <summary>Construye el plano de una planta. Llamar dentro del cerrojo.</summary>
    internal static FloorPlanDto? BuildPlan(MockWorkspaceStore store, FloorId floorId)
    {
        var floor = store.Floors.FirstOrDefault(f => f.Id == floorId);
        if (floor is null) return null;
        var site = store.Sites.First(s => s.Id == floor.SiteId);
        return new FloorPlanDto(
            floor.Id,
            site.Name,
            floor.Name,
            floor.PlanWidthPx,
            floor.PlanHeightPx,
            floor.PxPerMeter,
            // P3 · ORC-228: cada habitación resuelve su responsable efectivo contra el de la planta.
            store.Rooms.Where(r => r.FloorId == floorId).Select(r => WithResponsible(r, floor.ResponsiblePerson)).ToArray(),
            (store.RackPlacements.GetValueOrDefault(floorId) ?? new List<RackPlacementDto>()).ToArray(),
            (store.OutletPlacements.GetValueOrDefault(floorId) ?? new List<OutletPlacementDto>()).ToArray(),
            (store.CableRuns.GetValueOrDefault(floorId) ?? new List<CableRunDto>()).ToArray());
    }

    /// <summary>Habitación con su responsable propio normalizado y el efectivo (propio o heredado de la planta).</summary>
    internal static RoomDto WithResponsible(RoomDto room, string? floorResponsible)
    {
        var responsible = ResponsiblePersonResolver.Resolve(room.ResponsiblePerson, floorResponsible);
        return room with { ResponsiblePerson = responsible.Own, EffectiveResponsiblePerson = responsible.Effective };
    }
}
