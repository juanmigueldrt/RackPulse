using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts.Dtos;
using Windows.System;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Fase de la herramienta «Calibrar escala».</summary>
public enum ScaleCalibrationPhase
{
    /// <summary>Herramienta apagada.</summary>
    Inactive,

    /// <summary>Esperando el punto A.</summary>
    WaitingPointA,

    /// <summary>Punto A fijado; esperando el punto B (línea guía viva).</summary>
    WaitingPointB,

    /// <summary>Distancia medida; esperando la confirmación del diálogo.</summary>
    Measured,
}

/// <summary>Distancia medida por la herramienta de calibración (coordenadas de plano).</summary>
/// <param name="A">Punto A.</param>
/// <param name="B">Punto B.</param>
/// <param name="DistancePx">Distancia en px del plano.</param>
public sealed record ScaleMeasurement(PlanPoint A, PlanPoint B, double DistancePx);

/// <summary>
/// Herramienta interactiva «Calibrar escala» (P1 · ORC-208), capa superior del <see cref="FloorPlanCanvas"/>.
/// Clic 1 fija A, el movimiento dibuja una guía con la distancia en px y el clic 2 fija B y lanza <see cref="Measured"/>.
/// Esc o clic derecho cancelan. Inactiva no consume ningún evento, así no interfiere con racks, cables ni salas.
/// </summary>
public sealed partial class ScaleCalibrationLayer : FloorPlanLayer
{
    /// <summary>Distancia mínima entre A y B (px del plano).</summary>
    public const double MinDistancePx = 5;

    private const double MarkerRadius = 5;

    private readonly Line _guide = new() { StrokeThickness = 2, IsHitTestVisible = false, StrokeDashArray = new DoubleCollection { 4, 3 } };
    private readonly Ellipse _markerA = NewMarker();
    private readonly Ellipse _markerB = NewMarker();
    private readonly TextBlock _labelA = NewLabel("A");
    private readonly TextBlock _labelB = NewLabel("B");
    private readonly Border _distanceBadge = new() { Padding = new Thickness(6, 2, 6, 2), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1), IsHitTestVisible = false };
    private readonly TextBlock _distanceText = new() { FontSize = 12, FontWeight = FontWeights.SemiBold };
    private PlanPoint _a;
    private PlanPoint _b;

    public ScaleCalibrationLayer()
    {
        IsHitTestVisible = false;
        _distanceBadge.Child = _distanceText;
        Children.Add(_guide);
        Children.Add(_markerA);
        Children.Add(_markerB);
        Children.Add(_labelA);
        Children.Add(_labelB);
        Children.Add(_distanceBadge);
        Loaded += (_, _) => ApplyTheme();
        Reset();
    }

    /// <summary>Fase actual.</summary>
    public ScaleCalibrationPhase Phase { get; private set; } = ScaleCalibrationPhase.Inactive;

    /// <summary>Indica si la herramienta está activa (cualquier fase salvo <see cref="ScaleCalibrationPhase.Inactive"/>).</summary>
    public bool IsActive => Phase != ScaleCalibrationPhase.Inactive;

    /// <summary>Texto de ayuda de la fase actual (para el banner de la página).</summary>
    public string HintText => Phase switch
    {
        ScaleCalibrationPhase.WaitingPointA => "Calibrar escala: haz clic en el punto A de una distancia conocida (Esc para cancelar)",
        ScaleCalibrationPhase.WaitingPointB => "Calibrar escala: haz clic en el punto B (Esc o clic derecho para cancelar)",
        ScaleCalibrationPhase.Measured => "Calibrar escala: introduce la distancia real",
        _ => string.Empty,
    };

    /// <summary>Cambió la fase (o el texto de ayuda).</summary>
    public event EventHandler? PhaseChanged;

    /// <summary>Se midió A→B con al menos <see cref="MinDistancePx"/> px.</summary>
    public event EventHandler<ScaleMeasurement>? Measured;

    /// <summary>Los puntos estaban demasiado juntos; la herramienta vuelve a esperar el punto A.</summary>
    public event EventHandler? TooClose;

    /// <summary>El usuario canceló (Esc / clic derecho).</summary>
    public event EventHandler? Canceled;

    /// <summary>Distancia euclídea entre dos puntos del plano (OPT-A1: delega en <c>RoomGeometryHelper.Distance</c>).</summary>
    /// <param name="a">A.</param>
    /// <param name="b">B.</param>
    /// <returns>Distancia (px).</returns>
    public static double Distance(PlanPoint a, PlanPoint b) => RackPulse.Core.Geometry.RoomGeometryHelper.Distance(a, b);

    /// <summary>Activa la herramienta (espera el punto A).</summary>
    public void Start()
    {
        Reset();
        IsHitTestVisible = true;
        SetPhase(ScaleCalibrationPhase.WaitingPointA);
    }

    /// <summary>Apaga la herramienta y borra los marcadores.</summary>
    public void Stop()
    {
        Reset();
        IsHitTestVisible = false;
        SetPhase(ScaleCalibrationPhase.Inactive);
    }

    /// <summary>Cancela la medición en curso y avisa con <see cref="Canceled"/>.</summary>
    public void Cancel()
    {
        if (!IsActive)
        {
            return;
        }

        Stop();
        Canceled?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Tras rechazar el diálogo con «Medir de nuevo»: vuelve a esperar el punto A.</summary>
    public void Restart() => Start();

    public override void OnPlanLoaded(FloorPlanDto plan)
    {
        if (IsActive)
        {
            Stop();
        }
    }

    public override void OnThemeChanged() => ApplyTheme();

    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsActive)
        {
            return false;
        }

        var props = e.GetCurrentPoint(this).Properties;
        if (props.IsRightButtonPressed)
        {
            Cancel();
            return true;
        }

        if (!props.IsLeftButtonPressed)
        {
            return true;
        }

        switch (Phase)
        {
            case ScaleCalibrationPhase.WaitingPointA:
                _a = p;
                Place(_markerA, _labelA, p);
                _markerA.Visibility = Visibility.Visible;
                _labelA.Visibility = Visibility.Visible;
                UpdateGuide(p);
                SetPhase(ScaleCalibrationPhase.WaitingPointB);
                break;

            case ScaleCalibrationPhase.WaitingPointB:
                var distance = Distance(_a, p);
                if (distance < MinDistancePx)
                {
                    Start();
                    TooClose?.Invoke(this, EventArgs.Empty);
                    break;
                }

                _b = p;
                UpdateGuide(p);
                Place(_markerB, _labelB, p);
                _markerB.Visibility = Visibility.Visible;
                _labelB.Visibility = Visibility.Visible;
                SetPhase(ScaleCalibrationPhase.Measured);
                Measured?.Invoke(this, new ScaleMeasurement(_a, _b, distance));
                break;
        }

        return true;
    }

    public override bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsActive)
        {
            return false;
        }

        if (Phase == ScaleCalibrationPhase.WaitingPointB)
        {
            UpdateGuide(p);
        }

        return true;
    }

    public override bool HandlePointerReleased(PlanPoint p, PointerRoutedEventArgs e) => IsActive;

    public override bool HandleKeyDown(VirtualKey key)
    {
        if (!IsActive)
        {
            return false;
        }

        if (key == VirtualKey.Escape)
        {
            Cancel();
            return true;
        }

        // Mientras se calibra, el resto de atajos del lienzo (Supr, R, Espacio…) no deben actuar.
        return true;
    }

    private void UpdateGuide(PlanPoint to)
    {
        _guide.X1 = _a.X;
        _guide.Y1 = _a.Y;
        _guide.X2 = to.X;
        _guide.Y2 = to.Y;
        _guide.Visibility = Visibility.Visible;

        var distance = Distance(_a, to);
        _distanceText.Text = string.Create(CultureInfo.CurrentCulture, $"{distance:0.0} px");
        _distanceBadge.Visibility = Visibility.Visible;
        _distanceBadge.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        SetLeft(_distanceBadge, ((_a.X + to.X) / 2) - (_distanceBadge.DesiredSize.Width / 2));
        SetTop(_distanceBadge, ((_a.Y + to.Y) / 2) - _distanceBadge.DesiredSize.Height - 6);
    }

    private void Reset()
    {
        _guide.Visibility = Visibility.Collapsed;
        _markerA.Visibility = Visibility.Collapsed;
        _markerB.Visibility = Visibility.Collapsed;
        _labelA.Visibility = Visibility.Collapsed;
        _labelB.Visibility = Visibility.Collapsed;
        _distanceBadge.Visibility = Visibility.Collapsed;
    }

    private void SetPhase(ScaleCalibrationPhase phase)
    {
        Phase = phase;
        PhaseChanged?.Invoke(this, EventArgs.Empty);
    }

    private static void Place(Ellipse marker, TextBlock label, PlanPoint p)
    {
        SetLeft(marker, p.X - MarkerRadius);
        SetTop(marker, p.Y - MarkerRadius);
        SetLeft(label, p.X + MarkerRadius + 2);
        SetTop(label, p.Y - MarkerRadius - 14);
    }

    private void ApplyTheme()
    {
        var palette = PortBrushPalette.Resolve(this);
        _guide.Stroke = palette.Poe;
        foreach (var marker in new[] { _markerA, _markerB })
        {
            marker.Fill = palette.Poe;
            marker.Stroke = palette.Surface;
        }

        foreach (var label in new[] { _labelA, _labelB })
        {
            label.Foreground = palette.Poe;
            label.FontFamily = palette.MonoFont;
        }

        _distanceBadge.Background = palette.Elevated;
        _distanceBadge.BorderBrush = palette.Poe;
        _distanceText.Foreground = palette.TextPrimary;
        _distanceText.FontFamily = palette.MonoFont;
    }

    private static Ellipse NewMarker() => new()
    {
        Width = MarkerRadius * 2,
        Height = MarkerRadius * 2,
        StrokeThickness = 2,
        IsHitTestVisible = false,
    };

    private static TextBlock NewLabel(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontWeight = FontWeights.Bold,
        IsHitTestVisible = false,
    };
}
