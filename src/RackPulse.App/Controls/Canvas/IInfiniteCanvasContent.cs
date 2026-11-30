using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RackPulse.Core.Canvas;

// Mismo namespace que InfiniteCanvasHost (no "Controls.Canvas": ocultaría Microsoft.UI.Xaml.Controls.Canvas).
namespace RackPulse.App.Controls.InfiniteCanvas;

/// <summary>Fase de un evento de puntero que el <see cref="InfiniteCanvasHost"/> reenvía a su contenido.</summary>
public enum HostPointerKind
{
    /// <summary>Botón pulsado.</summary>
    Pressed,

    /// <summary>Puntero movido.</summary>
    Moved,

    /// <summary>Botón liberado.</summary>
    Released,
}

/// <summary>
/// Contenido de un <see cref="InfiniteCanvasHost"/> que conoce sus límites de mundo reales (ORC-233), aporta los
/// pinceles de fondo/rejilla y recibe el puntero de TODO el viewport (no solo dentro de sus bounds de layout).
/// </summary>
public interface IInfiniteCanvasContent
{
    /// <summary>Límites de mundo del contenido (pueden ser negativos o exceder el marco del plano).</summary>
    CanvasRect ContentBounds { get; }

    /// <summary>Paso base de la rejilla en px de mundo (p. ej. 1 m del plano).</summary>
    double GridBaseStepWorld { get; }

    /// <summary>Pincel de fondo del lienzo infinito (lo pinta el host en todo el viewport).</summary>
    Brush? SurfaceBrush { get; }

    /// <summary>Pincel de las líneas de la rejilla infinita.</summary>
    Brush? GridBrush { get; }

    /// <summary>Se lanza cuando cambian límites, escala o pinceles (tema).</summary>
    event EventHandler? ContentChanged;

    /// <summary>
    /// Recibe un evento de puntero del host (que no sea pan). Las coordenadas se obtienen con
    /// <c>e.GetCurrentPoint(content)</c> y pueden ser de mundo arbitrarias (negativas o fuera del plano).
    /// </summary>
    /// <param name="e">Evento original (marcar <c>Handled</c> si se consume).</param>
    /// <param name="kind">Fase del evento.</param>
    void RouteHostPointer(PointerRoutedEventArgs e, HostPointerKind kind);
}
