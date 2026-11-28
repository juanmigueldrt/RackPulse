using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>
/// Edición en memoria de la disposición de racks por caras. Un equipo ocupa sus U en las dos caras
/// (mismo <see cref="DeviceId"/>); cada cara muestra solo sus puertos.
/// </summary>
public sealed class MockRackLayoutEditService : IRackLayoutEditService
{
    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockRackLayoutEditService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task<RackFaceDto?> GetRackFaceAsync(RackId rackId, RackFace face, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var rack = _store.Racks.FirstOrDefault(r => r.Id == rackId);
            RackFaceDto? result = rack is null
                ? null
                : new RackFaceDto(rack.Id, rack.Name, face, rack.HeightU, rack.FaceList(face).OrderByDescending(d => d.PositionU).ToArray());
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task MoveDeviceAsync(RackDevicePlacementDto placement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(placement);
        lock (_store.Gate)
        {
            var rack = _store.RackOf(placement.RackId);
            var device = rack.FaceList(placement.Face).FirstOrDefault(d => d.Id == placement.DeviceId)
                ?? throw new KeyNotFoundException("El equipo no está en esta cara del rack.");
            EnsureFree(rack, placement.PositionU, device.HeightU, device.Id);
            var from = device.PositionU;
            foreach (var list in new[] { rack.Front, rack.Back })
            {
                var i = list.FindIndex(d => d.Id == device.Id);
                if (i >= 0) list[i] = list[i] with { PositionU = placement.PositionU };
            }
            _store.Log(ActivitySeverity.Info, ActivityCategory.Rack, $"{device.Name} movido de U{from} a U{placement.PositionU}", rack.Name);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<RackDeviceDto> AddDeviceFromTemplateAsync(RackId rackId, DeviceTemplateId templateId, int positionU, RackFace face, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var rack = _store.RackOf(rackId);
            var template = _store.Templates.FirstOrDefault(t => t.Id == templateId)
                ?? throw new KeyNotFoundException("No existe la plantilla.");
            EnsureFree(rack, positionU, template.HeightU, null);

            var prefix = template.Kind switch
            {
                DeviceKind.Switch => "SW",
                DeviceKind.Router => "RT",
                DeviceKind.PatchPanel => "PP",
                DeviceKind.Server => "SRV",
                DeviceKind.Ups => "UPS",
                DeviceKind.Firewall => "FW",
                _ => "ACC",
            };
            var n = 1;
            string name;
            do
            {
                name = $"{prefix}-{rack.Name.Replace("RACK-", string.Empty, StringComparison.Ordinal)}-{n++:00}";
            }
            while (rack.Front.Any(d => d.Name == name));

            var id = new DeviceId(Guid.NewGuid());
            RackDeviceDto Build(RackFace f) => new(
                id,
                name,
                template.Kind,
                $"{template.Vendor} {template.Model}",
                positionU,
                template.HeightU,
                template.Ports.Where(p => p.Face == f).Select(p => new PortDto(
                    new PortId(Guid.NewGuid()),
                    p.Number,
                    p.Medium,
                    PortLinkState.Free,
                    template.Kind == DeviceKind.PatchPanel ? null : p.Medium == PortMedium.SfpPlus ? "10GbE SFP+" : "1GbE",
                    null,
                    p.PoE,
                    p.Row,
                    p.Column)).ToArray());

            var front = Build(RackFace.Front);
            var back = Build(RackFace.Back);
            rack.Front.Add(front);
            rack.Back.Add(back);
            _store.Log(ActivitySeverity.Info, ActivityCategory.Rack,
                $"Montado {template.Vendor} {template.Model} ({template.HeightU}U) en U{positionU} como {name}", rack.Name);
            return Task.FromResult(face == RackFace.Front ? front : back);
        }
    }

    /// <inheritdoc />
    public Task RemoveDeviceAsync(RackId rackId, DeviceId deviceId, RackFace face, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var rack = _store.RackOf(rackId);
            var device = rack.FaceList(face).FirstOrDefault(d => d.Id == deviceId);
            if (device is null) return Task.CompletedTask;
            rack.Front.RemoveAll(d => d.Id == deviceId);
            rack.Back.RemoveAll(d => d.Id == deviceId);
            _store.Log(ActivitySeverity.Warning, ActivityCategory.Rack, $"{device.Name} desmontado de U{device.PositionU}", rack.Name);
        }
        return Task.CompletedTask;
    }

    /// <summary>Comprueba límites y solapamiento de U (en la cara frontal, que contiene todos los equipos).</summary>
    private static void EnsureFree(MockWorkspaceStore.RackState rack, int positionU, int heightU, DeviceId? ignore)
    {
        if (positionU < 1 || positionU + heightU - 1 > rack.HeightU)
        {
            throw new ArgumentOutOfRangeException(nameof(positionU), $"La posición U{positionU} ({heightU}U) no cabe en un rack de {rack.HeightU}U.");
        }
        var top = positionU + heightU - 1;
        var clash = rack.Front.FirstOrDefault(d => d.Id != ignore && positionU <= d.PositionU + d.HeightU - 1 && d.PositionU <= top);
        if (clash is not null)
        {
            throw new InvalidOperationException($"Las unidades U{positionU}–U{top} se solapan con {clash.Name}.");
        }
    }
}
