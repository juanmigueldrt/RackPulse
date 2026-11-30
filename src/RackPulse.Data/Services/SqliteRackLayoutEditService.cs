using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Naming;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.Traceability;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Naming;
using RackPulse.Data.Persistence;
using RackPulse.Data.Repositories;

namespace RackPulse.Data.Services;

/// <summary>
/// <see cref="IRackLayoutEditService"/> sobre SQLite. Un equipo ocupa sus U en las dos caras (mismo
/// <see cref="DeviceId"/>) y cada cara muestra solo sus puertos. Toda mutación se guarda con su entrada de
/// Actividad en una única transacción e invalida el grafo de trazabilidad (cambian nodos o la posición U).
/// </summary>
public sealed class SqliteRackLayoutEditService : IRackLayoutEditService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly IRackRepository _racks;
    private readonly ITraceabilityGraphService _graph;
    private readonly PermissionGate _gate;
    private readonly IConnectionRepository? _connections;
    private readonly INamingSchemeService? _naming;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="racks">Repositorio de racks.</param>
    /// <param name="graph">Motor de trazabilidad.</param>
    /// <param name="permissions">Permisos en cascada (P1 · ORC-210); nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual.</param>
    /// <param name="connections">Conexiones para pintar el cable de cada puerto (P2 · ORC-218); nulo = sin <see cref="PortDto.Cable"/>.</param>
    /// <param name="naming">Esquema de nombres configurable (P3 · ORC-224); nulo = prefijos por defecto (<see cref="NamingSchemeDefaults"/>).</param>
    public SqliteRackLayoutEditService(IDbContextFactory<RackPulseDbContext> factory, IRackRepository racks, ITraceabilityGraphService graph, IPermissionService? permissions = null, ICurrentUserService? session = null, IConnectionRepository? connections = null, INamingSchemeService? naming = null)
    {
        _connections = connections;
        _naming = naming;
        _gate = new PermissionGate(permissions, session);
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _racks = racks ?? throw new ArgumentNullException(nameof(racks));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
    }

    /// <inheritdoc />
    public async Task<RackFaceDto?> GetRackFaceAsync(RackId rackId, RackFace face, CancellationToken ct = default)
    {
        var rack = await _racks.GetWithDevicesAsync(rackId.Value, face, ct).ConfigureAwait(false);
        if (rack is null) return null;

        // P2 · ORC-218: el editor pinta tipo/color/estado del cable de cada puerto igual que la vista de rack.
        var cables = _connections is null
            ? null
            : SqliteRackQueryService.PortCables.Build(await _connections.GetRackPortCablesAsync(rack.Id, ct).ConfigureAwait(false));
        // P3 · ORC-228: responsable efectivo de cada equipo (propio o heredado de la planta del rack).
        var floorResponsible = await _factory.ReadAsync((db, token) => SqliteRackQueryService.FloorResponsibleOfRackAsync(db, rack.Id, token), ct).ConfigureAwait(false);
        return new RackFaceDto(new RackId(rack.Id), rack.Name, face, rack.HeightU,
            rack.Devices.Select(d => SqliteRackQueryService.ToDeviceDto(d, cables: cables, floorResponsible: floorResponsible)).ToArray());
    }

    /// <inheritdoc />
    public async Task MoveDeviceAsync(RackDevicePlacementDto placement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(placement);
        await _gate.ThrowIfDeniedAsync(Permission.EditRacks, "mover este equipo", ct, ResourceScopeTarget.Of(placement.DeviceId), ResourceScopeTarget.Of(placement.RackId)).ConfigureAwait(false);
        await _factory.WriteAsync(async (db, token) =>
        {
            var rack = await RequireRackAsync(db, placement.RackId, token).ConfigureAwait(false);
            var device = await db.Devices.FirstOrDefaultAsync(d => d.Id == placement.DeviceId.Value && d.RackId == rack.Id, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("El equipo no está en esta cara del rack.");
            await EnsureFreeAsync(db, rack, placement.PositionU, device.HeightU, device.Id, token).ConfigureAwait(false);
            var from = device.PositionU;
            device.PositionU = placement.PositionU;
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                $"{device.Name} movido de U{from} a U{placement.PositionU}", rack.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        _graph.Invalidate();
    }

    /// <inheritdoc />
    public async Task<RackDeviceDto> AddDeviceFromTemplateAsync(RackId rackId, DeviceTemplateId templateId, int positionU, RackFace face, CancellationToken ct = default)
    {
        var result = await _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditRacks, "montar equipos en este rack", token, ResourceScopeTarget.Of(rackId)).ConfigureAwait(false);
            var rack = await RequireRackAsync(db, rackId, token).ConfigureAwait(false);
            var template = await db.DeviceTemplates.AsNoTracking().FirstOrDefaultAsync(t => t.Id == templateId.Value, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("No existe la plantilla.");
            var templatePorts = await db.TemplatePorts.AsNoTracking().Where(p => p.TemplateId == template.Id)
                .OrderBy(p => p.SortOrder).ToListAsync(token).ConfigureAwait(false);
            await EnsureFreeAsync(db, rack, positionU, template.HeightU, null, token).ConfigureAwait(false);

            // P3 · ORC-224: nombre según el esquema configurable (por defecto, el histórico «SW-CPD-01»).
            var names = await db.Devices.Where(d => d.RackId == rack.Id).Select(d => d.Name).ToListAsync(token).ConfigureAwait(false);
            var name = await AutoDeviceNaming.NextDeviceNameAsync(_naming, rack.Id, rack.Name, template.Kind, names, token).ConfigureAwait(false);

            var device = new DeviceEntity
            {
                Id = Guid.NewGuid(),
                RackId = rack.Id,
                Name = name,
                Kind = template.Kind,
                Model = $"{template.Vendor} {template.Model}",
                Manufacturer = template.Vendor,
                PositionU = positionU,
                HeightU = template.HeightU,
                TemplateId = template.Id,
                Ports = templatePorts.Select(p => new PortEntity
                {
                    Id = Guid.NewGuid(),
                    Face = p.Face,
                    Number = p.Number,
                    Label = p.Label,
                    Medium = p.Medium,
                    State = PortLinkState.Free,
                    SpeedLabel = template.Kind == DeviceKind.PatchPanel ? null : p.Medium == PortMedium.SfpPlus ? "10GbE SFP+" : "1GbE",
                    PoE = p.PoE,
                    Row = p.Row,
                    Column = p.Column,
                }).ToList(),
            };
            foreach (var port in device.Ports) port.DeviceId = device.Id;
            db.Devices.Add(device);
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                $"Montado {template.Vendor} {template.Model} ({template.HeightU}U) en U{positionU} como {name}", rack.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);

            var facePorts = device.Ports.Where(p => p.Face == face).OrderBy(p => p.Number).ToList();
            // P3 · ORC-228: un equipo recién montado no tiene responsable propio; hereda el de la planta del rack.
            var floorResponsible = await SqliteRackQueryService.FloorResponsibleOfRackAsync(db, rack.Id, token).ConfigureAwait(false);
            var responsible = ResponsiblePersonResolver.Resolve(device.ResponsiblePerson, floorResponsible);
            return new RackDeviceDto(new DeviceId(device.Id), device.Name, device.Kind, device.Model, device.PositionU, device.HeightU,
                facePorts.Select(SqliteRackQueryService.ToPortDto).ToArray(), DeviceInventory.ToDto(device), responsible.Own, responsible.Effective);
        }, ct).ConfigureAwait(false);
        _graph.Invalidate();
        return result;
    }

    /// <inheritdoc />
    public async Task RemoveDeviceAsync(RackId rackId, DeviceId deviceId, RackFace face, CancellationToken ct = default)
    {
        var removed = await _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditRacks, "desmontar este equipo", token, ResourceScopeTarget.Of(deviceId)).ConfigureAwait(false);
            var device = await db.Devices.Where(d => d.Id == deviceId.Value && d.RackId == rackId.Value)
                .Select(d => new { d.Name, d.PositionU, RackName = d.Rack!.Name })
                .FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (device is null) return false;

            await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
            // Borrado en servidor: la cascada de SQLite elimina puertos, conexiones y asignaciones del equipo.
            await db.Devices.Where(d => d.Id == deviceId.Value).ExecuteDeleteAsync(token).ConfigureAwait(false);
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Rack,
                $"{device.Name} desmontado de U{device.PositionU}", device.RackName, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            await tx.CommitAsync(token).ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
        if (removed) _graph.Invalidate();
    }

    private static async Task<RackEntity> RequireRackAsync(RackPulseDbContext db, RackId rackId, CancellationToken ct)
        => await db.Racks.AsNoTracking().FirstOrDefaultAsync(r => r.Id == rackId.Value, ct).ConfigureAwait(false)
            ?? throw new KeyNotFoundException($"No existe el rack {rackId.Value}.");

    /// <summary>Comprueba límites y solapamiento de U con el resto de equipos del rack.</summary>
    private static async Task EnsureFreeAsync(RackPulseDbContext db, RackEntity rack, int positionU, int heightU, Guid? ignore, CancellationToken ct)
    {
        if (positionU < 1 || positionU + heightU - 1 > rack.HeightU)
        {
            throw new ArgumentOutOfRangeException(nameof(positionU), $"La posición U{positionU} ({heightU}U) no cabe en un rack de {rack.HeightU}U.");
        }
        var top = positionU + heightU - 1;
        var clash = await db.Devices.AsNoTracking()
            .Where(d => d.RackId == rack.Id && d.Id != ignore && positionU <= d.PositionU + d.HeightU - 1 && d.PositionU <= top)
            .Select(d => d.Name)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        if (clash is not null)
        {
            throw new InvalidOperationException($"Las unidades U{positionU}–U{top} se solapan con {clash}.");
        }
    }

    /// <summary>Prefijo por defecto por tipo de equipo (compatibilidad; los nombres automáticos usan <see cref="INamingSchemeService"/>).</summary>
    internal static string CodePrefix(DeviceKind kind) => NamingSchemeDefaults.DevicePrefixFor(kind);
}
