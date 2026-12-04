using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Geometry;
using Windows.Foundation;

namespace RackPulse.App.Controls.FloorPlan;

// ORC-268 · Único renderer del mobiliario: convierte las primitivas puras de FurnitureGeometry (cuadrado unidad) en
// formas WinUI. Lo usan el lienzo (RackPlanBackdropLayer) y las miniaturas de la paleta.

/// <summary>Visual de un elemento de mobiliario: contenedor girado/volteado y etiqueta sin girar.</summary>
internal sealed class FurnitureVisual
{
    /// <summary>Etiqueta (<c>Tag</c>) con la que AutoVerify reconoce el contenedor de mobiliario.</summary>
    public const string RootTag = "rp-furniture";

    private readonly PortBrushPalette _palette;
    private readonly CompositeTransform _transform = new();
    private FurnitureKind? _kind;
    private double _width;
    private double _depth;

    public FurnitureVisual(FurnitureDto furniture, PortBrushPalette palette)
    {
        _palette = palette;
        Id = furniture.Id;
        Root = new Canvas { IsHitTestVisible = false, Tag = RootTag, RenderTransform = _transform };
        Label = new TextBlock
        {
            FontFamily = palette.UiFont,
            Foreground = palette.FurnitureLabel,
            IsHitTestVisible = false,
        };
        if (Application.Current.Resources.TryGetValue("RpPlanFurnitureLabelFontSize", out var size) && size is double fontSize)
        {
            Label.FontSize = fontSize;
        }

        Update(furniture);
    }

    /// <summary>Identificador del elemento.</summary>
    public FurnitureId Id { get; }

    /// <summary>Contenedor con las formas (se gira y voltea alrededor de su centro).</summary>
    public Canvas Root { get; }

    /// <summary>Etiqueta, siempre horizontal, centrada bajo la forma.</summary>
    public TextBlock Label { get; }

    /// <summary>Aplica el estado del elemento; solo reconstruye las formas si cambia el tipo o el tamaño.</summary>
    /// <param name="f">Elemento.</param>
    public void Update(FurnitureDto f)
    {
        if (_kind != f.Kind || Math.Abs(_width - f.WidthPx) > 1e-6 || Math.Abs(_depth - f.DepthPx) > 1e-6)
        {
            _kind = f.Kind;
            _width = f.WidthPx;
            _depth = f.DepthPx;
            Root.Children.Clear();
            Root.Width = f.WidthPx;
            Root.Height = f.DepthPx;
            FurnitureRenderer.Fill(Root, f.Kind, f.WidthPx, f.DepthPx, _palette, thin: false);
            _transform.CenterX = f.WidthPx / 2;
            _transform.CenterY = f.DepthPx / 2;
        }

        Canvas.SetLeft(Root, f.Center.X - (f.WidthPx / 2));
        Canvas.SetTop(Root, f.Center.Y - (f.DepthPx / 2));
        _transform.ScaleX = f.FlipX ? -1 : 1;
        _transform.ScaleY = f.FlipY ? -1 : 1;
        _transform.Rotation = f.RotationDeg;

        if (string.IsNullOrWhiteSpace(f.Label))
        {
            Label.Visibility = Visibility.Collapsed;
            return;
        }

        Label.Text = f.Label;
        Label.Visibility = Visibility.Visible;
        Label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(Label, f.Center.X - (Label.DesiredSize.Width / 2));
        // Bajo la caja girada: centrada sobre la forma tapaba los muebles pequeños (revisión ORC-268).
        var rad = f.RotationDeg * Math.PI / 180;
        var halfHeight = ((Math.Abs(f.WidthPx * Math.Sin(rad)) + Math.Abs(f.DepthPx * Math.Cos(rad))) / 2) + LabelGap;
        Canvas.SetTop(Label, f.Center.Y + halfHeight);
    }

    private const double LabelGap = 2;
}

/// <summary>Construcción de formas a partir de <see cref="FurnitureGeometry"/>.</summary>
internal static class FurnitureRenderer
{
    private const double BodyStroke = 1.5;
    private const double DetailStroke = 1;
    private const double ArchitectureStroke = 2;

    /// <summary>Añade a <paramref name="host"/> las formas del tipo escaladas a <paramref name="w"/> × <paramref name="d"/>.</summary>
    /// <param name="host">Lienzo destino.</param>
    /// <param name="kind">Tipo.</param>
    /// <param name="w">Ancho.</param>
    /// <param name="d">Fondo.</param>
    /// <param name="palette">Pinceles del tema.</param>
    /// <param name="thin">Trazos finos (miniaturas).</param>
    public static void Fill(Canvas host, FurnitureKind kind, double w, double d, PortBrushPalette palette, bool thin)
    {
        foreach (var p in FurnitureGeometry.For(kind))
        {
            if (Build(p, w, d, palette, thin) is { } shape)
            {
                host.Children.Add(shape);
            }
        }
    }

    /// <summary>Miniatura cenital de un tipo que cabe en un cuadrado de <paramref name="box"/> px (conserva la proporción).</summary>
    /// <param name="kind">Tipo.</param>
    /// <param name="palette">Pinceles del tema.</param>
    /// <param name="box">Lado del cuadrado.</param>
    /// <returns>Lienzo con la miniatura.</returns>
    public static Canvas CreateThumbnail(FurnitureKind kind, PortBrushPalette palette, double box)
    {
        var info = FurnitureCatalog.Get(kind);
        var scale = box / Math.Max(info.WidthM, info.DepthM);
        var w = Math.Max(2, info.WidthM * scale);
        var d = Math.Max(2, info.DepthM * scale);
        var canvas = new Canvas { Width = w, Height = d, IsHitTestVisible = false };
        Fill(canvas, kind, w, d, palette, thin: true);
        return canvas;
    }

    private static Brush StrokeFor(FurnitureStrokeRole role, PortBrushPalette p) => role switch
    {
        FurnitureStrokeRole.Architecture => p.FurnitureArchitecture,
        FurnitureStrokeRole.Detail => p.FurnitureDetail,
        _ => p.FurnitureStroke,
    };

    private static double ThicknessFor(FurnitureStrokeRole role, bool thin) => thin
        ? DetailStroke * 0.75
        : role switch
        {
            FurnitureStrokeRole.Architecture => ArchitectureStroke,
            FurnitureStrokeRole.Detail => DetailStroke,
            _ => BodyStroke,
        };

    private static Brush FillFor(FurnitureStrokeRole role, PortBrushPalette p) =>
        role == FurnitureStrokeRole.Architecture ? p.FurnitureArchitecture : p.FurnitureFill;

    private static Shape? Build(FurniturePrimitive p, double w, double d, PortBrushPalette palette, bool thin)
    {
        Shape shape;
        switch (p.Kind)
        {
            case FurniturePrimitiveKind.Rect:
            case FurniturePrimitiveKind.RoundRect:
                var rect = new Rectangle { Width = Math.Max(0, p.W * w), Height = Math.Max(0, p.H * d) };
                if (p.Kind == FurniturePrimitiveKind.RoundRect)
                {
                    rect.RadiusX = rect.RadiusY = p.Radius * Math.Min(w, d);
                }

                Canvas.SetLeft(rect, p.X * w);
                Canvas.SetTop(rect, p.Y * d);
                shape = rect;
                break;
            case FurniturePrimitiveKind.Ellipse:
                var oval = new Ellipse { Width = Math.Max(0, p.W * w), Height = Math.Max(0, p.H * d) };
                Canvas.SetLeft(oval, p.X * w);
                Canvas.SetTop(oval, p.Y * d);
                shape = oval;
                break;
            case FurniturePrimitiveKind.Arc:
                var start = p.ArcPoint(p.StartDeg);
                var end = p.ArcPoint(p.StartDeg + p.SweepDeg);
                var figure = new PathFigure { StartPoint = new Point(start.X * w, start.Y * d), IsClosed = false };
                figure.Segments.Add(new ArcSegment
                {
                    Point = new Point(end.X * w, end.Y * d),
                    Size = new Size(Math.Max(0.01, p.W * w), Math.Max(0.01, p.H * d)),
                    SweepDirection = p.SweepDeg >= 0 ? SweepDirection.Clockwise : SweepDirection.Counterclockwise,
                    IsLargeArc = Math.Abs(p.SweepDeg) > 180,
                });
                var geometry = new PathGeometry();
                geometry.Figures.Add(figure);
                shape = new Microsoft.UI.Xaml.Shapes.Path { Data = geometry };
                break;
            case FurniturePrimitiveKind.Line:
                var pts = p.Points!;
                shape = new Line { X1 = pts[0].X * w, Y1 = pts[0].Y * d, X2 = pts[1].X * w, Y2 = pts[1].Y * d };
                break;
            default:
                var collection = new PointCollection();
                foreach (var pt in p.Points ?? Array.Empty<FurniturePoint>())
                {
                    collection.Add(new Point(pt.X * w, pt.Y * d));
                }

                shape = p.Closed ? new Polygon { Points = collection } : new Polyline { Points = collection };
                break;
        }

        shape.IsHitTestVisible = false;
        shape.Stroke = StrokeFor(p.Role, palette);
        shape.StrokeThickness = ThicknessFor(p.Role, thin);
        shape.StrokeLineJoin = PenLineJoin.Round;
        shape.StrokeStartLineCap = shape.StrokeEndLineCap = PenLineCap.Round;
        if (p.Filled)
        {
            shape.Fill = FillFor(p.Role, palette);
        }

        return shape;
    }
}
