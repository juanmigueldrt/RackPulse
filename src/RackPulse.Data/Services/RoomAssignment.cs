using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Geometry;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary>
/// Sala DEFAULT por planta y reasignación de racks/rosetas a habitaciones por geometría (P1 · ORC-212).
/// Todo trabaja sobre el contexto del llamador sin guardar, para ir en la misma unidad de trabajo que el cambio.
/// </summary>
internal static class RoomAssignment
{
    /// <summary>Nombre de la sala DEFAULT.</summary>
    public const string DefaultRoomName = "DEFAULT";

    /// <summary>Categoría de la sala DEFAULT.</summary>
    public const string DefaultRoomCategory = "Sin asignar";

    /// <summary>Crea (sin añadir) la sala DEFAULT de una planta.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="sortOrder">Orden (detrás de las demás).</param>
    /// <param name="id">Identificador, o nulo para uno nuevo.</param>
    /// <param name="name">Nombre, o nulo para <see cref="DefaultRoomName"/>.</param>
    /// <returns>La entidad.</returns>
    public static RoomEntity NewDefaultRoom(Guid floorId, int sortOrder, Guid? id = null, string? name = null) => new()
    {
        Id = id ?? Guid.NewGuid(),
        FloorId = floorId,
        Name = name ?? DefaultRoomName,
        Category = DefaultRoomCategory,
        Outline = new(),
        ShapeKind = RoomShapeKind.Polygon,
        IsDefault = true,
        SortOrder = sortOrder,
    };

    /// <summary>Devuelve la sala DEFAULT de la planta, añadiéndola al contexto (sin guardar) si no existe.</summary>
    /// <param name="db">Contexto.</param>
    /// <param name="floorId">Planta.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La sala (seguida por el contexto) y si se ha creado.</returns>
    public static async Task<(RoomEntity Room, bool Created)> EnsureDefaultRoomAsync(RackPulseDbContext db, Guid floorId, CancellationToken ct)
    {
        var local = db.Rooms.Local.FirstOrDefault(r => r.FloorId == floorId && r.IsDefault);
        if (local is not null) return (local, false);
        var existing = await db.Rooms.FirstOrDefaultAsync(r => r.FloorId == floorId && r.IsDefault, ct).ConfigureAwait(false);
        if (existing is not null) return (existing, false);

        var names = await db.Rooms.Where(r => r.FloorId == floorId).Select(r => r.Name).ToListAsync(ct).ConfigureAwait(false);
        var name = DefaultRoomName;
        for (var i = 2; names.Contains(name, StringComparer.Ordinal); i++) name = $"{DefaultRoomName}-{i}";
        var order = await db.Rooms.Where(r => r.FloorId == floorId).Select(r => (int?)r.SortOrder).MaxAsync(ct).ConfigureAwait(false) ?? -1;
        var room = NewDefaultRoom(floorId, order + 1, name: name);
        db.Rooms.Add(room);
        return (room, true);
    }

    /// <summary>Garantiza la sala DEFAULT en todas las plantas (arranque/actualización de bases existentes). Guarda.</summary>
    /// <param name="db">Contexto.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Número de salas creadas.</returns>
    public static async Task<int> EnsureDefaultRoomsForAllFloorsAsync(RackPulseDbContext db, CancellationToken ct)
    {
        var floors = await db.Floors.Where(f => !db.Rooms.Any(r => r.FloorId == f.Id && r.IsDefault)).Select(f => f.Id).ToListAsync(ct).ConfigureAwait(false);
        foreach (var floor in floors) await EnsureDefaultRoomAsync(db, floor, ct).ConfigureAwait(false);
        if (floors.Count > 0) await db.SaveChangesAsync(ct).ConfigureAwait(false);
        return floors.Count;
    }

    /// <summary>Habitación de un punto: la primera no DEFAULT que lo contiene o, si ninguna, la DEFAULT.</summary>
    /// <param name="rooms">Habitaciones de la planta en orden.</param>
    /// <param name="x">X (px).</param>
    /// <param name="y">Y (px).</param>
    /// <returns>La habitación, o nulo si no hay ninguna.</returns>
    public static RoomEntity? RoomFor(IEnumerable<RoomEntity> rooms, double x, double y)
        => RoomGeometryHelper.FindContainingRoom(rooms, r => PlanGeometry.ToPoints(r.Outline), r => r.IsDefault, new PlanPoint(x, y));

    /// <summary>
    /// Habitación de un punto de la planta: la primera no DEFAULT que lo contiene o, si ninguna, la sala DEFAULT (creándola
    /// en el contexto, sin guardar, si aún no existía). Así ningún elemento colocado queda con <c>RoomId</c> nulo.
    /// </summary>
    /// <param name="db">Contexto.</param>
    /// <param name="rooms">Habitaciones de la planta en orden.</param>
    /// <param name="floorId">Planta.</param>
    /// <param name="x">X (px).</param>
    /// <param name="y">Y (px).</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Identificador de la habitación.</returns>
    public static async Task<Guid> RoomOrDefaultAsync(RackPulseDbContext db, IEnumerable<RoomEntity> rooms, Guid floorId, double x, double y, CancellationToken ct)
    {
        if (RoomFor(rooms, x, y) is { } room) return room.Id;
        var (defaultRoom, _) = await EnsureDefaultRoomAsync(db, floorId, ct).ConfigureAwait(false);
        return defaultRoom.Id;
    }

    /// <summary>Reasigna racks y rosetas colocados en la planta (sin guardar).</summary>
    /// <param name="db">Contexto.</param>
    /// <param name="floorId">Planta.</param>
    /// <param name="mode">Modo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Recuento.</returns>
    public static async Task<RoomReassignmentDto> ReassignAsync(RackPulseDbContext db, Guid floorId, RoomReassignMode mode, CancellationToken ct)
    {
        var (defaultRoom, _) = await EnsureDefaultRoomAsync(db, floorId, ct).ConfigureAwait(false);
        var stored = await db.Rooms.Where(r => r.FloorId == floorId).ToListAsync(ct).ConfigureAwait(false);
        var rooms = stored.Union(db.Rooms.Local.Where(r => r.FloorId == floorId)).Distinct().OrderBy(r => r.IsDefault).ThenBy(r => r.SortOrder).ToList();
        var byId = rooms.ToDictionary(r => r.Id);

        Guid Target(Guid? current, double x, double y)
        {
            if (mode == RoomReassignMode.StaleOnly && current is { } c && byId.TryGetValue(c, out var cur) && !cur.IsDefault
                && RoomGeometryHelper.PointInPolygon(PlanGeometry.ToPoints(cur.Outline), new PlanPoint(x, y)))
                return c;
            return RoomFor(rooms, x, y)?.Id ?? defaultRoom.Id;
        }

        var racksChanged = 0;
        var racks = await db.Racks.Where(r => r.FloorId == floorId && r.PlanX != null && r.PlanY != null).ToListAsync(ct).ConfigureAwait(false);
        foreach (var rack in racks)
        {
            var target = Target(rack.RoomId, rack.PlanX!.Value, rack.PlanY!.Value);
            if (rack.RoomId == target) continue;
            rack.RoomId = target;
            racksChanged++;
        }

        var changedOutlets = new List<Guid>();
        var outlets = await db.Outlets.Where(o => o.FloorId == floorId && o.PlanX != null && o.PlanY != null).ToListAsync(ct).ConfigureAwait(false);
        foreach (var outlet in outlets)
        {
            var target = Target(outlet.RoomId, outlet.PlanX!.Value, outlet.PlanY!.Value);
            if (outlet.RoomId == target) continue;
            outlet.RoomId = target;
            changedOutlets.Add(outlet.Id);
        }

        var endpoints = changedOutlets.Count == 0 ? 0 : await db.Connections
            .CountAsync(c => c.Kind == ConnectionKind.UserDrop && c.FromOutletId != null && changedOutlets.Contains(c.FromOutletId.Value), ct)
            .ConfigureAwait(false);
        return new RoomReassignmentDto(new FloorId(floorId), new RoomId(defaultRoom.Id), racksChanged, changedOutlets.Count, endpoints);
    }
}
