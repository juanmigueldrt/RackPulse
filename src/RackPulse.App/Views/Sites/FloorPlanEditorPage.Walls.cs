using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.FloorPlan;
using Windows.System;

namespace RackPulse.App.Views.Sites;

// Editor de planos v2 · Paredes: panel de propiedades, gestos del lienzo, leyenda, píldora del plano CAD y resumen del cajón.
public sealed partial class FloorPlanEditorPage
{
    private const int WallSweepCommitDelayMs = 300;

    private static readonly (double Cm, string Key, string Fallback)[] WallProfiles =
    {
        (35, "FloorPlanEditor_WallProfile35", "Exterior"),
        (25, "FloorPlanEditor_WallProfile25", "Estructural"),
        (15, "FloorPlanEditor_WallProfile15", "Estándar"),
        (10, "FloorPlanEditor_WallProfile10", "Tabique"),
        (8, "FloorPlanEditor_WallProfile8", "Mampara / cristal"),
    };

    private readonly List<ToggleButton> _wallChipButtons = new();
    private readonly List<ToggleButton> _wallPresetButtons = new();
    private readonly SemaphoreSlim _wallCommitGate = new(1, 1);
    private DispatcherTimer? _wallSweepTimer;
    private bool _wallBusy;
    private bool _wallCanEdit;
    private bool _syncingWall;
    private bool _wallSliderDragging;
    private bool _wallSweepPending;
    private bool _wallFolded;
    private bool _settingsWasExpanded = true;
    private bool _notesWasExpanded = true;

    /// <summary>Leyenda de grosores (AutoVerify).</summary>
    internal FrameworkElement WallLegend => WallLegendCard;

    /// <summary>Filas de la leyenda (AutoVerify).</summary>
    internal int WallLegendRowCount => WallLegendRows.Children.OfType<Grid>().Count();

    /// <summary>Resumen de la selección de pared en el cajón (AutoVerify).</summary>
    internal TextBlock DrawerWallSummary => DrawerWallSummaryText;

    /// <summary>Píldora del plano CAD (AutoVerify).</summary>
    internal TextBlock PlanInfo => PlanInfoText;

    /// <summary>Controles del panel de pared para AutoVerify.</summary>
    internal (Slider Sweep, NumberBox Angle, NumberBox Thickness, NumberBox Length, NumberBox Height) WallPanelControls =>
        (WallSweepSlider, WallAngleBox, WallThicknessBox, WallLengthBox, WallHeightBox);

    /// <summary>Chips de barrido y presets de grosor (AutoVerify): cada botón lleva su valor en <c>Tag</c>.</summary>
    internal (IReadOnlyList<ToggleButton> Chips, IReadOnlyList<ToggleButton> Presets) WallPanelToggles => (_wallChipButtons, _wallPresetButtons);

    private void InitializeWallUi()
    {
        foreach (var deg in WallGeometry.SweepPresetsDeg)
        {
            var chip = new ToggleButton
            {
                Tag = deg,
                Content = string.Create(CultureInfo.CurrentCulture, $"{deg:0}°"),
                Padding = new Thickness(8, 2, 8, 2),
                MinWidth = 0,
            };
            chip.Click += WallChip_Click;
            _wallChipButtons.Add(chip);
            WallChipPanel.Children.Add(chip);
        }

        foreach (var (cm, key, fallback) in WallProfiles.Reverse())
        {
            var button = new ToggleButton
            {
                Tag = cm,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = WallProfileRow(cm, UiText.Get(key, fallback), withCheck: true),
            };
            button.Click += WallPreset_Click;
            _wallPresetButtons.Add(button);
            WallPresetPanel.Children.Add(button);
        }

        foreach (var (cm, key, fallback) in WallProfiles)
        {
            WallLegendRows.Children.Add(WallProfileRow(cm, UiText.Get(key, fallback), withCheck: false));
        }

        var scale = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        scale.Children.Add((FrameworkElement)XamlReader.Load(
            "<Rectangle xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" Width=\"32\" Height=\"1.5\" VerticalAlignment=\"Center\" Fill=\"{ThemeResource DsFillTextSecondaryBrush}\" />"));
        scale.Children.Add(new TextBlock { Text = UiText.Get("FloorPlanEditor_WallLegendScale", "1 m · escala"), VerticalAlignment = VerticalAlignment.Center, Style = (Style)Application.Current.Resources["DsCaptionTextStyle"] });
        WallLegendRows.Children.Add(scale);

        WallToolBannerText.Text = string.Empty;
        _wallSweepTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(WallSweepCommitDelayMs) };
        _wallSweepTimer.Tick += WallSweepTimer_Tick;
        WallSweepSlider.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(WallSweepSlider_PointerPressed), handledEventsToo: true);
        WallSweepSlider.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(WallSweepSlider_PointerEnded), handledEventsToo: true);
        WallSweepSlider.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(WallSweepSlider_PointerEnded), handledEventsToo: true);
    }

    /// <summary>Fila (muestra de trazo con el grosor relativo + «N cm» + perfil) de la leyenda y de los presets.</summary>
    private static FrameworkElement WallProfileRow(double cm, string profile, bool withCheck)
    {
        var height = Math.Clamp(cm / 3.5, 2, 10).ToString("0.#", CultureInfo.InvariantCulture);
        var swatch = (FrameworkElement)XamlReader.Load(
            "<Rectangle xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
            $"Width=\"32\" Height=\"{height}\" VerticalAlignment=\"Center\" Fill=\"{{ThemeResource RpPlanWallSolidBrush}}\" />");
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(swatch);
        var cmText = new TextBlock
        {
            Text = string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_WallPillThickness", "{0} cm"), cm.ToString("0.#", CultureInfo.CurrentCulture)),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var name = new TextBlock { Text = profile, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        foreach (var text in new[] { cmText, name })
        {
            if (withCheck)
            {
                // Dentro de un ToggleButton el texto hereda su Foreground (blanco sobre el acento al marcarse): el estilo de
                // leyenda fija el gris secundario y se perdía el contraste sobre el acento.
                text.FontSize = (double)Application.Current.Resources["DsCaptionFontSize"];
            }
            else
            {
                text.Style = (Style)Application.Current.Resources["DsCaptionTextStyle"];
            }
        }

        cmText.FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["RpMonoFontFamily"];
        Grid.SetColumn(cmText, 1);
        grid.Children.Add(cmText);
        Grid.SetColumn(name, 2);
        grid.Children.Add(name);
        return grid;
    }

    private void AttachWalls()
    {
        _wallLayer.ActiveGate = () => _racks.IsInteractive && !RoomToolActive && !WallToolActive && !_calibration.IsActive && !_placement.IsActive;
        _wallLayer.SelectionChanged += WallLayer_SelectionChanged;
        _wallLayer.ChangeRequested += WallLayer_ChangeRequested;
        _wallLayer.DeleteRequested += WallLayer_DeleteRequested;
        _wallDrawing.StyleProvider = () => ViewModel.NextWallDraft;
        _wallDrawing.PhaseChanged += WallDrawing_PhaseChanged;
        _wallDrawing.WallCommitRequested += WallDrawing_WallCommitRequested;
        _wallDrawing.Canceled += WallDrawing_Canceled;
    }

    private void DetachWalls()
    {
        _wallLayer.SelectionChanged -= WallLayer_SelectionChanged;
        _wallLayer.ChangeRequested -= WallLayer_ChangeRequested;
        _wallLayer.DeleteRequested -= WallLayer_DeleteRequested;
        _wallDrawing.PhaseChanged -= WallDrawing_PhaseChanged;
        _wallDrawing.WallCommitRequested -= WallDrawing_WallCommitRequested;
        _wallDrawing.Canceled -= WallDrawing_Canceled;
        _wallSweepTimer?.Stop();
    }

    // ===================== Utilidades =====================

    private double WallScale => ViewModel.Plan is { PxPerMeter: > 0 } plan ? plan.PxPerMeter : FurnitureCatalog.FallbackPxPerMeter;

    /// <summary>Código derivado de la pared: <c>W-{planta}-{orden+1:000}</c>.</summary>
    private string WallCode(FloorPlanWallDto wall)
    {
        var floor = ViewModel.Plan?.Code ?? (ViewModel.SelectedFloor?.Floor.Level ?? 0).ToString(CultureInfo.InvariantCulture);
        return string.Create(CultureInfo.InvariantCulture, $"W-{floor}-{wall.SortOrder + 1:000}");
    }

    private void ShowWallFailure(string detail) =>
        ShowStructure(InfoBarSeverity.Warning, UiText.Get("FloorPlanEditor_WallFailedTitle", "No se pudo guardar la pared"), detail);

    // ===================== Selección y panel =====================

    private void WallLayer_SelectionChanged(object? sender, FloorPlanWallDto? wall)
    {
        if (wall is not null)
        {
            // Selección exclusiva con salas, mobiliario y chinchetas.
            if (_roomSelectionModel.HasSelection)
            {
                _roomSelectionModel.Clear();
            }

            _furnitureLayer.SelectedId = null;
            ClearPinSelection();
        }

        UpdateWallPanelUi();
    }

    /// <summary>Muestra / oculta el panel de pared, pliega los ajustes de planta y sincroniza los campos.</summary>
    private void UpdateWallPanelUi()
    {
        var wall = _wallLayer.SelectedWall;
        var draftMode = wall is null && WallToolActive;
        var visible = wall is not null || draftMode;
        UpdateDrawerWallSummary(wall);
        if (!visible)
        {
            WallPropertiesPanel.Visibility = Visibility.Collapsed;
            if (_wallFolded)
            {
                _wallFolded = false;
                SettingsExpander.Visibility = Visibility.Visible;
                NotesExpander.Visibility = Visibility.Visible;
                RoomActionsPanel.Visibility = Visibility.Visible;
                SettingsExpander.IsExpanded = _settingsWasExpanded;
                NotesExpander.IsExpanded = _notesWasExpanded;
            }

            return;
        }

        if (!_wallFolded)
        {
            _wallFolded = true;
            _settingsWasExpanded = SettingsExpander.IsExpanded;
            _notesWasExpanded = NotesExpander.IsExpanded;
            SettingsExpander.IsExpanded = false;
            NotesExpander.IsExpanded = false;
            SettingsExpander.Visibility = Visibility.Collapsed;
            NotesExpander.Visibility = Visibility.Collapsed;
            RoomActionsPanel.Visibility = Visibility.Collapsed;
        }

        var draft = wall is not null ? FloorPlanWallDraft.From(wall) : ViewModel.NextWallDraft;
        var ppm = WallScale;
        var info = WallGeometry.Describe(draft.P1, draft.P2, draft.SweepDeg);
        _syncingWall = true;
        try
        {
            WallCodeText.Text = wall is not null
                ? string.Format(CultureInfo.CurrentCulture, "{0} · {1}", WallCode(wall), UiText.Get(info.IsStraight ? "FloorPlanEditor_WallStraightName" : "FloorPlanEditor_WallCurvedName", info.IsStraight ? "Pared recta" : "Pared curva"))
                : UiText.Get("FloorPlanEditor_WallNextName", "Siguiente pared");
            // Sin pared seleccionada (siguiente pared) la geometría va deshabilitada: un ToggleButton marcado y deshabilitado
            // pierde el texto en el tema claro, así que solo se marca con una pared real.
            WallModeStraightButton.IsChecked = wall is not null && info.IsStraight;
            WallModeArcButton.IsChecked = wall is not null && !info.IsStraight;
            WallSweepSlider.Value = draft.SweepDeg;
            WallAngleBox.Value = Math.Round(draft.SweepDeg, 2);
            WallRadiusBox.Value = wall is null || info.IsStraight ? double.NaN : Math.Round(WallGeometry.PxToM(info.Radius, ppm), 2);
            WallLengthBox.Value = wall is null ? double.NaN : Math.Round(WallGeometry.PxToM(info.Length, ppm), 2);
            WallThicknessBox.Value = Math.Round(draft.ThicknessCm, 1);
            WallHeightBox.Value = Math.Round(draft.HeightM, 2);
            foreach (var chip in _wallChipButtons)
            {
                var deg = (double)chip.Tag;
                chip.IsChecked = wall is not null && (deg == 0
                    ? info.IsStraight
                    : !info.IsStraight && Math.Abs(Math.Abs(draft.SweepDeg) - deg) < 0.5);
            }

            foreach (var preset in _wallPresetButtons)
            {
                preset.IsChecked = Math.Abs((double)preset.Tag - draft.ThicknessCm) < 0.01;
            }

            WallKindRadios.SelectedItem = draft.Kind switch
            {
                WallKind.Light => WallKindLightRadio,
                WallKind.Glass => WallKindGlassRadio,
                _ => WallKindSolidRadio,
            };
        }
        finally
        {
            _syncingWall = false;
        }

        WallPropertiesPanel.Visibility = Visibility.Visible;
        var editable = _wallCanEdit && !_wallBusy;
        var geometry = editable && wall is not null;
        WallModeStraightButton.IsEnabled = geometry;
        WallModeArcButton.IsEnabled = geometry;
        WallSweepSlider.IsEnabled = geometry;
        WallAngleBox.IsEnabled = geometry;
        WallRadiusBox.IsEnabled = geometry && !info.IsStraight;
        WallFlipButton.IsEnabled = geometry;
        WallLengthBox.IsEnabled = geometry;
        foreach (var chip in _wallChipButtons)
        {
            chip.IsEnabled = geometry;
        }

        WallThicknessBox.IsEnabled = editable;
        WallHeightBox.IsEnabled = editable;
        WallKindRadios.IsEnabled = editable;
        foreach (var preset in _wallPresetButtons)
        {
            preset.IsEnabled = editable;
        }

        WallConvertButton.IsEnabled = geometry;
        WallSplitButton.IsEnabled = geometry;
        WallDeleteButton.IsEnabled = geometry;
        WallDuplicateStyleButton.IsEnabled = wall is not null;
        WallScaleLinkButton.IsEnabled = _wallCanEdit;
    }

    private void UpdateDrawerWallSummary(FloorPlanWallDto? wall)
    {
        if (wall is null)
        {
            DrawerWallSummaryText.Visibility = Visibility.Collapsed;
            DrawerWallSummaryText.Text = string.Empty;
            return;
        }

        DrawerWallSummaryText.Text = string.Format(CultureInfo.CurrentCulture, UiText.Get("FloorPlanEditor_DrawerWallSelection", "· selección: pared {0}"), WallCode(wall));
        DrawerWallSummaryText.Visibility = Visibility.Visible;
    }

    private void WallPanelCloseButton_Click(object sender, RoutedEventArgs e)
    {
        if (WallToolActive)
        {
            _wallDrawing.Cancel();
        }

        _wallLayer.SelectedId = null;
        PlanFocusHost.Focus(FocusState.Programmatic);
    }

    // ===================== Edición desde el panel =====================

    /// <summary>
    /// Aplica una edición del panel: con una pared seleccionada la persiste (un paso de historial); con una herramienta de
    /// pared activa solo cambia el estilo de la siguiente pared.
    /// </summary>
    private Task EditWallAsync(Func<FloorPlanWallDraft, FloorPlanWallDraft> edit, string historyKey = FloorPlanEditorViewModel.HistoryEditWall)
    {
        if (_wallLayer.SelectedWall is { } wall)
        {
            var current = FloorPlanWallDraft.From(wall);
            var edited = edit(current);
            // Sin cambios reales (p. ej. eco de una sincronización del panel): no hay nada que guardar.
            return edited == current ? Task.CompletedTask : CommitWallAsync(wall, edited, historyKey);
        }

        ViewModel.NextWallDraft = edit(ViewModel.NextWallDraft);
        UpdateWallPanelUi();
        return Task.CompletedTask;
    }

    private async Task<bool> CommitWallAsync(FloorPlanWallDto original, FloorPlanWallDraft draft, string historyKey)
    {
        if (_wallBusy || ViewModel.Plan is not { } plan)
        {
            _wallLayer.RevertPreview();
            return false;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "editar paredes en esta planta"))
        {
            _wallLayer.RevertPreview();
            UpdateWallPanelUi();
            return false;
        }

        _wallBusy = true;
        UpdateWallPanelUi();
        try
        {
            ViewModel.ErrorText = null;
            var ok = await ViewModel.ExecuteTrackedAsync(historyKey, WallCode(original), () => ViewModel.UpdateWallAsync(original.Id, draft));
            if (!ok)
            {
                ShowWallFailure(ViewModel.ErrorText ?? WallCode(original));
            }

            await ReloadKeepingViewAsync(plan.FloorId);
            return ok;
        }
        finally
        {
            _wallBusy = false;
            _wallLayer.ClearPreview();
            UpdateWallPanelUi();
        }
    }

    private async void WallLayer_ChangeRequested(object? sender, WallChangeEventArgs e)
    {
        var key = e.Kind == WallEditKind.Move ? FloorPlanEditorViewModel.HistoryMoveWall : FloorPlanEditorViewModel.HistoryEditWall;
        var draft = FloorPlanWallDraft.From(e.Original) with { P1 = e.Updated.P1, P2 = e.Updated.P2, SweepDeg = e.Updated.SweepDeg };
        try
        {
            await CommitWallAsync(e.Original, draft, key);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage (paredes): {ex}");
            ShowWallFailure(ex.Message);
        }
    }

    private async void WallLayer_DeleteRequested(object? sender, FloorPlanWallDto wall)
    {
        try
        {
            await DeleteWallAsync(wall);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage (paredes): {ex}");
            ShowWallFailure(ex.Message);
        }
    }

    private async Task DeleteWallAsync(FloorPlanWallDto wall)
    {
        if (_wallBusy || ViewModel.Plan is not { } plan)
        {
            return;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "eliminar paredes de esta planta"))
        {
            return;
        }

        _wallBusy = true;
        try
        {
            ViewModel.ErrorText = null;
            _wallLayer.SelectedId = null;
            var ok = await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryDeleteWall, "1", () => ViewModel.DeleteWallsAsync(new[] { wall.Id }));
            if (!ok)
            {
                ShowWallFailure(ViewModel.ErrorText ?? WallCode(wall));
            }

            await ReloadKeepingViewAsync(plan.FloorId);
        }
        finally
        {
            _wallBusy = false;
            UpdateWallPanelUi();
        }
    }

    /// <summary>Alta de una pared desde la herramienta de dibujo: en orden, una entrada de historial por pared.</summary>
    private async void WallDrawing_WallCommitRequested(object? sender, FloorPlanWallDraft draft)
    {
        await _wallCommitGate.WaitAsync();
        try
        {
            if (ViewModel.Plan is not { } plan)
            {
                return;
            }

            ViewModel.ErrorText = null;
            FloorPlanWallDto? created = null;
            var ok = await ViewModel.ExecuteTrackedAsync(
                FloorPlanEditorViewModel.HistoryAddWall,
                () => created is null ? string.Empty : WallCode(created),
                async () =>
                {
                    created = await ViewModel.CreateWallAsync(draft);
                    return created is not null;
                });
            if (!ok)
            {
                ShowWallFailure(ViewModel.ErrorText ?? UiText.Get("FloorPlanEditor_WallFailedTitle", "No se pudo guardar la pared"));
            }

            await ReloadKeepingViewAsync(plan.FloorId);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage (paredes): {ex}");
            ShowWallFailure(ex.Message);
        }
        finally
        {
            _wallCommitGate.Release();
        }
    }

    // ===================== Controles del panel =====================

    private async void WallModeButton_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingWall)
        {
            return;
        }

        var arc = ReferenceEquals(sender, WallModeArcButton);
        await EditWallAsync(d => d with { SweepDeg = arc ? (WallGeometry.IsStraight(d.SweepDeg) ? 90 : d.SweepDeg) : 0 });
    }

    private void WallSweepSlider_ValueChanged(object sender, Microsoft.UI.Xaml.Controls.Primitives.RangeBaseValueChangedEventArgs e)
    {
        if (_syncingWall || _wallLayer.SelectedWall is not { } wall)
        {
            return;
        }

        // Vista previa en vivo; la confirmación (una sola entrada de historial) llega al soltar o tras 300 ms sin cambios.
        var sweep = Math.Round(e.NewValue);
        _wallLayer.ShowPreview(FloorPlanWallDraftToDto(wall, sweep));
        var info = WallGeometry.Describe(wall.P1, wall.P2, sweep);
        _syncingWall = true;
        WallAngleBox.Value = sweep;
        WallRadiusBox.Value = info.IsStraight ? double.NaN : Math.Round(WallGeometry.PxToM(info.Radius, WallScale), 2);
        WallLengthBox.Value = Math.Round(WallGeometry.PxToM(info.Length, WallScale), 2);
        _syncingWall = false;
        _wallSweepPending = true;
        _wallSweepTimer?.Stop();
        _wallSweepTimer?.Start();
    }

    private static FloorPlanWallDto FloorPlanWallDraftToDto(FloorPlanWallDto wall, double sweep) => wall with { SweepDeg = sweep };

    private void WallSweepSlider_PointerPressed(object sender, PointerRoutedEventArgs e) => _wallSliderDragging = true;

    private async void WallSweepSlider_PointerEnded(object sender, PointerRoutedEventArgs e)
    {
        _wallSliderDragging = false;
        await CommitPendingWallSweepAsync();
    }

    private async void WallSweepTimer_Tick(object? sender, object e)
    {
        _wallSweepTimer?.Stop();
        if (_wallSliderDragging)
        {
            return;
        }

        await CommitPendingWallSweepAsync();
    }

    private async Task CommitPendingWallSweepAsync()
    {
        if (!_wallSweepPending)
        {
            return;
        }

        _wallSweepPending = false;
        _wallSweepTimer?.Stop();
        var sweep = Math.Round(WallSweepSlider.Value);
        if (_wallLayer.SelectedWall is not { } wall || Math.Abs(wall.SweepDeg - sweep) < 1e-6)
        {
            _wallLayer.ClearPreview();
            return;
        }

        try
        {
            await CommitWallAsync(wall, FloorPlanWallDraft.From(wall) with { SweepDeg = sweep }, FloorPlanEditorViewModel.HistoryEditWall);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage (paredes): {ex}");
            ShowWallFailure(ex.Message);
        }
    }

    private async void WallAngleBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingWall || double.IsNaN(args.NewValue))
        {
            return;
        }

        var sweep = Math.Clamp(args.NewValue, -180, 180);
        await EditWallAsync(d => d with { SweepDeg = sweep });
    }

    private async void WallRadiusBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingWall || double.IsNaN(args.NewValue) || args.NewValue <= 0)
        {
            return;
        }

        var radiusPx = args.NewValue * WallScale;
        await EditWallAsync(d => d with { SweepDeg = WallGeometry.SweepFromRadius(d.P1, d.P2, radiusPx, d.SweepDeg) });
    }

    private async void WallFlipButton_Click(object sender, RoutedEventArgs e) =>
        await EditWallAsync(d => d with { SweepDeg = -d.SweepDeg });

    private async void WallChip_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingWall || sender is not ToggleButton { Tag: double deg })
        {
            return;
        }

        await EditWallAsync(d => d with { SweepDeg = deg == 0 ? 0 : (d.SweepDeg < 0 ? -deg : deg) });
    }

    private async void WallThicknessBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingWall || double.IsNaN(args.NewValue))
        {
            return;
        }

        var cm = Math.Clamp(args.NewValue, WallGeometry.MinThicknessCm, WallGeometry.MaxThicknessCm);
        await EditWallAsync(d => d with { ThicknessCm = cm });
    }

    private async void WallPreset_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingWall || sender is not ToggleButton { Tag: double cm })
        {
            return;
        }

        await EditWallAsync(d => d with { ThicknessCm = cm });
    }

    private async void WallLengthBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingWall || double.IsNaN(args.NewValue) || args.NewValue <= 0)
        {
            return;
        }

        var px = args.NewValue * WallScale;
        await EditWallAsync(d => d with { P2 = WallGeometry.WithLength(d.P1, d.P2, d.SweepDeg, px) });
    }

    private async void WallHeightBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingWall || double.IsNaN(args.NewValue))
        {
            return;
        }

        var m = Math.Clamp(args.NewValue, 0.1, WallGeometry.MaxHeightM);
        await EditWallAsync(d => d with { HeightM = m });
    }

    private async void WallKindRadios_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingWall || WallKindRadios.SelectedItem is not RadioButton { Tag: string tag } || !Enum.TryParse<WallKind>(tag, out var kind))
        {
            return;
        }

        await EditWallAsync(d => d with { Kind = kind });
    }

    private async void WallConvertButton_Click(object sender, RoutedEventArgs e) =>
        await EditWallAsync(d => d with { SweepDeg = WallGeometry.IsStraight(d.SweepDeg) ? 90 : 0 });

    private async void WallSplitButton_Click(object sender, RoutedEventArgs e)
    {
        if (_wallLayer.SelectedWall is not { } wall || _wallBusy || ViewModel.Plan is not { } plan)
        {
            return;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "dividir paredes de esta planta"))
        {
            return;
        }

        _wallBusy = true;
        try
        {
            ViewModel.ErrorText = null;
            _wallLayer.SelectedId = null;
            var ok = await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistorySplitWall, WallCode(wall), () => ViewModel.SplitWallAsync(wall.Id, 0.5));
            if (!ok)
            {
                ShowWallFailure(ViewModel.ErrorText ?? WallCode(wall));
            }

            await ReloadKeepingViewAsync(plan.FloorId);
        }
        finally
        {
            _wallBusy = false;
            UpdateWallPanelUi();
        }
    }

    private void WallDuplicateStyleButton_Click(object sender, RoutedEventArgs e)
    {
        if (_wallLayer.SelectedWall is not { } wall)
        {
            return;
        }

        ViewModel.NextWallDraft = ViewModel.NextWallDraft with { ThicknessCm = wall.ThicknessCm, HeightM = wall.HeightM, Kind = wall.Kind };
        ViewModel.StatusText = UiText.Get("FloorPlanEditor_WallStyleCopied", "Estilo copiado: se aplicará a la siguiente pared.");
    }

    private async void WallDeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (_wallLayer.SelectedWall is { } wall)
        {
            await DeleteWallAsync(wall);
        }
    }

    private void WallScaleLinkButton_Click(object sender, RoutedEventArgs e) => CalibrateScaleButton_Click(sender, e);

    // ===================== Capa visible, leyenda y píldora del plano CAD =====================

    /// <summary>Aplica «Paredes» y «Leyenda de grosores» del menú de capas.</summary>
    private void ApplyWallVisibility()
    {
        _wallLayer.ShowWalls = LayerWallsItem.IsChecked;
        UpdateWallLegend();
        UpdateWallPanelUi();
    }

    /// <summary>Mostrar u ocultar la capa de paredes (AutoVerify).</summary>
    /// <param name="visible">Visibilidad.</param>
    internal void SetWallsVisible(bool visible)
    {
        LayerWallsItem.IsChecked = visible;
        ApplyWallVisibility();
    }

    /// <summary>La leyenda se ve solo si la planta tiene paredes, la capa está activa y el conmutador de leyenda también.</summary>
    private void UpdateWallLegend() =>
        WallLegendCard.Visibility = LayerWallsItem.IsChecked && LayerWallLegendItem.IsChecked && ViewModel.Plan?.Walls is { Count: > 0 }
            ? Visibility.Visible
            : Visibility.Collapsed;

    private void UpdatePlanInfoPill()
    {
        var has = ViewModel.Plan?.PlanImage is not null;
        PlanInfoPill.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        if (has)
        {
            PlanInfoText.Text = string.Format(
                CultureInfo.CurrentCulture,
                UiText.Get("FloorPlanEditor_PlanInfoPill", "Plano CAD · opacidad {0} % · contraste {1} %"),
                Math.Round(PlanCanvas.PlanImageOpacity * 100),
                Math.Round(PlanCanvas.PlanImageContrast * 100));
        }
    }

    /// <summary>Refresca todo lo que depende de las paredes del plano recién cargado.</summary>
    private void UpdateWallUi()
    {
        UpdateWallLegend();
        UpdatePlanInfoPill();
    }
}
