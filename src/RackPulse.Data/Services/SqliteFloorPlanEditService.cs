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
/// <see cref="IFloorPlanEditService"/> sobre SQLite. Cada cambio se guarda junto con su entrada de Actividad
/// (mismo <c>SaveChanges</c>). Los tendidos alimentan el <c>CableRunId</c> de las aristas del grafo, así que
/// añadir, editar o quitar un tendido invalida el grafo de trazabilidad.
/// </summary>
public sealed class SqliteFloorPlanEditService : IFloorPlanEditService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly ITraceabilityGraphService _graph;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="graph">Motor de trazabilidad (se invalida tras cambios de cableado).</param>
    /// <param name="permissions">Permisos en cascada (P1 · ORC-210); nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual.</param>
    public SqliteFloorPlanEditService(IDbContextFactory<RackPulseDbContext> factory, ITraceabilityGraphService graph, IPermissionService? permissions = null, ICurrentUserService? session = null)
    {
        _gate = new PermissionGate(permissions, session);
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
    }

    /// <inheritdoc />
    public Task PlaceRackAsync(FloorId floorId, RackPlacementDto placement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(placement);
        return _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditRacks, "colocar este rack en el plano", token, ResourceScopeTarget.Of(floorId), ResourceScopeTarget.Of(placement.RackId)).ConfigureAwait(false);
            var floor = await RequireFloorAsync(db, floorId, token).ConfigureAwait(false);
            var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == placement.RackId.Value, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException($"No existe el rack {placement.RackId.Value}.");
            rack.FloorId = floor.Id;
            rack.PlanX = placement.Position.X;
            rack.PlanY = placement.Position.Y;
            rack.RotationDeg = placement.RotationDeg;
            rack.FootprintWidthPx = placement.WidthPx;
            rack.FootprintDepthPx = placement.DepthPx;
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                $"Rack colocado en {floor.Name} ({placement.Position.X:0}, {placement.Position.Y:0})", rack.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);
    }

    /// <inheritdoc />
    public Task MoveRackAsync(FloorId floorId, RackId rackId, PlanPoint position, double rotationDeg, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditRacks, "mover este rack en el plano", token, ResourceScopeTarget.Of(floorId), ResourceScopeTarget.Of(rackId)).ConfigureAwait(false);
            await RequireFloorAsync(db, floorId, token).ConfigureAwait(false);
            var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == rackId.Value && r.FloorId == floorId.Value, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("El rack no está colocado en esta planta.");
            rack.PlanX = position.X;
            rack.PlanY = position.Y;
            rack.RotationDeg = rotationDeg;
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                $"Rack movido a ({position.X:0}, {position.Y:0}) · giro {rotationDeg:0}°", rack.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);

    /// <inheritdoc />
    public async Task<CableRunDto> AddCableRunAsync(FloorId floorId, CableRunDto run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        await _gate.ThrowIfDeniedAsync(Permission.EditCabling, "trazar cables en esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false);
        Validate(run);
        var saved = await _factory.WriteAsync(async (db, token) =>
        {
            await RequireFloorAsync(db, floorId, token).ConfigureAwait(false);
            var result = run.Id.Value == Guid.Empty ? run with { Id = new CableRunId(Guid.NewGuid()) } : run;
            if (await db.CableRuns.AnyAsync(r => r.Id == result.Id.Value, token).ConfigureAwait(false))
            {
                throw new InvalidOperationException("Ya existe un tendido con ese identificador.");
            }
            var order = await db.CableRuns.Where(r => r.FloorId == floorId.Value).Select(r => (int?)r.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
            var entity = new CableRunEntity { Id = result.Id.Value, FloorId = floorId.Value, SortOrder = order + 1 };
            Apply(entity, result);
            db.CableRuns.Add(entity);
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Cable,
                $"Cable {result.Category} trazado ({result.Vertices.Count} vértices)", result.Label, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return result;
        }, ct).ConfigureAwait(false);
        _graph.Invalidate();
        return saved;
    }

    /// <inheritdoc />
    public async Task UpdateCableRunAsync(FloorId floorId, CableRunDto run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        await _gate.ThrowIfDeniedAsync(Permission.EditCabling, "editar cables de esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false);
        Validate(run);
        await _factory.WriteAsync(async (db, token) =>
        {
            var entity = await db.CableRuns.FirstOrDefaultAsync(r => r.Id == run.Id.Value && r.FloorId == floorId.Value, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("No existe el tendido.");
            Apply(entity, run);
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Cable, "Trazado de cable modificado", run.Label, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        _graph.Invalidate();
    }

    /// <inheritdoc />
    public async Task RemoveCableRunAsync(FloorId floorId, CableRunId runId, CancellationToken ct = default)
    {
        await _gate.ThrowIfDeniedAsync(Permission.EditCabling, "eliminar cables de esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false);
        var removed = await _factory.WriteAsync(async (db, token) =>
        {
            var entity = await db.CableRuns.FirstOrDefaultAsync(r => r.Id == runId.Value && r.FloorId == floorId.Value, token).ConfigureAwait(false);
            if (entity is null) return false;
            db.CableRuns.Remove(entity);
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Cable, "Cable eliminado del plano", entity.Label, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
        if (removed) _graph.Invalidate();
    }

    private static async Task<FloorEntity> RequireFloorAsync(RackPulseDbContext db, FloorId floorId, CancellationToken ct)
        => await db.Floors.AsNoTracking().FirstOrDefaultAsync(f => f.Id == floorId.Value, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException("No existe la planta.");

    private static void Apply(CableRunEntity entity, CableRunDto run)
    {
        entity.FromPortId = run.FromPort?.Value;
        entity.ToOutletId = run.ToOutlet?.Value;
        entity.Vertices = PlanGeometry.ToVertices(run.Vertices);
        entity.FirstBend = run.FirstBend;
        entity.Label = run.Label;
        entity.Category = run.Category;
        entity.ColorTokenKey = run.ColorTokenKey;
    }

    /// <summary>Solo se admiten tramos horizontales o verticales (esquinas de 90°).</summary>
    private static void Validate(CableRunDto run)
    {
        if (run.Vertices.Count < 2) throw new ArgumentException("Un tendido necesita al menos dos vértices.", nameof(run));
        for (var i = 1; i < run.Vertices.Count; i++)
        {
            var a = run.Vertices[i - 1];
            var b = run.Vertices[i];
            if (Math.Abs(a.X - b.X) > 0.01 && Math.Abs(a.Y - b.Y) > 0.01)
            {
                throw new ArgumentException($"El tramo {i} no es horizontal ni vertical.", nameof(run));
            }
        }
    }
}
