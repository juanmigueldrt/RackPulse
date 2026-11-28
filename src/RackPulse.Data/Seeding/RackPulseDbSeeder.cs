using Microsoft.EntityFrameworkCore;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Seeding;

/// <summary>Sembrador de la base de datos de RackPulse.</summary>
public interface IRackPulseDbSeeder
{
    /// <summary>Inserta el conjunto demo si la base no se ha sembrado nunca y está vacía.</summary>
    /// <param name="db">Contexto ya migrado.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si se insertaron datos en esta llamada.</returns>
    Task<bool> SeedAsync(RackPulseDbContext db, CancellationToken ct = default);
}

/// <summary>Opciones de la semilla demo.</summary>
public sealed class RackPulseSeedOptions
{
    /// <summary>Variable de entorno del mock que activa RACK-PERF-42U.</summary>
    public const string PerfRackVariable = "RACKPULSE_PERF";

    /// <summary>
    /// Incluir el rack denso RACK-PERF-42U (16 switches + 16 paneles + 2 routers, 1.616 puertos).
    /// Nulo = mismo criterio que el mock: solo si <c>RACKPULSE_PERF=1</c>.
    /// </summary>
    public bool? IncludePerfRack { get; init; }

    internal bool ResolveIncludePerfRack()
        => IncludePerfRack ?? string.Equals(Environment.GetEnvironmentVariable(PerfRackVariable), "1", StringComparison.Ordinal);
}

/// <summary>
/// Inserta el conjunto de datos equivalente al mock de la Fase 1 (mismos GUID, nombres, estados de puerto,
/// conexiones que producen los 8 casos de traza y datos de los 10 módulos).
/// Es idempotente: deja una marca en <c>SeedHistory</c> y nunca inserta si ya hay racks, locales, usuarios o
/// redes (aunque procedan de una importación), así que no duplica ni pisa cambios del usuario.
/// </summary>
public sealed class RackPulseDbSeeder : IRackPulseDbSeeder
{
    /// <summary>Clave de la marca de la semilla demo de la Fase 1.</summary>
    public const string Phase1DemoSeedId = "phase1-demo";

    private readonly RackPulseSeedOptions _options;

    /// <summary>Crea el sembrador.</summary>
    /// <param name="options">Opciones, o nulo para las de por defecto.</param>
    public RackPulseDbSeeder(RackPulseSeedOptions? options = null) => _options = options ?? new RackPulseSeedOptions();

    /// <inheritdoc />
    public async Task<bool> SeedAsync(RackPulseDbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);

        if (await db.SeedHistory.AnyAsync(s => s.Id == Phase1DemoSeedId, ct).ConfigureAwait(false)) return false;

        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);

        var hasUserData = await db.Racks.AnyAsync(ct).ConfigureAwait(false)
            || await db.Sites.AnyAsync(ct).ConfigureAwait(false)
            || await db.Users.AnyAsync(ct).ConfigureAwait(false)
            || await db.Networks.AnyAsync(ct).ConfigureAwait(false);

        var seeded = false;
        if (!hasUserData)
        {
            var dataset = Phase1DemoDataset.Build(_options.ResolveIncludePerfRack());
            Insert(db, dataset);
            if (!await db.AppSettings.AnyAsync(ct).ConfigureAwait(false))
            {
                db.AppSettings.Add(dataset.Settings);
            }
            seeded = true;
        }

        // La marca se guarda también cuando ya había datos: la semilla demo nunca vuelve a aplicarse.
        db.SeedHistory.Add(new SeedHistoryEntity { Id = Phase1DemoSeedId, AppliedAt = DateTimeOffset.UtcNow });

        var autoDetect = db.ChangeTracker.AutoDetectChangesEnabled;
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        }
        await tx.CommitAsync(ct).ConfigureAwait(false);
        db.ChangeTracker.Clear();
        return seeded;
    }

    private static void Insert(RackPulseDbContext db, Phase1DemoDataset d)
    {
        // Orden por dependencias (EF también lo ordena; así queda explícito).
        db.Sites.AddRange(d.Sites);
        db.Floors.AddRange(d.Floors);
        db.Rooms.AddRange(d.Rooms);
        db.DeviceTemplates.AddRange(d.Templates);
        db.TemplatePorts.AddRange(d.TemplatePorts);
        db.Racks.AddRange(d.Racks);
        db.Devices.AddRange(d.Devices);
        db.Ports.AddRange(d.Ports);
        db.Outlets.AddRange(d.Outlets);
        db.Endpoints.AddRange(d.Endpoints);
        db.Connections.AddRange(d.Connections);
        db.CableRuns.AddRange(d.CableRuns);
        db.Networks.AddRange(d.Networks);
        db.Wlans.AddRange(d.Wlans);
        db.PortAssignments.AddRange(d.PortAssignments);
        db.Roles.AddRange(d.Roles);
        db.Users.AddRange(d.Users);
        db.Projects.AddRange(d.Projects);
        db.ProjectSites.AddRange(d.ProjectSites);
        db.ProjectRacks.AddRange(d.ProjectRacks);
        db.Plans.AddRange(d.Plans);
        db.Customers.AddRange(d.Customers);
        db.Subscriptions.AddRange(d.Subscriptions);
        db.Invoices.AddRange(d.Invoices);
        db.ActivityEntries.AddRange(d.Activity);
    }
}
