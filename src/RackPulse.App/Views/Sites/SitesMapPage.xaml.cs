using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Map;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Views.Sites;

/// <summary>
/// Locales · Mapa libre (ORC-186 · D01/L01). Conecta el <see cref="SitesMapViewModel"/> con el
/// <see cref="MapLibreHost"/> (WebView2) y con el único <see cref="SiteLocationTooltipHost"/>.
/// </summary>
public sealed partial class SitesMapPage : Page
{
    private readonly PageGate _gate;
    private SiteLocationTooltipHost? _tooltip;
    private SiteCardItem? _structureTarget;
    private bool _wired;

    public SitesMapPage()
    {
        ViewModel = App.Services.GetRequiredService<SitesMapViewModel>();
        InitializeComponent();

        // P1 · ORC-207 / ORC-210: alta de local sobre la organización; planta/sala sobre el local de la tarjeta.
        _gate = new PageGate(this).Add(NewSiteButton, Permission.EditRacks, () => ResourceScopeTarget.Organization, "crear locales");
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => MapHost.SetTheme(ActualTheme);
    }

    public SitesMapViewModel ViewModel { get; }

    protected override async void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        Wire();
        await ViewModel.LoadCommand.ExecuteAsync(null);

        // Volver desde el plano con un local concreto lo deja enfocado.
        if (e.Parameter is SiteId siteId && ViewModel.Sites.FirstOrDefault(s => s.Id == siteId) is { } item)
        {
            ViewModel.FocusSiteCommand.Execute(item);
        }
    }

    protected override void OnNavigatedFrom(NavigationEventArgs e)
    {
        base.OnNavigatedFrom(e);
        _tooltip?.CloseNow();
        Unwire();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _tooltip ??= CreateTooltip();
        MapHost.SetTheme(ActualTheme);
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (_tooltip is not null)
        {
            _tooltip.OpenFloorPlanRequested -= OnTooltipOpenFloorPlan;
            _tooltip.CenterRequested -= OnTooltipCenter;
            _tooltip.Dispose();
            _tooltip = null;
        }
    }

    private SiteLocationTooltipHost CreateTooltip()
    {
        var host = new SiteLocationTooltipHost(this);
        host.OpenFloorPlanRequested += OnTooltipOpenFloorPlan;
        host.CenterRequested += OnTooltipCenter;
        return host;
    }

    private void Wire()
    {
        if (_wired)
        {
            return;
        }

        _wired = true;
        ViewModel.SitesChanged += OnSitesChanged;
        ViewModel.MapSettingsChanged += OnMapSettingsChanged;
        ViewModel.FocusRequested += OnFocusRequested;
        MapHost.SiteHovered += OnSiteHovered;
        MapHost.SiteHoverEnded += OnSiteHoverEnded;
        MapHost.SiteClicked += OnSiteClicked;
        MapHost.MapReady += OnMapReady;
    }

    private void Unwire()
    {
        if (!_wired)
        {
            return;
        }

        _wired = false;
        ViewModel.SitesChanged -= OnSitesChanged;
        ViewModel.MapSettingsChanged -= OnMapSettingsChanged;
        ViewModel.FocusRequested -= OnFocusRequested;
        MapHost.SiteHovered -= OnSiteHovered;
        MapHost.SiteHoverEnded -= OnSiteHoverEnded;
        MapHost.SiteClicked -= OnSiteClicked;
        MapHost.MapReady -= OnMapReady;
    }

    // ------------------------------------------------------------ ViewModel → mapa

    private void OnSitesChanged(object? sender, IReadOnlyList<SiteDto> sites)
    {
        MapHost.SetSites(sites);
        if (_tooltip?.CurrentSiteId is { } shown && sites.All(s => s.Id != shown))
        {
            _tooltip.CloseNow();
        }
    }

    private void OnMapSettingsChanged(object? sender, MapSettingsDto settings) => MapHost.SetMapSettings(settings);

    private void OnFocusRequested(object? sender, SiteId siteId) => MapHost.FocusSite(siteId);

    private void OnMapReady(object? sender, string mode) => ViewModel.IsOffline = mode == "fallback";

    // ------------------------------------------------------------ mapa → tooltip

    private void OnSiteHovered(object? sender, SiteHoverEventArgs e)
    {
        if (_tooltip is null || ViewModel.FindSite(e.SiteId) is not { } site)
        {
            return;
        }

        _tooltip.Show(site, MapHost.ToWindow(e.BoundsInHost), e.IsSelected);
    }

    private void OnSiteHoverEnded(object? sender, SiteId siteId)
    {
        if (_tooltip is null)
        {
            return;
        }

        switch (MapHost.LastHoverEndReason)
        {
            case "move":
                // El mapa se mueve: la tarjeta se recoloca cuando el JS vuelve a anunciar el local seleccionado.
                _tooltip.CloseNow();
                break;
            case "deselect":
                _tooltip.CloseNow();
                ViewModel.SelectedSite = null;
                break;
            default:
                // Salida del marcador: cierre diferido (una tarjeta fijada se mantiene).
                _tooltip.RequestClose();
                break;
        }
    }

    private void OnSiteClicked(object? sender, SiteId siteId)
    {
        ViewModel.SelectFromMap(siteId);
        if (ViewModel.SelectedSite is { } item)
        {
            SitesList.ScrollIntoView(item);
        }
    }

    private void OnTooltipOpenFloorPlan(object? sender, SiteId siteId) => ViewModel.OpenFloorPlanFor(siteId);

    private void OnTooltipCenter(object? sender, SiteId siteId) => MapHost.FocusSite(siteId);

    // ------------------------------------------------------------ panel izquierdo y controles flotantes

    private void SitesList_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is SiteCardItem item)
        {
            _tooltip?.CloseNow();
            ViewModel.FocusSiteCommand.Execute(item);
        }
    }

    private void OpenPlanButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SiteCardItem item })
        {
            ViewModel.OpenFloorPlanCommand.Execute(item);
        }
    }

    // P1 · ORC-209: informe PDF del local (selector de Windows + InfoBar con «Abrir PDF»).
    private async void ExportSitePdfButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SiteCardItem item })
        {
            _tooltip?.CloseNow();
            await PdfExportPresenter.ExportAsync(PdfInfoBar, sender as Control, PdfReportScopeKind.Site, item.Id.Value, item.Site.Name);
        }
    }

    private void FocusButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: SiteCardItem item })
        {
            _tooltip?.CloseNow();
            ViewModel.FocusSiteCommand.Execute(item);
        }
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e) => MapHost.Zoom(1);

    private void ZoomOut_Click(object sender, RoutedEventArgs e) => MapHost.Zoom(-1);

    private void FitAll_Click(object sender, RoutedEventArgs e)
    {
        _tooltip?.CloseNow();
        MapHost.FitAllSites();
    }

    // ===================== P1 · ORC-207: alta de local, planta y sala =====================

    private async void NewSiteButton_Click(object sender, RoutedEventArgs e)
    {
        _tooltip?.CloseNow();
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Organization, "crear locales"))
        {
            return;
        }

        if (await SiteStructurePresenter.CreateSiteAsync(this, PdfInfoBar) is { } site)
        {
            await ReloadAndFocusAsync(site.Id);
        }
    }

    private void AddStructureButton_Loaded(object sender, RoutedEventArgs e)
        => _gate.AddRow(sender, Permission.EditRacks, t => t is SiteCardItem i ? ResourceScopeTarget.Of(i.Id) : null, "añadir plantas o salas a este local");

    private void AddStructureFlyout_Opening(object sender, object e)
    {
        _tooltip?.CloseNow();
        _structureTarget = (sender as FlyoutBase)?.Target is FrameworkElement { Tag: SiteCardItem item } ? item : null;
        if (sender is MenuFlyout flyout && flyout.Items.Count > 1 && flyout.Items[1] is MenuFlyoutItem roomItem)
        {
            var hasFloors = _structureTarget?.HasFloors == true;
            roomItem.IsEnabled = hasFloors;
            roomItem.Text = hasFloors ? "Nueva sala" : "Nueva sala (crea antes una planta)";
        }
    }

    private async void NewFloorItem_Click(object sender, RoutedEventArgs e)
    {
        if (_structureTarget is not { } item
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Id), "crear plantas en este local"))
        {
            return;
        }

        if (await SiteStructurePresenter.CreateFloorAsync(this, PdfInfoBar, item.Id) is { } floor)
        {
            await ReloadAndFocusAsync(floor.SiteId);
            AddOpenPlanAction(floor.SiteId, floor.Id);
        }
    }

    private async void NewRoomItem_Click(object sender, RoutedEventArgs e)
    {
        if (_structureTarget is not { } item
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Id), "crear salas en este local"))
        {
            return;
        }

        if (await SiteStructurePresenter.CreateRoomAsync(this, PdfInfoBar, item.Id, null) is { } room)
        {
            await ReloadAndFocusAsync(item.Id);
            AddOpenPlanAction(item.Id, room.FloorId);
        }
    }

    /// <summary>Recarga la lista y el mapa y deja enfocado el local indicado.</summary>
    private async Task ReloadAndFocusAsync(SiteId siteId)
    {
        ViewModel.SearchText = string.Empty;
        await ViewModel.LoadCommand.ExecuteAsync(null);
        if (ViewModel.Sites.FirstOrDefault(s => s.Id == siteId) is { } card)
        {
            ViewModel.FocusSiteCommand.Execute(card);
            SitesList.ScrollIntoView(card);
        }

        await _gate.RefreshAsync();
    }

    /// <summary>Botón «Abrir plano» en la InfoBar tras crear planta o sala.</summary>
    private void AddOpenPlanAction(SiteId siteId, FloorId floorId)
    {
        var button = new Button { Content = "Abrir plano", Style = (Style)Application.Current.Resources["RpSubtleButtonStyle"] };
        button.Click += (_, _) =>
        {
            PdfInfoBar.IsOpen = false;
            App.Services.GetRequiredService<INavigationService>().NavigateTo(PageKeys.FloorPlan, floorId);
        };
        PdfInfoBar.ActionButton = button;
    }
}
