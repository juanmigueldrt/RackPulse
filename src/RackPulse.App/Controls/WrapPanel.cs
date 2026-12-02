using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace RackPulse.App.Controls;

/// <summary>
/// Fila horizontal que pasa a la línea siguiente cuando no cabe, con los elementos centrados en
/// vertical dentro de cada línea. Para filas de píldoras cuyo ancho creció con la tipografía
/// Fluent 2 de 12 px (IP + MAC de la traza, estado + coordenadas de un local). Mismo espaciado en ambos ejes.
/// </summary>
public sealed class WrapPanel : Panel
{
    public static readonly DependencyProperty SpacingProperty = DependencyProperty.Register(
        nameof(Spacing), typeof(double), typeof(WrapPanel), new PropertyMetadata(0d, (d, _) => ((WrapPanel)d).InvalidateMeasure()));

    public double Spacing
    {
        get => (double)GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        foreach (var child in Children)
        {
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
        }

        return Layout(availableSize.Width, arrange: false);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        Layout(finalSize.Width, arrange: true);
        return finalSize;
    }

    private Size Layout(double maxWidth, bool arrange)
    {
        var line = new List<UIElement>();
        double x = 0, y = 0, lineHeight = 0, width = 0;

        void EndLine()
        {
            if (arrange)
            {
                var lx = 0d;
                foreach (var c in line)
                {
                    var s = c.DesiredSize;
                    c.Arrange(new Rect(lx, y + (lineHeight - s.Height) / 2, s.Width, s.Height));
                    lx += s.Width + Spacing;
                }
            }

            line.Clear();
        }

        foreach (var child in Children)
        {
            var size = child.DesiredSize;
            if (child.Visibility == Visibility.Collapsed || size.Width <= 0)
            {
                continue;
            }

            if (line.Count > 0 && x + size.Width > maxWidth)
            {
                EndLine();
                y += lineHeight + Spacing;
                x = lineHeight = 0;
            }

            line.Add(child);
            x += size.Width + Spacing;
            width = Math.Max(width, x - Spacing);
            lineHeight = Math.Max(lineHeight, size.Height);
        }

        EndLine();
        return new Size(width, y + lineHeight);
    }
}
