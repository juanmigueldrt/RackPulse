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
    /// <remarks>
    /// OPT-B2 · B9: salas, racks y rosetas se leen <b>sin seguimiento</b> (proyección escalar para racks/rosetas) y solo se
    /// cargan con seguimiento los racks/rosetas cuyo <c>RoomId</c> cambia. Para no perder cambios pendientes del llamador,
    /// cualquier entidad ya seguida por el contexto tiene prioridad sobre la copia leída de la base de datos (mismo
    /// comportamiento que la consulta con seguimiento anterior, que resolvía a la instancia seguida).
    /// </remarks>
    public static async Task<RoomReassignmentDto> ReassignAsync(RackPulseDbContext db, Guid floorId, RoomReassignMode mode, CancellationToken ct)
    {
        var (defaultRoom, _) = await EnsureDefaultRoomAsync(db, floorId, ct).ConfigureAwait(false);

        // Salas: las seguidas (no borradas) de la planta + las de la BD que el contexto no sigue (sin seguimiento: solo se leen).
        var trackedRoomIds = db.ChangeTracker.Entries<RoomEntity>().Select(e => e.Entity.Id).ToHashSet();
        var stored = await db.Rooms.AsNoTracking().Where(r => r.FloorId == floorId).ToListAsync(ct).ConfigureAwait(false);
        var rooms = db.Rooms.Local.Where(r => r.FloorId == floorId)
            .Concat(stored.Where(r => !trackedRoomIds.Contains(r.Id)))
            .OrderBy(r => r.IsDefault).ThenBy(r => r.SortOrder).ToList();
        var byId = rooms.ToDictionary(r => r.Id);

        Guid Target(Guid? current, double x, double y)
        {
            if (mode == RoomReassignMode.StaleOnly && current is { } c && byId.TryGetValue(c, out var cur) && !cur.IsDefault
                && RoomGeometryHelper.PointInPolygon(PlanGeometry.ToPoints(cur.Outline), new PlanPoint(x, y)))
                return c;
            return RoomFor(rooms, x, y)?.Id ?? defaultRoom.Id;
        }

        // Racks: lectura escalar sin seguimiento; solo los que cambian de sala se cargan con seguimiento.
        var rackRows = await db.Racks.AsNoTracking()
            .Where(r => r.FloorId == floorId && r.PlanX != null && r.PlanY != null)
            .Select(r => new PlacedRow(r.Id, r.RoomId, r.PlanX!.Value, r.PlanY!.Value))
            .ToListAsync(ct).ConfigureAwait(false);
        var trackedRacks = db.ChangeTracker.Entries<RackEntity>().ToDictionary(e => e.Entity.Id, e => e.Entity);
        var rackTargets = new Dictionary<Guid, Guid>();
        foreach (var row in rackRows)
        {
            var (roomId, x, y) = trackedRacks.TryGetValue(row.Id, out var t)
                ? (t.RoomId, t.PlanX, t.PlanY)
                : (row.RoomId, (double?)row.X, (double?)row.Y);
            if (x is not { } px || y is not { } py) continue;
            var target = Target(roomId, px, py);
            if (roomId != target) rackTargets[row.Id] = target;
        }
        foreach (var rack in await LoadTrackedAsync(db.Racks, trackedRacks, rackTargets.Keys, ct).ConfigureAwait(false))
            rack.RoomId = rackTargets[rack.Id];

        // Rosetas: igual que los racks.
        var outletRows = await db.Outlets.AsNoTracking()
            .Where(o => o.FloorId == floorId && o.PlanX != null && o.PlanY != null)
            .Select(o => new PlacedRow(o.Id, o.RoomId, o.PlanX!.Value, o.PlanY!.Value))
            .ToListAsync(ct).ConfigureAwait(false);
        var trackedOutlets = db.ChangeTracker.Entries<OutletEntity>().ToDictionary(e => e.Entity.Id, e => e.Entity);
        var outletTargets = new Dictionary<Guid, Guid>();
        var changedOutlets = new List<Guid>();
        foreach (var row in outletRows)
        {
            var (roomId, x, y) = trackedOutlets.TryGetValue(row.Id, out var t)
                ? (t.RoomId, t.PlanX, t.PlanY)
                : (row.RoomId, (double?)row.X, (double?)row.Y);
            if (x is not { } px || y is not { } py) continue;
            var target = Target(roomId, px, py);
            if (roomId == target) continue;
            outletTargets[row.Id] = target;
            changedOutlets.Add(row.Id);
        }
        foreach (var outlet in await LoadTrackedAsync(db.Outlets, trackedOutlets, outletTargets.Keys, ct).ConfigureAwait(false))
            outlet.RoomId = outletTargets[outlet.Id];

        // ORC-268: el mobiliario también sigue a su sala por el centro (sin tocar si no cambia).
        var furnitureRows = await db.Furniture.AsNoTracking()
            .Where(x => x.FloorId == floorId)
            .Select(x => new PlacedRow(x.Id, x.RoomId, x.X, x.Y))
            .ToListAsync(ct).ConfigureAwait(false);
        var trackedFurniture = db.ChangeTracker.Entries<FurnitureEntity>().ToDictionary(e => e.Entity.Id, e => e.Entity);
        var furnitureTargets = new Dictionary<Guid, Guid>();
        foreach (var row in furnitureRows)
        {
            var (roomId, x, y) = trackedFurniture.TryGetValue(row.Id, out var t)
                ? (t.RoomId, t.X, t.Y)
                : (row.RoomId, row.X, row.Y);
            var target = Target(roomId, x, y);
            if (roomId != target) furnitureTargets[row.Id] = target;
        }
        foreach (var item in await LoadTrackedAsync(db.Furniture, trackedFurniture, furnitureTargets.Keys, ct).ConfigureAwait(false))
            item.RoomId = furnitureTargets[item.Id];

        var endpoints = changedOutlets.Count == 0 ? 0 : await db.Connections
            .CountAsync(c => c.Kind == ConnectionKind.UserDrop && c.FromOutletId != null && changedOutlets.Contains(c.FromOutletId.Value), ct)
            .ConfigureAwait(false);
        return new RoomReassignmentDto(new FloorId(floorId), new RoomId(defaultRoom.Id), rackTargets.Count, changedOutlets.Count, endpoints);
    }

    /// <summary>
    /// Entidades seguidas para los <paramref name="ids"/> indicados: las que el contexto ya sigue y, para el resto, una
    /// única consulta con seguimiento (solo cuando hay algo que modificar).
    /// </summary>
    private static async Task<List<T>> LoadTrackedAsync<T>(DbSet<T> set, IReadOnlyDictionary<Guid, T> tracked, IEnumerable<Guid> ids, CancellationToken ct)
        where T : class
    {
        var result = new List<T>();
        var missing = new List<Guid>();
        foreach (var id in ids)
        {
            if (tracked.TryGetValue(id, out var entity)) result.Add(entity);
            else missing.Add(id);
        }

        if (missing.Count > 0)
        {
            result.AddRange(await set.Where(e => missing.Contains(EF.Property<Guid>(e, "Id"))).ToListAsync(ct).ConfigureAwait(false));
        }

        return result;
    }

    /// <summary>Lectura escalar de un elemento colocado (rack o roseta).</summary>
    private sealed record PlacedRow(Guid Id, Guid? RoomId, double X, double Y);
}
