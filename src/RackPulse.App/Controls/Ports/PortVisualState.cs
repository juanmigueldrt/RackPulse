using Microsoft.UI.Xaml;
using RackPulse.Contracts;

namespace RackPulse.App.Controls.Ports;

/// <summary>
/// Aplica estado de enlace y resaltado a un puerto creado por <see cref="PortVisualFactory"/>,
/// cambiando pinceles y opacidades en sitio (O(1), sin recrear elementos ni buscar por nombre).
/// </summary>
public static class PortVisualState
{
    /// <summary>Opacidad de un puerto deshabilitado.</summary>
    public const double DisabledOpacity = 0.4;

    /// <summary>Opacidad del contorno de un puerto incompleto (<see cref="PortLinkState.Down"/>, borde atenuado).</summary>
    public const double DownOutlineOpacity = 0.5;

    /// <summary>Aplica el estado con la paleta que el puerto ya tenga asignada.</summary>
    public static void Apply(FrameworkElement port, PortLinkState state, bool highlighted)
        => Apply(port, state, highlighted, null);

    /// <summary>Aplica el estado de enlace y el resaltado al puerto.</summary>
    /// <param name="port">Visual raíz devuelto por <see cref="PortVisualFactory"/>.</param>
    /// <param name="state">Estado de enlace.</param>
    /// <param name="highlighted">Resaltado (borde de acento y fondo elevado).</param>
    /// <param name="palette">Paleta a usar (p. ej. la nueva tras un cambio de tema); nula = la actual del puerto.</param>
    public static void Apply(FrameworkElement port, PortLinkState state, bool highlighted, PortBrushPalette? palette = null)
    {
        ArgumentNullException.ThrowIfNull(port);

        if (!PortVisualFactory.TryGetParts(port, out var parts))
        {
            // Visual ajeno a la factoría: solo se puede reflejar el estado deshabilitado.
            port.Opacity = state == PortLinkState.Disabled ? DisabledOpacity : 1.0;
            return;
        }

        var p = palette ?? parts.Palette;
        parts.Palette = p;
        parts.State = state;
        parts.Highlighted = highlighted;

        // Contenedor de resaltado: borde de 1 px en acento y fondo ligeramente más claro.
        parts.Root.BorderBrush = highlighted ? p.Accent : p.Transparent;
        parts.Root.Background = highlighted ? p.Elevated : p.Transparent;
        parts.Root.Opacity = state == PortLinkState.Disabled ? DisabledOpacity : 1.0;

        // Cuerpo del conector.
        var outlineOpacity = state == PortLinkState.Down ? DownOutlineOpacity : 1.0;
        // Contorno: Planificado = atención, Averiado = rojo, resto = borde del tema (ORC-271).
        var contour = state switch
        {
            PortLinkState.Planned => p.Attention,
            PortLinkState.Faulty => p.LinkDown,
            _ => p.Border,
        };
        parts.Outline.Stroke = contour;
        parts.Outline.Opacity = outlineOpacity;
        if (parts.InnerCage is null)
        {
            parts.Outline.Fill = p.Socket;
        }
        else
        {
            parts.Outline.Fill = p.Surface;
            parts.InnerCage.Fill = p.Socket;
            parts.InnerCage.Stroke = contour;
            parts.InnerCage.Opacity = outlineOpacity;
        }

        // LED de estado.
        parts.Led.Fill = state switch
        {
            PortLinkState.Up => p.LinkUp,
            PortLinkState.Down => p.Poe, // Incompleto: marca ámbar, sin LED rojo
            PortLinkState.Faulty => p.LinkDown,
            _ => p.PortFree,
        };

        if (parts.Poe is not null)
        {
            parts.Poe.Fill = p.Poe;
        }

        parts.Label.Foreground = highlighted ? p.TextPrimary : p.TextSecondary;
        parts.Label.FontFamily = p.MonoFont;
    }

    /// <summary>Reaplica el último estado conocido del puerto con una paleta nueva (cambio de tema).</summary>
    public static void Reapply(FrameworkElement port, PortBrushPalette palette)
    {
        ArgumentNullException.ThrowIfNull(port);
        ArgumentNullException.ThrowIfNull(palette);

        if (PortVisualFactory.TryGetParts(port, out var parts))
        {
            Apply(port, parts.State, parts.Highlighted, palette);
        }
    }

    /// <summary>Reaplica la paleta a todos los puertos indicados (p. ej. tras <c>ActualThemeChanged</c>).</summary>
    public static void ReapplyAll(IEnumerable<FrameworkElement> ports, PortBrushPalette palette)
    {
        ArgumentNullException.ThrowIfNull(ports);
        ArgumentNullException.ThrowIfNull(palette);

        foreach (var port in ports)
        {
            Reapply(port, palette);
        }
    }

    /// <summary>Último estado aplicado al puerto, si se creó con <see cref="PortVisualFactory"/>.</summary>
    public static bool TryGetState(FrameworkElement port, out PortLinkState state, out bool highlighted)
    {
        if (port is not null && PortVisualFactory.TryGetParts(port, out var parts))
        {
            state = parts.State;
            highlighted = parts.Highlighted;
            return true;
        }

        state = default;
        highlighted = false;
        return false;
    }
}
