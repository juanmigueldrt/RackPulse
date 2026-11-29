using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Geometry;

/// <summary>Recuento de racks y rosetas de una habitación.</summary>
/// <param name="Racks">Racks.</param>
/// <param name="Outlets">Rosetas.</param>
public readonly record struct RoomElementCount(int Racks, int Outlets)
{
    /// <summary>Total de elementos.</summary>
    public int Total => Racks + Outlets;
}

/// <summary>
/// Ocupación de las habitaciones de un plano (P1 · ORC-212): cuántos racks y rosetas tiene asignados cada sala (incluida la
/// sala lógica <c>DEFAULT</c>) y cuáles han quedado desfasados respecto a su posición tras crear, mover, redimensionar o
/// borrar salas. Sigue el mismo criterio que <c>ReassignRoomElementsAsync(StaleOnly)</c> del backend: un elemento está
/// desfasado si no tiene sala, si apunta a una sala que ya no lo contiene o si está en <c>DEFAULT</c> (o en una sala que
/// ya no existe) pero ahora cae dentro de una sala dibujada.
/// </summary>
public sealed class RoomOccupancy
{
    private readonly Dictionary<RoomId, RoomElementCount> _counts;

    private RoomOccupancy(Dictionary<RoomId, RoomElementCount> counts, RoomElementCount unassigned, IReadOnlyList<RackId> staleRacks, IReadOnlyList<OutletId> staleOutlets, RoomId? defaultRoomId)
    {
        _counts = counts;
        Unassigned = unassigned;
        StaleRacks = staleRacks;
        StaleOutlets = staleOutlets;
        DefaultRoomId = defaultRoomId;
    }

    /// <summary>Sala DEFAULT del plano, o nulo.</summary>
    public RoomId? DefaultRoomId { get; }

    /// <summary>Elementos sin sala asignada (se muestran con la sala DEFAULT).</summary>
    public RoomElementCount Unassigned { get; }

    /// <summary>Racks cuya sala no corresponde a su posición.</summary>
    public IReadOnlyList<RackId> StaleRacks { get; }

    /// <summary>Rosetas cuya sala no corresponde a su posición.</summary>
    public IReadOnlyList<OutletId> StaleOutlets { get; }

    /// <summary>Indica si hay elementos desfasados.</summary>
    public bool HasStale => StaleRacks.Count + StaleOutlets.Count > 0;

    /// <summary>Recuento de una habitación (cero si no tiene nada).</summary>
    /// <param name="roomId">Habitación.</param>
    /// <returns>Recuento.</returns>
    public RoomElementCount CountOf(RoomId roomId) => _counts.TryGetValue(roomId, out var c) ? c : default;

    /// <summary>Recuento de la sala DEFAULT, sumando los elementos sin sala.</summary>
    public RoomElementCount DefaultCount
    {
        get
        {
            var d = DefaultRoomId is { } id ? CountOf(id) : default;
            return new RoomElementCount(d.Racks + Unassigned.Racks, d.Outlets + Unassigned.Outlets);
        }
    }

    /// <summary>Texto «2 racks y 3 rosetas» de los elementos desfasados (vacío si no hay).</summary>
    public string StaleSummary => Describe(StaleRacks.Count, StaleOutlets.Count);

    /// <summary>«2 racks y 3 rosetas», «1 rack», «4 rosetas»…</summary>
    /// <param name="racks">Racks.</param>
    /// <param name="outlets">Rosetas.</param>
    /// <returns>Texto.</returns>
    public static string Describe(int racks, int outlets)
    {
        var parts = new List<string>(2);
        if (racks > 0) parts.Add($"{racks} {(racks == 1 ? "rack" : "racks")}");
        if (outlets > 0) parts.Add($"{outlets} {(outlets == 1 ? "roseta" : "rosetas")}");
        return string.Join(" y ", parts);
    }

    /// <summary>Calcula la ocupación de un plano.</summary>
    /// <param name="plan">Plano (sus <see cref="FloorPlanDto.Rooms"/> no incluyen la sala DEFAULT).</param>
    /// <returns>Ocupación.</returns>
    public static RoomOccupancy Compute(FloorPlanDto plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var rooms = plan.Rooms.Where(r => !r.IsDefault).ToArray();
        var byId = rooms.ToDictionary(r => r.Id);
        var counts = new Dictionary<RoomId, RoomElementCount>();
        int unassignedRacks = 0, unassignedOutlets = 0;
        var staleRacks = new List<RackId>();
        var staleOutlets = new List<OutletId>();

        foreach (var rack in plan.Racks)
        {
            if (rack.RoomId is { } assigned)
            {
                Add(counts, assigned, racks: 1);
            }
            else
            {
                unassignedRacks++;
            }

            // Sin sala DEFAULT (datos simulados) el rack no trae sala: no se marca como desfasado.
            if (plan.DefaultRoomId is not null && IsStale(rack.RoomId, rack.Position, rooms, byId, plan.DefaultRoomId))
            {
                staleRacks.Add(rack.RackId);
            }
        }

        foreach (var outlet in plan.Outlets)
        {
            if (outlet.RoomId is { } assigned)
            {
                Add(counts, assigned, outlets: 1);
            }
            else
            {
                unassignedOutlets++;
            }

            if (plan.DefaultRoomId is not null && IsStale(outlet.RoomId, outlet.Position, rooms, byId, plan.DefaultRoomId))
            {
                staleOutlets.Add(outlet.OutletId);
            }
        }

        return new RoomOccupancy(counts, new RoomElementCount(unassignedRacks, unassignedOutlets), staleRacks, staleOutlets, plan.DefaultRoomId);
    }

    /// <summary>Sala que le corresponde a un punto: la primera que lo contiene o la DEFAULT.</summary>
    /// <param name="plan">Plano.</param>
    /// <param name="point">Punto.</param>
    /// <returns>La sala, o nulo si no hay sala DEFAULT ni ninguna lo contiene.</returns>
    public static RoomId? ExpectedRoom(FloorPlanDto plan, PlanPoint point)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return RoomGeometryHelper.FindContainingRoom(plan.Rooms, point) is { IsDefault: false } room ? room.Id : plan.DefaultRoomId;
    }

    private static bool IsStale(RoomId? assigned, PlanPoint position, IReadOnlyList<RoomDto> rooms, IReadOnlyDictionary<RoomId, RoomDto> byId, RoomId? defaultRoomId)
    {
        if (assigned is not { } current) return true;
        if (byId.TryGetValue(current, out var room))
        {
            // Sigue dentro de su sala (aunque otra solape): correcto.
            return !RoomGeometryHelper.PointInPolygon(room.Outline, position);
        }

        // En DEFAULT (o en una sala que ya no existe): desfasado si ahora cae en alguna sala, o si la sala no existe.
        var expected = RoomGeometryHelper.FindContainingRoom(rooms, position) is { IsDefault: false } inside ? inside.Id : defaultRoomId;
        return expected != current;
    }

    private static void Add(Dictionary<RoomId, RoomElementCount> counts, RoomId id, int racks = 0, int outlets = 0)
    {
        var c = counts.TryGetValue(id, out var existing) ? existing : default;
        counts[id] = new RoomElementCount(c.Racks + racks, c.Outlets + outlets);
    }
}
