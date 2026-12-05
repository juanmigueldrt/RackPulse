using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.Traceability;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary>
/// <see cref="IDataExchangeService"/> sobre SQLite: exporta todas las tablas de negocio a JSON y las restaura en una
/// única transacción (sustitución completa). Solo usa el flujo recibido; nunca escribe archivos por su cuenta.
/// </summary>
/// <remarks>
/// Formato <c>rackpulse-sqlite</c> versión <see cref="Snapshot.CurrentVersion"/> (filas de entidad, con puertos traseros,
/// conexiones y tendidos). Las exportaciones v1 de la maqueta en memoria de la Fase 1 no se importan: no contienen
/// las conexiones físicas que necesita el grafo de trazabilidad.
/// </remarks>
public sealed class SqliteDataExchangeService : IDataExchangeService
{
    private const string Format = "rackpulse-sqlite";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
    };

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly ITraceabilityGraphService _graph;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="graph">Motor de trazabilidad (se invalida tras importar).</param>
    /// <param name="permissions">Permisos en cascada (P1 · ORC-210); nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual.</param>
    public SqliteDataExchangeService(IDbContextFactory<RackPulseDbContext> factory, ITraceabilityGraphService graph, IPermissionService? permissions = null, ICurrentUserService? session = null)
    {
        _gate = new PermissionGate(permissions, session);
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
    }

    /// <inheritdoc />
    public async Task<ExportSummaryDto> ExportAsync(Stream destination, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        await _gate.ThrowIfDeniedAsync(Permission.ImportExport, "exportar los datos", ct, ResourceScopeTarget.Organization).ConfigureAwait(false);
        var snapshot = await _factory.ReadAsync(CaptureAsync, ct).ConfigureAwait(false);
        var summary = Summarize(snapshot);
        await JsonSerializer.SerializeAsync(destination, snapshot, JsonOptions, ct).ConfigureAwait(false);
        await destination.FlushAsync(ct).ConfigureAwait(false);
        await _factory.WriteAsync(async (db, token) =>
        {
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                $"Exportación JSON: {summary.Sites} locales, {summary.Racks} racks, {summary.Ports} puertos, {summary.CableRuns} cables",
                "Configuración · Importar y Exportar", ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        return summary;
    }

    /// <inheritdoc />
    public async Task<ExportSummaryDto> ImportAsync(Stream source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        await _gate.ThrowIfDeniedAsync(Permission.ImportExport, "importar datos", ct, ResourceScopeTarget.Organization).ConfigureAwait(false);
        Snapshot? snapshot;
        try
        {
            snapshot = await JsonSerializer.DeserializeAsync<Snapshot>(source, JsonOptions, ct).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("El archivo no es una exportación válida de RackPulse.", ex);
        }
        if (snapshot is null || snapshot.Format != Format || snapshot.Version != Snapshot.CurrentVersion)
        {
            throw new InvalidDataException("El archivo no es una exportación compatible de RackPulse.");
        }

        var summary = Summarize(snapshot);
        await _factory.WriteAsync(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
            await ClearAsync(db, token).ConfigureAwait(false);
            Restore(db, snapshot);
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Settings,
                $"Importación JSON: {summary.Sites} locales, {summary.Racks} racks, {summary.Ports} puertos, {summary.CableRuns} cables",
                "Configuración · Importar y Exportar", ct: token).ConfigureAwait(false);
            db.ChangeTracker.DetectChanges();
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            // ORC-271: el estado del puerto es documentado; un JSON antiguo con «Down» se acepta tal cual y se recalcula.
            db.ChangeTracker.Clear();
            db.ChangeTracker.AutoDetectChangesEnabled = true;
            await PortStateSynchronizer.RecomputeAsync(db, await db.Ports.AsNoTracking().Select(p => p.Id).ToListAsync(token).ConfigureAwait(false), [], token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            await tx.CommitAsync(token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);

        _graph.Invalidate();
        return summary with { Timestamp = DateTimeOffset.Now };
    }

    private static async Task<Snapshot> CaptureAsync(RackPulseDbContext db, CancellationToken ct) => new(
        Format,
        Snapshot.CurrentVersion,
        DateTimeOffset.Now,
        await db.Sites.ToListAsync(ct).ConfigureAwait(false),
        await db.Floors.ToListAsync(ct).ConfigureAwait(false),
        await db.Rooms.ToListAsync(ct).ConfigureAwait(false),
        await db.DeviceTemplates.ToListAsync(ct).ConfigureAwait(false),
        await db.TemplatePorts.ToListAsync(ct).ConfigureAwait(false),
        await db.Racks.ToListAsync(ct).ConfigureAwait(false),
        await db.Devices.ToListAsync(ct).ConfigureAwait(false),
        await db.Ports.ToListAsync(ct).ConfigureAwait(false),
        await db.Outlets.ToListAsync(ct).ConfigureAwait(false),
        await db.Endpoints.ToListAsync(ct).ConfigureAwait(false),
        await db.Connections.ToListAsync(ct).ConfigureAwait(false),
        await db.CableRuns.ToListAsync(ct).ConfigureAwait(false),
        await db.Networks.ToListAsync(ct).ConfigureAwait(false),
        await db.Wlans.ToListAsync(ct).ConfigureAwait(false),
        await db.PortAssignments.ToListAsync(ct).ConfigureAwait(false),
        await db.Roles.ToListAsync(ct).ConfigureAwait(false),
        await db.Users.ToListAsync(ct).ConfigureAwait(false),
        await db.Projects.ToListAsync(ct).ConfigureAwait(false),
        await db.ProjectSites.ToListAsync(ct).ConfigureAwait(false),
        await db.ProjectRacks.ToListAsync(ct).ConfigureAwait(false),
        await db.Plans.ToListAsync(ct).ConfigureAwait(false),
        await db.Customers.ToListAsync(ct).ConfigureAwait(false),
        await db.Subscriptions.ToListAsync(ct).ConfigureAwait(false),
        await db.Invoices.ToListAsync(ct).ConfigureAwait(false),
        await db.ActivityEntries.ToListAsync(ct).ConfigureAwait(false),
        await db.AppSettings.FirstOrDefaultAsync(ct).ConfigureAwait(false));

    /// <summary>Vacía las tablas de negocio de hijas a padres (SeedHistory se conserva: la semilla demo no vuelve).</summary>
    private static async Task ClearAsync(RackPulseDbContext db, CancellationToken ct)
    {
        await db.ActivityEntries.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Invoices.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Subscriptions.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Customers.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Plans.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.ProjectRacks.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.ProjectSites.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Projects.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Users.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Roles.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.PortAssignments.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Wlans.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Networks.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.CableRuns.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Connections.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Endpoints.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Outlets.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Ports.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Devices.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Racks.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.TemplatePorts.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.DeviceTemplates.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Rooms.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Floors.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Sites.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.AppSettings.ExecuteDeleteAsync(ct).ConfigureAwait(false);
    }

    private static void Restore(RackPulseDbContext db, Snapshot s)
    {
        db.Sites.AddRange(Detach(s.Sites, x => x.Floors = new()));
        db.Floors.AddRange(Detach(s.Floors, x => { x.Site = null; x.Rooms = new(); }));
        db.Rooms.AddRange(Detach(s.Rooms, x => x.Floor = null));
        db.DeviceTemplates.AddRange(Detach(s.DeviceTemplates, x => x.Ports = new()));
        db.TemplatePorts.AddRange(Detach(s.TemplatePorts, x => x.Template = null));
        db.Racks.AddRange(Detach(s.Racks, x => { x.Floor = null; x.Devices = new(); }));
        db.Devices.AddRange(Detach(s.Devices, x => { x.Rack = null; x.Template = null; x.Ports = new(); }));
        db.Ports.AddRange(Detach(s.Ports, x => x.Device = null));
        db.Outlets.AddRange(Detach(s.Outlets, x => { x.Floor = null; x.Room = null; }));
        db.Endpoints.AddRange(s.Endpoints ?? new());
        db.Connections.AddRange(Detach(s.Connections, x => { x.FromPort = null; x.ToPort = null; x.FromOutlet = null; x.ToOutlet = null; x.ToEndpoint = null; }));
        db.CableRuns.AddRange(Detach(s.CableRuns, x => { x.Floor = null; x.FromPort = null; x.ToOutlet = null; }));
        db.Networks.AddRange(s.Networks ?? new());
        db.Wlans.AddRange(Detach(s.Wlans, x => x.Network = null));
        db.PortAssignments.AddRange(Detach(s.PortAssignments, x => { x.Floor = null; x.Port = null; x.Outlet = null; x.Network = null; }));
        db.Roles.AddRange(s.Roles ?? new());
        db.Users.AddRange(s.Users ?? new());
        db.Projects.AddRange(Detach(s.Projects, x => { x.Sites = new(); x.Racks = new(); }));
        db.ProjectSites.AddRange(Detach(s.ProjectSites, x => { x.Project = null; x.Site = null; }));
        db.ProjectRacks.AddRange(Detach(s.ProjectRacks, x => { x.Project = null; x.Rack = null; }));
        db.Plans.AddRange(s.Plans ?? new());
        db.Customers.AddRange(Detach(s.Customers, x => { x.Subscriptions = new(); x.Invoices = new(); }));
        db.Subscriptions.AddRange(Detach(s.Subscriptions, x => { x.Customer = null; x.PlanInfo = null; }));
        db.Invoices.AddRange(Detach(s.Invoices, x => x.Customer = null));
        db.ActivityEntries.AddRange(Detach(s.ActivityEntries, x => x.User = null));
        if (s.AppSettings is { } settings)
        {
            settings.Id = AppSettingsEntity.SingletonId;
            db.AppSettings.Add(settings);
        }
    }

    /// <summary>Anula las navegaciones para que EF inserte cada fila una sola vez, desde su propia lista.</summary>
    private static List<T> Detach<T>(List<T>? rows, Action<T> clear)
    {
        rows ??= new List<T>();
        foreach (var row in rows) clear(row);
        return rows;
    }

    private static ExportSummaryDto Summarize(Snapshot s) => new(
        s.Sites?.Count ?? 0,
        s.Racks?.Count ?? 0,
        s.Ports?.Count ?? 0,
        s.CableRuns?.Count ?? 0,
        s.ExportedAt);

    /// <summary>Documento JSON de exportación (filas de todas las tablas de negocio).</summary>
    internal sealed record Snapshot(
        string Format,
        int Version,
        DateTimeOffset ExportedAt,
        List<SiteEntity> Sites,
        List<FloorEntity> Floors,
        List<RoomEntity> Rooms,
        List<DeviceTemplateEntity> DeviceTemplates,
        List<TemplatePortEntity> TemplatePorts,
        List<RackEntity> Racks,
        List<DeviceEntity> Devices,
        List<PortEntity> Ports,
        List<OutletEntity> Outlets,
        List<EndpointEntity> Endpoints,
        List<ConnectionEntity> Connections,
        List<CableRunEntity> CableRuns,
        List<NetworkEntity> Networks,
        List<WlanEntity> Wlans,
        List<PortAssignmentEntity> PortAssignments,
        List<RoleEntity> Roles,
        List<UserEntity> Users,
        List<ProjectEntity> Projects,
        List<ProjectSiteEntity> ProjectSites,
        List<ProjectRackEntity> ProjectRacks,
        List<PlanEntity> Plans,
        List<CustomerEntity> Customers,
        List<SubscriptionEntity> Subscriptions,
        List<InvoiceEntity> Invoices,
        List<ActivityEntryEntity> ActivityEntries,
        AppSettingsEntity? AppSettings)
    {
        /// <summary>Versión del formato de exportación SQLite.</summary>
        public const int CurrentVersion = 2;
    }
}
