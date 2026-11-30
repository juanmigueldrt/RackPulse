using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.Core.Canvas;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Views.Sites;

/// <summary>
/// Rack en plano (D03 / L03, ADR-002 §11.4): salas y rosetas (<see cref="RackPlanBackdropLayer"/>), cables de solo
/// lectura (<see cref="CableRoutingLayer"/>, se resaltan los del rack seleccionado) y racks
/// (<see cref="RackPlacementLayer"/>), con la ficha del rack seleccionado a la derecha.
/// </summary>
public sealed partial class RackOnPlanPage : Page
{
    private readonly INavigationService _navigation;
    private readonly RackPlanBackdropLayer _backdrop = new();
    private readonly CableRoutingLayer _cables = new() { IsSelectionEnabled = false };
    private readonly RackPlacementLayer _racks = new() { IsEditable = false };
    private CancellationTokenSource? _loadCts;
    private bool _fitPending;

    public RackOnPlanPage()
    {
        ViewModel = App.Services.GetRequiredService<RackOnPlanViewModel>();
        _navigation = App.Services.GetRequiredService<INavigationService>();
        InitializeComponent();

        PlanCanvas.AddLayer(_backdrop);
        PlanCanvas.AddLayer(_cables);
        PlanCanvas.AddLayer(_racks);

        // ORC-230B: lienzo infinito con pan por Mano / botón central / Espacio.
        InfiniteCanvasKeyboard.AttachSpacePan(PlanFocusHost, PlanCanvasHost);
        PlanCanvasHost.ViewportChanged += PlanCanvasHost_ViewportChanged;
        PlanCanvasHost.SizeChanged += PlanCanvasHost_SizeChanged;
    }

    public RackOnPlanViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        _racks.SelectedRackChanged += Racks_SelectedRackChanged;

        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        await ViewModel.LoadAsync(e.Parameter, ct);
        if (ct.IsCancellationRequested || ViewModel.Plan is not FloorPlanDto plan)
        {
            return;
        }

        PlanCanvas.Load(plan);
        _racks.SelectedRackId = ViewModel.SelectedRack?.RackId;
        _cables.SetEmphasis(ViewModel.HasSelectedRack ? ViewModel.SelectedRackRuns : null);
        FitToView(animate: false);
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _racks.SelectedRackChanged -= Racks_SelectedRackChanged;
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;
    }

    private void Racks_SelectedRackChanged(object? sender, RackPlacementDto? rack)
    {
        ViewModel.SelectRack(rack?.RackId);
        _cables.SetEmphasis(rack is null ? null : ViewModel.SelectedRackRuns);
    }

    private async void RotateButton_Click(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.RotateSelectedAsync() is RackPlacementDto updated)
        {
            _racks.UpdatePlacement(updated);
        }
    }

    // ===================== Navegación =====================

    private void BackButton_Click(object sender, RoutedEventArgs e) => _navigation.GoBack();

    private void RackDetailButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedRack is { } rack)
        {
            _navigation.NavigateTo(PageKeys.RackDetail, rack.RackId);
        }
    }

    private void RackEditorButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedRack is { } rack)
        {
            _navigation.NavigateTo(PageKeys.RackEditor, rack.RackId);
        }
    }

    private void FloorPlanEditorButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Plan is { } plan)
        {
            _navigation.NavigateTo(PageKeys.FloorPlanEditor, plan.FloorId);
        }
    }

    // ===================== Zoom (ORC-230B: lienzo infinito) =====================

    private void FitToView(bool animate = false)
    {
        _ = animate;
        if (PlanCanvas.CurrentPlan is not { } plan || PlanCanvasHost.ActualWidth <= 0 || PlanCanvasHost.ActualHeight <= 0)
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        PlanCanvasHost.WorldBounds = new CanvasRect(0, 0, plan.PlanWidthPx, plan.PlanHeightPx);
        PlanCanvasHost.FitToView();
        SyncZoomUi(PlanCanvasHost.Viewport);
    }

    private void SyncZoomUi(CanvasViewport viewport)
    {
        UpdateZoomLabel(viewport.Zoom);
    }

    private void PlanCanvasHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending)
        {
            FitToView();
        }
    }

    private void PlanCanvasHost_ViewportChanged(object? sender, CanvasViewport viewport) => SyncZoomUi(viewport);

    private void HandToolButton_Click(object sender, RoutedEventArgs e)
    {
        PlanCanvasHost.IsHandPanMode = HandToolButton.IsChecked == true;
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    private void UpdateZoomLabel(double zoom) =>
        ZoomResetButton.Content = string.Create(CultureInfo.CurrentCulture, $"{Math.Round(zoom * 100):0} %");

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => PlanCanvasHost.ZoomOut();

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => PlanCanvasHost.ZoomIn();

    private void ZoomResetButton_Click(object sender, RoutedEventArgs e) => PlanCanvasHost.ResetZoom();

    private void ZoomFitButton_Click(object sender, RoutedEventArgs e) => FitToView(animate: true);
}
