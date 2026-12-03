using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.Core.Canvas;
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
        // ORC-230B: lienzo infinito con pan por Mano / botón central / Espacio.
        InfiniteCanvasKeyboard.AttachSpacePan(PlanFocusHost, PlanCanvasHost);
        PlanCanvasHost.ViewportChanged += PlanCanvasHost_ViewportChanged;
        PlanCanvasHost.SizeChanged += PlanCanvasHost_SizeChanged;
    }

    /// <summary>ORC-254: exporta las redes y sus asignaciones de puertos a CSV.</summary>
    private async void OnExportCsvClick(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, sender as Control, RackPulse.Contracts.Export.CsvExportEntityKind.Vlans);

    private async void OnExportJsonClick(object sender, RoutedEventArgs e)
        => await JsonExportUiHelper.ExportAsync(this, ExportInfoBar, RackPulse.Contracts.Export.JsonExportKind.Networks);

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
        if (_fitPending)
        {
            // Primera carga: el host puede no tener tamaño todavía (Visibility ligada a HasPlan).
            DispatcherQueue.TryEnqueue(() => FitToView());
        }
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

    private void OnZoomInClick(object sender, RoutedEventArgs e) => PlanCanvasHost.ZoomIn();

    private void OnZoomOutClick(object sender, RoutedEventArgs e) => PlanCanvasHost.ZoomOut();

    private void OnZoomResetClick(object sender, RoutedEventArgs e) => PlanCanvasHost.ResetZoom();

    private void OnZoomFitClick(object sender, RoutedEventArgs e) => FitToView();

    private void FitToView(bool animate = false)
    {
        _ = animate;
        if (PlanCanvas.CurrentPlan is null || PlanCanvasHost.ActualWidth <= 0 || PlanCanvasHost.ActualHeight <= 0)
        {
            _fitPending = true;
            return;
        }

        _fitPending = false;
        // ORC-233: sin WorldBounds fijo, «Ajustar» encuadra ContentBounds del lienzo (coordenadas negativas incluidas)
        // más los marcadores de asignación que caigan fuera del rectángulo nominal del plano.
        var markers = ViewModel.BuildMarkers();
        PlanCanvas.ExtraBoundsPoints = markers.Count > 0 ? markers.Select(m => m.Position).ToList() : null;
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
        ZoomResetButton.Content = string.Create(System.Globalization.CultureInfo.CurrentCulture, $"{Math.Round(zoom * 100):0} %");

    // P1 · ORC-210: asignar / liberar redes de puertos exige EditNetworks.
    private void GatedRow_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.EditNetworks, null, "asignar redes a puertos");
}
