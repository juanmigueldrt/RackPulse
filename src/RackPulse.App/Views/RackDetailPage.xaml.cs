using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Diagnostics;
using RackPulse.App.Services;
using RackPulse.App.ViewModels;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Views;

/// <summary>
/// Detalle de un rack (ADR-002 §6, §8): cabecera con zoom, <c>RackCanvas</c> dentro de un
/// <c>ScrollViewer</c> con zoom nativo, leyenda y <c>DeviceInfoPanel</c> a la derecha.
/// </summary>
/// <remarks>
/// Puntos de enganche para <c>ORC-172</c> (<c>PortTooltipHost</c>): <see cref="AttachCanvas"/> y
/// <see cref="DetachCanvas"/> son el único sitio donde se suscriben/desuscriben eventos de
/// <c>RackCanvasControl</c>; el tooltip se crea allí y se cierra en <see cref="OnNavigatedFrom"/> y al
/// suspender el hover (zoom/desplazamiento). <c>PerfToolbarSlot</c> queda reservado para <c>ORC-173</c>.
/// </remarks>
public sealed partial class RackDetailPage : Page
{
    private const double ZoomStep = 1.25;
    private const float MinZoom = 0.25f;
    private const float MaxZoom = 4f;
    private const float MaxFitZoom = 1f;

    private readonly INavigationService _navigation;
    private CancellationTokenSource? _loadCts;
    private bool _canvasAttached;
    private bool _hoverSuspendedByView;
    private bool _fitPending;

    public RackDetailPage()
    {
        ViewModel = App.Services.GetRequiredService<RackDetailViewModel>();
        _navigation = App.Services.GetRequiredService<INavigationService>();
        InitializeComponent();
    }

    /// <summary>Estado de la página (rack, trazas, selección y estadísticas).</summary>
    public RackDetailViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);

        // rack.load (ADR-002 §9): de OnNavigatedTo al primer fotograma con todos los chasis creados.
        var loadProbe = PerfProbe.Begin("rack.load");

        AttachCanvas();

        if (e.Parameter is not RackId rackId)
        {
            System.Diagnostics.Debug.WriteLine($"RackDetailPage: parámetro de navegación inesperado '{e.Parameter}'.");
            return;
        }

        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        await ViewModel.LoadAsync(rackId, ct);
        if (ct.IsCancellationRequested || ViewModel.Rack is not { } rack)
        {
            return;
        }

        RackCanvasControl.Load(rack, ViewModel.Traces ?? new Dictionary<PortId, PortTraceDto>());
        RackCanvasControl.SelectedDeviceId = ViewModel.SelectedDeviceId;
        RackCanvasControl.CompleteLoadProbe(loadProbe);

        FitToHeight(animate: false);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        // ORC-172: cerrar aquí el tooltip (CloseNow) antes de soltar el lienzo.
        DetachCanvas();

        if (_hoverSuspendedByView)
        {
            _hoverSuspendedByView = false;
            RackCanvasControl.ResumeHover();
        }
    }

    // ===================== Lienzo y selección =====================

    /// <summary>Suscribe los eventos del lienzo y del ViewModel. ORC-172 engancha aquí <c>PortTooltipHost</c>.</summary>
    private void AttachCanvas()
    {
        if (_canvasAttached)
        {
            return;
        }

        _canvasAttached = true;
        RackCanvasControl.DeviceInvoked += RackCanvasControl_DeviceInvoked;
        ViewModel.PropertyChanged += ViewModel_PropertyChanged;

        // ORC-172: crear PortTooltipHost(RackCanvasControl) y suscribir PortHoverStarted / PortHoverEnded.
    }

    /// <summary>Desuscribe todo lo enganchado en <see cref="AttachCanvas"/>.</summary>
    private void DetachCanvas()
    {
        if (!_canvasAttached)
        {
            return;
        }

        _canvasAttached = false;
        RackCanvasControl.DeviceInvoked -= RackCanvasControl_DeviceInvoked;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;

        // ORC-172: desuscribir PortHoverStarted / PortHoverEnded y soltar PortTooltipHost.
    }

    private void RackCanvasControl_DeviceInvoked(object? sender, DeviceId deviceId) => ViewModel.SelectDevice(deviceId);

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(RackDetailViewModel.SelectedDeviceId)
            && RackCanvasControl.SelectedDeviceId != ViewModel.SelectedDeviceId)
        {
            RackCanvasControl.SelectedDeviceId = ViewModel.SelectedDeviceId;
        }
    }

    // ===================== Zoom (ADR-002 §6) =====================

    /// <summary>
    /// «Ajustar a alto»: <c>zoom = clamp(viewportHeight / canvasHeight, 0.25, 1)</c>. Si el visor aún no
    /// tiene tamaño, se aplica en el siguiente <c>SizeChanged</c>.
    /// </summary>
    private void FitToHeight(bool animate)
    {
        var contentHeight = GetCanvasOuterHeight();
        var viewportHeight = RackScrollViewer.ViewportHeight > 0 ? RackScrollViewer.ViewportHeight : RackScrollViewer.ActualHeight;
        if (contentHeight <= 0 || viewportHeight <= 0)
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        var zoom = (float)Math.Clamp(viewportHeight / contentHeight, MinZoom, MaxFitZoom);
        RackScrollViewer.ChangeView(null, 0, zoom, !animate);
        UpdateZoomLabel(zoom);
    }

    private double GetCanvasOuterHeight()
    {
        var height = RackCanvasControl.Height;
        if (double.IsNaN(height) || height <= 0)
        {
            return 0;
        }

        var margin = RackCanvasControl.Margin;
        return height + margin.Top + margin.Bottom;
    }

    private void ZoomBy(double factor)
    {
        var zoom = (float)Math.Clamp(RackScrollViewer.ZoomFactor * factor, MinZoom, MaxZoom);
        RackScrollViewer.ChangeView(null, null, zoom, false);
    }

    private void UpdateZoomLabel(float zoom) =>
        ZoomResetButton.Content = string.Create(CultureInfo.CurrentCulture, $"{Math.Round(zoom * 100):0} %");

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => ZoomBy(1 / ZoomStep);

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => ZoomBy(ZoomStep);

    private void ZoomResetButton_Click(object sender, RoutedEventArgs e) => RackScrollViewer.ChangeView(null, null, 1f, false);

    private void ZoomFitButton_Click(object sender, RoutedEventArgs e) => FitToHeight(animate: true);

    private void RackScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending)
        {
            FitToHeight(animate: false);
        }
    }

    // Hover suspendido durante zoom/desplazamiento (una sola suspensión por manipulación: RackCanvas la cuenta).
    private void RackScrollViewer_ViewChanging(object? sender, ScrollViewerViewChangingEventArgs e)
    {
        if (!_hoverSuspendedByView)
        {
            _hoverSuspendedByView = true;
            RackCanvasControl.SuspendHover();
        }
    }

    private void RackScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (e.IsIntermediate)
        {
            return;
        }

        UpdateZoomLabel(RackScrollViewer.ZoomFactor);

        if (_hoverSuspendedByView)
        {
            _hoverSuspendedByView = false;
            RackCanvasControl.ResumeHover();
        }
    }

    // ===================== Navegación =====================

    private void BackButton_Click(object sender, RoutedEventArgs e) => _navigation.GoBack();
}
