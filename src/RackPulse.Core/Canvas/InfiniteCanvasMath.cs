namespace RackPulse.Core.Canvas;

/// <summary>Punto 2D (mundo o pantalla, según el contexto) del canvas infinito.</summary>
/// <param name="X">Coordenada horizontal.</param>
/// <param name="Y">Coordenada vertical (crece hacia abajo).</param>
public readonly record struct CanvasPoint(double X, double Y);

/// <summary>Rectángulo alineado a ejes en coordenadas de mundo (plano 1:1).</summary>
/// <param name="X">Borde izquierdo.</param>
/// <param name="Y">Borde superior.</param>
/// <param name="Width">Ancho (debe ser &gt; 0 para considerarse válido).</param>
/// <param name="Height">Alto (debe ser &gt; 0 para considerarse válido).</param>
public readonly record struct CanvasRect(double X, double Y, double Width, double Height)
{
    /// <summary>Verdadero si todas las componentes son finitas y el ancho y alto son estrictamente positivos.</summary>
    public bool IsValid =>
        double.IsFinite(X) && double.IsFinite(Y) &&
        double.IsFinite(Width) && double.IsFinite(Height) &&
        Width > 0 && Height > 0;
}

/// <summary>
/// Estado de la vista del canvas infinito. Convención: <c>screen = world * Zoom + Pan</c>,
/// con <see cref="PanX"/>/<see cref="PanY"/> expresados en píxeles de pantalla.
/// </summary>
/// <param name="Zoom">Factor de escala mundo→pantalla (&gt; 0).</param>
/// <param name="PanX">Desplazamiento horizontal en píxeles de pantalla.</param>
/// <param name="PanY">Desplazamiento vertical en píxeles de pantalla.</param>
public readonly record struct CanvasViewport(double Zoom, double PanX, double PanY)
{
    /// <summary>Vista identidad: zoom 1 y sin desplazamiento.</summary>
    public static CanvasViewport Identity => new(1.0, 0.0, 0.0);
}

/// <summary>
/// Matemática pura (sin dependencias de UI) del canvas infinito: zoom anclado al cursor,
/// encuadre, desplazamiento y límites suaves. Convención: <c>screen = world * zoom + pan</c>.
/// Ninguna función lanza excepciones: las entradas no finitas o no positivas se sustituyen por
/// valores seguros y deterministas.
/// </summary>
public static class InfiniteCanvasMath
{
    /// <summary>Zoom mínimo por defecto.</summary>
    public const double DefaultMinZoom = 0.25;

    /// <summary>Zoom máximo por defecto.</summary>
    public const double DefaultMaxZoom = 4.0;

    /// <summary>Factor multiplicativo por defecto de un paso de zoom (botones +/−, una muesca de rueda).</summary>
    public const double DefaultZoomStepFactor = 1.25;

    /// <summary>Visible mínimo por defecto (px) que <see cref="SoftClampPan"/> mantiene dentro del viewport.</summary>
    public const double DefaultMinVisiblePx = 64.0;

    /// <summary>Margen por defecto (px) de <see cref="FitToBounds"/>.</summary>
    public const double DefaultFitPadding = 24.0;

    /// <summary>
    /// Acota <paramref name="zoom"/> a <c>[minZoom, maxZoom]</c>. Límites no válidos (no finitos o &lt;= 0)
    /// se sustituyen por los valores por defecto; si vienen invertidos se intercambian.
    /// <c>NaN</c> → <c>1.0</c> acotado; <c>+∞</c> → <c>maxZoom</c>; <c>&lt;= 0</c> o <c>−∞</c> → <c>minZoom</c>.
    /// </summary>
    public static double ClampZoom(double zoom, double minZoom = DefaultMinZoom, double maxZoom = DefaultMaxZoom)
    {
        var (min, max) = SanitizeLimits(minZoom, maxZoom);
        if (double.IsNaN(zoom))
            return Math.Clamp(1.0, min, max);
        if (double.IsPositiveInfinity(zoom))
            return max;
        if (zoom <= 0 || double.IsNegativeInfinity(zoom))
            return min;
        return Math.Clamp(zoom, min, max);
    }

    /// <summary>Convierte un punto de pantalla a coordenadas de mundo: <c>world = (screen - pan) / zoom</c>.</summary>
    public static CanvasPoint ScreenToWorld(CanvasViewport viewport, double screenX, double screenY)
    {
        var v = SanitizeViewport(viewport);
        return new CanvasPoint(
            (Finite(screenX) - v.PanX) / v.Zoom,
            (Finite(screenY) - v.PanY) / v.Zoom);
    }

    /// <summary>Convierte un punto de mundo a coordenadas de pantalla: <c>screen = world * zoom + pan</c>.</summary>
    public static CanvasPoint WorldToScreen(CanvasViewport viewport, double worldX, double worldY)
    {
        var v = SanitizeViewport(viewport);
        return new CanvasPoint(
            Finite(worldX) * v.Zoom + v.PanX,
            Finite(worldY) * v.Zoom + v.PanY);
    }

    /// <summary>
    /// Cambia el zoom manteniendo fijo en pantalla el punto de mundo situado bajo el cursor:
    /// <c>newPan = cursor - (cursor - pan) * (newZoom / currentZoom)</c>.
    /// Si el zoom resultante (tras el clamp) no cambia, el pan se devuelve intacto (sin deriva).
    /// Si <paramref name="currentZoom"/> no es válido no se puede anclar, y se devuelve el zoom destino
    /// acotado con el pan original saneado.
    /// </summary>
    public static CanvasViewport ZoomAtPoint(
        double currentZoom,
        double targetZoom,
        double panX,
        double panY,
        double cursorX,
        double cursorY,
        double minZoom = DefaultMinZoom,
        double maxZoom = DefaultMaxZoom)
    {
        double px = Finite(panX);
        double py = Finite(panY);
        bool currentValid = IsPositiveFinite(currentZoom);

        double newZoom = double.IsNaN(targetZoom)
            ? ClampZoom(currentValid ? currentZoom : double.NaN, minZoom, maxZoom)
            : ClampZoom(targetZoom, minZoom, maxZoom);

        if (!currentValid)
            return new CanvasViewport(newZoom, px, py);

        if (newZoom == currentZoom)
            return new CanvasViewport(newZoom, px, py);

        double cx = Finite(cursorX);
        double cy = Finite(cursorY);
        double ratio = newZoom / currentZoom;
        double newPanX = cx - (cx - px) * ratio;
        double newPanY = cy - (cy - py) * ratio;
        if (!double.IsFinite(newPanX) || !double.IsFinite(newPanY))
            return new CanvasViewport(newZoom, px, py);
        return new CanvasViewport(newZoom, newPanX, newPanY);
    }

    /// <summary>Sobrecarga de <see cref="ZoomAtPoint(double,double,double,double,double,double,double,double)"/> sobre un <see cref="CanvasViewport"/>.</summary>
    public static CanvasViewport ZoomAtPoint(
        CanvasViewport viewport,
        double targetZoom,
        double cursorX,
        double cursorY,
        double minZoom = DefaultMinZoom,
        double maxZoom = DefaultMaxZoom)
        => ZoomAtPoint(viewport.Zoom, targetZoom, viewport.PanX, viewport.PanY, cursorX, cursorY, minZoom, maxZoom);

    /// <summary>
    /// Avanza <paramref name="steps"/> pasos de zoom multiplicativos: <c>currentZoom * factor^steps</c>, acotado.
    /// Un factor no válido (no finito, &lt;= 0 o igual a 1) usa <see cref="DefaultZoomStepFactor"/>; un factor &lt; 1
    /// se invierte para que los pasos positivos siempre acerquen.
    /// </summary>
    public static double StepZoom(
        double currentZoom,
        int steps,
        double factor = DefaultZoomStepFactor,
        double minZoom = DefaultMinZoom,
        double maxZoom = DefaultMaxZoom)
    {
        double current = ClampZoom(currentZoom, minZoom, maxZoom);
        if (steps == 0)
            return current;
        double f = IsPositiveFinite(factor) && factor != 1.0 ? factor : DefaultZoomStepFactor;
        if (f < 1.0)
            f = 1.0 / f;
        return ClampZoom(current * Math.Pow(f, steps), minZoom, maxZoom);
    }

    /// <summary>
    /// Calcula el mayor zoom en <c>[minZoom, maxZoom]</c> con el que <paramref name="worldBounds"/> cabe en
    /// <c>(viewportWidth - 2·padding) × (viewportHeight - 2·padding)</c> y centra los límites en el viewport.
    /// Si los límites o el viewport son vacíos o no finitos devuelve <c>ClampZoom(1.0)</c> centrado.
    /// Si el padding no deja espacio útil se ignora.
    /// </summary>
    public static CanvasViewport FitToBounds(
        CanvasRect worldBounds,
        double viewportWidth,
        double viewportHeight,
        double padding = DefaultFitPadding,
        double minZoom = DefaultMinZoom,
        double maxZoom = DefaultMaxZoom)
    {
        bool viewportValid = IsPositiveFinite(viewportWidth) && IsPositiveFinite(viewportHeight);
        double vw = viewportValid ? viewportWidth : 0;
        double vh = viewportValid ? viewportHeight : 0;

        double zoom;
        double centerX;
        double centerY;
        if (worldBounds.IsValid)
        {
            centerX = worldBounds.X + worldBounds.Width / 2;
            centerY = worldBounds.Y + worldBounds.Height / 2;
            if (viewportValid)
            {
                double pad = double.IsFinite(padding) && padding > 0 ? padding : 0;
                double aw = vw - 2 * pad;
                double ah = vh - 2 * pad;
                if (aw <= 0 || ah <= 0)
                {
                    aw = vw;
                    ah = vh;
                }
                zoom = ClampZoom(Math.Min(aw / worldBounds.Width, ah / worldBounds.Height), minZoom, maxZoom);
            }
            else
            {
                zoom = ClampZoom(1.0, minZoom, maxZoom);
            }
        }
        else
        {
            zoom = ClampZoom(1.0, minZoom, maxZoom);
            centerX = double.IsFinite(worldBounds.X) ? worldBounds.X + PositiveOrZero(worldBounds.Width) / 2 : 0;
            centerY = double.IsFinite(worldBounds.Y) ? worldBounds.Y + PositiveOrZero(worldBounds.Height) / 2 : 0;
        }

        return new CanvasViewport(zoom, vw / 2 - centerX * zoom, vh / 2 - centerY * zoom);
    }

    /// <summary>Desplaza la vista de forma aditiva (en píxeles de pantalla). Deltas no finitos cuentan como 0.</summary>
    public static CanvasViewport Pan(CanvasViewport viewport, double deltaX, double deltaY)
    {
        var v = SanitizeViewport(viewport);
        return v with { PanX = v.PanX + Finite(deltaX), PanY = v.PanY + Finite(deltaY) };
    }

    /// <summary>
    /// Límite suave del pan: deja desplazarse libremente fuera del plano (sin bordes duros en 0) y solo
    /// corrige el pan cuando el plano se perdería por completo, garantizando que al menos
    /// <c>min(minVisiblePx, tamaño del plano en pantalla, tamaño del viewport)</c> de <paramref name="worldBounds"/>
    /// quede dentro del viewport en cada eje. Con límites o viewport no válidos devuelve la vista saneada sin cambios.
    /// </summary>
    public static CanvasViewport SoftClampPan(
        CanvasViewport viewport,
        CanvasRect worldBounds,
        double viewportWidth,
        double viewportHeight,
        double minVisiblePx = DefaultMinVisiblePx)
    {
        var v = SanitizeViewport(viewport);
        if (!worldBounds.IsValid || !IsPositiveFinite(viewportWidth) || !IsPositiveFinite(viewportHeight))
            return v;

        double minVisible = double.IsNaN(minVisiblePx) ? DefaultMinVisiblePx : Math.Max(0, minVisiblePx);

        double panX = ClampAxis(v.PanX, v.Zoom, worldBounds.X, worldBounds.Width, viewportWidth, minVisible);
        double panY = ClampAxis(v.PanY, v.Zoom, worldBounds.Y, worldBounds.Height, viewportHeight, minVisible);
        return v with { PanX = panX, PanY = panY };
    }

    /// <summary>
    /// Convierte el pan en offsets de <c>ScrollViewer</c> (<c>ChangeView</c>): <c>(max(0, -PanX), max(0, -PanY))</c>.
    /// </summary>
    public static (double HorizontalOffset, double VerticalOffset) ToScrollOffsets(CanvasViewport viewport)
        => (Math.Max(0, -Finite(viewport.PanX)), Math.Max(0, -Finite(viewport.PanY)));

    // ---------------------------------------------------------------- helpers

    private static double ClampAxis(double pan, double zoom, double start, double length, double viewportLength, double minVisible)
    {
        double screenLength = length * zoom;
        double required = Math.Min(minVisible, Math.Min(screenLength, viewportLength));
        // El borde lejano (start+length) no puede quedar a la izquierda de `required`,
        // y el borde cercano (start) no puede quedar a la derecha de `viewportLength - required`.
        double lower = required - (start + length) * zoom;
        double upper = viewportLength - required - start * zoom;
        if (!double.IsFinite(lower) || !double.IsFinite(upper))
            return pan;
        if (lower > upper)
            return (lower + upper) / 2;
        return Math.Clamp(pan, lower, upper);
    }

    private static (double Min, double Max) SanitizeLimits(double minZoom, double maxZoom)
    {
        double min = IsPositiveFinite(minZoom) ? minZoom : DefaultMinZoom;
        double max = IsPositiveFinite(maxZoom) ? maxZoom : DefaultMaxZoom;
        return min <= max ? (min, max) : (max, min);
    }

    private static CanvasViewport SanitizeViewport(CanvasViewport viewport)
        => new(
            IsPositiveFinite(viewport.Zoom) ? viewport.Zoom : 1.0,
            Finite(viewport.PanX),
            Finite(viewport.PanY));

    private static bool IsPositiveFinite(double value) => double.IsFinite(value) && value > 0;

    private static double Finite(double value) => double.IsFinite(value) ? value : 0.0;

    private static double PositiveOrZero(double value) => double.IsFinite(value) && value > 0 ? value : 0.0;
}
