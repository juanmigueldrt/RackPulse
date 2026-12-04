using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Geometry;

// ORC-268 · Geometría cenital pura del mobiliario. Todas las primitivas viven en el cuadrado unidad [0,1]×[0,1]
// (x a la derecha, y hacia abajo); la interfaz las escala a ancho×fondo, aplica volteo y giro. Un único renderer
// sirve para el lienzo y para las miniaturas de la paleta.

/// <summary>Tipo de primitiva vectorial.</summary>
public enum FurniturePrimitiveKind
{
    /// <summary>Rectángulo (X, Y, W, H).</summary>
    Rect,
    /// <summary>Rectángulo redondeado (X, Y, W, H, Radius).</summary>
    RoundRect,
    /// <summary>Elipse inscrita en (X, Y, W, H).</summary>
    Ellipse,
    /// <summary>Arco: centro (X, Y), radios (W, H), ángulo inicial y barrido en grados (0° = +X, y hacia abajo).</summary>
    Arc,
    /// <summary>Segmento entre los dos puntos de <see cref="FurniturePrimitive.Points"/>.</summary>
    Line,
    /// <summary>Polilínea (o polígono si <see cref="FurniturePrimitive.Closed"/>).</summary>
    Polyline,
}

/// <summary>Rol visual de una primitiva (decide el token de color).</summary>
public enum FurnitureStrokeRole
{
    /// <summary>Cuerpo del mueble.</summary>
    Body,
    /// <summary>Detalle (sillas, arcos, peldaños…).</summary>
    Detail,
    /// <summary>Elemento arquitectónico (muros, pilares, marcos).</summary>
    Architecture,
}

/// <summary>Punto en el cuadrado unidad.</summary>
/// <param name="X">X.</param>
/// <param name="Y">Y.</param>
public readonly record struct FurniturePoint(double X, double Y);

/// <summary>Primitiva vectorial normalizada.</summary>
/// <param name="Kind">Tipo.</param>
/// <param name="Role">Rol visual.</param>
/// <param name="Filled">Se rellena (relleno de cuerpo, o sólido arquitectónico).</param>
/// <param name="X">X o centro X.</param>
/// <param name="Y">Y o centro Y.</param>
/// <param name="W">Ancho o radio X.</param>
/// <param name="H">Alto o radio Y.</param>
/// <param name="Radius">Radio de esquina (RoundRect).</param>
/// <param name="StartDeg">Ángulo inicial (Arc).</param>
/// <param name="SweepDeg">Barrido (Arc).</param>
/// <param name="Points">Puntos (Line, Polyline).</param>
/// <param name="Closed">Polilínea cerrada.</param>
public sealed record FurniturePrimitive(
    FurniturePrimitiveKind Kind,
    FurnitureStrokeRole Role,
    bool Filled,
    double X = 0,
    double Y = 0,
    double W = 0,
    double H = 0,
    double Radius = 0,
    double StartDeg = 0,
    double SweepDeg = 0,
    IReadOnlyList<FurniturePoint>? Points = null,
    bool Closed = false)
{
    /// <summary>Punto del arco a un ángulo dado (grados).</summary>
    /// <param name="deg">Ángulo.</param>
    /// <returns>Punto.</returns>
    public FurniturePoint ArcPoint(double deg)
    {
        var r = deg * Math.PI / 180.0;
        return new FurniturePoint(X + (W * Math.Cos(r)), Y + (H * Math.Sin(r)));
    }

    /// <summary>Caja envolvente (muestrea los arcos).</summary>
    /// <returns>Mínimo y máximo.</returns>
    public (double MinX, double MinY, double MaxX, double MaxY) Bounds()
    {
        switch (Kind)
        {
            case FurniturePrimitiveKind.Rect:
            case FurniturePrimitiveKind.RoundRect:
            case FurniturePrimitiveKind.Ellipse:
                return (X, Y, X + W, Y + H);
            case FurniturePrimitiveKind.Arc:
                double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
                for (var i = 0; i <= 32; i++)
                {
                    var p = ArcPoint(StartDeg + (SweepDeg * i / 32.0));
                    minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                    minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
                }
                return (minX, minY, maxX, maxY);
            default:
                var pts = Points ?? Array.Empty<FurniturePoint>();
                return pts.Count == 0
                    ? (0, 0, 0, 0)
                    : (pts.Min(p => p.X), pts.Min(p => p.Y), pts.Max(p => p.X), pts.Max(p => p.Y));
        }
    }
}

/// <summary>Primitivas cenitales de cada tipo de mobiliario y utilidades de transformación puras.</summary>
public static class FurnitureGeometry
{
    private static readonly Dictionary<FurnitureKind, IReadOnlyList<FurniturePrimitive>> Cache = BuildAll();

    /// <summary>Primitivas de un tipo (en el cuadrado unidad, de atrás hacia delante).</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Primitivas.</returns>
    public static IReadOnlyList<FurniturePrimitive> For(FurnitureKind kind) => Cache[kind];

    /// <summary>Punto del plano → coordenadas locales unitarias [0,1]² (deshace giro y volteo).</summary>
    /// <param name="point">Punto en px de plano.</param>
    /// <param name="center">Centro del mueble.</param>
    /// <param name="widthPx">Ancho.</param>
    /// <param name="depthPx">Fondo.</param>
    /// <param name="rotationDeg">Giro en grados.</param>
    /// <param name="flipX">Volteo horizontal.</param>
    /// <param name="flipY">Volteo vertical.</param>
    /// <returns>Punto local (dentro del mueble si ambos componentes están en [0,1]).</returns>
    public static FurniturePoint ToLocalUnit(PlanPoint point, PlanPoint center, double widthPx, double depthPx, double rotationDeg, bool flipX, bool flipY)
    {
        var r = -rotationDeg * Math.PI / 180.0;
        var dx = point.X - center.X;
        var dy = point.Y - center.Y;
        var lx = (dx * Math.Cos(r)) - (dy * Math.Sin(r));
        var ly = (dx * Math.Sin(r)) + (dy * Math.Cos(r));
        var u = widthPx > 0 ? (lx / widthPx) + 0.5 : 0.5;
        var v = depthPx > 0 ? (ly / depthPx) + 0.5 : 0.5;
        return new FurniturePoint(flipX ? 1 - u : u, flipY ? 1 - v : v);
    }

    /// <summary>Indica si un punto del plano cae dentro del rectángulo girado del mueble.</summary>
    /// <param name="point">Punto en px de plano.</param>
    /// <param name="f">Mueble.</param>
    /// <returns>Verdadero si lo contiene.</returns>
    public static bool Contains(PlanPoint point, FurnitureDto f)
    {
        var p = ToLocalUnit(point, f.Center, f.WidthPx, f.DepthPx, f.RotationDeg, f.FlipX, f.FlipY);
        return p.X >= 0 && p.X <= 1 && p.Y >= 0 && p.Y <= 1;
    }

    /// <summary>Normaliza un giro a [0,360).</summary>
    /// <param name="deg">Grados.</param>
    /// <returns>Grados normalizados.</returns>
    public static double NormalizeDegrees(double deg)
    {
        if (!double.IsFinite(deg)) return 0;
        var d = deg % 360.0;
        if (d < 0) d += 360.0;
        return d >= 360.0 ? 0 : d;
    }

    // ------------------------------------------------------------------ construcción

    private static Dictionary<FurnitureKind, IReadOnlyList<FurniturePrimitive>> BuildAll()
    {
        var d = new Dictionary<FurnitureKind, IReadOnlyList<FurniturePrimitive>>();
        foreach (var kind in Enum.GetValues<FurnitureKind>()) d[kind] = Build(kind);
        return d;
    }

    private static FurniturePrimitive Rect(FurnitureStrokeRole role, bool filled, double x, double y, double w, double h)
        => new(FurniturePrimitiveKind.Rect, role, filled, x, y, w, h);

    private static FurniturePrimitive Round(FurnitureStrokeRole role, bool filled, double x, double y, double w, double h, double radius = 0.06)
        => new(FurniturePrimitiveKind.RoundRect, role, filled, x, y, w, h, radius);

    private static FurniturePrimitive Oval(FurnitureStrokeRole role, bool filled, double x, double y, double w, double h)
        => new(FurniturePrimitiveKind.Ellipse, role, filled, x, y, w, h);

    private static FurniturePrimitive Arc(FurnitureStrokeRole role, double cx, double cy, double rx, double ry, double start, double sweep)
        => new(FurniturePrimitiveKind.Arc, role, false, cx, cy, rx, ry, 0, start, sweep);

    private static FurniturePrimitive Line(FurnitureStrokeRole role, double x1, double y1, double x2, double y2)
        => new(FurniturePrimitiveKind.Line, role, false, Points: new[] { new FurniturePoint(x1, y1), new FurniturePoint(x2, y2) });

    private static FurniturePrimitive Poly(FurnitureStrokeRole role, bool filled, bool closed, params double[] xy)
    {
        var pts = new FurniturePoint[xy.Length / 2];
        for (var i = 0; i < pts.Length; i++) pts[i] = new FurniturePoint(xy[2 * i], xy[(2 * i) + 1]);
        return new FurniturePrimitive(FurniturePrimitiveKind.Polyline, role, filled, Points: pts, Closed: closed);
    }

    private static IReadOnlyList<FurniturePrimitive> Build(FurnitureKind kind)
    {
        const FurnitureStrokeRole B = FurnitureStrokeRole.Body;
        const FurnitureStrokeRole D = FurnitureStrokeRole.Detail;
        const FurnitureStrokeRole A = FurnitureStrokeRole.Architecture;
        var l = new List<FurniturePrimitive>();
        switch (kind)
        {
            case FurnitureKind.DoorSingle:
                l.Add(Rect(A, true, 0, 0, 0.07, 1));
                l.Add(Arc(D, 0, 1, 1, 1, -90, 90));
                break;
            case FurnitureKind.DoorDouble:
                l.Add(Rect(A, true, 0, 0, 0.04, 1));
                l.Add(Rect(A, true, 0.96, 0, 0.04, 1));
                l.Add(Arc(D, 0, 1, 0.5, 1, -90, 90));
                l.Add(Arc(D, 1, 1, 0.5, 1, -90, -90));
                break;
            case FurnitureKind.DoorSliding:
                l.Add(Rect(A, false, 0, 0, 1, 1));
                l.Add(Rect(A, true, 0, 0, 0.55, 0.5));
                l.Add(Rect(A, true, 0.45, 0.5, 0.55, 0.5));
                l.Add(Line(D, 0.2, 0.5, 0.8, 0.5));
                l.Add(Poly(D, false, false, 0.7, 0.35, 0.8, 0.5, 0.7, 0.65));
                break;
            case FurnitureKind.Window:
                l.Add(Rect(A, false, 0, 0, 1, 1));
                l.Add(Line(D, 0, 0.35, 1, 0.35));
                l.Add(Line(D, 0, 0.65, 1, 0.65));
                break;
            case FurnitureKind.Column:
                l.Add(Rect(A, true, 0, 0, 1, 1));
                break;
            case FurnitureKind.Stairs:
                l.Add(Rect(B, true, 0, 0, 1, 1));
                for (var i = 1; i < 10; i++) l.Add(Line(D, 0, i / 10.0, 1, i / 10.0));
                l.Add(Line(D, 0.5, 0.92, 0.5, 0.08));
                l.Add(Poly(D, false, false, 0.38, 0.2, 0.5, 0.08, 0.62, 0.2));
                break;
            case FurnitureKind.PartitionWall:
                l.Add(Rect(A, true, 0, 0, 1, 1));
                break;
            case FurnitureKind.BarStraight:
                l.Add(Round(B, true, 0, 0, 1, 1, 0.08));
                l.Add(Line(D, 0.02, 0.72, 0.98, 0.72));
                break;
            case FurnitureKind.BarCorner:
                l.Add(Poly(B, true, true, 0, 0, 1, 0, 1, 0.25, 0.25, 0.25, 0.25, 1, 0, 1));
                l.Add(Poly(D, false, false, 0.03, 0.18, 0.18, 0.18, 0.18, 0.97));
                break;
            case FurnitureKind.TableRect2:
                l.Add(Round(B, true, 0.05, 0.25, 0.9, 0.5));
                AddChairs(l, new[] { 0.5 }, 0.0, 0.2, 0.3);
                AddChairs(l, new[] { 0.5 }, 0.8, 0.2, 0.3);
                break;
            case FurnitureKind.TableRect4:
                l.Add(Round(B, true, 0.05, 0.25, 0.9, 0.5));
                AddChairs(l, new[] { 0.3, 0.7 }, 0.0, 0.2, 0.25);
                AddChairs(l, new[] { 0.3, 0.7 }, 0.8, 0.2, 0.25);
                break;
            case FurnitureKind.TableRect6:
                l.Add(Round(B, true, 0.03, 0.25, 0.94, 0.5));
                AddChairs(l, new[] { 0.2, 0.5, 0.8 }, 0.0, 0.2, 0.2);
                AddChairs(l, new[] { 0.2, 0.5, 0.8 }, 0.8, 0.2, 0.2);
                break;
            case FurnitureKind.TableRound:
                l.Add(Oval(B, true, 0.15, 0.15, 0.7, 0.7));
                l.Add(Round(D, true, 0.38, 0.0, 0.24, 0.13, 0.04));
                l.Add(Round(D, true, 0.38, 0.87, 0.24, 0.13, 0.04));
                l.Add(Round(D, true, 0.0, 0.38, 0.13, 0.24, 0.04));
                l.Add(Round(D, true, 0.87, 0.38, 0.13, 0.24, 0.04));
                break;
            case FurnitureKind.TableHigh:
                l.Add(Oval(B, true, 0.25, 0.25, 0.5, 0.5));
                l.Add(Oval(D, true, 0.0, 0.4, 0.2, 0.2));
                l.Add(Oval(D, true, 0.8, 0.4, 0.2, 0.2));
                break;
            case FurnitureKind.Chair:
                l.Add(Round(B, true, 0, 0, 1, 1, 0.12));
                l.Add(Round(D, true, 0.05, 0.0, 0.9, 0.25, 0.08));
                break;
            case FurnitureKind.Stool:
                l.Add(Oval(B, true, 0, 0, 1, 1));
                l.Add(Oval(D, false, 0.25, 0.25, 0.5, 0.5));
                break;
            case FurnitureKind.Counter:
                l.Add(Round(B, true, 0, 0, 1, 1, 0.05));
                l.Add(Line(D, 0.02, 0.7, 0.98, 0.7));
                l.Add(Rect(D, false, 0.7, 0.12, 0.22, 0.4));
                break;
            case FurnitureKind.KitchenCounter:
                l.Add(Rect(B, true, 0, 0, 1, 1));
                l.Add(Oval(D, false, 0.08, 0.2, 0.12, 0.6));
                l.Add(Oval(D, false, 0.24, 0.2, 0.12, 0.6));
                l.Add(Oval(D, false, 0.40, 0.2, 0.12, 0.6));
                l.Add(Round(D, false, 0.62, 0.15, 0.3, 0.7, 0.1));
                break;
            case FurnitureKind.TerraceUmbrella:
                l.Add(Oval(B, true, 0, 0, 1, 1));
                for (var i = 0; i < 8; i++)
                {
                    var a = i * Math.PI / 4;
                    l.Add(Line(D, 0.5, 0.5, 0.5 + (0.5 * Math.Cos(a)), 0.5 + (0.5 * Math.Sin(a))));
                }
                l.Add(Oval(D, true, 0.44, 0.44, 0.12, 0.12));
                break;
            case FurnitureKind.Desk:
                l.Add(Rect(B, true, 0, 0, 1, 0.6));
                l.Add(Rect(D, false, 0.38, 0.08, 0.24, 0.06));
                l.Add(Round(D, true, 0.3, 0.64, 0.4, 0.36, 0.12));
                break;
            case FurnitureKind.MeetingTable:
                l.Add(Round(B, true, 0.03, 0.2, 0.94, 0.6, 0.12));
                AddChairs(l, new[] { 0.14, 0.38, 0.62, 0.86 }, 0.0, 0.16, 0.14);
                AddChairs(l, new[] { 0.14, 0.38, 0.62, 0.86 }, 0.84, 0.16, 0.14);
                break;
            case FurnitureKind.OfficeChair:
                l.Add(Oval(B, true, 0.05, 0.1, 0.9, 0.9));
                l.Add(Arc(D, 0.5, 0.55, 0.45, 0.45, 200, 140));
                break;
            case FurnitureKind.Sofa:
                l.Add(Round(B, true, 0, 0, 1, 1, 0.1));
                l.Add(Round(D, false, 0.0, 0.0, 1, 0.3, 0.08));
                l.Add(Round(D, false, 0.0, 0.0, 0.12, 1, 0.08));
                l.Add(Round(D, false, 0.88, 0.0, 0.12, 1, 0.08));
                break;
            case FurnitureKind.Cabinet:
                l.Add(Rect(B, true, 0, 0, 1, 1));
                l.Add(Line(D, 0, 0, 1, 1));
                l.Add(Line(D, 1, 0, 0, 1));
                break;
            case FurnitureKind.Plant:
                l.Add(Oval(B, true, 0, 0, 1, 1));
                for (var i = 0; i < 6; i++)
                {
                    var a = i * Math.PI / 3;
                    l.Add(Line(D, 0.5, 0.5, 0.5 + (0.4 * Math.Cos(a)), 0.5 + (0.4 * Math.Sin(a))));
                }
                break;
            case FurnitureKind.Restroom:
                l.Add(Rect(A, false, 0, 0, 1, 1));
                l.Add(Round(B, true, 0.3, 0.04, 0.4, 0.2, 0.05));
                l.Add(Oval(B, true, 0.3, 0.2, 0.4, 0.35));
                l.Add(Round(B, true, 0.2, 0.78, 0.6, 0.18, 0.06));
                l.Add(Oval(D, false, 0.4, 0.82, 0.2, 0.1));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(kind));
        }
        return l;
    }

    private static void AddChairs(List<FurniturePrimitive> list, double[] centersX, double y, double h, double w)
    {
        foreach (var cx in centersX) list.Add(Round(FurnitureStrokeRole.Detail, true, cx - (w / 2), y, w, h, 0.04));
    }
}
