using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Controls.Chassis;

/// <summary>
/// Frontal de un router. Stub de M2-03: marco y nombre/modelo.
/// Los puertos se completan en Ola 2 con <see cref="ChassisBase.AddPort"/>.
/// </summary>
public sealed partial class RouterChassis : ChassisBase
{
    /// <inheritdoc />
    protected override void BuildFaceplate(Canvas surface, RackDeviceDto device)
    {
        _ = DrawChassisFrame(surface, device, showKindBadge: false);
    }
}
