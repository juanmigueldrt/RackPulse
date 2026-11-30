using Microsoft.UI;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RackPulse.Core.Canvas;
using Windows.Foundation;
using Windows.System;

// Nota: el namespace NO es "RackPulse.App.Controls.Canvas" a propósito. Un namespace llamado "Canvas"
// bajo RackPulse.App.Controls ocultaría el tipo Microsoft.UI.Xaml.Controls.Canvas en todos los archivos
// de RackPulse.App.Controls.* (p. ej. "FloorPlanCanvas : Canvas") y rompería la compilación (CS0118).
namespace RackPulse.App.Controls.InfiniteCanvas;

/// <summary>
/// Lienzo infinito reutilizable (ORC-230B). Envuelve un <see cref="UIElement"/> (p. ej. <c>FloorPlanCanvas</c>)
/// y le aplica un <see cref="CompositeTransform"/> (escala + traslación) según la convención
/// <c>screen = world * zoom + pan</c> de <see cref="InfiniteCanvasMath"/>. El hijo sigue trabajando en sus
/// coordenadas locales 1:1 (<c>e.GetCurrentPoint(floorPlanCanvas)</c> ya descuenta la transformación),
/// así que capas, calibración <c>PxPerMeter</c>, tiradas en L y dibujo de salas no cambian.
/// <list type="bullet">
/// <item>Botón central: pan inmediato desde cualquier punto.</item>
/// <item>Botón izquierdo: pan solo con <see cref="IsHandPanMode"/> o <see cref="IsSpacePanActive"/>.</item>
/// <item>Rueda: zoom al cursor (siempre con Ctrl; sin modificadores si <see cref="ZoomOnPlainWheel"/>);
/// Shift + rueda desplaza en horizontal.</item>
/// </list>
/// Sin barras de desplazamiento: el lienzo queda limpio para que toolbars y banners de las páginas no se solapen.
/// </summary>
public sealed partial class InfiniteCanvasHost : Grid
{
    private const double WheelDeltaPerNotch = 120.0;

    private readonly Microsoft.UI.Xaml.Controls.Canvas _surface;
    private readonly Border _contentHost;
    private readonly CompositeTransform _transform;
    private readonly RectangleGeometry _clip;

    private CanvasViewport _viewport = CanvasViewport.Identity;
    private UIElement? _content;
    private double _minZoom = InfiniteCanvasMath.DefaultMinZoom;
    private double _maxZoom = InfiniteCanvasMath.DefaultMaxZoom;
    private bool _isHandPanMode;
    private bool _isSpacePanActive;
    private bool _spaceFromKeyboard;

    private bool _isPanning;
    private uint _panPointerId;
    private Point _lastPanPoint;

    /// <summary>Crea el host vacío con vista identidad.</summary>
    public InfiniteCanvasHost()
    {
        // Fondo transparente (no nulo): captura puntero también en el área libre alrededor del plano.
        Background = new SolidColorBrush(Colors.Transparent);

        _clip = new RectangleGeometry { Rect = new Rect(0, 0, 0, 0) };
        Clip = _clip;

        _transform = new CompositeTransform();
        _contentHost = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            RenderTransform = _transform,
            RenderTransformOrigin = new Point(0, 0),
        };

        // Canvas: mide al hijo con tamaño infinito y no lo recorta por layout aunque supere el viewport.
        _surface = new Microsoft.UI.Xaml.Controls.Canvas
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        _surface.Children.Add(_contentHost);
        Children.Add(_surface);

        // Central / mano / espacio deben funcionar aunque una capa haya marcado el evento como manejado.
        AddHandler(PointerPressedEvent, new PointerEventHandler(OnHostPointerPressed), handledEventsToo: true);
        AddHandler(PointerMovedEvent, new PointerEventHandler(OnHostPointerMoved), handledEventsToo: true);
        AddHandler(PointerReleasedEvent, new PointerEventHandler(OnHostPointerReleased), handledEventsToo: true);
        AddHandler(PointerCaptureLostEvent, new PointerEventHandler(OnHostPointerCaptureLost), handledEventsToo: true);
        AddHandler(PointerCanceledEvent, new PointerEventHandler(OnHostPointerCaptureLost), handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, new PointerEventHandler(OnHostPointerWheelChanged), handledEventsToo: true);
        // Teclado: solo si ninguna capa consumió Espacio (CableRunTool.FlipLiveLeg, RoomVertexEditLayer...).
        AddHandler(KeyDownEvent, new KeyEventHandler(OnHostKeyDown), handledEventsToo: false);
        AddHandler(KeyUpEvent, new KeyEventHandler(OnHostKeyUp), handledEventsToo: false);

        SizeChanged += OnHostSizeChanged;
        LostFocus += (_, _) => ReleaseKeyboardSpace();
        Unloaded += (_, _) =>
        {
            EndPan(null);
            ReleaseKeyboardSpace();
        };

        ApplyTransform();
    }

    // ================================================================= propiedades

    /// <summary>Contenido del lienzo (en coordenadas de mundo 1:1), p. ej. un <c>FloorPlanCanvas</c>.</summary>
    public UIElement? CanvasContent
    {
        get => _content;
        set
        {
            if (ReferenceEquals(_content, value))
                return;
            _content = value;
            _contentHost.Child = value;
        }
    }

    /// <summary>Límites del contenido en coordenadas de mundo, usados por <see cref="FitToView"/> y el límite suave del pan.
    /// Si no es válido se usa el tamaño del <see cref="CanvasContent"/>.</summary>
    public CanvasRect WorldBounds { get; set; }

    /// <summary>Zoom mínimo permitido (por defecto 0.25).</summary>
    public double MinZoom
    {
        get => _minZoom;
        set
        {
            _minZoom = double.IsFinite(value) && value > 0 ? value : InfiniteCanvasMath.DefaultMinZoom;
            SetViewport(_viewport, applySoftClamp: false);
        }
    }

    /// <summary>Zoom máximo permitido (por defecto 4.0).</summary>
    public double MaxZoom
    {
        get => _maxZoom;
        set
        {
            _maxZoom = double.IsFinite(value) && value > 0 ? value : InfiniteCanvasMath.DefaultMaxZoom;
            SetViewport(_viewport, applySoftClamp: false);
        }
    }

    /// <summary>Margen (px) que deja <see cref="FitToView"/> alrededor del contenido.</summary>
    public double FitPadding { get; set; } = 32.0;

    /// <summary>Factor por paso de <see cref="ZoomIn"/>/<see cref="ZoomOut"/>.</summary>
    public double ZoomStepFactor { get; set; } = InfiniteCanvasMath.DefaultZoomStepFactor;

    /// <summary>Factor por muesca de rueda (más suave que los botones).</summary>
    public double WheelZoomStepFactor { get; set; } = 1.15;

    /// <summary>Visible mínimo (px) del contenido que mantiene el límite suave del pan.</summary>
    public double MinVisiblePx { get; set; } = InfiniteCanvasMath.DefaultMinVisiblePx;

    /// <summary>Si es verdadero, la rueda sin modificadores hace zoom al cursor; si no, desplaza en vertical.
    /// Ctrl + rueda siempre hace zoom.</summary>
    public bool ZoomOnPlainWheel { get; set; } = true;

    /// <summary>Si es verdadero, mantener Espacio (no consumido por ninguna capa) activa <see cref="IsSpacePanActive"/>.</summary>
    public bool EnableSpaceKeyPan { get; set; } = true;

    /// <summary>Aplica <see cref="InfiniteCanvasMath.SoftClampPan"/> para no perder nunca el contenido de vista.</summary>
    public bool AllowSoftClamp { get; set; } = true;

    /// <summary>Herramienta mano: arrastrar con el botón izquierdo desplaza la vista.</summary>
    public bool IsHandPanMode
    {
        get => _isHandPanMode;
        set
        {
            if (_isHandPanMode == value)
                return;
            _isHandPanMode = value;
            UpdatePanModeVisuals();
        }
    }

    /// <summary>Pan temporal con Espacio (controlado externamente o por teclado si <see cref="EnableSpaceKeyPan"/>).</summary>
    public bool IsSpacePanActive
    {
        get => _isSpacePanActive;
        set
        {
            if (!value)
                _spaceFromKeyboard = false;
            if (_isSpacePanActive == value)
                return;
            _isSpacePanActive = value;
            UpdatePanModeVisuals();
        }
    }

    /// <summary>Verdadero mientras hay un arrastre de pan en curso.</summary>
    public bool IsPanning => _isPanning;

    /// <summary>Vista actual (<c>screen = world * Zoom + Pan</c>).</summary>
    public CanvasViewport Viewport => _viewport;

    /// <summary>Zoom actual.</summary>
    public double Zoom => _viewport.Zoom;

    /// <summary>Se lanza cada vez que cambian zoom o pan.</summary>
    public event EventHandler<CanvasViewport>? ViewportChanged;

    // ================================================================= API pública

    /// <summary>Fija la vista (zoom acotado a <see cref="MinZoom"/>..<see cref="MaxZoom"/>, valores no finitos saneados).</summary>
    public void SetViewport(CanvasViewport viewport, bool applySoftClamp = true)
    {
        double zoom = InfiniteCanvasMath.ClampZoom(viewport.Zoom, _minZoom, _maxZoom);
        var next = new CanvasViewport(
            zoom,
            double.IsFinite(viewport.PanX) ? viewport.PanX : 0,
            double.IsFinite(viewport.PanY) ? viewport.PanY : 0);

        if (applySoftClamp && AllowSoftClamp && ActualWidth > 0 && ActualHeight > 0)
        {
            var bounds = EffectiveWorldBounds();
            if (bounds.IsValid)
                next = InfiniteCanvasMath.SoftClampPan(next, bounds, ActualWidth, ActualHeight, MinVisiblePx);
        }

        if (next == _viewport)
            return;
        _viewport = next;
        ApplyTransform();
        ViewportChanged?.Invoke(this, _viewport);
    }

    /// <summary>Zoom anclado a un punto de pantalla (coordenadas relativas a este host).</summary>
    public void ZoomAtPoint(double targetZoom, double cursorX, double cursorY)
        => SetViewport(InfiniteCanvasMath.ZoomAtPoint(_viewport, targetZoom, cursorX, cursorY, _minZoom, _maxZoom));

    /// <summary>Zoom anclado al centro del viewport.</summary>
    public void ZoomAtCenter(double targetZoom)
        => ZoomAtPoint(targetZoom, ActualWidth / 2, ActualHeight / 2);

    /// <summary>Acerca un paso (<see cref="ZoomStepFactor"/>) centrado en el viewport.</summary>
    public void ZoomIn()
        => ZoomAtCenter(InfiniteCanvasMath.StepZoom(_viewport.Zoom, 1, ZoomStepFactor, _minZoom, _maxZoom));

    /// <summary>Aleja un paso (<see cref="ZoomStepFactor"/>) centrado en el viewport.</summary>
    public void ZoomOut()
        => ZoomAtCenter(InfiniteCanvasMath.StepZoom(_viewport.Zoom, -1, ZoomStepFactor, _minZoom, _maxZoom));

    /// <summary>Vuelve a zoom 1:1 manteniendo el centro del viewport.</summary>
    public void ResetZoom() => ZoomAtCenter(1.0);

    /// <summary>Encaja <see cref="WorldBounds"/> (o el tamaño del contenido) en el viewport con <see cref="FitPadding"/>.</summary>
    public void FitToView()
    {
        if (ActualWidth <= 0 || ActualHeight <= 0)
            return;
        var fit = InfiniteCanvasMath.FitToBounds(EffectiveWorldBounds(), ActualWidth, ActualHeight, FitPadding, _minZoom, _maxZoom);
        SetViewport(fit, applySoftClamp: false);
    }

    /// <summary>Desplaza la vista en píxeles de pantalla.</summary>
    public void PanBy(double deltaX, double deltaY)
        => SetViewport(InfiniteCanvasMath.Pan(_viewport, deltaX, deltaY));

    /// <summary>Convierte un punto relativo a este host a coordenadas de mundo.</summary>
    public CanvasPoint ScreenToWorld(Point screenPoint)
        => InfiniteCanvasMath.ScreenToWorld(_viewport, screenPoint.X, screenPoint.Y);

    /// <summary>Convierte un punto de mundo a coordenadas relativas a este host.</summary>
    public CanvasPoint WorldToScreen(double worldX, double worldY)
        => InfiniteCanvasMath.WorldToScreen(_viewport, worldX, worldY);

    // ================================================================= puntero

    private void OnHostPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (_isPanning)
            return;

        var props = e.GetCurrentPoint(this).Properties;
        bool middle = props.IsMiddleButtonPressed;
        bool leftPan = props.IsLeftButtonPressed && (_isHandPanMode || _isSpacePanActive);
        if (!middle && !leftPan)
            return;

        if (!CapturePointer(e.Pointer))
            return;
        _isPanning = true;
        _panPointerId = e.Pointer.PointerId;
        _lastPanPoint = e.GetCurrentPoint(this).Position;
        SetCursor(InputSystemCursorShape.SizeAll);
        e.Handled = true;
    }

    private void OnHostPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPanning || e.Pointer.PointerId != _panPointerId)
            return;

        var position = e.GetCurrentPoint(this).Position;
        double dx = position.X - _lastPanPoint.X;
        double dy = position.Y - _lastPanPoint.Y;
        _lastPanPoint = position;
        if (dx != 0 || dy != 0)
            PanBy(dx, dy);
        e.Handled = true;
    }

    private void OnHostPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPanning || e.Pointer.PointerId != _panPointerId)
            return;
        EndPan(e.Pointer);
        e.Handled = true;
    }

    private void OnHostPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!_isPanning || e.Pointer.PointerId != _panPointerId)
            return;
        EndPan(null);
    }

    private void EndPan(Pointer? pointer)
    {
        if (!_isPanning)
            return;
        _isPanning = false;
        if (pointer is not null)
        {
            try { ReleasePointerCapture(pointer); }
            catch { /* la captura ya se había perdido */ }
        }
        UpdatePanModeVisuals();
    }

    private void OnHostPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        int delta = point.Properties.MouseWheelDelta;
        if (delta == 0)
            return;

        var modifiers = e.KeyModifiers;
        bool ctrl = (modifiers & VirtualKeyModifiers.Control) != 0;
        bool shift = (modifiers & VirtualKeyModifiers.Shift) != 0;

        // Si un hijo (p. ej. un ScrollViewer interno) ya consumió la rueda, solo Ctrl fuerza el zoom.
        if (e.Handled && !ctrl)
            return;

        if (point.Properties.IsHorizontalMouseWheel)
        {
            PanBy(-delta, 0);
        }
        else if (ctrl || (ZoomOnPlainWheel && !shift))
        {
            double factor = double.IsFinite(WheelZoomStepFactor) && WheelZoomStepFactor > 1 ? WheelZoomStepFactor : 1.15;
            double target = _viewport.Zoom * Math.Pow(factor, delta / WheelDeltaPerNotch);
            ZoomAtPoint(target, point.Position.X, point.Position.Y);
        }
        else if (shift)
        {
            PanBy(delta, 0);
        }
        else
        {
            PanBy(0, delta);
        }
        e.Handled = true;
    }

    // ================================================================= teclado

    private void OnHostKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (!EnableSpaceKeyPan || e.Key != VirtualKey.Space || e.Handled)
            return;
        if (!_isSpacePanActive)
        {
            IsSpacePanActive = true;
            _spaceFromKeyboard = true;
        }
        e.Handled = true;
    }

    private void OnHostKeyUp(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != VirtualKey.Space || !_spaceFromKeyboard)
            return;
        ReleaseKeyboardSpace();
        e.Handled = true;
    }

    private void ReleaseKeyboardSpace()
    {
        if (!_spaceFromKeyboard)
            return;
        IsSpacePanActive = false;
    }

    // ================================================================= internos

    private void OnHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        _clip.Rect = new Rect(0, 0, Math.Max(0, e.NewSize.Width), Math.Max(0, e.NewSize.Height));
        // Reaplica el límite suave con el nuevo tamaño (no altera vistas válidas).
        SetViewport(_viewport);
    }

    private CanvasRect EffectiveWorldBounds()
    {
        if (WorldBounds.IsValid)
            return WorldBounds;
        if (_content is FrameworkElement fe)
        {
            double w = double.IsFinite(fe.Width) && fe.Width > 0 ? fe.Width : fe.ActualWidth;
            double h = double.IsFinite(fe.Height) && fe.Height > 0 ? fe.Height : fe.ActualHeight;
            return new CanvasRect(0, 0, w, h);
        }
        if (_content is not null)
        {
            var size = _content.RenderSize;
            return new CanvasRect(0, 0, size.Width, size.Height);
        }
        return default;
    }

    private void ApplyTransform()
    {
        _transform.ScaleX = _viewport.Zoom;
        _transform.ScaleY = _viewport.Zoom;
        _transform.TranslateX = _viewport.PanX;
        _transform.TranslateY = _viewport.PanY;
    }

    private void UpdatePanModeVisuals()
    {
        bool panTool = _isHandPanMode || _isSpacePanActive;
        // En modo mano/espacio el contenido no recibe puntero: el clic izquierdo no selecciona ni dispara herramientas.
        _contentHost.IsHitTestVisible = !panTool;
        if (_isPanning)
            SetCursor(InputSystemCursorShape.SizeAll);
        else if (panTool)
            SetCursor(InputSystemCursorShape.Hand);
        else
            SetCursor(null);
    }

    private void SetCursor(InputSystemCursorShape? shape)
    {
        try
        {
            ProtectedCursor = shape is { } s ? InputSystemCursor.Create(s) : null;
        }
        catch
        {
            // Sin ventana/entrada (headless, pruebas) el cursor no es esencial.
        }
    }
}
