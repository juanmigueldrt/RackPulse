using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Security;
using RackPulse.Core.Traceability;
using RackPulse.Data.Commands;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Hierarchy;

/// <summary>
/// Movimientos de jerarquía sobre SQLite (P3 · ORC-223). Ola P3-0: stub que devuelve
/// <see cref="CommandErrorCode.NotImplemented"/>; el worker de ORC-223 (P3-B) lo implementa en ESTE archivo siguiendo
/// las reglas documentadas en <see cref="IHierarchyMoveService"/> (PermissionGate en origen y destino, sala DEFAULT
/// protegida, <c>RoomAssignment</c>, <c>ActivityRecorder</c> e invalidación de <see cref="ITraceabilityGraphService"/>).
/// </summary>
public sealed class SqliteHierarchyMoveService : IHierarchyMoveService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly ITraceabilityGraphService _graph;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="graph">Grafo de trazabilidad (se invalida tras mover).</param>
    /// <param name="permissions">Permisos, o nulo.</param>
    /// <param name="session">Sesión, o nula.</param>
    public SqliteHierarchyMoveService(
        IDbContextFactory<RackPulseDbContext> factory,
        ITraceabilityGraphService graph,
        IPermissionService? permissions = null,
        ICurrentUserService? session = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
        _gate = new PermissionGate(permissions, session);
    }

    /// <inheritdoc />
    public Task<CommandResult<HierarchyMoveResultDto>> MoveRoomToFloorAsync(RoomId roomId, FloorId targetFloorId, HierarchyMoveOptions? options = null, CancellationToken ct = default)
        => NotYet("Mover salas", roomId.Value);

    /// <inheritdoc />
    public Task<CommandResult<HierarchyMoveResultDto>> MoveFloorToSiteAsync(FloorId floorId, SiteId targetSiteId, HierarchyMoveOptions? options = null, CancellationToken ct = default)
        => NotYet("Mover plantas", floorId.Value);

    /// <inheritdoc />
    public Task<CommandResult<HierarchyMoveResultDto>> MoveSiteToOrganizationAsync(SiteId siteId, OrganizationId targetOrganizationId, HierarchyMoveOptions? options = null, CancellationToken ct = default)
        => NotYet("Mover sitios", siteId.Value);

    private static Task<CommandResult<HierarchyMoveResultDto>> NotYet(string what, Guid id)
        => Task.FromResult(CommandResult<HierarchyMoveResultDto>.Fail(CommandErrorCode.NotImplemented, $"{what}: pendiente (ORC-223).", id));

    // Reservado para la implementación de ORC-223.
    internal (IDbContextFactory<RackPulseDbContext> Factory, ITraceabilityGraphService Graph, PermissionGate Gate) Dependencies => (_factory, _graph, _gate);
}
