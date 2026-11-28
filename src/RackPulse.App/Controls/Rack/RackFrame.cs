using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using RackPulse.App.Controls.Chassis;
using RackPulse.App.Controls.Ports;

namespace RackPulse.App.Controls.Rack;

/// <summary>
/// Bastidor de 19" del rack (ADR-002 §8): regla de U a la izquierda, montantes laterales con
/// orificios de montaje, cabecera, pie y paneles ciegos tenues en las U vacías. Es pura decoración:
/// ningún elemento responde al puntero.
/// </summary>
/// <remarks>
/// Las medidas del rack salen de <see cref="ChassisBase"/>; este archivo solo define las propias del
/// bastidor (<see cref="HeaderPx"/> y <see cref="RulerWidth"/>). Los pinceles se resuelven con
/// <see cref="PortBrushPalette"/> (tokens <c>Rp*</c> del tema) y en <c>ActualThemeChanged</c> solo se
/// vuelven a asignar, sin reconstruir el árbol.
/// </remarks>
public sealed partial class RackFrame : Canvas
{
    /// <summary>Alto de la cabecera y del pie del bastidor.</summary>
    public const double HeaderPx = 24;

    /// <summary>Ancho de la regla de U (números <c>U{n}</c>) a la izquierda del bastidor.</summary>
    public const double RulerWidth = 40;

    private const double HoleWidth = 6;
    private const double HoleHeight = 10;
    private const double LabelHeight = 12;
    private const double LabelRightGap = 6;
    private const double TickWidth = 4;
    private const double BlankPanelOpacity = 0.35;

    private readonly List<Rectangle> rails = new(2);
    private readonly List<Rectangle> caps = new(2);
    private readonly List<Rectangle> holes = new();
    private readonly List<Rectangle> blanks = new();
    private readonly GeometryGroup tickGeometry = new() { FillRule = FillRule.Nonzero };
    private Path? ticks;
    private readonly List<TextBlock> labels = new();
    private Rectangle? interior;
    private PortBrushPalette? palette;

    /// <summary>Crea un bastidor vacío; se dibuja con <see cref="Build"/>.</summary>
    public RackFrame()
    {
        IsHitTestVisible = false;
        UseLayoutRounding = true;
        ActualThemeChanged += OnActualThemeChanged;
        Loaded += OnLoaded;
    }

    /// <summary>Ancho total del bastidor: regla + frontal de 19".</summary>
    public static double GetTotalWidth() => RulerWidth + ChassisBase.ChassisWidth;

    /// <summary>Alto total del bastidor: cabecera + <paramref name="heightU"/> U + pie.</summary>
    public static double GetTotalHeight(int heightU) => (2 * HeaderPx) + (Math.Max(0, heightU) * ChassisBase.RackUnitHeight);

    /// <summary>Coordenada Y (en el bastidor) del borde superior de la U <paramref name="unit"/> (1 = abajo).</summary>
    public static double GetUnitTop(int rackHeightU, int unit) => HeaderPx + ((rackHeightU - unit) * ChassisBase.RackUnitHeight);

    /// <summary>
    /// Dibuja el bastidor para un rack de <paramref name="heightU"/> U. Las U de
    /// <paramref name="occupiedUnits"/> no llevan panel ciego ni orificios (los tapa el chasis).
    /// </summary>
    public void Build(int heightU, IReadOnlySet<int> occupiedUnits)
    {
        ArgumentNullException.ThrowIfNull(occupiedUnits);

        Children.Clear();
        rails.Clear();
        caps.Clear();
        holes.Clear();
        blanks.Clear();
        tickGeometry.Children.Clear();
        labels.Clear();
        interior = null;

        heightU = Math.Max(0, heightU);
        var totalHeight = GetTotalHeight(heightU);
        Width = GetTotalWidth();
        Height = totalHeight;

        var rackLeft = RulerWidth;
        var unitsHeight = heightU * ChassisBase.RackUnitHeight;
        var rightRailLeft = rackLeft + ChassisBase.ChassisWidth - ChassisBase.EarWidth;

        // Fondo interior del bastidor (entre montantes, cabecera y pie incluidos).
        interior = CreateRect(ChassisBase.ChassisWidth, totalHeight, rackLeft, 0);

        // Montantes laterales a todo lo alto.
        foreach (var railLeft in new[] { rackLeft, rightRailLeft })
        {
            rails.Add(CreateRect(ChassisBase.EarWidth, totalHeight, railLeft, 0));
        }

        // Cabecera y pie.
        caps.Add(CreateRect(ChassisBase.ChassisWidth, HeaderPx, rackLeft, 0));
        caps.Add(CreateRect(ChassisBase.ChassisWidth, HeaderPx, rackLeft, HeaderPx + unitsHeight));

        for (var unit = heightU; unit >= 1; unit--)
        {
            var top = GetUnitTop(heightU, unit);

            // Marca de división entre U en la regla.
            AddTick(rackLeft - TickWidth, top);

            var label = new TextBlock
            {
                Text = "U" + unit.ToString(CultureInfo.InvariantCulture),
                FontSize = 9,
                Width = RulerWidth - LabelRightGap - TickWidth,
                Height = LabelHeight,
                LineHeight = LabelHeight,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextAlignment = TextAlignment.Right,
                TextWrapping = TextWrapping.NoWrap,
                IsHitTestVisible = false,
                UseLayoutRounding = true,
            };
            SetLeft(label, 0);
            SetTop(label, top + Math.Floor((ChassisBase.RackUnitHeight - LabelHeight) / 2));
            Children.Add(label);
            labels.Add(label);

            if (occupiedUnits.Contains(unit))
            {
                continue;
            }

            // Panel ciego tenue entre montantes.
            var blank = CreateRect(
                ChassisBase.ChassisWidth - (2 * ChassisBase.EarWidth),
                ChassisBase.RackUnitHeight,
                rackLeft + ChassisBase.EarWidth,
                top);
            blank.Opacity = BlankPanelOpacity;
            blanks.Add(blank);

            // Orificios de montaje de la U, uno por montante (en las U ocupadas los dibuja el chasis).
            var holeTop = top + Math.Floor((ChassisBase.RackUnitHeight - HoleHeight) / 2);
            foreach (var railLeft in new[] { rackLeft, rightRailLeft })
            {
                var hole = CreateRect(HoleWidth, HoleHeight, railLeft + Math.Floor((ChassisBase.EarWidth - HoleWidth) / 2), holeTop);
                hole.RadiusX = HoleWidth / 2;
                hole.RadiusY = HoleWidth / 2;
                holes.Add(hole);
            }
        }

        // Cierre inferior de la regla.
        if (heightU > 0)
        {
            AddTick(rackLeft - TickWidth, HeaderPx + unitsHeight - 1);
        }

        // Todas las marcas de la regla en una sola Path (42U = 43 marcas → 1 elemento).
        ticks = new Path { Data = tickGeometry, IsHitTestVisible = false };
        Children.Add(ticks);

        ApplyPalette(palette ??= PortBrushPalette.Resolve(this));
    }

    private Rectangle CreateRect(double width, double height, double left, double top)
    {
        var rect = new Rectangle
        {
            Width = width,
            Height = height,
            StrokeThickness = 1,
            IsHitTestVisible = false,
            UseLayoutRounding = true,
        };
        SetLeft(rect, left);
        SetTop(rect, top);
        Children.Add(rect);
        return rect;
    }

    private void AddTick(double left, double top)
        => tickGeometry.Children.Add(new RectangleGeometry { Rect = new Windows.Foundation.Rect(left, top, TickWidth, 1) });

    private void ApplyPalette(PortBrushPalette p)
    {
        if (interior is not null)
        {
            interior.Fill = p.Canvas;
            interior.Stroke = p.Border;
        }

        foreach (var rail in rails)
        {
            rail.Fill = p.Elevated;
            rail.Stroke = p.Border;
        }

        foreach (var cap in caps)
        {
            cap.Fill = p.Elevated;
            cap.Stroke = p.Border;
        }

        foreach (var blank in blanks)
        {
            blank.Fill = p.Surface;
            blank.Stroke = p.Border;
        }

        foreach (var hole in holes)
        {
            hole.Fill = p.Canvas;
            hole.Stroke = p.Border;
        }

        if (ticks is not null)
        {
            ticks.Fill = p.Border;
        }

        foreach (var label in labels)
        {
            label.Foreground = p.TextSecondary;
            label.FontFamily = p.MonoFont;
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        palette = PortBrushPalette.Resolve(this);
        ApplyPalette(palette);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // El tema efectivo solo es fiable dentro del árbol: se vuelve a resolver si cambió.
        if (palette is null || palette.Theme != ActualTheme)
        {
            palette = PortBrushPalette.Resolve(this);
            ApplyPalette(palette);
        }
    }
}
