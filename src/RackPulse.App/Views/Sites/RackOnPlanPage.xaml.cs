using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.FloorPlan;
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
    private const double ZoomStep = 1.25;
    private const float MinZoom = 0.25f;
    private const float MaxZoom = 4f;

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

    // ===================== Zoom =====================

    private void FitToView(bool animate)
    {
        var plan = ViewModel.Plan;
        var viewportWidth = PlanScrollViewer.ViewportWidth > 0 ? PlanScrollViewer.ViewportWidth : PlanScrollViewer.ActualWidth;
        var viewportHeight = PlanScrollViewer.ViewportHeight > 0 ? PlanScrollViewer.ViewportHeight : PlanScrollViewer.ActualHeight;
        if (plan is null || viewportWidth <= 0 || viewportHeight <= 0)
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        var margin = PlanCanvas.Margin;
        var zoom = (float)Math.Clamp(
            Math.Min(
                viewportWidth / (plan.PlanWidthPx + margin.Left + margin.Right),
                viewportHeight / (plan.PlanHeightPx + margin.Top + margin.Bottom)),
            MinZoom,
            2);
        PlanScrollViewer.ChangeView(0, 0, zoom, !animate);
        UpdateZoomLabel(zoom);
    }

    private void ZoomBy(double factor)
    {
        var zoom = (float)Math.Clamp(PlanScrollViewer.ZoomFactor * factor, MinZoom, MaxZoom);
        PlanScrollViewer.ChangeView(null, null, zoom, false);
    }

    private void UpdateZoomLabel(float zoom) =>
        ZoomResetButton.Content = string.Create(CultureInfo.CurrentCulture, $"{Math.Round(zoom * 100):0} %");

    private void ZoomOutButton_Click(object sender, RoutedEventArgs e) => ZoomBy(1 / ZoomStep);

    private void ZoomInButton_Click(object sender, RoutedEventArgs e) => ZoomBy(ZoomStep);

    private void ZoomResetButton_Click(object sender, RoutedEventArgs e) => PlanScrollViewer.ChangeView(null, null, 1f, false);

    private void ZoomFitButton_Click(object sender, RoutedEventArgs e) => FitToView(animate: true);

    private void PlanScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (_fitPending)
        {
            FitToView(animate: false);
        }
    }

    private void PlanScrollViewer_ViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (!e.IsIntermediate)
        {
            UpdateZoomLabel(PlanScrollViewer.ZoomFactor);
        }
    }
}
