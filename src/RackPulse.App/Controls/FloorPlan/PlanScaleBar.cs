using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Indicador de escala del plano (P1 · ORC-208): «Escala: 40,0 px/m» más una barra gráfica de referencia (1, 2, 5, 10…
/// metros) cuya longitud en pantalla es la real con la escala y el zoom actuales, así cambia al calibrar o al hacer zoom.
/// </summary>
public sealed partial class PlanScaleBar : StackPanel
{
    private const double TargetBarPx = 90;
    private static readonly double[] Steps = { 0.5, 1, 2, 5, 10, 20, 50, 100, 200, 500 };

    private readonly TextBlock _scaleText = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 12 };
    private readonly Rectangle _bar = new() { Height = 4, RadiusX = 1, RadiusY = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly Rectangle _tickLeft = new() { Width = 1, Height = 10 };
    private readonly Rectangle _tickRight = new() { Width = 1, Height = 10 };
    private readonly TextBlock _barText = new() { VerticalAlignment = VerticalAlignment.Center, FontSize = 11 };
    private double _pxPerMeter;
    private double _zoom = 1;

    public PlanScaleBar()
    {
        Orientation = Orientation.Horizontal;
        Spacing = 8;
        VerticalAlignment = VerticalAlignment.Center;
        var barPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        barPanel.Children.Add(_tickLeft);
        barPanel.Children.Add(_bar);
        barPanel.Children.Add(_tickRight);
        Children.Add(_scaleText);
        Children.Add(barPanel);
        Children.Add(_barText);
        ToolTipService.SetToolTip(this, "Escala del plano. La barra mide la distancia real indicada con el zoom actual.");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, "Escala del plano");
        ActualThemeChanged += (_, _) => ApplyTheme();
        Loaded += (_, _) => ApplyTheme();
        Refresh();
    }

    /// <summary>Escala actual (px del plano por metro).</summary>
    public double PxPerMeter
    {
        get => _pxPerMeter;
        set
        {
            _pxPerMeter = value;
            Refresh();
        }
    }

    /// <summary>Zoom del <c>ScrollViewer</c> que contiene el plano.</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            _zoom = value > 0 ? value : 1;
            Refresh();
        }
    }

    /// <summary>Longitud de referencia (m) que da una barra cercana a <paramref name="targetPx"/> píxeles de pantalla.</summary>
    /// <param name="screenPxPerMeter">Píxeles de pantalla por metro.</param>
    /// <param name="targetPx">Longitud objetivo.</param>
    /// <returns>Metros de la barra.</returns>
    public static double ReferenceMeters(double screenPxPerMeter, double targetPx = TargetBarPx)
    {
        if (screenPxPerMeter <= 0)
        {
            return 1;
        }

        var best = Steps[0];
        foreach (var step in Steps)
        {
            if (step * screenPxPerMeter <= targetPx * 1.6)
            {
                best = step;
            }
        }

        return best;
    }

    private void Refresh()
    {
        if (_pxPerMeter <= 0 || double.IsNaN(_pxPerMeter))
        {
            _scaleText.Text = "Escala: sin calibrar";
            _bar.Width = 0;
            _barText.Text = string.Empty;
            return;
        }

        var screen = _pxPerMeter * _zoom;
        var meters = ReferenceMeters(screen);
        _scaleText.Text = string.Create(CultureInfo.CurrentCulture, $"Escala: {_pxPerMeter:0.0} px/m");
        _bar.Width = Math.Max(2, meters * screen);
        _barText.Text = string.Create(CultureInfo.CurrentCulture, $"{meters:0.#} m");
    }

    private void ApplyTheme()
    {
        var palette = PortBrushPalette.Resolve(this);
        _scaleText.Foreground = palette.TextSecondary;
        _scaleText.FontFamily = palette.MonoFont;
        _barText.Foreground = palette.TextPrimary;
        _barText.FontFamily = palette.MonoFont;
        _bar.Fill = palette.Accent;
        _tickLeft.Fill = palette.Accent;
        _tickRight.Fill = palette.Accent;
    }
}
