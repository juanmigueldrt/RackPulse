using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using RackPulse.Core.Canvas;
using Windows.Foundation;
using Path = Microsoft.UI.Xaml.Shapes.Path;

// Mismo namespace que InfiniteCanvasHost (no "Controls.Canvas": ocultaría Microsoft.UI.Xaml.Controls.Canvas).
namespace RackPulse.App.Controls.InfiniteCanvas;

/// <summary>
/// Rejilla infinita adaptativa pintada en ESPACIO PANTALLA (ORC-233). Dos <see cref="Path"/> (menor y mayor) con
/// líneas que cubren <c>[-paso, viewport + paso]</c>; el pan solo mueve su <see cref="TranslateTransform"/> (O(1)) y la
/// geometría se reconstruye únicamente cuando cambia el paso en pantalla (zoom) o el tamaño del viewport.
/// No participa en el hit-testing.
/// </summary>
public sealed partial class InfiniteGridLayer : Microsoft.UI.Xaml.Controls.Canvas
{
    private const double Tolerance = 1e-4;

    /// <summary>Salvaguarda: nunca más de estas líneas por eje y trazo (si el paso es diminuto se toma 1 de cada k).</summary>
    private const int MaxLinesPerAxis = 1500;

    private readonly Path _minorPath = new() { StrokeThickness = 1, IsHitTestVisible = false };
    private readonly Path _majorPath = new() { StrokeThickness = 1, IsHitTestVisible = false };
    private readonly TranslateTransform _minorTranslate = new();
    private readonly TranslateTransform _majorTranslate = new();

    private readonly Track _minor = new();
    private readonly Track _major = new();
    private double _builtWidth = -1;
    private double _builtHeight = -1;
    private Brush? _stroke;

    /// <summary>Crea la capa vacía.</summary>
    public InfiniteGridLayer()
    {
        IsHitTestVisible = false;
        _minorPath.RenderTransform = _minorTranslate;
        _majorPath.RenderTransform = _majorTranslate;
        _minorPath.Opacity = MinorOpacity;
        _majorPath.Opacity = MajorOpacity;
        Children.Add(_minorPath);
        Children.Add(_majorPath);
    }

    /// <summary>Pincel de las líneas (menor y mayor).</summary>
    public Brush? Stroke
    {
        get => _stroke;
        set
        {
            _stroke = value;
            _minorPath.Stroke = value;
            _majorPath.Stroke = value;
        }
    }

    /// <summary>Opacidad base de la rejilla menor (se multiplica por <see cref="InfiniteGridSpec.MinorOpacityFactor"/>).</summary>
    public double MinorOpacity { get; set; } = 0.35;

    /// <summary>Opacidad de la rejilla mayor.</summary>
    public double MajorOpacity { get; set; } = 0.7;

    /// <summary>Número de líneas menores (verticales + horizontales) de la última geometría.</summary>
    public int MinorLineCount { get; private set; }

    /// <summary>Número de líneas mayores (verticales + horizontales) de la última geometría.</summary>
    public int MajorLineCount { get; private set; }

    /// <summary>Verdadero si ambas rejillas cubren todo el viewport en X e Y tras la última actualización.</summary>
    public bool CoversViewport { get; private set; }

    /// <summary>Última especificación aplicada.</summary>
    public InfiniteGridSpec LastSpec { get; private set; }

    /// <summary>
    /// Aplica la especificación al viewport. Reconstruye la geometría solo si cambian los pasos en pantalla o el tamaño;
    /// si solo cambia el pan, actualiza las traslaciones.
    /// </summary>
    /// <param name="spec">Rejilla calculada con <see cref="InfiniteGridMath.Compute"/>.</param>
    /// <param name="viewportW">Ancho del viewport (px de pantalla).</param>
    /// <param name="viewportH">Alto del viewport (px de pantalla).</param>
    public void Update(InfiniteGridSpec spec, double viewportW, double viewportH)
    {
        LastSpec = spec;
        double w = double.IsFinite(viewportW) && viewportW > 0 ? viewportW : 0;
        double h = double.IsFinite(viewportH) && viewportH > 0 ? viewportH : 0;

        bool sizeChanged = !Near(w, _builtWidth) || !Near(h, _builtHeight);
        bool minorChanged = sizeChanged || !Near(spec.MinorStepScreen, _minor.Step);
        bool majorChanged = sizeChanged || !Near(spec.MajorStepScreen, _major.Step);

        if (minorChanged)
        {
            Rebuild(_minor, _minorPath, spec.MinorStepScreen, w, h);
        }

        if (majorChanged)
        {
            Rebuild(_major, _majorPath, spec.MajorStepScreen, w, h);
        }

        _builtWidth = w;
        _builtHeight = h;

        Translate(_minor, _minorTranslate, spec.MinorOffsetX, spec.MinorOffsetY);
        Translate(_major, _majorTranslate, spec.MajorOffsetX, spec.MajorOffsetY);

        double factor = double.IsFinite(spec.MinorOpacityFactor) ? Math.Clamp(spec.MinorOpacityFactor, 0, 1) : 0;
        _minorPath.Opacity = Math.Clamp(MinorOpacity * factor, 0, 1);
        _majorPath.Opacity = Math.Clamp(MajorOpacity, 0, 1);

        MinorLineCount = _minor.LineCount;
        MajorLineCount = _major.LineCount;
        CoversViewport = w > 0 && h > 0 && _minor.Covers(_minorTranslate, w, h) && _major.Covers(_majorTranslate, w, h);
    }

    private static void Rebuild(Track track, Path path, double step, double w, double h)
    {
        track.Step = step;
        if (!(double.IsFinite(step) && step > 0) || w <= 0 || h <= 0)
        {
            track.EffectiveStep = 0;
            track.CountX = track.CountY = 0;
            path.Data = null;
            path.Visibility = Visibility.Collapsed;
            return;
        }

        // Salvaguarda: si el paso es diminuto se dibuja 1 de cada k líneas (múltiplo entero: sigue alineada al mundo).
        double span = Math.Max(w, h) + (2 * step);
        double needed = Math.Ceiling(span / step);
        int k = needed > MaxLinesPerAxis ? (int)Math.Ceiling(needed / MaxLinesPerAxis) : 1;
        double eff = step * k;

        // Líneas en i·eff, i = 0..n, con traslación (offset - eff) ∈ [-eff, 0): la primera queda ≤ 0 y la última
        // ≥ -eff + n·eff ≥ viewport + eff.
        int nx = (int)Math.Ceiling((w + (2 * eff)) / eff);
        int ny = (int)Math.Ceiling((h + (2 * eff)) / eff);
        double lenX = (nx * eff) + eff; // longitud de las horizontales
        double lenY = (ny * eff) + eff; // longitud de las verticales

        var group = new GeometryGroup();
        for (int i = 0; i <= nx; i++)
        {
            double x = i * eff;
            group.Children.Add(new LineGeometry { StartPoint = new Point(x, 0), EndPoint = new Point(x, lenY) });
        }

        for (int j = 0; j <= ny; j++)
        {
            double y = j * eff;
            group.Children.Add(new LineGeometry { StartPoint = new Point(0, y), EndPoint = new Point(lenX, y) });
        }

        track.EffectiveStep = eff;
        track.CountX = nx + 1;
        track.CountY = ny + 1;
        path.Data = group;
        path.Visibility = Visibility.Visible;
    }

    private static void Translate(Track track, TranslateTransform transform, double offsetX, double offsetY)
    {
        double eff = track.EffectiveStep;
        if (eff <= 0)
        {
            transform.X = 0;
            transform.Y = 0;
            return;
        }

        // Offsets en [0, paso) ⊂ [0, eff): se re-normalizan por si llegan no finitos o fuera de rango.
        double ox = InfiniteGridMath.PositiveMod(offsetX, eff);
        double oy = InfiniteGridMath.PositiveMod(offsetY, eff);
        transform.X = ox - eff;
        transform.Y = oy - eff;
    }

    private static bool Near(double a, double b) =>
        (double.IsNaN(a) && double.IsNaN(b)) || Math.Abs(a - b) <= Tolerance;

    /// <summary>Estado de un trazo (menor o mayor).</summary>
    private sealed class Track
    {
        public double Step { get; set; } = -1;

        public double EffectiveStep { get; set; }

        public int CountX { get; set; }

        public int CountY { get; set; }

        public int LineCount => CountX + CountY;

        public bool Covers(TranslateTransform t, double w, double h)
        {
            if (EffectiveStep <= 0 || CountX < 1 || CountY < 1)
            {
                return false;
            }

            double firstX = t.X;
            double lastX = t.X + ((CountX - 1) * EffectiveStep);
            double firstY = t.Y;
            double lastY = t.Y + ((CountY - 1) * EffectiveStep);
            return firstX <= 0.5 && lastX >= w - 0.5 && firstY <= 0.5 && lastY >= h - 0.5;
        }
    }
}
