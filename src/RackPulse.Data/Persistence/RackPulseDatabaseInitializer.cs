using Microsoft.EntityFrameworkCore;
using RackPulse.Data.Seeding;

namespace RackPulse.Data.Persistence;

/// <summary>Aplica las migraciones pendientes y la semilla demo idempotente.</summary>
public static class RackPulseDatabaseInitializer
{
    /// <summary>Migra la base (<see cref="RelationalDatabaseFacadeExtensions.MigrateAsync"/>) y siembra si está vacía.</summary>
    /// <param name="db">Contexto.</param>
    /// <param name="seeder">Sembrador, o nulo para usar <see cref="RackPulseDbSeeder"/> por defecto.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si se insertó la semilla en esta llamada.</returns>
    public static async Task<bool> MigrateAndSeedAsync(RackPulseDbContext db, IRackPulseDbSeeder? seeder = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        await db.Database.MigrateAsync(ct).ConfigureAwait(false);
        var seeded = await (seeder ?? new RackPulseDbSeeder()).SeedAsync(db, ct).ConfigureAwait(false);
        // P1: sala DEFAULT por planta y contraseñas demo en bases que ya existían (idempotente).
        await P1DataUpgrade.ApplyAsync(db, ct).ConfigureAwait(false);
        // P3: organización por defecto, backfill de OrganizationId y reglas de nombres por defecto (idempotente).
        await P3DataUpgrade.ApplyAsync(db, ct).ConfigureAwait(false);
        // UX · ORC-235: semilla demo MapLibre intacta → OpenStreetMap Raster (respeta configuraciones personalizadas).
        await UxDataUpgrade.ApplyAsync(db, ct).ConfigureAwait(false);
        // ORC-271: estado de puerto documentado (Incompleto/Planificado/Averiado); recalculado único protegido por marca.
        await Orc271PortStatesUpgrade.ApplyAsync(db, ct).ConfigureAwait(false);
        return seeded;
    }
}
