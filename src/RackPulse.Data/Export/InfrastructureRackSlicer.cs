using RackPulse.Contracts.Export;

namespace RackPulse.Data.Export;

/// <summary>
/// Recorta un paquete completo a un único rack autocontenido y topológicamente válido:
/// <list type="bullet">
/// <item>el rack, todos sus equipos y todos sus puertos (ambas caras);</item>
/// <item>todas las conexiones con algún extremo en un puerto del rack; si un latiguillo sale hacia otro rack, se incluye
/// el equipo remoto (con sus puertos) y la fila de su rack, para no dejar referencias rotas;</item>
/// <item>en cadena: las rosetas del cableado estructurado, sus conexiones de usuario y los equipos finales;</item>
/// <item>los cables de plano y asignaciones de red de esos puertos/rosetas, con sus redes;</item>
/// <item>las plantas implicadas (con todas sus habitaciones) y sus locales, y las plantillas de librería de los equipos.</item>
/// </list>
/// Mantiene el orden por ID del paquete de entrada (exportación reproducible).
/// </summary>
internal static class InfrastructureRackSlicer
{
    /// <summary>Recorta <paramref name="full"/> al rack <paramref name="rackId"/>.</summary>
    /// <param name="full">Paquete completo.</param>
    /// <param name="rackId">Rack.</param>
    /// <returns>Paquete <see cref="InfrastructureExportScope.SingleRack"/>.</returns>
    /// <exception cref="KeyNotFoundException">Si el rack no existe.</exception>
    public static InfrastructureExportPackage Slice(InfrastructureExportPackage full, Guid rackId)
    {
        ArgumentNullException.ThrowIfNull(full);
        if (full.Racks.All(r => r.Id != rackId))
        {
            throw new KeyNotFoundException("El rack que quieres exportar ya no existe.");
        }

        var portById = full.Ports.ToDictionary(p => p.Id);
        var deviceById = full.Devices.ToDictionary(d => d.Id);

        var deviceIds = full.Devices.Where(d => d.RackId == rackId).Select(d => d.Id).ToHashSet();
        var rackPortIds = full.Ports.Where(p => deviceIds.Contains(p.DeviceId)).Select(p => p.Id).ToHashSet();

        var connections = full.Connections
            .Where(c => (c.FromPortId is { } f && rackPortIds.Contains(f)) || (c.ToPortId is { } t && rackPortIds.Contains(t)))
            .ToList();

        // Equipos remotos al otro lado de un latiguillo entre racks.
        foreach (var c in connections)
        {
            foreach (var portId in new[] { c.FromPortId, c.ToPortId })
            {
                if (portId is { } id && portById.TryGetValue(id, out var port)) deviceIds.Add(port.DeviceId);
            }
        }

        var rackIds = new HashSet<Guid> { rackId };
        foreach (var id in deviceIds)
        {
            if (deviceById.TryGetValue(id, out var d)) rackIds.Add(d.RackId);
        }

        var outletIds = connections
            .Where(c => c.Kind == InfrastructureConnectionKind.StructuredCabling && c.ToOutletId is not null)
            .Select(c => c.ToOutletId!.Value)
            .ToHashSet();

        var userDrops = full.Connections
            .Where(c => c.Kind == InfrastructureConnectionKind.UserDrop && c.FromOutletId is { } o && outletIds.Contains(o))
            .ToList();
        var endpointIds = userDrops.Where(c => c.ToEndpointId is not null).Select(c => c.ToEndpointId!.Value).ToHashSet();
        var connectionIds = connections.Concat(userDrops).Select(c => c.Id).ToHashSet();

        var ports = full.Ports.Where(p => deviceIds.Contains(p.DeviceId)).ToList();
        var portIds = ports.Select(p => p.Id).ToHashSet();
        var outlets = full.Outlets.Where(o => outletIds.Contains(o.Id)).ToList();

        bool Within(Guid? portId, Guid? outletId) =>
            (portId is null || portIds.Contains(portId.Value)) && (outletId is null || outletIds.Contains(outletId.Value))
            && (portId is not null || outletId is not null);

        var cables = full.FloorPlanCables.Where(c => Within(c.FromPortId, c.ToOutletId)).ToList();
        var assignments = full.PortAssignments.Where(a => Within(a.PortId, a.OutletId)).ToList();
        var networkIds = assignments.Select(a => a.NetworkId).ToHashSet();

        var racks = full.Racks.Where(r => rackIds.Contains(r.Id)).ToList();
        var devices = full.Devices.Where(d => deviceIds.Contains(d.Id)).ToList();

        var roomIds = outlets.Where(o => o.RoomId is not null).Select(o => o.RoomId!.Value).ToHashSet();
        var floorIds = racks.Where(r => r.FloorId is not null).Select(r => r.FloorId!.Value)
            .Concat(outlets.Where(o => o.FloorId is not null).Select(o => o.FloorId!.Value))
            .Concat(cables.Select(c => c.FloorId))
            .Concat(assignments.Select(a => a.FloorId))
            .Concat(full.Rooms.Where(r => roomIds.Contains(r.Id)).Select(r => r.FloorId))
            .ToHashSet();
        var floors = full.Floors.Where(f => floorIds.Contains(f.Id)).ToList();
        var siteIds = floors.Select(f => f.SiteId).ToHashSet();

        var templateIds = devices.Where(d => d.TemplateId is not null).Select(d => d.TemplateId!.Value).ToHashSet();

        return new InfrastructureExportPackage
        {
            ExportedAtUtc = full.ExportedAtUtc,
            Scope = InfrastructureExportScope.SingleRack,
            SourceRackId = rackId,
            Sites = full.Sites.Where(s => siteIds.Contains(s.Id)).ToList(),
            Floors = floors,
            Rooms = full.Rooms.Where(r => floorIds.Contains(r.FloorId)).ToList(),
            DeviceTemplates = full.DeviceTemplates.Where(t => templateIds.Contains(t.Id)).ToList(),
            TemplatePorts = full.TemplatePorts.Where(t => templateIds.Contains(t.TemplateId)).ToList(),
            Networks = full.Networks.Where(n => networkIds.Contains(n.Id)).ToList(),
            Wlans = Array.Empty<WlanExportDto>(),
            Racks = racks,
            Devices = devices,
            Ports = ports,
            Outlets = outlets,
            Endpoints = full.Endpoints.Where(e => endpointIds.Contains(e.Id)).ToList(),
            Connections = full.Connections.Where(c => connectionIds.Contains(c.Id)).ToList(),
            FloorPlanCables = cables,
            PortAssignments = assignments,
        };
    }
}
