using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Controls.Chassis;

/// <summary>Crea el control de chasis adecuado para cada tipo de equipo.</summary>
public static class ChassisFactory
{
    /// <summary>
    /// Devuelve la subclase de <see cref="ChassisBase"/> correspondiente a <see cref="RackDeviceDto.Kind"/>,
    /// con <see cref="ChassisBase.Device"/> ya asignado. Los tipos desconocidos usan un chasis genérico
    /// (marco + nombre/modelo + badge), nunca lanzan.
    /// </summary>
    /// <param name="device">Equipo a representar.</param>
    /// <param name="palette">Paleta ya resuelta para compartir entre chasis (opcional).</param>
    public static ChassisBase Create(RackDeviceDto device, PortBrushPalette? palette = null)
    {
        ArgumentNullException.ThrowIfNull(device);

        ChassisBase chassis = device.Kind switch
        {
            DeviceKind.Switch => new SwitchChassis(),
            DeviceKind.PatchPanel => new PatchPanelChassis(),
            DeviceKind.Router => new RouterChassis(),
            _ => new GenericChassis(),
        };

        chassis.InitialPalette = palette;
        chassis.Device = device;
        return chassis;
    }
}

/// <summary>Fallback seguro para tipos de equipo sin frontal específico.</summary>
internal sealed partial class GenericChassis : ChassisBase
{
    /// <inheritdoc />
    protected override void BuildFaceplate(Canvas surface, RackDeviceDto device)
    {
        _ = DrawChassisFrame(surface, device, showKindBadge: true);
    }
}
