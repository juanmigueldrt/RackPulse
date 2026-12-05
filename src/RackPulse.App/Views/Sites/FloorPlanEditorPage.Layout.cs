using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Diagnostics;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Views.Sites;

// ORC-252 · Maquetación unificada: paneles plegables, pestañas de planta, ajustes de planta, notas, apariencia del plano,
// cajón «DEVICES & CONNECTIONS», insignia «Saved» y giro de chincheta (migrado desde el visor).
public sealed partial class FloorPlanEditorPage
{
    private const double PinRotationStepDeg = 45;
    private const int AppearanceDebounceMs = 600;

    private bool _leftPaneOpen = true;
    private bool _rightPaneOpen = true;
    private bool _drawerOpen;
    private bool _syncingSettings;
    private bool _settingsBusy;
    private bool _notesEditing;
    private bool _canEditSettings;
    private bool _syncingDrawer;
    private bool _appearanceDirty;
    private DispatcherQueueTimer? _appearanceTimer;

    /// <summary>AutoVerify: recarga completa de la planta indicada (selector y lienzo).</summary>
    internal Task AutoVerifyReloadAsync(FloorId floorId) => ReloadAsync(floorId);

    // ===================== Inicialización =====================

    /// <summary>Se llama desde el constructor, tras <c>InitializeComponent</c>.</summary>
    private void InitializeLayout()
    {
        if (FloatingToolbar.Shadow is ThemeShadow shadow)
        {
            shadow.Receivers.Add(PlanFocusHost);
        }

        UpdateSavedBadge();
        UpdateNotesUi(null);
    }

    private string UnassignedText => UiText.Get("FloorPlanEditor_Unassigned", "Sin asignar");

    // ===================== Paneles plegables =====================

    internal bool IsLeftPaneOpen => _leftPaneOpen;

    internal bool IsRightPaneOpen => _rightPaneOpen;

    internal bool IsDrawerOpen => _drawerOpen;

    internal void SetLeftPaneOpen(bool open)
    {
        _leftPaneOpen = open;
        LeftPane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        if (DevicePalette.IsExpanded != open)
        {
            DevicePalette.IsExpanded = open;
        }
    }

    internal void SetRightPaneOpen(bool open)
    {
        _rightPaneOpen = open;
        RightPane.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
    }

    internal void SetDrawerOpen(bool open)
    {
        _drawerOpen = open;
        DrawerContent.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        DrawerChevron.Glyph = open ? "" : ""; // chevron abajo / arriba
    }

    private void DevicePalette_ExpandedChanged(object? sender, bool expanded)
    {
        if (_leftPaneOpen != expanded)
        {
            SetLeftPaneOpen(expanded);
        }
    }

    private void LibraryRailButton_Click(object sender, RoutedEventArgs e) => SetLeftPaneOpen(!_leftPaneOpen);

    private void SettingsRailButton_Click(object sender, RoutedEventArgs e) => SetRightPaneOpen(!_rightPaneOpen);

    private void ToggleSettingsPaneButton_Click(object sender, RoutedEventArgs e) => SetRightPaneOpen(!_rightPaneOpen);

    private void AddDeviceButton_Click(object sender, RoutedEventArgs e)
    {
        SetLeftPaneOpen(true);
        DevicePalette.FocusSearch();
    }

    private void MoreToolsToggle_Click(object sender, RoutedEventArgs e) =>
        MoreToolsPanel.Visibility = MoreToolsPanel.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible;

    private void DrawerToggleButton_Click(object sender, RoutedEventArgs e) => SetDrawerOpen(!_drawerOpen);

    private void DrawerTab_Click(object sender, RoutedEventArgs e)
    {
        var connections = ReferenceEquals(sender, DrawerConnectionsTab);
        SetDrawerTab(connections);
    }

    internal void SetDrawerTab(bool connections)
    {
        DrawerDevicesTab.IsChecked = !connections;
        DrawerConnectionsTab.IsChecked = connections;
        DrawerDevicesList.Visibility = connections ? Visibility.Collapsed : Visibility.Visible;
        CableList.Visibility = connections ? Visibility.Visible : Visibility.Collapsed;
    }

    // ===================== Pestañas de planta, migas y capas =====================

    /// <summary>
    /// ORC-252: regenera las pestañas de planta (todas las plantas del local, en orden) y marca solo la abierta con la
    /// pastilla de acento del sistema. Se llama al cambiar <see cref="FloorPlanEditorViewModel.Floors"/> o la planta.
    /// </summary>
    internal void RebuildFloorTabs()
    {
        var resources = Application.Current.Resources;
        var accent = (Style)resources["DsAccentButtonStyle"];
        var subtle = (Style)resources["DsSubtleButtonStyle"];
        var pill = (CornerRadius)resources["DsPillCornerRadius"];
        FloorTabs.Children.Clear();
        foreach (var option in ViewModel.Floors)
        {
            var tab = new Button
            {
                Content = option.TabText,
                Tag = option,
                MinWidth = 36,
                CornerRadius = pill,
                Style = option == ViewModel.SelectedFloor ? accent : subtle,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(tab, option.Name);
            tab.Click += FloorTab_Click;
            FloorTabs.Children.Add(tab);
        }
    }

    /// <summary>ORC-252: pestaña de planta activa (la de la pastilla de acento), o nula.</summary>
    internal FloorOption? ActiveFloorTabOption =>
        FloorTabs.Children.OfType<Button>().FirstOrDefault(b => ReferenceEquals(b.Style, Application.Current.Resources["DsAccentButtonStyle"]))?.Tag as FloorOption;

    private void Floors_CollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e) => RebuildFloorTabs();

    private async void FloorTab_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if ((sender as FrameworkElement)?.Tag is not FloorOption option)
            {
                return;
            }

            await SelectFloorTabAsync(option);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("FloorPlanEditorPage.FloorTab", ex);
        }
    }

    /// <summary>Cambia de planta limpiamente (cancela herramientas y selección antes de cargar).</summary>
    internal async Task SelectFloorTabAsync(FloorOption option)
    {
        if (option == ViewModel.SelectedFloor)
        {
            return;
        }

        if (_appearanceDirty)
        {
            await FlushAppearanceAsync();
        }

        _cables.Tool.Cancel();
        StopRoomTools();
        ExitPlacementMode();
        ClearPinSelection();
        UpdatePinSelectionUi();
        await ViewModel.SelectFloorAsync(option, _loadCts?.Token ?? CancellationToken.None);
    }

    private void UpdateFloorHeader()
    {
        var option = ViewModel.SelectedFloor;
        var tab = option?.TabText ?? string.Empty;
        FloorHeaderText.Text = string.IsNullOrEmpty(tab) ? ViewModel.SiteName : $"{ViewModel.SiteName}/{tab}";
        PlanBreadcrumb.ItemsSource = new List<string>
        {
            UiText.Get("FloorPlanEditor_BreadcrumbOrganization", "Organización"),
            UiText.Get("FloorPlanEditor_BreadcrumbLocations", "Locales"),
            ViewModel.SiteName,
            tab,
        };
    }

    private void PlanBreadcrumb_ItemClicked(BreadcrumbBar sender, BreadcrumbBarItemClickedEventArgs args)
    {
        if (args.Index is 0 or 1 or 2)
        {
            _navigation.NavigateTo(PageKeys.Sites);
        }
    }

    private void LayerItem_Click(object sender, RoutedEventArgs e)
    {
        PlanCanvas.PlanImageVisible = LayerPlanItem.IsChecked;
        PlanCanvasHost.ShowGrid = LayerGridItem.IsChecked;
        _cables.Visibility = LayerConnectionsItem.IsChecked ? Visibility.Visible : Visibility.Collapsed;
        ApplyFurnitureVisibility(); // ORC-268
        ApplyWallVisibility();
    }

    private const double FloatingToolbarBottomReserve = 88;

    // ===================== Insignia «Saved» =====================

    private void CanvasStage_SizeChanged(object sender, SizeChangedEventArgs e) =>
        // ORC-252: la barra flotante nunca desborda el lienzo ni toca la fila de escala / el cajón inferior: margen superior e
        // inferior (DsPaddingM) más una franja reservada a la fila «Ajuste · zoom · escala»; si no cabe, se desplaza en vertical.
        FloatingToolbar.MaxHeight = Math.Max(120, e.NewSize.Height - FloatingToolbarBottomReserve);

    private void UpdateSavedBadge()
    {
        var saving = ViewModel.IsSaving;
        var failed = ViewModel.LastSaveFailed && !saving;
        SavedBadgeText.Text = saving
            ? UiText.Get("FloorPlanEditor_Saving", "Guardando…")
            : failed
                ? UiText.Get("FloorPlanEditor_SaveFailed", "Error al guardar")
                : UiText.Get("FloorPlanEditor_Saved", "Guardado");
        SavedBadgeIcon.Glyph = saving ? "" : failed ? "" : "";
        var fill = failed ? "DsFillSystemCriticalBackgroundBrush" : "DsFillSystemSuccessBackgroundBrush";
        var ink = failed ? "DsFillSystemCriticalBrush" : "DsFillSystemSuccessBrush";
        if (Application.Current.Resources.TryGetValue(fill, out var bg) && bg is Brush bgBrush)
        {
            SavedBadge.Background = bgBrush;
        }

        if (Application.Current.Resources.TryGetValue(ink, out var fg) && fg is Brush fgBrush)
        {
            SavedBadgeText.Foreground = fgBrush;
            SavedBadgeIcon.Foreground = fgBrush;
        }
    }

    /// <summary>Texto actual de la insignia (AutoVerify).</summary>
    internal string SavedBadgeCurrentText => SavedBadgeText.Text;

    // ===================== Ajustes de planta =====================

    private void UpdateFloorSettingsUi(FloorPlanDto plan)
    {
        _syncingSettings = true;
        try
        {
            var floor = ViewModel.SelectedFloor?.Floor;
            var level = floor?.Level ?? 0;
            FloorIdBox.Text = plan.Code ?? level.ToString(CultureInfo.InvariantCulture);
            FloorNameBox.Text = plan.FloorName;
            FloorLevelBox.Value = level;
            SetResponsibleSelection(floor?.ResponsiblePerson);
            PlanOpacityBox.Value = Math.Round(PlanCanvas.PlanImageOpacity * 100);
            PlanContrastBox.Value = Math.Round(PlanCanvas.PlanImageContrast * 100);
        }
        finally
        {
            _syncingSettings = false;
        }

        _notesEditing = false;
        UpdateNotesUi(plan);
        UpdateFloorHeader();
    }

    /// <summary>Elige en el selector a la persona responsable (nula = «Sin asignar»); si no está en la lista se añade.</summary>
    private void SetResponsibleSelection(string? responsible)
    {
        var text = string.IsNullOrWhiteSpace(responsible) ? UnassignedText : responsible.Trim();
        if (FloorResponsibleBox.Items.Count == 0)
        {
            FloorResponsibleBox.Items.Add(UnassignedText);
        }

        if (!FloorResponsibleBox.Items.Contains(text))
        {
            FloorResponsibleBox.Items.Add(text);
        }

        FloorResponsibleBox.SelectedItem = text;
    }

    private async Task LoadResponsibleOptionsAsync()
    {
        try
        {
            var directory = App.Services.GetService<IUserDirectoryService>();
            var names = directory is null
                ? new List<string>()
                : (await directory.GetUsersAsync()).Select(u => u.Name).Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().OrderBy(n => n).ToList();
            var current = FloorResponsibleBox.Text;
            _syncingSettings = true;
            FloorResponsibleBox.Items.Clear();
            FloorResponsibleBox.Items.Add(UnassignedText);
            foreach (var name in names)
            {
                FloorResponsibleBox.Items.Add(name);
            }

            SetResponsibleSelection(current == UnassignedText ? null : current);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("FloorPlanEditorPage.ResponsibleOptions", ex);
        }
        finally
        {
            _syncingSettings = false;
        }
    }

    private async void SettingsField_LostFocus(object sender, RoutedEventArgs e) => await CommitSafelyAsync();

    private async void SettingsField_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter)
        {
            e.Handled = true;
            await CommitSafelyAsync();
        }
    }

    private async void FloorResponsibleBox_DropDownClosed(object? sender, object e) => await CommitSafelyAsync();

    private async void FloorResponsibleBox_TextSubmitted(ComboBox sender, ComboBoxTextSubmittedEventArgs args)
    {
        args.Handled = true;
        sender.Text = args.Text;
        await CommitSafelyAsync();
    }

    private async Task CommitSafelyAsync(string? notes = null)
    {
        try
        {
            await CommitFloorSettingsAsync(notes);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("FloorPlanEditorPage.CommitSettings", ex);
            ShowStructure(InfoBarSeverity.Error, UiText.Get("FloorPlanEditor_SettingsSaveFailed", "No se pudieron guardar los ajustes"), ex.Message);
        }
    }

    /// <summary>Guarda ID, nombre, nivel, responsable y notas de la planta activa si algo cambió.</summary>
    /// <param name="notes">Notas a guardar; nulo = conservar las actuales.</param>
    internal async Task CommitFloorSettingsAsync(string? notes = null)
    {
        if (_syncingSettings || _settingsBusy
            || ViewModel.Plan is not { } plan
            || ViewModel.SelectedFloor?.Floor is not { } floor)
        {
            return;
        }

        var idText = (FloorIdBox.Text ?? string.Empty).Trim();
        var levelText = floor.Level.ToString(CultureInfo.InvariantCulture);
        // Sin ID propio la interfaz enseña el nivel: no se guarda como ID salvo que el usuario lo cambie.
        var code = idText.Length == 0 || (floor.Code is null && idText == levelText) ? null : idText;
        var name = (FloorNameBox.Text ?? string.Empty).Trim();
        var level = double.IsNaN(FloorLevelBox.Value) ? floor.Level : (int)Math.Round(FloorLevelBox.Value);
        var responsibleText = (FloorResponsibleBox.Text ?? string.Empty).Trim();
        var responsible = responsibleText == UnassignedText ? string.Empty : responsibleText;
        var finalNotes = notes ?? floor.Notes;

        var unchanged = code == floor.Code
            && name == floor.Name
            && level == floor.Level
            && (finalNotes ?? string.Empty) == (floor.Notes ?? string.Empty)
            && responsible == (floor.ResponsiblePerson ?? string.Empty);
        if (unchanged)
        {
            return;
        }

        _settingsBusy = true;
        try
        {
            if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "cambiar los ajustes de esta planta"))
            {
                UpdateFloorSettingsUi(plan);
                return;
            }

            var result = await ViewModel.SaveFloorSettingsAsync(new FloorSettingsDraft(code, name, level, finalNotes, responsible));
            if (result is null || result.Failed)
            {
                ShowStructure(
                    InfoBarSeverity.Error,
                    UiText.Get("FloorPlanEditor_SettingsSaveFailed", "No se pudieron guardar los ajustes"),
                    result?.ErrorMessage ?? string.Empty);
                UpdateFloorSettingsUi(plan);
                return;
            }

            _keepViewOnReload = true;
            try
            {
                await ReloadAsync(floor.Id);
            }
            finally
            {
                _keepViewOnReload = false;
            }
        }
        finally
        {
            _settingsBusy = false;
        }
    }

    private void UpdateSettingsPermissions(bool canRacks)
    {
        _canEditSettings = canRacks;
        SettingsFields.IsEnabled = canRacks;
        NotesEditButton.IsEnabled = canRacks;
    }

    // ===================== Notas =====================

    private void UpdateNotesUi(FloorPlanDto? plan)
    {
        var notes = plan?.Notes;
        var empty = string.IsNullOrWhiteSpace(notes);
        NotesDisplayText.Text = empty ? UiText.Get("FloorPlanEditor_NotesPlaceholder", "Añade tu primera nota…") : notes!;
        NotesDisplayText.Opacity = empty ? 0.6 : 1.0;
        NotesEditBox.Text = notes ?? string.Empty;
        NotesDisplayText.Visibility = _notesEditing ? Visibility.Collapsed : Visibility.Visible;
        NotesEditBox.Visibility = _notesEditing ? Visibility.Visible : Visibility.Collapsed;
        NotesEditText.Text = _notesEditing
            ? UiText.Get("FloorPlanEditor_NotesSave", "Guardar")
            : UiText.Get("FloorPlanEditor_NotesEdit", "Editar");
        NotesEditIcon.Glyph = _notesEditing ? "" : "";
    }

    private async void NotesEditButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!_notesEditing)
            {
                _notesEditing = true;
                UpdateNotesUi(ViewModel.Plan);
                NotesEditBox.Focus(FocusState.Programmatic);
                return;
            }

            var text = NotesEditBox.Text ?? string.Empty;
            _notesEditing = false;
            await CommitFloorSettingsAsync(text);
            UpdateNotesUi(ViewModel.Plan);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("FloorPlanEditorPage.Notes", ex);
            ShowStructure(InfoBarSeverity.Error, UiText.Get("FloorPlanEditor_SettingsSaveFailed", "No se pudieron guardar los ajustes"), ex.Message);
        }
    }

    // ===================== Apariencia del plano =====================

    private void PlanOpacityBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingSettings)
        {
            return;
        }

        if (double.IsNaN(args.NewValue))
        {
            RestoreAppearanceBoxes();
            return;
        }

        PlanCanvas.PlanImageOpacity = Math.Clamp(args.NewValue, 0, 100) / 100.0;
        UpdatePlanInfoPill();
        ScheduleAppearanceSave();
    }

    private async void PlanContrastBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingSettings)
        {
            return;
        }

        if (double.IsNaN(args.NewValue))
        {
            RestoreAppearanceBoxes();
            return;
        }

        try
        {
            ScheduleAppearanceSave();
            await PlanCanvas.SetPlanImageContrastAsync(Math.Clamp(args.NewValue, 0, 200) / 100.0);
            UpdatePlanInfoPill();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("FloorPlanEditorPage.Contrast", ex);
        }
    }

    private void RestoreAppearanceBoxes()
    {
        _syncingSettings = true;
        PlanOpacityBox.Value = Math.Round(PlanCanvas.PlanImageOpacity * 100);
        PlanContrastBox.Value = Math.Round(PlanCanvas.PlanImageContrast * 100);
        _syncingSettings = false;
    }

    private void ScheduleAppearanceSave()
    {
        if (!_canEditSettings)
        {
            return;
        }

        _appearanceDirty = true;
        _appearanceTimer ??= CreateAppearanceTimer();
        _appearanceTimer.Stop();
        _appearanceTimer.Start();
    }

    private DispatcherQueueTimer CreateAppearanceTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(AppearanceDebounceMs);
        timer.IsRepeating = false;
        timer.Tick += async (_, _) =>
        {
            try
            {
                await FlushAppearanceAsync();
            }
            catch (Exception ex)
            {
                ErrorLog.Write("FloorPlanEditorPage.AppearanceSave", ex);
            }
        };
        return timer;
    }

    /// <summary>Guarda ya la opacidad y el contraste pendientes (también lo usa AutoVerify para no esperar al debounce).</summary>
    internal async Task FlushAppearanceAsync()
    {
        _appearanceTimer?.Stop();
        if (!_appearanceDirty)
        {
            return;
        }

        _appearanceDirty = false;
        await ViewModel.SaveAppearanceAsync(PlanCanvas.PlanImageOpacity, PlanCanvas.PlanImageContrast);
    }

    // ===================== Menú de planta =====================

    private async void FloorMenuRename_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var floor = ViewModel.SelectedFloor?.Floor;
            if (floor is null
                || !await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "editar esta planta"))
            {
                return;
            }

            _cables.Tool.Cancel();
            if (await SiteStructurePresenter.EditFloorAsync(this, StructureInfoBar, floor) is { } updated)
            {
                await ReloadAsync(updated.Id);
            }
        }
        catch (Exception ex)
        {
            ErrorLog.Write("FloorPlanEditorPage.RenameFloor", ex);
        }
    }

    private async void FloorMenuDelete_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ViewModel.SelectedFloor?.Floor is not { } floor
                || App.Services.GetService<ISiteCommandService>() is not { } commands
                || !await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "eliminar esta planta"))
            {
                return;
            }

            if (!await ConfirmFloorDeleteAsync(floor.Name, withContents: false))
            {
                return;
            }

            var result = await commands.DeleteFloorAsync(floor.Id, force: false);
            if (result.Failed && result.ErrorCode == CommandErrorCode.InUse)
            {
                if (!await ConfirmFloorDeleteAsync(floor.Name, withContents: true))
                {
                    return;
                }

                result = await commands.DeleteFloorAsync(floor.Id, force: true);
            }

            if (result.Failed)
            {
                ShowStructure(InfoBarSeverity.Error, UiText.Get("FloorPlanEditor_FloorDeleteFailed", "No se pudo eliminar la planta"), result.ErrorMessage ?? string.Empty);
                return;
            }

            ViewModel.ClearHistory();
            ClearPinSelection();
            var siteId = floor.SiteId;
            await ViewModel.LoadAsync(siteId, _loadCts?.Token ?? CancellationToken.None);
            LoadCanvasIfStale();
        }
        catch (Exception ex)
        {
            ErrorLog.Write("FloorPlanEditorPage.DeleteFloor", ex);
            ShowStructure(InfoBarSeverity.Error, UiText.Get("FloorPlanEditor_FloorDeleteFailed", "No se pudo eliminar la planta"), ex.Message);
        }
    }

    private async Task<bool> ConfirmFloorDeleteAsync(string name, bool withContents)
    {
        var body = withContents
            ? UiText.Get("FloorPlanEditor_FloorDeleteContentsBody", "La planta «{0}» tiene racks o rosetas colocados. Se retirarán del plano (siguen existiendo en el inventario) y la planta se eliminará.")
            : UiText.Get("FloorPlanEditor_FloorDeleteBody", "La planta «{0}» se eliminará con sus salas y su plano. No se puede deshacer.");
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = UiText.Get("FloorPlanEditor_FloorDeleteTitle", "Eliminar planta"),
            Content = new TextBlock
            {
                Text = string.Format(CultureInfo.CurrentCulture, body, name),
                TextWrapping = TextWrapping.WrapWholeWords,
                Style = (Style)Application.Current.Resources["DsBodyTextStyle"],
            },
            PrimaryButtonText = UiText.Get("FloorPlanEditor_FloorDeletePrimary", "Eliminar"),
            CloseButtonText = UiText.Get("FloorPlanEditor_DeletePinConfirmClose", "Cancelar"),
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)Application.Current.Resources["DsSubtleButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["DsAccentButtonStyle"],
            Background = (Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
        };
        return await Dialogs.CommandFeedback.ShowSafeAsync(dialog) == ContentDialogResult.Primary;
    }

    // ===================== Cajón: selección bidireccional =====================

    private void DrawerDevicesList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingDrawer || DrawerDevicesList.SelectedItem is not PlanEquipmentItem item || ViewModel.Plan is not { } plan)
        {
            return;
        }

        _syncingDrawer = true;
        try
        {
            if (item.RackId is { } rackId)
            {
                _backdrop.SelectedOutletId = null;
                _racks.SelectedRackId = rackId;
                if (plan.Racks.FirstOrDefault(r => r.RackId == rackId) is { } rack)
                {
                    CenterOnWorld(rack.Position.X, rack.Position.Y);
                }
            }
            else if (item.OutletId is { } outletId)
            {
                _racks.SelectedRackId = null;
                _backdrop.SelectedOutletId = outletId;
                if (plan.Outlets.FirstOrDefault(o => o.OutletId == outletId) is { } outlet)
                {
                    CenterOnWorld(outlet.Position.X, outlet.Position.Y);
                }
            }
        }
        finally
        {
            _syncingDrawer = false;
        }
    }

    /// <summary>Resalta en el cajón la fila de la chincheta seleccionada en el lienzo (con guarda anti-reentrada).</summary>
    private void SyncDrawerSelection()
    {
        if (_syncingDrawer)
        {
            return;
        }

        _syncingDrawer = true;
        try
        {
            PlanEquipmentItem? match = null;
            if (_racks.SelectedRackId is { } rackId)
            {
                match = ViewModel.Equipment.FirstOrDefault(i => i.RackId == rackId);
            }
            else if (_backdrop.SelectedOutletId is { } outletId)
            {
                match = ViewModel.Equipment.FirstOrDefault(i => i.OutletId == outletId);
            }

            DrawerDevicesList.SelectedItem = match;
            if (match is not null)
            {
                DrawerDevicesList.ScrollIntoView(match);
            }
        }
        finally
        {
            _syncingDrawer = false;
        }
    }

    /// <summary>Centra la vista en un punto de mundo.</summary>
    internal void CenterOnWorld(double x, double y)
    {
        if (PlanCanvasHost.ActualWidth <= 0 || PlanCanvasHost.ActualHeight <= 0)
        {
            return;
        }

        var screen = PlanCanvasHost.WorldToScreen(x, y);
        PlanCanvasHost.PanBy((PlanCanvasHost.ActualWidth / 2) - screen.X, (PlanCanvasHost.ActualHeight / 2) - screen.Y);
    }

    // ===================== Giro de chincheta (migrado desde el visor) =====================

    private async void RotatePinButton_Click(object sender, RoutedEventArgs e) => await RotateSelectedPinSafeAsync(automatic: false);

    /// <summary>ORC-252: tecla R sobre la roseta seleccionada (la capa ya aplicó EditorKeyboardGuard vía RootGrid_PreviewKeyDown).</summary>
    private async void Backdrop_OutletRotateRequested(object? sender, OutletPlacementDto outlet) => await RotateSelectedPinSafeAsync(automatic: false);

    private async void AutoPinButton_Click(object sender, RoutedEventArgs e) => await RotateSelectedPinSafeAsync(automatic: true);

    private async Task RotateSelectedPinSafeAsync(bool automatic)
    {
        try
        {
            await RotateSelectedPinAsync(automatic);
        }
        catch (Exception ex)
        {
            ErrorLog.Write("FloorPlanEditorPage.RotatePin", ex);
            ShowStructure(InfoBarSeverity.Error, UiText.Get("FloorPlan_RotatePinFailed", "No se pudo girar la chincheta"), ex.Message);
        }
    }

    /// <summary>
    /// Gira 45° la chincheta de la roseta seleccionada (partiendo del giro que se ve) o la devuelve al encuadre
    /// automático, lo guarda y repinta el plano sin mover la vista ni perder la selección.
    /// </summary>
    internal async Task RotateSelectedPinAsync(bool automatic)
    {
        if (_pinBusy
            || _backdrop.SelectedOutlet is not { } outlet
            || ViewModel.Plan is not { } plan
            || App.Services.GetService<ISiteCommandService>() is not { } commands
            || !await _gate.EnsureAsync(this, Permission.EditCabling, FloorTarget(), "girar la chincheta de esta roseta"))
        {
            return;
        }

        _pinBusy = true;
        try
        {
            double? angle = automatic ? null : (PlanPinLayout.For(plan, outlet).AngleDeg + PinRotationStepDeg) % 360;
            ViewModel.BeginSaving();
            var ok = false;
            try
            {
                var result = await commands.SetOutletPinAngleAsync(outlet.OutletId, angle);
                ok = result.Succeeded;
                if (!ok)
                {
                    ShowStructure(InfoBarSeverity.Error, UiText.Get("FloorPlan_RotatePinFailed", "No se pudo girar la chincheta"), result.ErrorMessage ?? string.Empty);
                    return;
                }
            }
            finally
            {
                ViewModel.EndSaving(ok);
            }

            var id = outlet.OutletId;
            await ReloadKeepingViewAsync(plan.FloorId);
            _backdrop.SelectedOutletId = id;
        }
        finally
        {
            _pinBusy = false;
            UpdatePinSelectionUi();
        }
    }
}
