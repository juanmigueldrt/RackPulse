using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Controls.Chassis;

/// <summary>
/// Frontal de un switch de 1U (o más): nombre/modelo a la izquierda, rejilla RJ45 de 2 filas
/// (impares arriba, pares abajo) en bloques de 12 puertos y, a la derecha, las jaulas SFP+
/// separadas por una línea divisoria.
/// </summary>
/// <remarks>
/// <para>
/// El visual de un puerto (<see cref="PortVisualFactory.GetFootprint"/>) mide 26×32 (RJ45) y 30×30 (SFP+)
/// unidades con número y borde de resaltado incluidos: dos filas ocupan 64 unidades y no caben en los
/// 44 px de 1U. Por eso los puertos se colocan, en unidades sin escalar, dentro de una única capa
/// <see cref="Canvas"/> con un <see cref="ScaleTransform"/> compartido (un solo transform por chasis,
/// nunca por puerto). En 1U la escala es (44 − 4) / 64 = 0,625: cada fila mide 20 px y la rejilla
/// ocupa y = 2..42 px. Si el contenido no cupiera a lo ancho, la escala se reduce para que quepa.
/// </para>
/// <para>
/// Geometría en 1U (escala 0,625, zona de puertos x = 190..850 sin badge):
/// SW-Core-01 (48 RJ45 + 4 SFP+): RJ45 x = 190..696,25 px, divisoria en x ≈ 704, SFP+ x = 711,25..797,5 px.
/// SW-Access-01 (24 RJ45 + 2 SFP+): RJ45 x = 190..436,25 px, divisoria en x ≈ 444, SFP+ x = 451,25..492,5 px.
/// </para>
/// </remarks>
public sealed partial class SwitchChassis : ChassisBase
{
    /// <summary>Paso horizontal entre columnas RJ45 (huella 26 + 6 de hueco), en unidades sin escalar.</summary>
    private const double Rj45Pitch = 32;

    /// <summary>Columnas por bloque (6 columnas × 2 filas = 12 puertos).</summary>
    private const int ColumnsPerBlock = 6;

    /// <summary>Separación extra entre bloques de 12, en unidades sin escalar (10 px a escala 0,625).</summary>
    private const double BlockGap = 16;

    /// <summary>Separación entre el último bloque RJ45 y las jaulas SFP+ (la divisoria va en su centro).</summary>
    private const double SfpSectionGap = 24;

    /// <summary>Paso horizontal entre jaulas SFP+ (huella 30 + 6 de hueco), en unidades sin escalar.</summary>
    private const double SfpPitch = 36;

    /// <summary>Margen vertical mínimo, en píxeles, entre la rejilla y el borde del chasis (por lado).</summary>
    private const double VerticalMargin = 2;

    /// <inheritdoc />
    protected override void BuildFaceplate(Canvas surface, RackDeviceDto device)
    {
        // Sin badge: con 48 RJ45 + 4 SFP+ el contenido ocupa ~608 px y la zona con badge solo tiene 578.
        var area = DrawChassisFrame(surface, device, showKindBadge: false);

        var rj45Footprint = PortVisualFactory.GetFootprint(PortMedium.Rj45);
        var sfpFootprint = PortVisualFactory.GetFootprint(PortMedium.SfpPlus);
        var rowHeight = rj45Footprint.Height;
        var gridHeight = 2 * rowHeight;

        // Primera pasada: rango de columnas por medio y si las SFP+ usan dos filas.
        int rj45MinColumn = int.MaxValue, rj45MaxColumn = int.MinValue;
        int sfpMinColumn = int.MaxValue, sfpMaxColumn = int.MinValue;
        var sfpTwoRows = false;
        foreach (var port in device.Ports)
        {
            if (port.Medium == PortMedium.Rj45)
            {
                rj45MinColumn = Math.Min(rj45MinColumn, port.Column);
                rj45MaxColumn = Math.Max(rj45MaxColumn, port.Column);
            }
            else
            {
                sfpMinColumn = Math.Min(sfpMinColumn, port.Column);
                sfpMaxColumn = Math.Max(sfpMaxColumn, port.Column);
                sfpTwoRows |= port.Row > 0;
            }
        }

        var hasRj45 = rj45MaxColumn >= rj45MinColumn;
        var hasSfp = sfpMaxColumn >= sfpMinColumn;
        if (!hasRj45 && !hasSfp)
        {
            return;
        }

        // Ancho del contenido en unidades sin escalar.
        var rj45Width = hasRj45 ? Rj45X(rj45MaxColumn - rj45MinColumn) + rj45Footprint.Width : 0;
        var sfpLeft = hasRj45 ? rj45Width + SfpSectionGap : 0;
        var sfpWidth = hasSfp ? ((sfpMaxColumn - sfpMinColumn) * SfpPitch) + sfpFootprint.Width : 0;
        var contentWidth = hasSfp ? sfpLeft + sfpWidth : rj45Width;

        // Escala: la mayor que deja 2 px arriba y abajo (0,625 en 1U), limitada a 1 y al ancho disponible.
        var chassisHeight = GetHeightForUnits(device.HeightU);
        var scale = Math.Min(1.0, (chassisHeight - (2 * VerticalMargin)) / gridHeight);
        if (contentWidth * scale > area.Width && contentWidth > 0)
        {
            scale = area.Width / contentWidth;
        }

        var layerLeft = Math.Round(area.Left);
        var layerTop = Math.Round((chassisHeight - (gridHeight * scale)) / 2);

        // Capa de puertos: sin fondo (no intercepta el puntero), solo sus hijos responden al hover.
        var layer = new Canvas
        {
            Width = contentWidth,
            Height = gridHeight,
            RenderTransform = new ScaleTransform { ScaleX = scale, ScaleY = scale },
        };
        Canvas.SetLeft(layer, layerLeft);
        Canvas.SetTop(layer, layerTop);
        surface.Children.Add(layer);

        // AddPort registra el puerto (Tag = PortId, hover compartido) y aplica su estado inicial con
        // PortVisualState.Apply (LED Up/Down/Free, opacidad Disabled, punto PoE).
        var sfpTop = (gridHeight - sfpFootprint.Height) / 2;
        var sfpRowOffset = (rowHeight - sfpFootprint.Height) / 2;
        foreach (var port in device.Ports)
        {
            if (port.Medium == PortMedium.Rj45)
            {
                var top = port.Row == 0 ? 0 : rowHeight;
                AddPort(layer, port, Rj45X(port.Column - rj45MinColumn), top, labelAbove: port.Row == 0);
            }
            else
            {
                var left = sfpLeft + ((port.Column - sfpMinColumn) * SfpPitch);
                var top = sfpTwoRows ? (port.Row == 0 ? 0 : rowHeight) + sfpRowOffset : sfpTop;
                AddPort(layer, port, left, top, labelAbove: sfpTwoRows && port.Row == 0);
            }
        }

        // Única decoración propia (presupuesto ADR-002 §8: marco 7 + divisoria 1 = 8 por U).
        if (hasRj45 && hasSfp)
        {
            var dividerHeight = Math.Round(gridHeight * scale) - 4;
            var divider = new Rectangle
            {
                Width = 1,
                Height = Math.Max(1, dividerHeight),
                IsHitTestVisible = false,
            };
            Canvas.SetLeft(divider, Math.Round(layerLeft + ((rj45Width + (SfpSectionGap / 2)) * scale)));
            Canvas.SetTop(divider, layerTop + 2);
            surface.Children.Add(divider);
            RegisterThemeApplier(p => divider.Fill = p.Border);
        }
    }

    /// <summary>X sin escalar de una columna RJ45 relativa: paso fijo más el hueco de cada bloque de 12 anterior.</summary>
    private static double Rj45X(int relativeColumn)
        => (relativeColumn * Rj45Pitch) + ((relativeColumn / ColumnsPerBlock) * BlockGap);
}
