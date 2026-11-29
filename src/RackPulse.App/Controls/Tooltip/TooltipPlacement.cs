using Windows.Foundation;

namespace RackPulse.App.Controls.Tooltip;

/// <summary>
/// Posicionamiento del tooltip de traza (ADR-002 §1, ORC-172). Función pura y determinista:
/// no toca el árbol visual, así que se puede probar sin XAML.
/// </summary>
public static class TooltipPlacement
{
    /// <summary>
    /// Calcula la esquina superior izquierda del tooltip en coordenadas de ventana.
    /// Orden de preferencia: derecha (alineado arriba), izquierda (alineado arriba), abajo y arriba
    /// (centrados en horizontal). El resultado siempre queda dentro de la ventana con <paramref name="margin"/>.
    /// </summary>
    /// <param name="anchorBoundsInWindow">Rectángulo del puerto en coordenadas de ventana.</param>
    /// <param name="tooltipSize">Tamaño deseado del tooltip.</param>
    /// <param name="viewportSize">Tamaño de la ventana (o de la raíz XAML).</param>
    /// <param name="gap">Separación entre puerto y tooltip (<c>RpSpacingS</c> = 8 px).</param>
    /// <param name="margin">Margen mínimo respecto a los bordes de la ventana.</param>
    /// <returns>Desplazamiento (<c>HorizontalOffset</c>, <c>VerticalOffset</c>) del <c>Popup</c>.</returns>
    public static Point ComputeOffset(Rect anchorBoundsInWindow, Size tooltipSize, Size viewportSize, double gap = 8, double margin = 8)
    {
        var a = anchorBoundsInWindow;
        var w = Sanitize(tooltipSize.Width);
        var h = Sanitize(tooltipSize.Height);
        var vw = Sanitize(viewportSize.Width);
        var vh = Sanitize(viewportSize.Height);

        var minX = margin;
        var maxX = vw - w - margin;
        var minY = margin;
        var maxY = vh - h - margin;

        // 1. Derecha, alineado arriba.
        var rightX = a.Right + gap;
        if (rightX + w + margin <= vw)
        {
            return new Point(rightX, Clamp(a.Top, minY, maxY));
        }

        // 2. Izquierda, alineado arriba.
        var leftX = a.Left - gap - w;
        if (leftX >= margin)
        {
            return new Point(leftX, Clamp(a.Top, minY, maxY));
        }

        var centeredX = Clamp(a.Left + (a.Width - w) / 2, minX, maxX);

        // 3. Abajo, centrado en horizontal.
        var belowY = a.Bottom + gap;
        if (belowY + h + margin <= vh)
        {
            return new Point(centeredX, belowY);
        }

        // 4. Arriba, centrado en horizontal.
        var aboveY = a.Top - gap - h;
        if (aboveY >= margin)
        {
            return new Point(centeredX, aboveY);
        }

        // 5. Caso extremo: no cabe en ningún lado. Se usa el lado horizontal con más espacio y se
        //    clampa a la ventana (puede tapar el puerto, pero el tooltip queda completo en pantalla).
        var spaceRight = vw - a.Right;
        var spaceLeft = a.Left;
        var x = spaceRight >= spaceLeft ? rightX : leftX;
        return new Point(Clamp(x, minX, maxX), Clamp(a.Top, minY, maxY));
    }

    /// <summary>Separación por defecto entre la banda del equipo y el tooltip (M3-06c / ORC-204).</summary>
    public const double DefaultBandClearance = 12;

    /// <summary>
    /// Igual que <see cref="ComputeOffset(Rect, Size, Size, double, double)"/>, pero el tooltip se coloca fuera de
    /// la banda horizontal de puertos del equipo (<paramref name="bandBoundsInWindow"/>, el chasis completo)
    /// para no tapar los puertos vecinos (M3-06c / ORC-204).
    /// </summary>
    /// <remarks>
    /// Orden: a la derecha del chasis y a la izquierda del chasis, con <paramref name="bandClearance"/> de
    /// separación y alineado arriba con el puerto. Como todos los equipos de un rack comparten la misma banda
    /// horizontal, en esas dos posiciones el tooltip no cubre ningún puerto del rack. Si no cabe a ningún lado
    /// (ventana muy estrecha) se usa la colocación junto al puerto.
    /// </remarks>
    /// <param name="anchorBoundsInWindow">Rectángulo del puerto en coordenadas de ventana.</param>
    /// <param name="bandBoundsInWindow">Rectángulo del chasis que contiene el puerto, en coordenadas de ventana.</param>
    /// <param name="tooltipSize">Tamaño deseado del tooltip.</param>
    /// <param name="viewportSize">Tamaño de la ventana (o de la raíz XAML).</param>
    /// <param name="bandClearance">Separación entre el borde del chasis y el tooltip.</param>
    /// <param name="gap">Separación junto al puerto en la colocación de reserva.</param>
    /// <param name="margin">Margen mínimo respecto a los bordes de la ventana.</param>
    public static Point ComputeOffset(
        Rect anchorBoundsInWindow,
        Rect bandBoundsInWindow,
        Size tooltipSize,
        Size viewportSize,
        double bandClearance = DefaultBandClearance,
        double gap = 8,
        double margin = 8)
    {
        var a = anchorBoundsInWindow;
        var band = bandBoundsInWindow;
        if (band.IsEmpty || !(band.Width > 0))
        {
            return ComputeOffset(a, tooltipSize, viewportSize, gap, margin);
        }

        var w = Sanitize(tooltipSize.Width);
        var h = Sanitize(tooltipSize.Height);
        var vw = Sanitize(viewportSize.Width);
        var vh = Sanitize(viewportSize.Height);
        var y = Clamp(a.Top, margin, vh - h - margin);

        // 1. A la derecha del chasis.
        var rightX = Math.Max(band.Right, a.Right) + bandClearance;
        if (rightX + w + margin <= vw)
        {
            return new Point(rightX, y);
        }

        // 2. A la izquierda del chasis.
        var leftX = Math.Min(band.Left, a.Left) - bandClearance - w;
        if (leftX >= margin)
        {
            return new Point(leftX, y);
        }

        // 3. Reserva: junto al puerto (puede tapar puertos vecinos).
        return ComputeOffset(a, tooltipSize, viewportSize, gap, margin);
    }

    // Si el tooltip es mayor que la ventana (max < min) se ancla al margen inicial.
    private static double Clamp(double value, double min, double max)
    {
        if (max < min)
        {
            return min;
        }

        return value < min ? min : value > max ? max : value;
    }

    private static double Sanitize(double value) => double.IsFinite(value) && value > 0 ? value : 0;
}
