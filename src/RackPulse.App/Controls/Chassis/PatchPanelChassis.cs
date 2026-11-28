using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

namespace RackPulse.App.Controls.Chassis;

/// <summary>
/// Frontal de un panel de parcheo (infraestructura pasiva): nombre en monoespaciada y modelo a la
/// izquierda, y conectores sin LED en filas de 24, agrupados de 6 en 6 bajo una franja de etiquetas.
/// </summary>
/// <remarks>
/// <para>
/// Render pasivo: la raíz de cada puerto la crea <see cref="PortVisualFactory"/> (así queda inscrita en
/// su tabla de piezas y <see cref="PortVisualState.Apply"/> le aplica resaltado, tema y opacidad de
/// deshabilitado igual que en el resto de chasis), pero el contorno RJ45, el LED y el punto PoE se
/// retiran del árbol visual y se sustituyen por un cuerpo de conector plano y una marca ámbar.
/// El LED retirado se conserva solo como señal: cuando <c>Apply</c> le cambia el pincel (cambio de
/// estado o de tema) un único manejador compartido repinta el conector.
/// </para>
/// <para>
/// Geometría (px enteros, zona de puertos x = 190..850): puerto de 24 px de ancho, paso 26, grupos de 6
/// separados 10 px → grupos en x = 190, 356, 522 y 688; la fila acaba en x = 842.
/// 1U 24p: una fila de 32 px en y = 6..38. 2U 48p: dos filas de 32 px en y = 8..40 y 48..80.
/// 1U 48p (compacto): dos filas de 19 px en y = 2..21 y 23..42.
/// Decoración propia: una sola <see cref="Path"/> con todas las franjas (marco 7 + 1 = 8 en 1U).
/// </para>
/// </remarks>
public sealed partial class PatchPanelChassis : ChassisBase
{
    /// <summary>Ancho de la raíz de un puerto (borde de resaltado incluido).</summary>
    private const double PortWidth = 24;

    /// <summary>Paso horizontal entre puertos (24 + 2 de hueco).</summary>
    private const double PortPitch = 26;

    /// <summary>Puertos por grupo.</summary>
    private const int PortsPerGroup = 6;

    /// <summary>Separación extra entre grupos de 6.</summary>
    private const double GroupGap = 10;

    /// <summary>Ancho del cuerpo del conector y de la marca ámbar.</summary>
    private const double ConnectorWidth = 16;

    /// <summary>Alto de fila normal (borde 1 + relleno 1 + etiqueta 10 + conector 18 + relleno 1 + borde 1).</summary>
    private const double RowHeight = 32;

    /// <summary>Separación entre filas normales.</summary>
    private const double RowGap = 8;

    /// <summary>Alto de fila compacta (borde 1 + etiqueta 8 + conector 9 + borde 1), para 2 filas en 1U.</summary>
    private const double CompactRowHeight = 19;

    /// <summary>Separación entre filas compactas.</summary>
    private const double CompactRowGap = 2;

    /// <summary>Margen vertical mínimo entre las filas y el borde del chasis (por lado).</summary>
    private const double VerticalMargin = 2;

    private readonly List<PassivePort> passivePorts = new();
    private DependencyPropertyChangedCallback? ledFillChanged;

    /// <inheritdoc />
    protected override void BuildFaceplate(Canvas surface, RackDeviceDto device)
    {
        passivePorts.Clear();

        var area = DrawChassisFrame(surface, device, showKindBadge: false);

        // Nombre del panel en monoespaciada (el marco lo pinta con la fuente de interfaz): el nombre es
        // el primer TextBlock del marco; este applier se ejecuta después del suyo en cada cambio de tema.
        foreach (var child in surface.Children)
        {
            if (child is TextBlock name)
            {
                RegisterThemeApplier(p => name.FontFamily = p.MonoFont);
                break;
            }
        }

        if (device.Ports.Count == 0)
        {
            return;
        }

        int minColumn = int.MaxValue, maxColumn = int.MinValue, maxRow = 0;
        foreach (var port in device.Ports)
        {
            minColumn = Math.Min(minColumn, port.Column);
            maxColumn = Math.Max(maxColumn, port.Column);
            maxRow = Math.Max(maxRow, port.Row);
        }

        var rows = maxRow + 1;
        var columns = maxColumn - minColumn + 1;
        var groups = ((columns - 1) / PortsPerGroup) + 1;

        // Filas normales si caben; si no (48 puertos en 1U), filas compactas.
        var chassisHeight = GetHeightForUnits(device.HeightU);
        var available = chassisHeight - (2 * VerticalMargin);
        var compact = (rows * RowHeight) + ((rows - 1) * RowGap) > available;
        var rowHeight = compact ? CompactRowHeight : RowHeight;
        var rowGap = compact ? CompactRowGap : RowGap;
        var chrome = compact ? 1.0 : 2.0;               // borde (1) + relleno (0 o 1) de la raíz
        var labelHeight = compact ? 8.0 : 10.0;
        var bodyWidth = PortWidth - (2 * chrome);
        var bodyHeight = rowHeight - (2 * chrome) - labelHeight;
        var markHeight = compact ? 2.0 : 3.0;
        var connectorHeight = bodyHeight - markHeight - 3; // 1 arriba + 1 entre conector y marca + 1 abajo
        var connectorLeft = (bodyWidth - ConnectorWidth) / 2;

        // Si hubiera más columnas de las previstas, se sacrifica la separación entre grupos.
        var groupGap = ((columns - 1) * PortPitch) + PortWidth + ((groups - 1) * GroupGap) > area.Width ? 0 : GroupGap;
        var originX = Math.Round(area.Left);
        var totalHeight = (rows * rowHeight) + ((rows - 1) * rowGap);
        var originY = Math.Max(0, Math.Floor((chassisHeight - totalHeight) / 2));

        // Franjas de etiqueta: un rectángulo por grupo y fila, todos en una única Path decorativa
        // situada bajo los puertos (los números son el TextBlock de cada puerto).
        var stripGeometry = new GeometryGroup { FillRule = FillRule.Nonzero };
        for (var row = 0; row < rows; row++)
        {
            var stripTop = originY + (row * (rowHeight + rowGap)) + chrome;
            for (var group = 0; group < groups; group++)
            {
                var portsInGroup = Math.Min(PortsPerGroup, columns - (group * PortsPerGroup));
                stripGeometry.Children.Add(new RectangleGeometry
                {
                    Rect = new Rect(
                        originX + (group * ((PortsPerGroup * PortPitch) + groupGap)),
                        stripTop,
                        ((portsInGroup - 1) * PortPitch) + PortWidth,
                        labelHeight),
                });
            }
        }

        var strips = new Path { Data = stripGeometry, IsHitTestVisible = false };
        surface.Children.Add(strips);

        // Pasada de tema: franjas y conectores (el estado se lee del propio puerto).
        RegisterThemeApplier(p =>
        {
            strips.Fill = p.Elevated;
            foreach (var passive in passivePorts)
            {
                Repaint(passive, p);
            }
        });

        ledFillChanged ??= OnLedFillChanged;
        foreach (var port in device.Ports)
        {
            var column = port.Column - minColumn;
            var left = originX + (column * PortPitch) + ((column / PortsPerGroup) * groupGap);
            var top = originY + (Math.Max(0, port.Row) * (rowHeight + rowGap));

            var visual = PortVisualFactory.Create(port, Palette, labelAbove: true);
            if (PortVisualFactory.TryGetParts(visual, out var parts) && parts.Outline.Parent is Canvas body)
            {
                // Fuera contorno RJ45, LED y punto PoE: el puerto queda en raíz + pila + número + cuerpo
                // + conector + marca (5 hijos, ninguno responde al puntero).
                body.Children.Clear();
                body.Width = bodyWidth;
                body.Height = bodyHeight;

                parts.Root.Width = PortWidth;
                parts.Root.Height = rowHeight;
                parts.Root.Padding = new Thickness(chrome - 1);
                parts.Label.Height = labelHeight;
                parts.Label.LineHeight = labelHeight;

                var connector = new Rectangle
                {
                    Width = ConnectorWidth,
                    Height = connectorHeight,
                    RadiusX = 1,
                    RadiusY = 1,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(connector, connectorLeft);
                Canvas.SetTop(connector, 1);
                body.Children.Add(connector);

                // Marca ámbar de «cableado a roseta sin latiguillo»: siempre presente, visible solo en Down
                // (se conmuta por opacidad para no provocar layout).
                var mark = new Rectangle
                {
                    Width = ConnectorWidth,
                    Height = markHeight,
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(mark, connectorLeft);
                Canvas.SetTop(mark, connectorHeight + 2);
                body.Children.Add(mark);

                var passive = new PassivePort(parts.Root, connector, mark);
                passivePorts.Add(passive);
                Repaint(passive, Palette);

                // El LED ya no está en el árbol: solo avisa de los cambios de estado (SetPortState).
                parts.Led.Tag = passive;
                parts.Led.RegisterPropertyChangedCallback(Shape.FillProperty, ledFillChanged);
            }

            Canvas.SetLeft(visual, left);
            Canvas.SetTop(visual, top);
            surface.Children.Add(visual);
            RegisterPort(port, visual);
        }
    }

    /// <summary>Pinta conector y marca según el último estado aplicado al puerto.</summary>
    private static void Repaint(PassivePort passive, PortBrushPalette palette)
    {
        if (!PortVisualState.TryGetState(passive.Root, out var state, out _))
        {
            state = PortLinkState.Free;
        }

        // Ocupado = texto secundario; libre, incompleto o deshabilitado = puerto libre.
        // La opacidad 0,4 de Disabled la pone PortVisualState.Apply en la raíz.
        passive.Connector.Fill = state == PortLinkState.Up ? palette.TextSecondary : palette.PortFree;
        passive.Mark.Fill = palette.Poe;
        passive.Mark.Opacity = state == PortLinkState.Down ? 1.0 : 0.0;
    }

    /// <summary>Manejador único (compartido por todos los puertos) del cambio de pincel del LED retirado.</summary>
    private void OnLedFillChanged(DependencyObject sender, DependencyProperty dp)
    {
        if (sender is FrameworkElement { Tag: PassivePort passive })
        {
            Repaint(passive, Palette);
        }
    }

    /// <summary>Piezas propias de un puerto pasivo.</summary>
    private sealed class PassivePort
    {
        public PassivePort(FrameworkElement root, Rectangle connector, Rectangle mark)
        {
            Root = root;
            Connector = connector;
            Mark = mark;
        }

        public FrameworkElement Root { get; }

        public Rectangle Connector { get; }

        public Rectangle Mark { get; }
    }
}
