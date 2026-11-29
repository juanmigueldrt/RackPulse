using Microsoft.EntityFrameworkCore;
using RackPulse.Core.Geometry;
using RackPulse.Data.Security;
using RackPulse.Data.Services;

namespace RackPulse.Data.Persistence;

/// <summary>
/// Ajustes de datos idempotentes que acompañan a la migración <c>P1SchemaUpdate</c> en bases que ya existían (o que se
/// importaron sin ellos): sala DEFAULT en cada planta y contraseña demo para los usuarios que no tienen ninguna.
/// Las columnas nuevas ya llevan valores por defecto seguros desde la propia migración.
/// </summary>
public static class P1DataUpgrade
{
    /// <summary>Aplica los ajustes.</summary>
    /// <param name="db">Contexto ya migrado.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Número de filas ajustadas.</returns>
    public static async Task<int> ApplyAsync(RackPulseDbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var rooms = await RoomAssignment.EnsureDefaultRoomsForAllFloorsAsync(db, ct).ConfigureAwait(false);

        var users = await db.Users.Where(u => u.PasswordHash == null).ToListAsync(ct).ConfigureAwait(false);
        foreach (var user in users) user.PasswordHash = LocalPasswordHasher.DemoHashFor(user.Role);

        // La migración deja ShapeKind = 'Rectangle' en las salas existentes: se corrige según su contorno real.
        var shapes = 0;
        var existingRooms = await db.Rooms.Where(r => !r.IsDefault).ToListAsync(ct).ConfigureAwait(false);
        foreach (var room in existingRooms)
        {
            var shape = RoomGeometryHelper.ShapeOf(PlanGeometry.ToPoints(room.Outline));
            if (room.ShapeKind == shape) continue;
            room.ShapeKind = shape;
            shapes++;
        }

        if (users.Count + shapes > 0) await db.SaveChangesAsync(ct).ConfigureAwait(false);
        db.ChangeTracker.Clear();
        return rooms + users.Count + shapes;
    }
}
