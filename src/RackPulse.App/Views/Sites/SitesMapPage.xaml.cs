using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Map;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Security;
using Windows.ApplicationModel.DataTransfer;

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
    private SiteCardItem? _actionsTarget;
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

    // ===================== P2 · ORC-216: acciones de la tarjeta (copiar ID / enlace, notas, eliminar) =====================

    private void SiteActionsFlyout_Opening(object sender, object e)
    {
        _tooltip?.CloseNow();
        _actionsTarget = (sender as FlyoutBase)?.Target is FrameworkElement { DataContext: SiteCardItem item } ? item : null;
        if (sender is not MenuFlyout flyout)
        {
            return;
        }

        var gated = flyout.Items.OfType<MenuFlyoutItem>().Where(i => i.Tag is "edit" or "edit-site" or "delete" or "move-site" or "move-floor" or "move-room").ToList();
        foreach (var gatedItem in gated)
        {
            // Deshabilitados hasta confirmar el permiso (evita un clic antes de que llegue la respuesta).
            gatedItem.IsEnabled = false;
        }

        if (_actionsTarget is { } target)
        {
            _ = ApplyActionsGateAsync(gated, target);
        }
    }

    private async Task ApplyActionsGateAsync(IReadOnlyList<MenuFlyoutItem> items, SiteCardItem target)
    {
        bool allowed;
        bool canManageOrganizations;
        try
        {
            allowed = await _gate.CanAsync(Permission.EditRacks, ResourceScopeTarget.Of(target.Id));
            // P3 · ORC-223: mover un local de organización exige además gestionar usuarios/organizaciones.
            canManageOrganizations = allowed && await _gate.CanAsync(Permission.ManageUsers, ResourceScopeTarget.Organization);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SitesMapPage: comprobación de permisos fallida: {ex.Message}");
            allowed = false;
            canManageOrganizations = false;
        }

        if (!ReferenceEquals(_actionsTarget, target))
        {
            return; // El menú ya se abrió sobre otro local.
        }

        foreach (var item in items)
        {
            // P3 · ORC-223: requisitos estructurales de los movimientos (plantas en el local / otro local destino).
            var (structural, structuralReason) = item.Tag switch
            {
                "move-floor" when !target.HasFloors => (false, "Este local no tiene plantas que mover."),
                "move-floor" when !ViewModel.HasOtherSites(target.Id) => (false, "No hay otro local al que mover la planta."),
                "move-room" when !target.HasFloors => (false, "Este local no tiene plantas ni salas que mover."),
                _ => (true, (string?)null),
            };
            var permitted = item.Tag is "move-site" ? canManageOrganizations : allowed;
            item.IsEnabled = permitted && structural;
            var action = item.Tag switch
            {
                "delete" => "eliminar este local",
                "edit-site" => "editar este local",
                "move-site" => "mover este local a otra organización",
                "move-floor" => "mover plantas de este local",
                "move-room" => "mover salas de este local",
                _ => "editar las notas de este local",
            };
            var required = item.Tag is "move-site" && allowed ? Permission.ManageUsers : Permission.EditRacks;
            ToolTipService.SetToolTip(item, !permitted ? _gate.DeniedReason(required, action) : structuralReason);
        }
    }

    private void CopySiteIdItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is not { } item)
        {
            return;
        }

        if (TryCopyToClipboard(item.IdText))
        {
            PdfInfoBar.ActionButton = null;
            CommandFeedback.Show(PdfInfoBar, InfoBarSeverity.Success, "ID copiado", $"{item.Name}: {item.IdText}");
        }
    }

    private void CopySiteLinkItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is not { } item || string.IsNullOrEmpty(item.DeepLink))
        {
            return;
        }

        if (TryCopyToClipboard(item.DeepLink))
        {
            PdfInfoBar.ActionButton = null;
            CommandFeedback.Show(PdfInfoBar, InfoBarSeverity.Success, "Enlace copiado", $"Enlace copiado: {item.DeepLink}");
        }
    }

    // P3 · ORC-228: nombre, dirección, estado y persona responsable del local.
    private async void EditSiteItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is not { } item
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Id), "editar este local"))
        {
            return;
        }

        if (await SiteStructurePresenter.EditSiteAsync(this, PdfInfoBar, item.Site) is { } updated)
        {
            await ReloadAndFocusAsync(updated.Id);
        }
    }

    private async void EditSiteNotesItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is not { } item
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Id), "editar las notas de este local"))
        {
            return;
        }

        if (await SiteStructurePresenter.EditSiteNotesAsync(this, PdfInfoBar, item.Site) is { } updated)
        {
            await ReloadAndFocusAsync(updated.Id);
        }
    }

    private async void DeleteSiteItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is not { } item
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Id), "eliminar este local"))
        {
            return;
        }

        if (await SiteStructurePresenter.DeleteSiteAsync(this, PdfInfoBar, item.Site))
        {
            _tooltip?.CloseNow();
            if (ReferenceEquals(ViewModel.SelectedSite, item))
            {
                ViewModel.SelectedSite = null;
            }

            _actionsTarget = null;
            await ViewModel.LoadCommand.ExecuteAsync(null); // SitesChanged → MapHost.SetSites: el marcador desaparece.
            await _gate.RefreshAsync();
        }
    }

    // ===================== P3 · ORC-223: mover local / planta / sala a otro padre =====================

    private async void MoveSiteItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is not { } item
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Id), "mover este local")
            || !await _gate.EnsureAsync(this, Permission.ManageUsers, ResourceScopeTarget.Organization, "mover locales a otra organización"))
        {
            return;
        }

        if (await SiteStructurePresenter.MoveSiteAsync(this, PdfInfoBar, item.Site) is not null)
        {
            // El local suele salir de la organización activa: recarga sin intentar enfocarlo.
            _tooltip?.CloseNow();
            if (ReferenceEquals(ViewModel.SelectedSite, item))
            {
                ViewModel.SelectedSite = null;
            }

            _actionsTarget = null;
            await ReloadAfterMoveAsync(item.Id);
        }
    }

    private async void MoveFloorItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is not { } item
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Id), "mover plantas de este local"))
        {
            return;
        }

        if (await SiteStructurePresenter.MoveFloorFromSiteAsync(this, PdfInfoBar, item.Id) is { } result)
        {
            await ReloadAfterMoveAsync(new SiteId(result.ToParentId));
            AddOpenPlanAction(new SiteId(result.ToParentId), new FloorId(result.MovedId));
        }
    }

    private async void MoveRoomItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is not { } item
            || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Id), "mover salas de este local"))
        {
            return;
        }

        if (await SiteStructurePresenter.MoveRoomFromSiteAsync(this, PdfInfoBar, item.Id) is { } result)
        {
            var floorId = new FloorId(result.ToParentId);
            await ReloadAfterMoveAsync(item.Id);
            AddOpenPlanAction(item.Id, floorId);
        }
    }

    /// <summary>Recarga lista y mapa tras un movimiento (recuentos de plantas/racks/rosetas) y enfoca el local si sigue visible.</summary>
    private async Task ReloadAfterMoveAsync(SiteId focusSiteId)
    {
        ViewModel.SearchText = string.Empty;
        await ViewModel.LoadCommand.ExecuteAsync(null);
        if (ViewModel.Sites.FirstOrDefault(s => s.Id == focusSiteId) is { } card)
        {
            ViewModel.FocusSiteCommand.Execute(card);
            SitesList.ScrollIntoView(card);
        }

        await _gate.RefreshAsync();
    }

    /// <summary>Copia texto al portapapeles de Windows; muestra el error en la InfoBar si falla.</summary>
    private bool TryCopyToClipboard(string text)
    {
        try
        {
            var package = new DataPackage { RequestedOperation = DataPackageOperation.Copy };
            package.SetText(text);
            Clipboard.SetContent(package);
            Clipboard.Flush(); // Conserva el contenido aunque la app se cierre.
            return true;
        }
        catch (Exception ex)
        {
            // El portapapeles puede estar bloqueado por otro proceso (COMException CLIPBRD_E_CANT_OPEN).
            PdfInfoBar.ActionButton = null;
            CommandFeedback.Show(PdfInfoBar, InfoBarSeverity.Error, "No se pudo copiar al portapapeles", ex.Message);
            return false;
        }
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
