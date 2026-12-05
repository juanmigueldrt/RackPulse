using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Media;

namespace RackPulse.App.Controls.Ports;

/// <summary>
/// Pinceles de composición de un chasis (ADR-002 §7, Plan B), resueltos desde <see cref="PortBrushPalette"/>
/// (tokens <c>Rp*</c> de <c>Themes/UniFiTheme.xaml</c>). Todos los <c>SpriteVisual</c> de puertos del chasis
/// comparten estas instancias: un cambio de tema solo actualiza <see cref="CompositionColorBrush.Color"/> de
/// cada pincel (≈ 11 escrituras) y se propaga a todos los puertos sin recorrer el árbol.
/// </summary>
public sealed class CompositionPortPalette
{
    /// <summary>Crea los pinceles con los colores de <paramref name="palette"/>.</summary>
    public CompositionPortPalette(Compositor compositor, PortBrushPalette palette)
    {
        ArgumentNullException.ThrowIfNull(compositor);
        ArgumentNullException.ThrowIfNull(palette);

        Surface = compositor.CreateColorBrush();
        Elevated = compositor.CreateColorBrush();
        Border = compositor.CreateColorBrush();
        LinkUp = compositor.CreateColorBrush();
        LinkDown = compositor.CreateColorBrush();
        Attention = compositor.CreateColorBrush();
        PortFree = compositor.CreateColorBrush();
        Poe = compositor.CreateColorBrush();
        Accent = compositor.CreateColorBrush();
        TextSecondary = compositor.CreateColorBrush();
        Canvas = compositor.CreateColorBrush();
        Socket = compositor.CreateColorBrush();
        Update(palette);
    }

    /// <summary><c>RpSurfaceBrush</c>: cuerpo de las jaulas SFP+.</summary>
    public CompositionColorBrush Surface { get; }

    /// <summary><c>RpElevatedBrush</c>: fondo del resaltado.</summary>
    public CompositionColorBrush Elevated { get; }

    /// <summary><c>RpBorderBrush</c>: contornos de conector.</summary>
    public CompositionColorBrush Border { get; }

    /// <summary><c>RpLinkUpBrush</c>: LED con enlace.</summary>
    public CompositionColorBrush LinkUp { get; }

    /// <summary><c>RpLinkDownBrush</c>: cable averiado (anotado, ORC-271).</summary>
    public CompositionColorBrush LinkDown { get; }

    /// <summary><c>DsFillSystemAttentionBrush</c>: contorno de un puerto planificado (ORC-271).</summary>
    public CompositionColorBrush Attention { get; }

    /// <summary><c>RpPortFreeBrush</c>: LED de puerto libre o deshabilitado, conector pasivo libre.</summary>
    public CompositionColorBrush PortFree { get; }

    /// <summary><c>RpPoeBrush</c>: punto PoE y marca ámbar del panel pasivo.</summary>
    public CompositionColorBrush Poe { get; }

    /// <summary><c>RpAccentBrush</c>: marco de resaltado.</summary>
    public CompositionColorBrush Accent { get; }

    /// <summary><c>RpTextSecondaryBrush</c>: conector pasivo ocupado.</summary>
    public CompositionColorBrush TextSecondary { get; }

    /// <summary><c>RpCanvasBrush</c>.</summary>
    public CompositionColorBrush Canvas { get; }

    /// <summary>Hueco del conector (siempre el <c>RpSurfaceColor</c> oscuro, igual que <see cref="PortBrushPalette.Socket"/>).</summary>
    public CompositionColorBrush Socket { get; }

    /// <summary>Color de un pincel XAML del tema (los tokens <c>Rp*</c> son <see cref="SolidColorBrush"/>).</summary>
    public static Windows.UI.Color ColorOf(Brush? brush) => brush is SolidColorBrush solid ? solid.Color : Colors.Gray;

    /// <summary>Actualiza en sitio los colores (cambio de tema): O(1), sin tocar ningún visual.</summary>
    public void Update(PortBrushPalette palette)
    {
        ArgumentNullException.ThrowIfNull(palette);
        Set(Surface, palette.Surface);
        Set(Elevated, palette.Elevated);
        Set(Border, palette.Border);
        Set(LinkUp, palette.LinkUp);
        Set(LinkDown, palette.LinkDown);
        Set(Attention, palette.Attention);
        Set(PortFree, palette.PortFree);
        Set(Poe, palette.Poe);
        Set(Accent, palette.Accent);
        Set(TextSecondary, palette.TextSecondary);
        Set(Canvas, palette.Canvas);
        Set(Socket, palette.Socket);
    }

    private static void Set(CompositionColorBrush target, Brush source)
    {
        var color = ColorOf(source);
        if (target.Color != color)
        {
            target.Color = color;
        }
    }
}
