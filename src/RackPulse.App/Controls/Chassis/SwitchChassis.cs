using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Controls.Chassis;

/// <summary>
/// Frontal de un switch. Stub de M2-03: marco, orejas de montaje, nombre/modelo y badge de tipo.
/// La rejilla de puertos (RJ45 + SFP+) se completa en Ola 2 con <see cref="ChassisBase.AddPort"/>
/// dentro de la zona devuelta por <see cref="ChassisBase.DrawChassisFrame"/>.
/// </summary>
public sealed partial class SwitchChassis : ChassisBase
{
    /// <inheritdoc />
    protected override void BuildFaceplate(Canvas surface, RackDeviceDto device)
    {
        _ = DrawChassisFrame(surface, device, showKindBadge: true);
    }
}
