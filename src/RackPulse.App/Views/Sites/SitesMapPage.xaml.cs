using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.Map;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Security;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace RackPulse.App.Views.Sites;

/// <summary>
/// Locales · Mapa libre (ORC-186 · D01/L01). Conecta el <see cref="SitesMapViewModel"/> con el
/// <see cref="MapLibreHost"/> (WebView2) y con el único <see cref="SiteLocationTooltipHost"/>.
/// UX · ORC-235: modo «Ajustar ubicación en mapa» (pin arrastrable, barra Guardar/Cancelar; Escape, salir de la página o
/// cambiar de organización lo cancelan sin escribir nada).
/// </summary>
public sealed partial class SitesMapPage : Page
{
    private readonly PageGate _gate;
    private SiteLocationTooltipHost? _tooltip;
    private SiteCardItem? _structureTarget;
    private SiteCardItem? _actionsTarget;
    private bool _wired;
    private IActiveOrganizationContext? _activeOrganization;

    public SitesMapPage()
    {
        ViewModel = App.Services.GetRequiredService<SitesMapViewModel>();
        InitializeComponent();

        // P1 · ORC-207 / ORC-210: alta de local sobre la organización; planta/sala sobre el local de la tarjeta.
        _gate = new PageGate(this).Add(NewSiteButton, Permission.EditRacks, () => ResourceScopeTarget.Organization, "crear locales");
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        ActualThemeChanged += (_, _) => MapHost.SetTheme(ActualTheme);

        // UX · ORC-235: Escape cancela el ajuste del pin cuando el foco está en la UI XAML (en el mapa lo gestiona el JS).
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += OnEscapeInvoked;
        KeyboardAccelerators.Add(escape);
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
        // UX · ORC-235: salir de la página cancela el ajuste sin guardar.
        ViewModel.CancelPinCommand.Execute(null);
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

        // UX · ORC-235: ajuste del pin.
        ViewModel.PinAdjustStarted += OnPinAdjustStarted;
        ViewModel.PinAdjustEnded += OnPinAdjustEnded;
        ViewModel.PinFeedback += OnPinFeedback;
        ViewModel.PropertyChanged += OnViewModelPropertyChanged;
        MapHost.PinMoved += OnPinMoved;
        MapHost.PinAdjustCancelled += OnMapPinAdjustCancelled;
        _activeOrganization = App.Services.GetService<IActiveOrganizationContext>();
        if (_activeOrganization is not null)
        {
            _activeOrganization.Changed += OnActiveOrganizationChanged;
        }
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

        ViewModel.PinAdjustStarted -= OnPinAdjustStarted;
        ViewModel.PinAdjustEnded -= OnPinAdjustEnded;
        ViewModel.PinFeedback -= OnPinFeedback;
        ViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        MapHost.PinMoved -= OnPinMoved;
        MapHost.PinAdjustCancelled -= OnMapPinAdjustCancelled;
        if (_activeOrganization is not null)
        {
            _activeOrganization.Changed -= OnActiveOrganizationChanged;
            _activeOrganization = null;
        }
    }

    // ------------------------------------------------------------ ViewModel → mapa

    private void OnSitesChanged(object? sender, IReadOnlyList<SiteDto> sites)
    {
        MapHost.SetSites(PinnedSites(sites));
        if (_tooltip?.CurrentSiteId is { } shown && sites.All(s => s.Id != shown))
        {
            _tooltip.CloseNow();
        }
    }

    /// <summary>
    /// ORC-251: solo los locales con ubicación pintan pin (MapLibre y modo fallback). Excepción: el local cuyo pin se está
    /// ajustando aparece en el centro por defecto para poder colocarlo.
    /// </summary>
    internal IReadOnlyList<SiteDto> PinnedSites(IEnumerable<SiteDto> sites) => sites
        .Where(s => s.HasLocation || s.Id == ViewModel.AdjustingSiteId)
        .Select(s => s.HasLocation ? s : s with { Location = ViewModel.PinStart(s) })
        .ToList();

    private void RefreshMapSites() => MapHost.SetSites(PinnedSites(ViewModel.Sites.Select(c => c.Site)));

    private void OnMapSettingsChanged(object? sender, MapSettingsDto settings) => MapHost.SetMapSettings(settings);

    private void OnFocusRequested(object? sender, SiteId siteId) => MapHost.FocusSite(siteId);

    private void OnMapReady(object? sender, string mode) => ViewModel.IsOffline = mode == "fallback";

    // ------------------------------------------------------------ mapa → tooltip

    private void OnSiteHovered(object? sender, SiteHoverEventArgs e)
    {
        // Durante el ajuste del pin la tarjeta flotante taparía el mapa: no se muestra.
        if (_tooltip is null || ViewModel.IsAdjustingPin || ViewModel.FindSite(e.SiteId) is not { } site)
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

    // ===================== UX · ORC-235: ajuste del pin del local en el mapa =====================

    /// <summary>El botón flotante «Ajustar ubicación» se ve con un local seleccionado y fuera del modo ajuste.</summary>
    public Visibility ShowAdjustPinButton(bool hasSelectedSite, bool isAdjusting)
        => hasSelectedSite && !isAdjusting ? Visibility.Visible : Visibility.Collapsed;

    private void OnViewModelPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SitesMapViewModel.SelectedSite))
        {
            _ = RefreshAdjustPinButtonAsync();
        }
    }

    /// <summary>Habilita «Ajustar ubicación» solo con <c>EditRacks</c> sobre el local seleccionado.</summary>
    private async Task RefreshAdjustPinButtonAsync()
    {
        var target = ViewModel.SelectedSite;
        AdjustPinButton.IsEnabled = false;
        if (target is null)
        {
            return;
        }

        bool allowed;
        try
        {
            allowed = await _gate.CanAsync(Permission.EditRacks, ResourceScopeTarget.Of(target.Id));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SitesMapPage: comprobación de permisos fallida: {ex.Message}");
            allowed = false;
        }

        if (ReferenceEquals(ViewModel.SelectedSite, target))
        {
            AdjustPinButton.IsEnabled = allowed;
            ToolTipService.SetToolTip(AdjustPinButton, allowed
                ? Localized("SitesMap_AdjustPinButton.[using:Microsoft.UI.Xaml.Controls]ToolTipService.ToolTip", "Ajustar ubicación del local seleccionado")
                : _gate.DeniedReason(Permission.EditRacks, "mover la ubicación de este local"));
        }
    }

    private async void AdjustPinItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is { } item)
        {
            await StartPinAdjustAsync(item);
        }
    }

    private async void AdjustPinButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedSite is { } item)
        {
            await StartPinAdjustAsync(item);
        }
    }

    /// <summary>Comprueba <c>EditRacks</c> sobre el local y entra en modo ajuste.</summary>
    /// <param name="item">Local.</param>
    /// <returns>Verdadero si se inició el ajuste.</returns>
    internal async Task<bool> StartPinAdjustAsync(SiteCardItem item)
    {
        _tooltip?.CloseNow();
        if (!await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Id), "mover la ubicación de este local"))
        {
            return false;
        }

        MapInfoBar.IsOpen = false;
        ViewModel.BeginPinAdjustCommand.Execute(item);
        SitesList.ScrollIntoView(item);
        return ViewModel.IsAdjustingPin;
    }

    // ===================== ORC-251: quitar el pin del local del mapa =====================

    /// <summary>El botón «Quitar pin del mapa» se ve con un local seleccionado que tiene ubicación.</summary>
    public Visibility ShowRemovePinButton(SiteCardItem? selected)
        => selected is { HasLocation: true } ? Visibility.Visible : Visibility.Collapsed;

    private async void RemovePinItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is { } item)
        {
            await RemoveSitePinAsync(item);
        }
    }

    private async void RemoveSitePinButton_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedSite is { } item)
        {
            await RemoveSitePinAsync(item);
        }
    }

    /// <summary>Cancela un ajuste en curso, comprueba <c>EditRacks</c>, confirma y quita el pin (el local se conserva).</summary>
    internal async Task<bool> RemoveSitePinAsync(SiteCardItem item)
    {
        try
        {
            if (ViewModel.IsAdjustingPin)
            {
                ViewModel.CancelPinCommand.Execute(null);
            }

            _tooltip?.CloseNow();
            if (!item.HasLocation
                || !await _gate.EnsureAsync(this, Permission.EditRacks, ResourceScopeTarget.Of(item.Id), "quitar el pin de este local del mapa"))
            {
                return false;
            }

            var dialog = new ContentDialog
            {
                XamlRoot = XamlRoot,
                RequestedTheme = ActualTheme,
                Title = Localized("SitesMap_RemovePinConfirmTitle", "Quitar pin del mapa"),
                Content = new TextBlock
                {
                    Text = string.Format(
                        System.Globalization.CultureInfo.CurrentCulture,
                        Localized("SitesMap_RemovePinConfirmBody", "«{0}» dejará de aparecer en el mapa. El local y sus datos se conservan y podrás volver a ubicarlo con «Ajustar ubicación»."),
                        item.Name),
                    TextWrapping = TextWrapping.WrapWholeWords,
                },
                PrimaryButtonText = Localized("SitesMap_RemovePinConfirmPrimary", "Quitar pin"),
                CloseButtonText = Localized("SitesMap_RemovePinConfirmClose", "Cancelar"),
                DefaultButton = ContentDialogButton.Close,
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
            };
            if (await CommandFeedback.ShowSafeAsync(dialog) != ContentDialogResult.Primary)
            {
                return false;
            }

            var ok = await ViewModel.ClearLocationAsync(item.Id); // recarga y SitesChanged → SetSites sin el pin
            await _gate.RefreshAsync();
            _ = RefreshAdjustPinButtonAsync();
            return ok;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"SitesMapPage.RemoveSitePin: {ex}");
            CommandFeedback.Show(MapInfoBar, InfoBarSeverity.Error, Localized("SitesMap_RemovePinFailed", "No se pudo quitar el pin"), ex.Message);
            return false;
        }
    }

    private async void SavePinButton_Click(object sender, RoutedEventArgs e)
        => await ViewModel.SavePinCommand.ExecuteAsync(null);

    private void CancelPinButton_Click(object sender, RoutedEventArgs e)
        => ViewModel.CancelPinCommand.Execute(null);

    private void OnPinAdjustStarted(object? sender, SiteId siteId)
    {
        if (ViewModel.FindSite(siteId) is { HasLocation: false })
        {
            RefreshMapSites(); // ORC-251: muestra el pin provisional del local sin ubicación.
        }

        MapHost.BeginPinAdjust(siteId);
    }

    private void OnPinAdjustEnded(object? sender, bool revert)
    {
        MapHost.EndPinAdjust(revert);
        RefreshMapSites(); // ORC-251: un local sin ubicación cancelado deja de pintar su pin provisional.
    }

    private void OnPinMoved(object? sender, PinMovedEventArgs e) => ViewModel.ApplyPinPreview(e.SiteId, e.Location);

    // Escape en el mapa: el JS ya devolvió el pin a su sitio; el ViewModel sale del modo ajuste.
    private void OnMapPinAdjustCancelled(object? sender, EventArgs e) => ViewModel.CancelPinCommand.Execute(null);

    private void OnEscapeInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        if (ViewModel.IsAdjustingPin)
        {
            ViewModel.CancelPinCommand.Execute(null);
            args.Handled = true;
        }
    }

    // Cambiar de organización con un ajuste en curso lo cancela (el evento puede llegar fuera del hilo de UI).
    private void OnActiveOrganizationChanged(object? sender, ActiveOrganizationChangedEventArgs e)
        => DispatcherQueue.TryEnqueue(() => ViewModel.CancelPinCommand.Execute(null));

    private void OnPinFeedback(object? sender, PinFeedbackEventArgs e)
    {
        MapInfoBar.ActionButton = null;
        CommandFeedback.Show(MapInfoBar, e.IsSuccess ? InfoBarSeverity.Success : InfoBarSeverity.Error, e.Title, e.Message);
    }

    private static string Localized(string key, string fallback)
    {
        var text = App.Services.GetService<RackPulse.Contracts.Localization.ILocalizationService>()?.GetString(key);
        return string.IsNullOrEmpty(text) || text == key ? fallback : text;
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

    // ORC-255: acciones del menú del local (abrir, nuevo plano, exportar) y exportación de la cabecera.
    private void OpenSiteItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is { } item)
        {
            ViewModel.OpenFloorPlanCommand.Execute(item);
        }
    }

    private async void NewPlanItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is not { } item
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

    private async void ExportSitePdfItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is { } item)
        {
            await PdfExportPresenter.ExportAsync(PdfInfoBar, null, PdfReportScopeKind.Site, item.Id.Value, item.Site.Name);
        }
    }

    private async void ExportSiteJsonItem_Click(object sender, RoutedEventArgs e)
    {
        if (_actionsTarget is { } item)
        {
            await JsonExportUiHelper.ExportAsync(this, PdfInfoBar, RackPulse.Contracts.Export.JsonExportKind.Sites, item.Id.Value);
        }
    }

    private async void HeaderExportPdf_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.SelectedSite is { } item)
        {
            await PdfExportPresenter.ExportAsync(PdfInfoBar, null, PdfReportScopeKind.Site, item.Id.Value, item.Site.Name);
        }
        else
        {
            CommandFeedback.Show(PdfInfoBar, InfoBarSeverity.Warning, "Exportar PDF", "Selecciona primero un local.");
        }
    }

    private async void HeaderExportCsv_Click(object sender, RoutedEventArgs e)
        => await CsvExportUiHelper.ExportFromPageAsync(this, null, RackPulse.Contracts.Export.CsvExportEntityKind.Sites);

    private async void HeaderExportJson_Click(object sender, RoutedEventArgs e)
        => await JsonExportUiHelper.ExportAsync(this, PdfInfoBar, RackPulse.Contracts.Export.JsonExportKind.Sites);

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

        var gated = flyout.Items.OfType<MenuFlyoutItem>().Where(i => i.Tag is "edit" or "edit-site" or "delete" or "move-site" or "move-floor" or "move-room" or "adjust-pin").ToList();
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
                "adjust-pin" => "mover la ubicación de este local",
                "new-plan" => "crear plantas en este local",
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
