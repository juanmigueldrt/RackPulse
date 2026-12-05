using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Shapes;
using Path = Microsoft.UI.Xaml.Shapes.Path;
using RackPulse.App.Controls.Ports;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using RackPulse.Core.FloorPlan;
using RackPulse.Core.Geometry;
using Windows.Foundation;
using Windows.System;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Modo de la herramienta de pared.</summary>
public enum WallDrawMode
{
    /// <summary>Apagada.</summary>
    Inactive,

    /// <summary>Pared recta (W).</summary>
    Straight,

    /// <summary>Pared curva (C): P1, P2 y curvatura en vivo.</summary>
    Arc,
}

/// <summary>
/// Editor de planos v2 · Dibujo de paredes. Clic P1 → previsualización elástica → clic P2. En modo <see cref="WallDrawMode.Straight"/>
/// la pared se solicita al fijar P2; en <see cref="WallDrawMode.Arc"/>, tras P2 queda el tirador de curvatura en vivo y la pared
/// (con su barrido final) se solicita al confirmar con un clic. Tras cada pared el trazo se encadena desde su P2. Esc o clic
/// derecho termina. Mayús: ángulo en pasos de 15° (o barrido en pasos de 15°); Alt: sin acople.
/// </summary>
public sealed partial class WallDrawingLayer : FloorPlanLayer
{
    private enum Phase
    {
        AwaitP1,
        AwaitP2,
        Curve,
    }

    private readonly Canvas _chrome = new() { IsHitTestVisible = false };
    private PortBrushPalette? _palette;
    private FloorPlanDto? _plan;
    private Phase _phase = Phase.AwaitP1;
    private PlanPoint _p1;
    private PlanPoint _p2;
    private PlanPoint _hover;
    private bool _hasHover;
    private double _sweep;
    private double _zoom = 1;
    private WallSnapKind _snapKind;
    private bool _shift;
    private bool _alt;

    public WallDrawingLayer()
    {
        IsHitTestVisible = false;
        Children.Add(_chrome);
    }

    /// <summary>Modo actual.</summary>
    public WallDrawMode Mode { get; private set; } = WallDrawMode.Inactive;

    /// <summary>Herramienta activa.</summary>
    public bool IsActive => Mode != WallDrawMode.Inactive;

    /// <summary>Hay un trazo en curso (P1 ya fijado).</summary>
    public bool IsDrawingInProgress => IsActive && _phase != Phase.AwaitP1;

    /// <summary>Estilo (grosor, altura, tipo) de la siguiente pared; el barrido lo fija el gesto.</summary>
    public Func<FloorPlanWallDraft>? StyleProvider { get; set; }

    /// <summary>Cambió la fase (texto de ayuda del banner).</summary>
    public event EventHandler? PhaseChanged;

    /// <summary>Hay que crear una pared con estos datos; el llamador la persiste (en orden) y recarga.</summary>
    public event EventHandler<FloorPlanWallDraft>? WallCommitRequested;

    /// <summary>Esc o clic derecho: la herramienta terminó.</summary>
    public event EventHandler? Canceled;

    /// <summary>Zoom del visor (cromo de tamaño constante en pantalla).</summary>
    public double Zoom
    {
        get => _zoom;
        set
        {
            var z = double.IsFinite(value) && value > 0 ? value : 1;
            if (Math.Abs(z - _zoom) > 1e-9)
            {
                _zoom = z;
                Redraw();
            }
        }
    }

    /// <summary>Texto de ayuda de la fase actual.</summary>
    public string HintText => Mode switch
    {
        WallDrawMode.Inactive => string.Empty,
        WallDrawMode.Straight => UiText.Get("FloorPlanEditor_WallBannerStraight", "Pared recta — clic P1 · clic P2 · Mayús = pasos de 15° · Alt = sin snap · Esc = terminar"),
        _ when _phase == Phase.Curve => UiText.Get("FloorPlanEditor_WallBannerCurve", "Pared curva — mueve el cursor para curvar · clic = confirmar · Mayús = pasos de 15° · Alt = sin snap · Esc = terminar"),
        _ => UiText.Get("FloorPlanEditor_WallBannerArc", "Pared curva — clic P1 · clic P2 · arrastra el tirador central para curvar · Mayús = pasos de 15° · Alt = sin snap · Esc = terminar"),
    };

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    /// <summary>Activa la herramienta.</summary>
    /// <param name="mode">Recta o curva.</param>
    public void Start(WallDrawMode mode)
    {
        Reset();
        if (mode == WallDrawMode.Inactive)
        {
            Stop();
            return;
        }

        IsHitTestVisible = true;
        Mode = mode;
        RaisePhase();
    }

    /// <summary>Apaga la herramienta y borra la vista previa.</summary>
    public void Stop()
    {
        Reset();
        IsHitTestVisible = false;
        Mode = WallDrawMode.Inactive;
        RaisePhase();
    }

    /// <summary>Termina la herramienta y avisa con <see cref="Canceled"/>.</summary>
    public void Cancel()
    {
        if (!IsActive)
        {
            return;
        }

        Stop();
        Canceled?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public override void OnPlanLoaded(FloorPlanDto plan) => _plan = plan;

    /// <inheritdoc />
    public override void OnThemeChanged()
    {
        _palette = null;
        Redraw();
    }

    /// <inheritdoc />
    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsActive)
        {
            return false;
        }

        var props = e.GetCurrentPoint(null).Properties;
        if (props.IsRightButtonPressed)
        {
            Cancel();
            return true;
        }

        if (!props.IsLeftButtonPressed)
        {
            return true;
        }

        Track(p, e);
        switch (_phase)
        {
            case Phase.AwaitP1:
                _p1 = _hover;
                _phase = Phase.AwaitP2;
                break;
            case Phase.AwaitP2:
                if (Distance(_p1, _hover) < WallGeometry.MinChordPx)
                {
                    return true; // clic accidental sobre P1
                }

                _p2 = _hover;
                if (Mode == WallDrawMode.Straight)
                {
                    Commit(0);
                    return true;
                }

                _sweep = 0;
                _phase = Phase.Curve;
                break;
            case Phase.Curve:
                Commit(_sweep);
                return true;
        }

        RaisePhase();
        Redraw();
        return true;
    }

    /// <inheritdoc />
    public override bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsActive)
        {
            return false;
        }

        Track(p, e);
        Redraw();
        return true;
    }

    /// <inheritdoc />
    public override bool HandlePointerReleased(PlanPoint p, PointerRoutedEventArgs e) => IsActive;

    /// <inheritdoc />
    public override bool HandleKeyDown(VirtualKey key)
    {
        if (!IsActive)
        {
            return false;
        }

        if (key == VirtualKey.Escape)
        {
            Cancel();
        }

        // Mientras se dibuja, el resto de atajos del lienzo (Supr, R, Espacio…) no deben actuar.
        return true;
    }

    private void Commit(double sweep)
    {
        var style = StyleProvider?.Invoke() ?? new FloorPlanWallDraft(_p1, _p2);
        var draft = style with { P1 = _p1, P2 = _p2, SweepDeg = sweep };
        // Encadena: el P1 de la siguiente pared es el P2 de ésta.
        _p1 = _p2;
        _phase = Phase.AwaitP2;
        _sweep = 0;
        ReportSnap(null);
        RaisePhase();
        Redraw();
        WallCommitRequested?.Invoke(this, draft);
    }

    private void Track(PlanPoint p, PointerRoutedEventArgs? e)
    {
        _shift = e is not null && e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        _alt = IsAltDown(e);
        _hasHover = true;
        _snapKind = WallSnapKind.None;
        if (_phase == Phase.Curve)
        {
            _hover = PlanCoordinates.Sanitize(p);
            var mode = _shift ? WallSweepSnap.Step15 : _alt ? WallSweepSnap.None : WallSweepSnap.Presets;
            _sweep = WallGeometry.SweepFromHandle(_p1, _p2, _hover, mode);
            return;
        }

        var q = p;
        if (_phase == Phase.AwaitP2 && _shift)
        {
            q = WallLayer.AngleStep(_p1, p);
        }
        else if (!_alt)
        {
            var r = WallGeometry.Snap(p, WallUi.SnapVertices(_plan, null), WallUi.SnapWalls(_plan, null), WallUi.SnapRadiusScreenPx / _zoom, EffectiveSnapStep(e));
            q = r.Point;
            _snapKind = r.Kind;
        }

        _hover = PlanCoordinates.Sanitize(q);
    }

    // ===================== Dibujo =====================

    private void Redraw()
    {
        _chrome.Children.Clear();
        if (!IsActive || !_hasHover)
        {
            ReportSnap(null);
            return;
        }

        var palette = Palette;
        var ppm = WallUi.Scale(_plan);
        var style = StyleProvider?.Invoke();
        var thickness = Math.Max(WallGeometry.CmToPx(style?.ThicknessCm ?? WallGeometry.DefaultThicknessCm, ppm), 1.0 / _zoom);
        var thin = 1.5 / _zoom;
        var marker = 9 / _zoom;

        if (_phase == Phase.AwaitP1)
        {
            AddMarker(_hover, marker, thin, palette);
            AddSnapChip(_hover, palette);
            ReportSnap(_snapKind != WallSnapKind.None && !_alt ? _hover : null);
            return;
        }

        var end = _phase == Phase.Curve ? _p2 : _hover;
        var sweep = _phase == Phase.Curve ? _sweep : 0;
        if (Distance(_p1, end) >= 0.5)
        {
            var path = new Path
            {
                Data = WallVisual.BuildGeometry(_p1, end, sweep),
                Stroke = FloorPlanBrushCache.Translucent(palette.Accent, 0.55),
                StrokeThickness = thickness,
                StrokeStartLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Flat,
                StrokeEndLineCap = Microsoft.UI.Xaml.Media.PenLineCap.Flat,
                IsHitTestVisible = false,
            };
            _chrome.Children.Add(path);
            _chrome.Children.Add(new Path
            {
                Data = WallVisual.BuildGeometry(_p1, end, sweep),
                Stroke = palette.Accent,
                StrokeThickness = thin,
                StrokeDashArray = FloorPlanBrushCache.Dash(4, 3),
                IsHitTestVisible = false,
            });
        }

        AddMarker(_p1, marker, thin, palette);
        AddMarker(end, marker, thin, palette);

        var info = WallGeometry.Describe(_p1, end, sweep);
        string tip;
        if (_phase == Phase.Curve)
        {
            if (!info.IsStraight)
            {
                var d = info.Radius * 2;
                var circle = new Ellipse
                {
                    Width = d,
                    Height = d,
                    Stroke = palette.WallGuide,
                    StrokeThickness = thin,
                    StrokeDashArray = FloorPlanBrushCache.Dash(5, 4),
                    IsHitTestVisible = false,
                };
                Canvas.SetLeft(circle, info.Center.X - info.Radius);
                Canvas.SetTop(circle, info.Center.Y - info.Radius);
                _chrome.Children.Add(circle);
            }

            _chrome.Children.Add(new Line
            {
                X1 = _p1.X,
                Y1 = _p1.Y,
                X2 = end.X,
                Y2 = end.Y,
                Stroke = palette.WallGuide,
                StrokeThickness = thin,
                StrokeDashArray = FloorPlanBrushCache.Dash(5, 4),
                IsHitTestVisible = false,
            });
            var radius = info.IsStraight ? "—" : WallUi.Meters(info.Radius, ppm);
            tip = WallUi.Format(
                "FloorPlanEditor_WallTipCurve",
                "Curvatura {0} · R {1} m · Arco {2} m\nMayús: pasos de 15° · Alt: sin snap",
                WallUi.Degrees(sweep),
                radius,
                WallUi.Meters(info.Length, ppm));
        }
        else
        {
            var ang = Math.Atan2(end.Y - _p1.Y, end.X - _p1.X) * 180.0 / Math.PI;
            tip = WallUi.Format("FloorPlanEditor_WallTipLength", "{0} m · {1}", WallUi.Meters(info.Length, ppm), WallUi.Degrees(ang));
        }

        _chrome.Children.Add(WallUi.Pill(tip, palette, _zoom, _hover.X + (16 / _zoom), _hover.Y + (16 / _zoom), accent: true));
        if (_phase == Phase.Curve)
        {
            _chrome.Children.Add(WallUi.Pill(UiText.Get("FloorPlanEditor_WallTipHint", "Mayús: pasos de 15° · Alt: sin snap"), palette, _zoom, _hover.X + (16 / _zoom), _hover.Y + (40 / _zoom)));
        }

        AddSnapChip(_hover, palette, 64);
        ReportSnap(_phase != Phase.Curve && _snapKind != WallSnapKind.None && !_alt ? _hover : null);
    }

    private void AddSnapChip(PlanPoint at, PortBrushPalette palette, double dy = 16)
    {
        if (_phase != Phase.Curve && WallUi.SnapText(_snapKind) is { } text)
        {
            _chrome.Children.Add(WallUi.Pill(text, palette, _zoom, at.X + (16 / _zoom), at.Y + (dy / _zoom)));
        }
    }

    private void AddMarker(PlanPoint at, double size, double thin, PortBrushPalette palette)
    {
        var marker = new Rectangle { Width = size, Height = size, Fill = palette.Elevated, Stroke = palette.Accent, StrokeThickness = thin, IsHitTestVisible = false };
        Canvas.SetLeft(marker, at.X - (size / 2));
        Canvas.SetTop(marker, at.Y - (size / 2));
        _chrome.Children.Add(marker);
    }

    private void Reset()
    {
        _phase = Phase.AwaitP1;
        _hasHover = false;
        _sweep = 0;
        _snapKind = WallSnapKind.None;
        _chrome.Children.Clear();
        ReportSnap(null);
    }

    private void RaisePhase() => PhaseChanged?.Invoke(this, EventArgs.Empty);

    private static double Distance(PlanPoint a, PlanPoint b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));
}
