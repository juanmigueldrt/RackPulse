using Microsoft.UI.Xaml;
using RackPulse.Contracts;
using Windows.Foundation;

namespace RackPulse.App.Controls.Chassis;

/// <summary>
/// Arrastre de un cable desde un puerto de <see cref="ChassisBase"/> (P2 · ORC-221). La posición se guarda en coordenadas de
/// la ventana (<c>GetCurrentPoint(null)</c>); <see cref="GetPosition"/> la traduce a cualquier elemento (con zoom y scroll).
/// </summary>
public sealed class PortDragEventArgs : EventArgs
{
    /// <summary>Crea los datos del arrastre.</summary>
    /// <param name="source">Chasis donde empezó el arrastre.</param>
    /// <param name="sourcePortId">Puerto origen.</param>
    /// <param name="sourceBounds">Rectángulo del puerto origen en coordenadas de <paramref name="source"/>.</param>
    /// <param name="rootPosition">Posición del puntero en coordenadas de la ventana.</param>
    /// <param name="targetChassis">Chasis bajo el puntero, o nulo.</param>
    /// <param name="targetPortId">Puerto bajo el puntero (puede ser el propio origen), o nulo.</param>
    public PortDragEventArgs(ChassisBase source, PortId sourcePortId, Rect sourceBounds, Point rootPosition, ChassisBase? targetChassis, PortId? targetPortId)
    {
        Source = source;
        SourcePortId = sourcePortId;
        SourceBounds = sourceBounds;
        RootPosition = rootPosition;
        TargetChassis = targetChassis;
        TargetPortId = targetPortId;
    }

    /// <summary>Chasis donde empezó el arrastre.</summary>
    public ChassisBase Source { get; }

    /// <summary>Puerto origen.</summary>
    public PortId SourcePortId { get; }

    /// <summary>Rectángulo del puerto origen en coordenadas de <see cref="Source"/>.</summary>
    public Rect SourceBounds { get; }

    /// <summary>Posición del puntero en coordenadas de la ventana.</summary>
    public Point RootPosition { get; }

    /// <summary>Chasis bajo el puntero (otro equipo del mismo bastidor o el propio origen), o nulo.</summary>
    public ChassisBase? TargetChassis { get; }

    /// <summary>Puerto bajo el puntero, o nulo si no hay ninguno.</summary>
    public PortId? TargetPortId { get; }

    /// <summary>Verdadero si hay un puerto destino distinto del origen.</summary>
    public bool HasValidTarget => TargetPortId is PortId target && target != SourcePortId;

    /// <summary>Posición del puntero relativa a <paramref name="relativeTo"/>.</summary>
    /// <param name="relativeTo">Elemento de referencia.</param>
    /// <returns>La posición, o <see cref="RootPosition"/> si no se puede transformar.</returns>
    public Point GetPosition(UIElement relativeTo) => ChassisBase.FromRoot(relativeTo, RootPosition);
}
