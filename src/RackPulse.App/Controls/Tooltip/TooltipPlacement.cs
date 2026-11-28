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
