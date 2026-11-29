using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Validation;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

/// <summary>Cableado físico: latiguillos, cableado estructurado, conexiones de usuario y liberación de puertos.</summary>
public sealed partial class SqliteInfrastructureCommandService
{
    /// <inheritdoc />
    public Task<CommandResult<ConnectionDto>> ConnectSwitchToPatchPanelAsync(PortId devicePortId, PortId panelPortId, CableAttributes? attributes = null, CancellationToken ct = default)
        => CreateConnectionAsync(new CreateConnectionCommand(
            TopologyConnectionKind.PatchCable, TopologyNodeRef.Port(devicePortId), TopologyNodeRef.Port(panelPortId), Attributes: attributes), ct);

    /// <inheritdoc />
    public Task<CommandResult<ConnectionDto>> ConnectPatchPanelToOutletAsync(PortId panelPortId, OutletId outletId, CableAttributes? attributes = null, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            // Un puerto frontal de panel se traduce a su gemelo de la regleta trasera (donde termina el cableado fijo).
            var backId = await _factory.ReadAsync(async (db, token) =>
            {
                var port = await db.Ports.Where(p => p.Id == panelPortId.Value)
                    .Select(p => new { p.Id, p.DeviceId, p.Face, p.Number, p.Device!.Kind })
                    .FirstOrDefaultAsync(token).ConfigureAwait(false);
                if (port is null || port.Kind != DeviceKind.PatchPanel || port.Face == RackFace.Back) return panelPortId.Value;
                var twin = await db.Ports.Where(p => p.DeviceId == port.DeviceId && p.Number == port.Number && p.Face == RackFace.Back)
                    .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(token).ConfigureAwait(false);
                return twin ?? port.Id;
            }, ct).ConfigureAwait(false);
            return await CreateConnectionAsync(new CreateConnectionCommand(
                TopologyConnectionKind.StructuredCabling, TopologyNodeRef.Port(new PortId(backId)), TopologyNodeRef.Outlet(outletId), Attributes: attributes), ct).ConfigureAwait(false);
        });

    /// <inheritdoc />
    public Task<CommandResult<ConnectionDto>> ConnectOutletToEndpointAsync(OutletId outletId, EndpointId endpointId, CableAttributes? attributes = null, CancellationToken ct = default)
        => CreateConnectionAsync(new CreateConnectionCommand(
            TopologyConnectionKind.UserDrop, TopologyNodeRef.Outlet(outletId), TopologyNodeRef.Endpoint(endpointId), Attributes: attributes), ct);

    /// <inheritdoc />
    public Task<CommandResult<ConnectionDto>> CreateConnectionAsync(CreateConnectionCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<ConnectionDto>(Permission.EditCabling, "conectar este cable", ct, CableTargets(command.Source, command.Target)).ConfigureAwait(false) is { } denied)
                return denied;

            // 1) Validación: con errores bloqueantes no se toca SQLite.
            var validation = await _validation.ValidateConnectionAsync(new ConnectionValidationRequest(
                command.Kind, command.Source, command.Target, command.SourceFace, command.TargetFace), ct).ConfigureAwait(false);
            if (!validation.IsValid) return CommandResult<ConnectionDto>.Fail(validation);

            // 2) Persistencia + estado de puertos + actividad en una transacción.
            var attributes = command.Attributes ?? new CableAttributes();
            var dto = await _factory.WriteAsync(async (db, token) =>
            {
                var entity = new ConnectionEntity { Id = Guid.NewGuid(), Kind = MapKind(command.Kind) };
                SetEndpoints(entity, command.Kind, command.Source, command.Target, command.SourceFace, command.TargetFace);
                var description = await DescribeAsync(db, entity, token).ConfigureAwait(false);
                entity.Face ??= await DefaultFaceAsync(db, entity, token).ConfigureAwait(false);
                ApplyAttributes(entity, attributes, description.Label, await DefaultCategoryAsync(db, entity, token).ConfigureAwait(false));

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                db.Connections.Add(entity);
                await CommandGuard.AddActivityAsync(db, ActivitySeverity.Info, ActivityCategory.Cable,
                    $"{KindLabel(entity.Kind)} conectado: {description.Label}", description.Target, validation, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await PortStateSynchronizer.RecomputeAsync(db, PortsOf(entity), OutletsOf(entity), token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return ToDto(entity);
            }, ct).ConfigureAwait(false);

            // 3) El grafo de trazabilidad se reconstruye en el siguiente acceso.
            _graph.Invalidate();
            return CommandResult<ConnectionDto>.Ok(dto, validation);
        });
    }

    /// <inheritdoc />
    public Task<CommandResult<ConnectionDto>> UpdateConnectionAsync(UpdateConnectionCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(command.Attributes);
        if (command.LinkState is PortLinkState.Free or PortLinkState.Disabled)
        {
            return Task.FromResult(CommandGuard.Invalid<ConnectionDto>("El estado de enlace de un cable solo puede forzarse a Up o Down.", command.ConnectionId));
        }
        return CommandGuard.RunAsync(async () =>
        {
            var existing = await _factory.ReadAsync((db, token) =>
                db.Connections.FirstOrDefaultAsync(c => c.Id == command.ConnectionId, token), ct).ConfigureAwait(false);
            if (existing is null) return CommandResult<ConnectionDto>.NotFound("La conexión no existe.", command.ConnectionId);

            var kind = MapKind(existing.Kind);
            var (source, target) = EndpointsOf(existing);
            // Extremos actuales y, si se re-parchea, también los nuevos.
            if (await _gate.CheckAsync<ConnectionDto>(Permission.EditCabling, "editar este cable", ct,
                    CableTargets(source, target, command.NewSource, command.NewTarget)).ConfigureAwait(false) is { } denied)
                return denied;
            var rewired = (command.NewSource is { } ns && ns != source) || (command.NewTarget is { } nt && nt != target);
            source = command.NewSource ?? source;
            target = command.NewTarget ?? target;

            // Toda edición se valida (excluyendo la propia conexión) para recuperar los avisos PoE vigentes.
            var validation = await _validation.ValidateConnectionAsync(new ConnectionValidationRequest(
                kind, source, target, rewired ? null : FromFace(existing), null, command.ConnectionId), ct).ConfigureAwait(false);
            if (!validation.IsValid) return CommandResult<ConnectionDto>.Fail(validation);

            var dto = await _factory.WriteAsync(async (db, token) =>
            {
                var entity = await db.Connections.FirstAsync(c => c.Id == command.ConnectionId, token).ConfigureAwait(false);
                var oldPorts = PortsOf(entity).ToList();
                var oldOutlets = OutletsOf(entity).ToList();
                var oldLabel = (await DescribeAsync(db, entity, token).ConfigureAwait(false)).Label;
                var oldStatus = entity.Status;

                if (rewired)
                {
                    entity.Face = null;
                    SetEndpoints(entity, kind, source, target, null, null);
                    entity.Face = await DefaultFaceAsync(db, entity, token).ConfigureAwait(false);
                }
                var description = await DescribeAsync(db, entity, token).ConfigureAwait(false);
                ApplyAttributes(entity, command.Attributes, rewired ? description.Label : entity.Label ?? description.Label, entity.Category);

                var changes = new List<string>();
                if (rewired) changes.Add($"re-parcheado ({oldLabel} → {description.Label})");
                if (oldStatus != entity.Status) changes.Add($"estado {StatusLabel(oldStatus)} → {StatusLabel(entity.Status)}");
                if (command.LinkState is { } ls) changes.Add($"enlace forzado a {ls}");

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await CommandGuard.AddActivityAsync(db, entity.Status == ConnectionStatus.Faulty ? ActivitySeverity.Warning : ActivitySeverity.Info,
                    ActivityCategory.Cable,
                    $"Cable editado{(changes.Count == 0 ? string.Empty : ": " + string.Join(", ", changes))}", entity.Label ?? description.Label,
                    validation, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                if (rewired || oldStatus != entity.Status)
                {
                    await PortStateSynchronizer.RecomputeAsync(db, oldPorts.Concat(PortsOf(entity)), oldOutlets.Concat(OutletsOf(entity)), token).ConfigureAwait(false);
                }
                if (command.LinkState is { } link)
                {
                    var ids = PortsOf(entity).ToList();
                    foreach (var port in await db.Ports.Where(p => ids.Contains(p.Id) && p.State != PortLinkState.Disabled).ToListAsync(token).ConfigureAwait(false))
                    {
                        port.State = link;
                    }
                }
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return ToDto(entity);
            }, ct).ConfigureAwait(false);

            _graph.Invalidate();
            return CommandResult<ConnectionDto>.Ok(dto, validation);
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> DisconnectConnectionAsync(Guid connectionId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            var ends = await _factory.ReadAsync((db, token) => db.Connections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == connectionId, token), ct).ConfigureAwait(false);
            if (ends is not null)
            {
                var (endA, endB) = EndpointsOf(ends);
                if (await _gate.CheckAsync(Permission.EditCabling, "desconectar este cable", ct, CableTargets(endA, endB)).ConfigureAwait(false) is { } denied)
                    return denied;
            }
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var entity = await db.Connections.FirstOrDefaultAsync(c => c.Id == connectionId, token).ConfigureAwait(false);
                if (entity is null) return CommandResult.NotFound("La conexión no existe.", connectionId);
                var description = await DescribeAsync(db, entity, token).ConfigureAwait(false);
                var ports = PortsOf(entity).ToList();
                var outlets = OutletsOf(entity).ToList();

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                db.Connections.Remove(entity);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Cable,
                    $"{KindLabel(entity.Kind)} desconectado: {entity.Label ?? description.Label}", description.Target, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await PortStateSynchronizer.RecomputeAsync(db, ports, outlets, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) _graph.Invalidate();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult<int>> FreePortAsync(PortId portId, RackFace? face = null, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<int>(Permission.EditCabling, "liberar este puerto", ct, ResourceScopeTarget.Of(portId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var port = await db.Ports.Where(p => p.Id == portId.Value)
                    .Select(p => new { p.Id, p.DeviceId, p.Face, p.Number, DeviceName = p.Device!.Name, RackName = p.Device.Rack!.Name })
                    .FirstOrDefaultAsync(token).ConfigureAwait(false);
                if (port is null) return CommandResult<int>.NotFound("El puerto no existe.", portId.Value);

                var targetId = port.Id;
                var targetFace = port.Face;
                if (face is { } f && f != port.Face)
                {
                    var twin = await db.Ports.Where(p => p.DeviceId == port.DeviceId && p.Number == port.Number && p.Face == f)
                        .Select(p => (Guid?)p.Id).FirstOrDefaultAsync(token).ConfigureAwait(false);
                    if (twin is null)
                        return CommandResult<int>.NotFound($"{port.DeviceName} no tiene puerto {port.Number} en la cara {FaceLabel(f)}.", port.Id);
                    targetId = twin.Value;
                    targetFace = f;
                }

                var connections = await db.Connections.Where(c => c.FromPortId == targetId || c.ToPortId == targetId).ToListAsync(token).ConfigureAwait(false);
                if (connections.Count == 0) return CommandResult<int>.Ok(0);

                var ports = connections.SelectMany(PortsOf).Append(targetId).Distinct().ToList();
                var outlets = connections.SelectMany(OutletsOf).Distinct().ToList();
                var labels = new List<string>();
                foreach (var c in connections) labels.Add(c.Label ?? (await DescribeAsync(db, c, token).ConfigureAwait(false)).Label);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                db.Connections.RemoveRange(connections);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Cable,
                    $"Puerto liberado: {port.DeviceName} p{port.Number} ({FaceLabel(targetFace)}) · {string.Join("; ", labels)}", port.RackName, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await PortStateSynchronizer.RecomputeAsync(db, ports, outlets, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<int>.Ok(connections.Count);
            }, ct).ConfigureAwait(false);
            if (result.Succeeded && result.Value > 0) _graph.Invalidate();
            return result;
        });

    // =================================================================================================
    // Utilidades de conexión
    // =================================================================================================

    private sealed record ConnectionDescription(string Label, string? Target);

    /// <summary>Objetivos de permiso de un cable: todos sus extremos (los nulos se ignoran).</summary>
    private static ResourceScopeTarget?[] CableTargets(params TopologyNodeRef?[] nodes)
        => nodes.Where(n => n is not null).Select(n => (ResourceScopeTarget?)PermissionTargets.Of(n!.Value)).ToArray();

    /// <summary>Rellena los extremos de la entidad según el tipo, aceptando origen/destino en cualquier orden.</summary>
    private static void SetEndpoints(ConnectionEntity e, TopologyConnectionKind kind, TopologyNodeRef source, TopologyNodeRef target, RackFace? sourceFace, RackFace? targetFace)
    {
        e.FromPortId = e.ToPortId = e.FromOutletId = e.ToOutletId = e.ToEndpointId = null;
        switch (kind)
        {
            case TopologyConnectionKind.PatchCable:
                e.FromPortId = source.Id;
                e.ToPortId = target.Id;
                e.Face = sourceFace ?? targetFace;
                break;
            case TopologyConnectionKind.StructuredCabling:
                var (port, portFace, outlet) = source.Kind == TopologyNodeKind.Port ? (source, sourceFace, target) : (target, targetFace, source);
                e.FromPortId = port.Id;
                e.ToOutletId = outlet.Id;
                e.Face = portFace ?? RackFace.Back;
                break;
            case TopologyConnectionKind.UserDrop:
                var (o, ep) = source.Kind == TopologyNodeKind.Outlet ? (source, target) : (target, source);
                e.FromOutletId = o.Id;
                e.ToEndpointId = ep.Id;
                e.Face = null;
                break;
        }
    }

    private static (TopologyNodeRef Source, TopologyNodeRef Target) EndpointsOf(ConnectionEntity e) => e.Kind switch
    {
        ConnectionKind.PatchCable => (new TopologyNodeRef(TopologyNodeKind.Port, e.FromPortId!.Value), new TopologyNodeRef(TopologyNodeKind.Port, e.ToPortId!.Value)),
        ConnectionKind.StructuredCabling => (new TopologyNodeRef(TopologyNodeKind.Port, e.FromPortId!.Value), new TopologyNodeRef(TopologyNodeKind.Outlet, e.ToOutletId!.Value)),
        _ => (new TopologyNodeRef(TopologyNodeKind.Outlet, e.FromOutletId!.Value), new TopologyNodeRef(TopologyNodeKind.Endpoint, e.ToEndpointId!.Value)),
    };

    // La cara persistida solo es explícita en el cableado estructurado (regleta trasera); en latiguillos manda la cara del puerto.
    private static RackFace? FromFace(ConnectionEntity e) => e.Kind == ConnectionKind.StructuredCabling ? e.Face : null;

    private static IEnumerable<Guid> PortsOf(ConnectionEntity e)
    {
        if (e.FromPortId is { } f) yield return f;
        if (e.ToPortId is { } t) yield return t;
    }

    private static IEnumerable<Guid> OutletsOf(ConnectionEntity e)
    {
        if (e.FromOutletId is { } f) yield return f;
        if (e.ToOutletId is { } t) yield return t;
    }

    private static void ApplyAttributes(ConnectionEntity e, CableAttributes a, string defaultLabel, string? defaultCategory)
    {
        e.Label = CommandGuard.Clean(a.Label) ?? defaultLabel;
        e.Category = CommandGuard.Clean(a.Category) ?? defaultCategory;
        e.LengthM = a.LengthM is > 0 ? a.LengthM : null;
        e.Color = CommandGuard.Clean(a.Color);
        e.Status = a.Status switch
        {
            CableStatus.Planned => ConnectionStatus.Planned,
            CableStatus.Faulty => ConnectionStatus.Faulty,
            _ => ConnectionStatus.Active,
        };
    }

    private static async Task<RackFace?> DefaultFaceAsync(RackPulseDbContext db, ConnectionEntity e, CancellationToken ct)
    {
        if (e.Kind == ConnectionKind.UserDrop) return null;
        if (e.Kind == ConnectionKind.StructuredCabling) return e.Face ?? RackFace.Back;
        return await db.Ports.Where(p => p.Id == e.FromPortId).Select(p => (RackFace?)p.Face).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? RackFace.Front;
    }

    private static async Task<string?> DefaultCategoryAsync(RackPulseDbContext db, ConnectionEntity e, CancellationToken ct)
    {
        switch (e.Kind)
        {
            case ConnectionKind.PatchCable:
                var sfp = await db.Ports.AnyAsync(p => (p.Id == e.FromPortId || p.Id == e.ToPortId) && p.Medium == PortMedium.SfpPlus, ct).ConfigureAwait(false);
                return sfp ? "SFP+" : "Cat6";
            case ConnectionKind.StructuredCabling:
                var model = await db.Ports.Where(p => p.Id == e.FromPortId).Select(p => p.Device!.Model).FirstOrDefaultAsync(ct).ConfigureAwait(false);
                return model is not null && model.Contains("Cat6A", StringComparison.Ordinal) ? "Cat6A" : "Cat6";
            default:
                return "Cat6";
        }
    }

    /// <summary>Etiqueta legible («SW-CPD-01 p3 → PP-CPD-01 p3», «PP-01 p5 → R-114», «R-114 → PC-RECEP-01») y rack afectado.</summary>
    private static async Task<ConnectionDescription> DescribeAsync(RackPulseDbContext db, ConnectionEntity e, CancellationToken ct)
    {
        async Task<(string Name, string? Rack)> PortAsync(Guid? id)
        {
            if (id is null) return ("?", null);
            var p = await db.Ports.Where(x => x.Id == id).Select(x => new { x.Number, Device = x.Device!.Name, Rack = x.Device.Rack!.Name })
                .FirstOrDefaultAsync(ct).ConfigureAwait(false);
            return p is null ? ("?", null) : ($"{p.Device} p{p.Number}", p.Rack);
        }

        async Task<string> OutletAsync(Guid? id)
            => id is null ? "?" : await db.Outlets.Where(o => o.Id == id).Select(o => o.Code).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? "?";

        switch (e.Kind)
        {
            case ConnectionKind.PatchCable:
                var a = await PortAsync(e.FromPortId).ConfigureAwait(false);
                var b = await PortAsync(e.ToPortId).ConfigureAwait(false);
                return new($"{a.Name} → {b.Name}", a.Rack ?? b.Rack);
            case ConnectionKind.StructuredCabling:
                var p = await PortAsync(e.FromPortId).ConfigureAwait(false);
                return new($"{p.Name} → {await OutletAsync(e.ToOutletId).ConfigureAwait(false)}", p.Rack);
            default:
                var outlet = await OutletAsync(e.FromOutletId).ConfigureAwait(false);
                var endpoint = e.ToEndpointId is null
                    ? "?"
                    : await db.Endpoints.Where(x => x.Id == e.ToEndpointId).Select(x => x.Name).FirstOrDefaultAsync(ct).ConfigureAwait(false) ?? "?";
                return new($"{outlet} → {endpoint}", outlet);
        }
    }

    internal static ConnectionDto ToDto(ConnectionEntity e) => new(
        e.Id,
        MapKind(e.Kind),
        e.FromPortId is { } fp ? new PortId(fp) : null,
        e.ToPortId is { } tp ? new PortId(tp) : null,
        e.FromOutletId is { } fo ? new OutletId(fo) : null,
        e.ToOutletId is { } to ? new OutletId(to) : null,
        e.ToEndpointId is { } te ? new EndpointId(te) : null,
        e.Face,
        e.Label,
        e.Category,
        e.LengthM,
        e.Color,
        e.Status switch
        {
            ConnectionStatus.Planned => CableStatus.Planned,
            ConnectionStatus.Faulty => CableStatus.Faulty,
            _ => CableStatus.Active,
        });

    private static ConnectionKind MapKind(TopologyConnectionKind kind) => kind switch
    {
        TopologyConnectionKind.StructuredCabling => ConnectionKind.StructuredCabling,
        TopologyConnectionKind.UserDrop => ConnectionKind.UserDrop,
        _ => ConnectionKind.PatchCable,
    };

    private static TopologyConnectionKind MapKind(ConnectionKind kind) => kind switch
    {
        ConnectionKind.StructuredCabling => TopologyConnectionKind.StructuredCabling,
        ConnectionKind.UserDrop => TopologyConnectionKind.UserDrop,
        _ => TopologyConnectionKind.PatchCable,
    };

    private static string KindLabel(ConnectionKind kind) => kind switch
    {
        ConnectionKind.StructuredCabling => "Cableado estructurado",
        ConnectionKind.UserDrop => "Conexión de usuario",
        _ => "Latiguillo",
    };

    private static string StatusLabel(ConnectionStatus s) => s switch
    {
        ConnectionStatus.Planned => "planificado",
        ConnectionStatus.Faulty => "averiado",
        _ => "activo",
    };
}
