using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Controls.Chassis;

/// <summary>
/// Frontal de un router de 1U: nombre (monoespaciado) y modelo a la izquierda, una pequeña pantalla
/// de estado decorativa, una única fila de RJ45 agrupada en WAN (2 primeros) y LAN (resto) y, a la
/// derecha, las jaulas SFP+ separadas por una línea divisoria.
/// </summary>
/// <remarks>
/// <para>
/// A diferencia de <see cref="SwitchChassis"/>, los puertos van a escala 1 (sin transform) y en una
/// sola fila con paso de 32 px: la baja densidad y la pantalla distinguen el router de un switch.
/// </para>
/// <para>
/// Geometría en 1U (880 × 44 px, todo en píxeles enteros):
/// pantalla x = 190..236, y = 10..34 ·
/// rótulos de grupo y = 1..11 ·
/// RJ45 (huella 26×32) y = 11..43, con el conector en y = 13..31 y el número debajo ·
/// SFP+ (huella 30×30) y = 12..42, con la jaula en y = 14..30 (centrada con los RJ45).
/// RT-Edge-01 (8 RJ45 + 2 SFP+): WAN x = 254..312, LAN x = 334..520, divisoria x = 532, SFP+ x = 544..610.
/// RT-PERF-01 (8 RJ45): WAN x = 254..312, LAN x = 334..520, sin divisoria ni SFP+.
/// </para>
/// <para>
/// Decoración propia: pantalla (2) + rótulos WAN/LAN/SFP+ (3) + divisoria (1) = 6 elementos,
/// todos con <c>IsHitTestVisible = false</c>.
/// </para>
/// </remarks>
public sealed partial class RouterChassis : ChassisBase
{
    /// <summary>Ancho de la pantalla de estado decorativa.</summary>
    private const double DisplayWidth = 46;

    /// <summary>Alto de la pantalla de estado decorativa.</summary>
    private const double DisplayHeight = 24;

    /// <summary>Lado del indicador de estado dentro de la pantalla.</summary>
    private const double DisplayLedSize = 6;

    /// <summary>Separación entre la pantalla y el primer puerto.</summary>
    private const double DisplayGap = 18;

    /// <summary>Paso horizontal entre RJ45 (huella 26 + 6 de hueco).</summary>
    private const double Rj45Pitch = 32;

    /// <summary>Número de puertos RJ45 del grupo WAN (los primeros).</summary>
    private const int WanPortCount = 2;

    /// <summary>Separación extra entre el grupo WAN y el grupo LAN.</summary>
    private const double GroupGap = 16;

    /// <summary>Separación entre el último RJ45 y las jaulas SFP+ (la divisoria va en su centro).</summary>
    private const double SfpSectionGap = 24;

    /// <summary>Paso horizontal entre jaulas SFP+ (huella 30 + 6 de hueco).</summary>
    private const double SfpPitch = 36;

    /// <summary>Y de los rótulos de grupo (WAN / LAN / SFP+).</summary>
    private const double GroupLabelTop = 1;

    /// <summary>Alto de línea de los rótulos de grupo (texto de 8 px).</summary>
    private const double GroupLabelHeight = 10;

    /// <summary>Y de la fila de RJ45: justo debajo de los rótulos de grupo.</summary>
    private const double Rj45Top = GroupLabelTop + GroupLabelHeight;

    /// <inheritdoc />
    protected override void BuildFaceplate(Canvas surface, RackDeviceDto device)
    {
        // Sin badge: el router se reconoce por su pantalla y sus rótulos WAN/LAN.
        var area = DrawChassisFrame(surface, device, showKindBadge: false);

        // El marco común añade nombre y modelo, en ese orden: el primer TextBlock es el nombre.
        TextBlock? nameText = null;
        foreach (var child in surface.Children)
        {
            if (child is TextBlock text)
            {
                nameText = text;
                break;
            }
        }

        var rj45Footprint = PortVisualFactory.GetFootprint(PortMedium.Rj45);
        var sfpFootprint = PortVisualFactory.GetFootprint(PortMedium.SfpPlus);

        // Pantalla de estado decorativa (borde + indicador).
        var displayLeft = Math.Round(area.Left);
        var displayLed = new Ellipse
        {
            Width = DisplayLedSize,
            Height = DisplayLedSize,
            Margin = new Thickness(6, 0, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        var display = new Border
        {
            Width = DisplayWidth,
            Height = DisplayHeight,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
            Child = displayLed,
            IsHitTestVisible = false,
            UseLayoutRounding = true,
        };
        Canvas.SetLeft(display, displayLeft);
        Canvas.SetTop(display, Math.Round((RackUnitHeight - DisplayHeight) / 2));
        surface.Children.Add(display);

        // Puertos por medio, en orden de rejilla (fila, columna, número): el router usa una sola fila.
        var rj45Ports = new List<PortDto>();
        var sfpPorts = new List<PortDto>();
        foreach (var port in device.Ports)
        {
            (port.Medium == PortMedium.Rj45 ? rj45Ports : sfpPorts).Add(port);
        }

        rj45Ports.Sort(ComparePorts);
        sfpPorts.Sort(ComparePorts);

        var labels = new List<TextBlock>(3);
        var layer = CreatePortLayer(0, 0);
        var portsLeft = displayLeft + DisplayWidth + DisplayGap;

        // AddPort crea los sprites, el número y la celda de hit-testing del puerto y aplica su estado inicial. Conector arriba y número debajo: el rótulo de grupo queda sobre el conector.
        for (var i = 0; i < rj45Ports.Count; i++)
        {
            AddPort(layer, rj45Ports[i], portsLeft + Rj45X(i), Rj45Top, labelAbove: false);
        }

        var rj45Right = portsLeft;
        if (rj45Ports.Count > 0)
        {
            var wanCount = Math.Min(WanPortCount, rj45Ports.Count);
            var wanRight = portsLeft + Rj45X(wanCount - 1) + rj45Footprint.Width;
            labels.Add(AddGroupLabel(surface, "WAN", portsLeft, wanRight - portsLeft));

            rj45Right = portsLeft + Rj45X(rj45Ports.Count - 1) + rj45Footprint.Width;
            if (rj45Ports.Count > wanCount)
            {
                var lanLeft = portsLeft + Rj45X(wanCount);
                labels.Add(AddGroupLabel(surface, "LAN", lanLeft, rj45Right - lanLeft));
            }
        }

        Rectangle? divider = null;
        if (sfpPorts.Count > 0)
        {
            var sfpLeft = rj45Ports.Count > 0 ? rj45Right + SfpSectionGap : portsLeft;

            // La jaula SFP+ (16 px) se centra en vertical con el conector RJ45 (18 px).
            var sfpTop = Rj45Top + ((PortVisualFactory.Rj45Height - PortVisualFactory.SfpHeight) / 2);
            for (var i = 0; i < sfpPorts.Count; i++)
            {
                AddPort(layer, sfpPorts[i], sfpLeft + (i * SfpPitch), sfpTop, labelAbove: false);
            }

            var sfpWidth = ((sfpPorts.Count - 1) * SfpPitch) + sfpFootprint.Width;
            labels.Add(AddGroupLabel(surface, "SFP+", sfpLeft, sfpWidth));

            if (rj45Ports.Count > 0)
            {
                divider = new Rectangle
                {
                    Width = 1,
                    Height = RackUnitHeight - 16,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(divider, rj45Right + (SfpSectionGap / 2));
                Canvas.SetTop(divider, 8);
                surface.Children.Add(divider);
            }
        }

        // Se registra después del marco común: en cada cambio de tema se ejecuta tras su applier,
        // así el nombre conserva la fuente monoespaciada.
        RegisterThemeApplier(p =>
        {
            if (nameText is not null)
            {
                nameText.FontFamily = p.MonoFont;
            }

            display.Background = p.Canvas;
            display.BorderBrush = p.Border;
            displayLed.Fill = p.LinkUp;

            foreach (var label in labels)
            {
                label.Foreground = p.TextSecondary;
                label.FontFamily = p.MonoFont;
            }

            if (divider is not null)
            {
                divider.Fill = p.Border;
            }
        });
    }

    /// <summary>X relativa de un RJ45 por índice: paso fijo más el hueco entre los grupos WAN y LAN.</summary>
    private static double Rj45X(int index)
        => (index * Rj45Pitch) + (index >= WanPortCount ? GroupGap : 0);

    private static int ComparePorts(PortDto a, PortDto b)
    {
        var byRow = a.Row.CompareTo(b.Row);
        if (byRow != 0)
        {
            return byRow;
        }

        var byColumn = a.Column.CompareTo(b.Column);
        return byColumn != 0 ? byColumn : a.Number.CompareTo(b.Number);
    }

    /// <summary>Añade un rótulo de grupo de 8 px centrado sobre el tramo indicado.</summary>
    private static TextBlock AddGroupLabel(Canvas surface, string text, double left, double width)
    {
        var label = new TextBlock
        {
            Text = text,
            FontSize = 8,
            Width = width,
            Height = GroupLabelHeight,
            LineHeight = GroupLabelHeight,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextAlignment = TextAlignment.Center,
            TextWrapping = TextWrapping.NoWrap,
            IsHitTestVisible = false,
            UseLayoutRounding = true,
        };
        Canvas.SetLeft(label, left);
        Canvas.SetTop(label, GroupLabelTop);
        surface.Children.Add(label);
        return label;
    }
}
