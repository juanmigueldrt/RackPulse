using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Security;
using RackPulse.Core.Traceability;
using RackPulse.Data.Commands;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Export;

/// <summary>
/// <see cref="IInfrastructureJsonPortService"/> sobre SQLite + <c>System.Text.Json</c> (formato
/// <c>rackpulse.infrastructure</c> v1, camelCase, enums como texto, orden por ID).
/// </summary>
/// <remarks>
/// <para>Previsualizar y aplicar comparten el mismo cálculo puro (<see cref="InfrastructureImportAnalyzer"/>): estado proyectado
/// en memoria → conteos crear/sobrescribir/eliminar → IDs duplicados, referencias rotas y restricciones únicas →
/// <c>TopologyValidator.ValidateSnapshot()</c>. Al aplicar, el análisis se repite dentro de la misma transacción SQLite
/// que escribe, así que lo validado es exactamente lo que se confirma.</para>
/// <para><see cref="InfrastructureImportMode.ReplaceAll"/> vacía las 15 tablas de infraestructura de hijas a padres e
/// inserta el paquete con los mismos IDs (round-trip exacto). Los vínculos proyecto→local/rack, que caen en cascada al
/// borrar, se reponen para los locales y racks que siguen existiendo. Usuarios, proyectos, facturación, actividad y
/// ajustes no se tocan.</para>
/// <para>Acepta también el backup completo heredado <c>rackpulse-sqlite</c> v2 de <c>SqliteDataExchangeService</c>
/// (solo su parte de infraestructura).</para>
/// </remarks>
public sealed class SqliteInfrastructureJsonPortService : IInfrastructureJsonPortService
{
    private const string ActivityTarget = "Configuración · Importar y Exportar";

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly ITraceabilityGraphService _graph;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="graph">Motor de trazabilidad (se invalida tras importar).</param>
    /// <param name="permissions">Permisos (P1 · ORC-210): importar/exportar exige <see cref="Permission.ImportExport"/>; nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual.</param>
    public SqliteInfrastructureJsonPortService(
        IDbContextFactory<RackPulseDbContext> factory,
        ITraceabilityGraphService graph,
        IPermissionService? permissions = null,
        ICurrentUserService? session = null)
    {
        _gate = new PermissionGate(permissions, session);
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
    }

    /// <inheritdoc />
    public async Task<string> ExportAllToJsonAsync(CancellationToken ct = default)
    {
        await _gate.ThrowIfDeniedAsync(Permission.ImportExport, "exportar la infraestructura", ct, ResourceScopeTarget.Organization).ConfigureAwait(false);
        var full = await _factory.ReadAsync(LoadAsync, ct).ConfigureAwait(false);
        var package = full with { ExportedAtUtc = DateTimeOffset.UtcNow, Scope = InfrastructureExportScope.FullInfrastructure, SourceRackId = null };
        var json = InfrastructurePackageReader.Serialize(package);
        await LogAsync(ActivitySeverity.Info, string.Create(CultureInfo.InvariantCulture,
            $"Exportación JSON de infraestructura: {package.Sites.Count} locales, {package.Racks.Count} racks, {package.Devices.Count} equipos, {package.Ports.Count} puertos, {package.Connections.Count} conexiones"), ct).ConfigureAwait(false);
        return json;
    }

    /// <inheritdoc />
    public async Task<string> ExportRackToJsonAsync(Guid rackId, CancellationToken ct = default)
    {
        await _gate.ThrowIfDeniedAsync(Permission.ImportExport, "exportar este rack", ct, new ResourceScopeTarget(ResourceScopeKind.Rack, rackId)).ConfigureAwait(false);
        var full = await _factory.ReadAsync(LoadAsync, ct).ConfigureAwait(false);
        var package = InfrastructureRackSlicer.Slice(full with { ExportedAtUtc = DateTimeOffset.UtcNow }, rackId);
        var json = InfrastructurePackageReader.Serialize(package);
        var name = package.Racks.First(r => r.Id == rackId).Name;
        await LogAsync(ActivitySeverity.Info, string.Create(CultureInfo.InvariantCulture,
            $"Exportación JSON del rack «{name}»: {package.Devices.Count} equipos, {package.Ports.Count} puertos, {package.Connections.Count} conexiones, {package.Outlets.Count} rosetas"), ct).ConfigureAwait(false);
        return json;
    }

    /// <inheritdoc />
    public async Task<InfrastructureImportSummaryDto> PreviewImportFromJsonAsync(
        string json,
        InfrastructureImportMode mode = InfrastructureImportMode.MergeAndOverwrite,
        CancellationToken ct = default)
    {
        var read = await Task.Run(() => InfrastructurePackageReader.Read(json), ct).ConfigureAwait(false);
        if (read.Package is null)
        {
            return InfrastructureImportAnalyzer.Analyze(new InfrastructureExportPackage(), read, mode).Summary;
        }

        return await _factory.ReadAsync(
            async (db, token) => InfrastructureImportAnalyzer.Analyze(await LoadAsync(db, token).ConfigureAwait(false), read, mode).Summary,
            ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<InfrastructureImportApplyResult> ApplyImportFromJsonAsync(
        string json,
        InfrastructureImportMode mode = InfrastructureImportMode.MergeAndOverwrite,
        CancellationToken ct = default)
    {
        var read = await Task.Run(() => InfrastructurePackageReader.Read(json), ct).ConfigureAwait(false);
        if (read.Package is null)
        {
            var rejected = InfrastructureImportAnalyzer.Analyze(new InfrastructureExportPackage(), read, mode).Summary;
            return new InfrastructureImportApplyResult(false, rejected, "El archivo no se puede importar: " + string.Join(" ", rejected.FormatErrors));
        }

        // Importar reescribe la infraestructura de toda la organización: sin permiso no se abre ninguna transacción.
        if (await _gate.CheckAsync(Permission.ImportExport, "importar infraestructura", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
        {
            var summaryOnly = InfrastructureImportAnalyzer.Analyze(new InfrastructureExportPackage(), read, mode).Summary;
            return new InfrastructureImportApplyResult(false, summaryOnly, denied.ErrorMessage);
        }

        var result = await _factory.WriteAsync(async (db, token) =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);

            // Revalidación dentro de la transacción que escribe.
            var current = await LoadAsync(db, token).ConfigureAwait(false);
            var analysis = InfrastructureImportAnalyzer.Analyze(current, read, mode);
            var summary = analysis.Summary;
            if (!summary.CanImport || analysis.Incoming is null)
            {
                return new InfrastructureImportApplyResult(false, summary, RejectionMessage(summary));
            }

            try
            {
                if (mode == InfrastructureImportMode.ReplaceAll)
                {
                    await ReplaceAllAsync(db, analysis.Incoming, token).ConfigureAwait(false);
                }
                else
                {
                    await MergeAsync(db, analysis.Incoming, analysis.Existing, token).ConfigureAwait(false);
                }

                // ORC-271: el estado del puerto es documentado; un JSON antiguo con «Down» se acepta tal cual y se recalcula.
                db.ChangeTracker.Clear();
                await PortStateSynchronizer.RecomputeAsync(db, analysis.Incoming.Ports.Select(x => x.Id), [], token).ConfigureAwait(false);

                var created = summary.Changes.Sum(c => c.ToCreate);
                var overwritten = summary.Changes.Sum(c => c.ToOverwrite);
                var scope = summary.Scope == InfrastructureExportScope.SingleRack
                    ? $"rack «{summary.SourceRackName ?? summary.SourceRackId?.ToString()}»"
                    : "infraestructura completa";
                var modeLabel = mode == InfrastructureImportMode.ReplaceAll ? "reemplazar todo" : "combinar y sobrescribir";
                await ActivityRecorder.Add(db,
                    mode == InfrastructureImportMode.ReplaceAll ? ActivitySeverity.Warning : ActivitySeverity.Info,
                    ActivityCategory.Settings,
                    string.Create(CultureInfo.InvariantCulture,
                        $"Importación JSON ({scope}, {modeLabel}): {created} creados, {overwritten} sobrescritos, {summary.TotalToDelete} eliminados, {summary.Validation.Warnings.Count} avisos"),
                    ActivityTarget, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return new InfrastructureImportApplyResult(true, summary, null);
            }
            catch (Exception ex) when (ex is DbUpdateException or InvalidOperationException or ArgumentException)
            {
                await tx.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                var detail = ex.InnerException?.Message ?? ex.Message;
                return new InfrastructureImportApplyResult(false, summary, $"La importación se ha revertido por completo: {detail}");
            }
        }, ct).ConfigureAwait(false);

        if (result.Succeeded)
        {
            _graph.Invalidate();
        }

        return result;
    }

    // ===== Lectura =====

    /// <summary>Lee las 15 tablas de infraestructura sin seguimiento, ordenadas por clave (exportación determinista).</summary>
    private static async Task<InfrastructureExportPackage> LoadAsync(RackPulseDbContext db, CancellationToken ct)
    {
        var sites = await db.Sites.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var floors = await db.Floors.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var rooms = await db.Rooms.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var templates = await db.DeviceTemplates.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var templatePorts = await db.TemplatePorts.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var networks = await db.Networks.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var wlans = await db.Wlans.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var racks = await db.Racks.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var devices = await db.Devices.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var ports = await db.Ports.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var outlets = await db.Outlets.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var endpoints = await db.Endpoints.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var connections = await db.Connections.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var cables = await db.CableRuns.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var furniture = await db.Furniture.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var walls = await db.FloorPlanWalls.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var assignments = await db.PortAssignments.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);

        return new InfrastructureExportPackage
        {
            Scope = InfrastructureExportScope.FullInfrastructure,
            Sites = sites.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            Floors = floors.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            Rooms = rooms.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            Furniture = furniture.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            Walls = walls.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            DeviceTemplates = templates.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            TemplatePorts = templatePorts.Select(InfrastructureExportMapper.ToDto)
                .OrderBy(x => x.TemplateId).ThenBy(x => x.Face).ThenBy(x => x.Number).ToList(),
            Networks = networks.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            Wlans = wlans.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            Racks = racks.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            Devices = devices.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            Ports = ports.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            Outlets = outlets.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            Endpoints = endpoints.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            Connections = connections.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            FloorPlanCables = cables.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
            PortAssignments = assignments.Select(InfrastructureExportMapper.ToDto).OrderBy(x => x.Id).ToList(),
        };
    }

    // ===== Escritura =====

    /// <summary>Vacía la infraestructura de hijas a padres e inserta el paquete con sus IDs.</summary>
    private static async Task ReplaceAllAsync(RackPulseDbContext db, InfrastructureExportPackage p, CancellationToken ct)
    {
        // Vínculos de proyectos: dependen de Sites/Racks con borrado en cascada; se reponen al final.
        var projectSites = await db.ProjectSites.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);
        var projectRacks = await db.ProjectRacks.AsNoTracking().ToListAsync(ct).ConfigureAwait(false);

        await db.PortAssignments.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.CableRuns.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Connections.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Endpoints.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Outlets.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Ports.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Devices.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.ProjectRacks.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Racks.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.TemplatePorts.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.DeviceTemplates.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Wlans.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Networks.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Furniture.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.FloorPlanWalls.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Rooms.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Floors.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.ProjectSites.ExecuteDeleteAsync(ct).ConfigureAwait(false);
        await db.Sites.ExecuteDeleteAsync(ct).ConfigureAwait(false);

        var none = new InfrastructureExistingKeys();
        await MergeAsync(db, p, none, ct).ConfigureAwait(false);

        var siteIds = p.Sites.Select(s => s.Id).ToHashSet();
        var rackIds = p.Racks.Select(r => r.Id).ToHashSet();
        foreach (var link in projectSites.Where(l => siteIds.Contains(l.SiteId)))
        {
            link.Project = null;
            link.Site = null;
            db.ProjectSites.Add(link);
        }

        foreach (var link in projectRacks.Where(l => rackIds.Contains(l.RackId)))
        {
            link.Project = null;
            link.Rack = null;
            db.ProjectRacks.Add(link);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Inserta las filas nuevas y sobrescribe (todas las columnas) las existentes por clave, por niveles de padres a hijas,
    /// guardando tras cada nivel para que cada FK apunte siempre a una fila ya escrita.
    /// </summary>
    private static async Task MergeAsync(RackPulseDbContext db, InfrastructureExportPackage p, InfrastructureExistingKeys existing, CancellationToken ct)
    {
        async Task Tier<TDto, TEntity>(IEnumerable<TDto> rows, Func<TDto, TEntity> toEntity, Func<TDto, bool> exists)
            where TEntity : class
        {
            foreach (var row in rows)
            {
                var entity = toEntity(row);
                if (exists(row)) db.Update(entity);
                else db.Add(entity);
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            db.ChangeTracker.Clear();
        }

        await Tier(p.Sites, InfrastructureExportMapper.ToEntity, x => existing.Sites.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.Floors, InfrastructureExportMapper.ToEntity, x => existing.Floors.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.Rooms, InfrastructureExportMapper.ToEntity, x => existing.Rooms.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.Furniture, InfrastructureExportMapper.ToEntity, x => existing.Furniture.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.Walls, InfrastructureExportMapper.ToEntity, x => existing.Walls.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.DeviceTemplates, InfrastructureExportMapper.ToEntity, x => existing.DeviceTemplates.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.TemplatePorts, InfrastructureExportMapper.ToEntity, x => existing.TemplatePorts.Contains((x.TemplateId, x.Face, x.Number))).ConfigureAwait(false);
        await Tier(p.Networks, InfrastructureExportMapper.ToEntity, x => existing.Networks.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.Wlans, InfrastructureExportMapper.ToEntity, x => existing.Wlans.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.Racks, InfrastructureExportMapper.ToEntity, x => existing.Racks.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.Devices, InfrastructureExportMapper.ToEntity, x => existing.Devices.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.Ports, InfrastructureExportMapper.ToEntity, x => existing.Ports.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.Outlets, InfrastructureExportMapper.ToEntity, x => existing.Outlets.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.Endpoints, InfrastructureExportMapper.ToEntity, x => existing.Endpoints.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.Connections, InfrastructureExportMapper.ToEntity, x => existing.Connections.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.FloorPlanCables, InfrastructureExportMapper.ToEntity, x => existing.FloorPlanCables.Contains(x.Id)).ConfigureAwait(false);
        await Tier(p.PortAssignments, InfrastructureExportMapper.ToEntity, x => existing.PortAssignments.Contains(x.Id)).ConfigureAwait(false);
    }

    private Task LogAsync(ActivitySeverity severity, string message, CancellationToken ct)
        => _factory.WriteAsync(async (db, token) =>
        {
            await ActivityRecorder.Add(db, severity, ActivityCategory.Settings, message, ActivityTarget, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);

    private static string RejectionMessage(InfrastructureImportSummaryDto summary)
    {
        if (summary.FormatErrors.Count > 0)
        {
            return string.Create(CultureInfo.InvariantCulture,
                $"Importación rechazada: {summary.FormatErrors.Count} error(es) de formato. Primero: {summary.FormatErrors[0]}");
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"Importación rechazada: {summary.Validation.Errors.Count} error(es) topológicos bloqueantes. Primero: {summary.Validation.Errors[0].Message}");
    }
}
