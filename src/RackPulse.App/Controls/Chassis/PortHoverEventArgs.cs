using Microsoft.UI.Xaml;
using RackPulse.Contracts;

namespace RackPulse.App.Controls.Chassis;

/// <summary>Datos de entrada/salida del puntero sobre un puerto de un chasis.</summary>
/// <param name="PortId">Puerto bajo el puntero.</param>
/// <param name="Anchor">Visual del puerto, útil para anclar un tooltip o flyout.</param>
public sealed record PortHoverEventArgs(PortId PortId, FrameworkElement Anchor);
