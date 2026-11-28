using Microsoft.UI.Xaml;
using RackPulse.Contracts;
using Windows.Foundation;

namespace RackPulse.App.Controls.Chassis;

/// <summary>Datos de entrada/salida del puntero sobre un puerto de un chasis.</summary>
/// <param name="PortId">Puerto bajo el puntero.</param>
/// <param name="Anchor">Elemento de anclaje del tooltip o flyout. En el Plan B (ADR-002 §7) es el <see cref="ChassisBase"/>.</param>
/// <param name="AnchorBounds">
/// Rectángulo del puerto en coordenadas de <paramref name="Anchor"/>, o nulo si el ancla es el propio puerto.
/// </param>
public sealed record PortHoverEventArgs(PortId PortId, FrameworkElement Anchor, Rect? AnchorBounds = null);
