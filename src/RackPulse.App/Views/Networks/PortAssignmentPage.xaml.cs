using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Networks;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Networks;

/// <summary>
/// Asignación de puertos sobre plano (ORC-188, D18): <see cref="FloorPlanCanvas"/> + <see cref="PortAssignmentLayer"/>
/// a la izquierda (zoom por <see cref="ScrollViewer"/>) y paleta de redes + lista de puertos a la derecha.
/// </summary>
public sealed partial class PortAssignmentPage : Page
{
    private readonly PageGate _gate;
    private const float ZoomStep = 1.25f;

    private readonly PortAssignmentLayer _layer = new();
    private bool _fitPending;

    public PortAssignmentPage()
    {
        ViewModel = App.Services.GetRequiredService<PortAssignmentViewModel>();
        InitializeComponent();
        _gate = new PageGate(this);

        PlanCanvas.AddLayer(_layer);
        _layer.MarkerSelected += OnMarkerSelected;

        ViewModel.BrushResolver = key => key is null ? null : NetworkTokenBrushes.Resolve(key, this);
        ViewModel.PlanChanged += OnPlanChanged;
        ViewModel.MarkersChanged += OnMarkersChanged;
        ViewModel.SelectionChanged += OnSelectionChanged;

        ActualThemeChanged += (_, _) =>
        {
            ViewModel.RefreshBrushes();
            RedrawMarkers();
        };
        PlanScroller.SizeChanged += (_, _) =>
        {
            if (_fitPending)
            {
                FitToView();
            }
        };
    }

    public PortAssignmentViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        await ViewModel.LoadCommand.ExecuteAsync(null);
    }

    private void OnPlanChanged(object? sender, FloorPlanDto? plan)
    {
        if (plan is null)
        {
            return;
        }

        PlanCanvas.Load(plan);
        _fitPending = true;
        FitToView();
    }

    private void OnMarkersChanged(object? sender, EventArgs e) => RedrawMarkers();

    private void RedrawMarkers() => _layer.SetMarkers(ViewModel.BuildMarkers(), ViewModel.BuildLegend());

    private void OnSelectionChanged(object? sender, string? key)
    {
        _layer.Select(key);
        if (ViewModel.SelectedTarget is { } target)
        {
            TargetList.ScrollIntoView(target);
        }
    }

    private void OnMarkerSelected(object? sender, string key) => ViewModel.SelectByKey(key);

    private async void OnPaletteItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is PaletteNetworkItem item)
        {
            await ViewModel.ActivateNetworkAsync(item);
        }
    }

    private async void OnAssignClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AssignmentTargetItem target })
        {
            ViewModel.SelectedTarget = target;
            await ViewModel.AssignAsync(target);
        }
    }

    private async void OnUnassignClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: AssignmentTargetItem target })
        {
            ViewModel.SelectedTarget = target;
            await ViewModel.UnassignAsync(target);
        }
    }

    private void OnZoomInClick(object sender, RoutedEventArgs e) => ZoomBy(ZoomStep);

    private void OnZoomOutClick(object sender, RoutedEventArgs e) => ZoomBy(1 / ZoomStep);

    private void OnZoomFitClick(object sender, RoutedEventArgs e) => FitToView();

    private void ZoomBy(float factor)
    {
        _fitPending = false;
        var target = Math.Clamp(PlanScroller.ZoomFactor * factor, PlanScroller.MinZoomFactor, PlanScroller.MaxZoomFactor);

        // Mantiene el centro de la vista al cambiar el zoom.
        var centerX = (PlanScroller.HorizontalOffset + (PlanScroller.ViewportWidth / 2)) / PlanScroller.ZoomFactor;
        var centerY = (PlanScroller.VerticalOffset + (PlanScroller.ViewportHeight / 2)) / PlanScroller.ZoomFactor;
        PlanScroller.ChangeView(
            Math.Max(0, (centerX * target) - (PlanScroller.ViewportWidth / 2)),
            Math.Max(0, (centerY * target) - (PlanScroller.ViewportHeight / 2)),
            target);
    }

    private void FitToView()
    {
        var plan = PlanCanvas.CurrentPlan;
        if (plan is null || plan.PlanWidthPx <= 0 || plan.PlanHeightPx <= 0)
        {
            return;
        }

        var viewportWidth = PlanScroller.ActualWidth;
        var viewportHeight = PlanScroller.ActualHeight;
        if (viewportWidth <= 0 || viewportHeight <= 0)
        {
            // Aún sin layout: se reintenta en SizeChanged.
            return;
        }

        _fitPending = false;
        var factor = (float)Math.Min(viewportWidth / plan.PlanWidthPx, viewportHeight / plan.PlanHeightPx);
        factor = Math.Clamp(factor * 0.98f, PlanScroller.MinZoomFactor, PlanScroller.MaxZoomFactor);
        PlanScroller.ChangeView(0, 0, factor, disableAnimation: true);
    }

    // P1 · ORC-210: asignar / liberar redes de puertos exige EditNetworks.
    private void GatedRow_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.EditNetworks, null, "asignar redes a puertos");
}
