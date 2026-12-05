using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;
using Windows.Foundation;
using Windows.System;

namespace RackPulse.App.Views.Sites;

// ORC-268 · Mobiliario y elementos arquitectónicos: colocación, inspector, menú contextual, portapapeles y capa visible.
public sealed partial class FloorPlanEditorPage
{
    private const int FurnitureWheelCommitDelayMs = 450;

    private bool _furnitureBusy;
    private bool _furnitureCanEdit;
    private bool _syncingFurniture;
    private bool _furnitureClipboardActive;
    private DispatcherTimer? _furnitureWheelTimer;
    private double _furnitureWheelAngle;

    /// <summary>ORC-268 · Capa de entrada del mobiliario (AutoVerify).</summary>
    internal FurnitureLayer FurnitureInput => _furnitureLayer;

    /// <summary>ORC-268 · Inspector del mobiliario seleccionado (AutoVerify).</summary>
    internal FrameworkElement FurnitureInspector => FurnitureSelectionPanel;

    /// <summary>ORC-268 · Panel izquierdo de la biblioteca (AutoVerify).</summary>
    internal DevicePalettePanel LibraryPalette => DevicePalette;

    private void AttachFurniture()
    {
        _furnitureLayer.ActiveGate = () => _racks.IsInteractive && !RoomToolActive && !_calibration.IsActive && !_placement.IsActive;
        _furnitureLayer.SelectionChanged += FurnitureLayer_SelectionChanged;
        _furnitureLayer.ChangeRequested += FurnitureLayer_ChangeRequested;
        _furnitureLayer.DeleteRequested += FurnitureLayer_DeleteRequested;
        _furnitureLayer.ContextMenuRequested += FurnitureLayer_ContextMenuRequested;
        FurnitureAngleBox.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(FurnitureAngleBox_PointerWheelChanged), handledEventsToo: true);
    }

    private void DetachFurniture()
    {
        _furnitureLayer.SelectionChanged -= FurnitureLayer_SelectionChanged;
        _furnitureLayer.ChangeRequested -= FurnitureLayer_ChangeRequested;
        _furnitureLayer.DeleteRequested -= FurnitureLayer_DeleteRequested;
        _furnitureLayer.ContextMenuRequested -= FurnitureLayer_ContextMenuRequested;
        FurnitureAngleBox.RemoveHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler(FurnitureAngleBox_PointerWheelChanged));
        _furnitureWheelTimer?.Stop();
    }

    // ===================== Utilidades =====================

    private double FurnitureScale => ViewModel.Plan is { PxPerMeter: > 0 } plan ? plan.PxPerMeter : FurnitureCatalog.FallbackPxPerMeter;

    private static string FurnitureDisplayName(FurnitureDto f)
    {
        if (!string.IsNullOrWhiteSpace(f.Label))
        {
            return f.Label;
        }

        var info = FurnitureCatalog.Get(f.Kind);
        return UiText.Get(info.ResourceKey, info.LabelEs);
    }

    private static string FurnitureKindName(FurnitureKind kind)
    {
        var info = FurnitureCatalog.Get(kind);
        return UiText.Get(info.ResourceKey, info.LabelEs);
    }

    private void ShowFurnitureFailure(string detail) =>
        ShowStructure(InfoBarSeverity.Warning, UiText.Get("FloorPlanEditor_FurnitureFailedTitle", "No se pudo guardar el mueble"), detail);

    // ===================== Selección e inspector =====================

    private void FurnitureLayer_SelectionChanged(object? sender, FurnitureDto? furniture)
    {
        if (furniture is not null)
        {
            // Selección exclusiva con salas y chinchetas.
            if (_roomSelectionModel.HasSelection)
            {
                _roomSelectionModel.Clear();
            }

            ClearPinSelection();
            _wallLayer.SelectedId = null; // selección exclusiva con las paredes.
            if (ViewModel.IsSelectTool)
            {
                ViewModel.StatusText = string.Create(CultureInfo.CurrentCulture, $"{FurnitureDisplayName(furniture)} · ({furniture.Center.X:0}, {furniture.Center.Y:0}) — Supr lo elimina");
            }
        }

        UpdateFurnitureSelectionUi();
    }

    /// <summary>Muestra / oculta el inspector «Mobiliario» y sincroniza sus campos con el elemento seleccionado.</summary>
    private void UpdateFurnitureSelectionUi()
    {
        if (_furnitureLayer.SelectedFurniture is not { } f)
        {
            FurnitureSelectionPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var scale = FurnitureScale;
        _syncingFurniture = true;
        try
        {
            FurnitureKindText.Text = FurnitureKindName(f.Kind);
            FurnitureLabelBox.Text = f.Label;
            FurnitureWidthBox.Value = Math.Round(f.WidthPx / scale, 2);
            FurnitureDepthBox.Value = Math.Round(f.DepthPx / scale, 2);
            FurnitureAngleBox.Value = Math.Round(RoomRotationMath.NormalizeSigned(f.RotationDeg), 2);
            FurnitureLockSwitch.IsOn = f.IsLocked;
        }
        finally
        {
            _syncingFurniture = false;
        }

        FurnitureSelectionPanel.Visibility = Visibility.Visible;
        var editable = _furnitureCanEdit && !_furnitureBusy;
        var geometry = editable && !f.IsLocked;
        FurnitureLabelBox.IsEnabled = editable;
        FurnitureWidthBox.IsEnabled = geometry;
        FurnitureDepthBox.IsEnabled = geometry;
        FurnitureAngleBox.IsEnabled = geometry;
        FurnitureFlipHButton.IsEnabled = geometry;
        FurnitureFlipVButton.IsEnabled = geometry;
        FurnitureFrontButton.IsEnabled = editable;
        FurnitureBackButton.IsEnabled = editable;
        FurnitureLockSwitch.IsEnabled = editable;
        DeleteFurnitureButton.IsEnabled = editable;
    }

    // ===================== Gestos del lienzo =====================

    private async void FurnitureLayer_ChangeRequested(object? sender, FurnitureChangeEventArgs e)
    {
        var key = e.Kind switch
        {
            FurnitureEditKind.Resize => FloorPlanEditorViewModel.HistoryResizeFurniture,
            FurnitureEditKind.Rotate => FloorPlanEditorViewModel.HistoryRotateFurniture,
            _ => FloorPlanEditorViewModel.HistoryMoveFurniture,
        };
        var draft = FurnitureDraft.From(e.Original) with
        {
            Center = e.Updated.Center,
            WidthPx = e.Updated.WidthPx,
            DepthPx = e.Updated.DepthPx,
            RotationDeg = e.Updated.RotationDeg,
        };
        try
        {
            await CommitFurnitureAsync(e.Original, draft, key);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage (ORC-268): {ex}");
            ShowFurnitureFailure(ex.Message);
        }
    }

    private async void FurnitureLayer_DeleteRequested(object? sender, FurnitureDto furniture)
    {
        try
        {
            await DeleteFurnitureItemAsync(furniture);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage (ORC-268): {ex}");
            ShowFurnitureFailure(ex.Message);
        }
    }

    private void FurnitureLayer_ContextMenuRequested(object? sender, (FurnitureDto Furniture, Point Anchor) e) =>
        DispatcherQueue.TryEnqueue(() => ShowFurnitureContextMenu(e.Furniture, e.Anchor));

    private void ShowFurnitureContextMenu(FurnitureDto furniture, Point anchor)
    {
        var enabled = _furnitureCanEdit && !_furnitureBusy;
        var geometry = enabled && !furniture.IsLocked;
        MenuFlyoutItem Item(string key, string fallback, Func<Task> action, bool isEnabled, string? accelerator = null)
        {
            var item = new MenuFlyoutItem { Text = UiText.Get(key, fallback), IsEnabled = isEnabled };
            if (accelerator is not null)
            {
                item.KeyboardAcceleratorTextOverride = accelerator;
            }

            item.Click += async (_, _) => await RunFurnitureActionAsync(action);
            return item;
        }

        var flyout = new MenuFlyout();
        flyout.Items.Add(Item("FloorPlanEditor_FurnitureMenuDuplicate", "Duplicar", DuplicateSelectedFurnitureAsync, enabled, "Ctrl+D"));
        flyout.Items.Add(Item("FloorPlanEditor_FurnitureMenuCopy", "Copiar", () => { CopySelectedFurniture(); return Task.CompletedTask; }, true, "Ctrl+C"));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(Item("FloorPlanEditor_FurnitureMenuFlipH", "Voltear horizontalmente", () => FlipSelectedFurnitureAsync(horizontal: true), geometry));
        flyout.Items.Add(Item("FloorPlanEditor_FurnitureMenuFlipV", "Voltear verticalmente", () => FlipSelectedFurnitureAsync(horizontal: false), geometry));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(Item("FloorPlanEditor_FurnitureMenuFront", "Traer al frente", () => ReorderSelectedFurnitureAsync(FurnitureZMove.Front), enabled));
        flyout.Items.Add(Item("FloorPlanEditor_FurnitureMenuBack", "Enviar atrás", () => ReorderSelectedFurnitureAsync(FurnitureZMove.Back), enabled));
        flyout.Items.Add(Item(
            furniture.IsLocked ? "FloorPlanEditor_FurnitureMenuUnlock" : "FloorPlanEditor_FurnitureMenuLock",
            furniture.IsLocked ? "Desbloquear posición" : "Bloquear posición",
            () => SetSelectedFurnitureLockedAsync(!furniture.IsLocked),
            enabled));
        flyout.Items.Add(new MenuFlyoutSeparator());
        flyout.Items.Add(Item("FloorPlanEditor_FurnitureMenuDelete", "Eliminar", DeleteSelectedFurnitureAsync, enabled, "Supr"));
        flyout.ShowAt(PlanCanvas, new FlyoutShowOptions { Position = anchor });
    }

    private async Task RunFurnitureActionAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage (ORC-268): {ex}");
            ShowFurnitureFailure(ex.Message);
        }
    }

    // ===================== Comandos (todos pasan por el historial) =====================

    /// <summary>Guarda un cambio de un mueble: permiso → historial → recarga conservando la vista y la selección.</summary>
    private async Task<bool> CommitFurnitureAsync(FurnitureDto original, FurnitureDraft draft, string historyKey)
    {
        if (_furnitureBusy || ViewModel.Plan is not { } plan)
        {
            _furnitureLayer.RevertPreview();
            return false;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "editar mobiliario en esta planta"))
        {
            _furnitureLayer.RevertPreview();
            return false;
        }

        _furnitureBusy = true;
        UpdateFurnitureSelectionUi();
        try
        {
            ViewModel.ErrorText = null;
            var ok = await ViewModel.ExecuteTrackedAsync(historyKey, FurnitureDisplayName(original), () => ViewModel.UpdateFurnitureAsync(original.Id, draft));
            if (!ok)
            {
                ShowFurnitureFailure(ViewModel.ErrorText ?? FurnitureDisplayName(original));
            }

            await ReloadKeepingViewAsync(plan.FloorId);
            return ok;
        }
        finally
        {
            _furnitureBusy = false;
            UpdateFurnitureSelectionUi();
        }
    }

    /// <summary>Coloca un elemento del catálogo (clic o arrastre desde la paleta) y lo deja seleccionado.</summary>
    /// <param name="kind">Tipo.</param>
    /// <param name="position">Centro en coordenadas del plano.</param>
    internal async Task PlaceFurnitureAsync(FurnitureKind kind, PlanPoint position)
    {
        if (_furnitureBusy || ViewModel.Plan is not { } plan)
        {
            return;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "colocar mobiliario en esta planta"))
        {
            return;
        }

        var step = IsAltDown() ? 0 : PlanCanvas.SnapContext.EffectiveStep;
        if (step > 0)
        {
            position = GridSnap.Snap(position, step);
        }

        _furnitureBusy = true;
        _keepViewOnReload = true;
        FurnitureDto? created = null;
        try
        {
            ViewModel.ErrorText = null;
            var ok = await ViewModel.ExecuteTrackedAsync(
                FloorPlanEditorViewModel.HistoryAddFurniture,
                () => created is null ? FurnitureKindName(kind) : FurnitureDisplayName(created),
                async () =>
                {
                    created = await ViewModel.PlaceFurnitureAsync(kind, position, _loadCts?.Token ?? CancellationToken.None);
                    return created is not null;
                });
            await ReloadKeepingViewAsync(plan.FloorId);
            if (ok && created is not null)
            {
                _furnitureLayer.SelectedId = created.Id;
                ShowStructure(InfoBarSeverity.Success, UiText.Get("FloorPlanEditor_FurniturePlacedTitle", "Mueble colocado"), FurnitureKindName(kind));
            }
            else
            {
                ShowFurnitureFailure(ViewModel.ErrorText ?? FurnitureKindName(kind));
            }
        }
        finally
        {
            _keepViewOnReload = false;
            _furnitureBusy = false;
            UpdateFurnitureSelectionUi();
        }
    }

    private Task<bool> EditSelectedFurnitureAsync(Func<FurnitureDto, FurnitureDraft> edit, string historyKey)
        => _furnitureLayer.SelectedFurniture is { } f ? CommitFurnitureAsync(f, edit(f), historyKey) : Task.FromResult(false);

    /// <summary>Voltea el mueble seleccionado (H o V).</summary>
    internal Task FlipSelectedFurnitureAsync(bool horizontal) => EditSelectedFurnitureAsync(
        f => FurnitureDraft.From(f) with { FlipX = horizontal ? !f.FlipX : f.FlipX, FlipY = horizontal ? f.FlipY : !f.FlipY },
        FloorPlanEditorViewModel.HistoryFlipFurniture);

    /// <summary>Bloquea o desbloquea la posición del mueble seleccionado.</summary>
    internal Task SetSelectedFurnitureLockedAsync(bool locked) => EditSelectedFurnitureAsync(
        f => FurnitureDraft.From(f) with { IsLocked = locked },
        FloorPlanEditorViewModel.HistoryEditFurniture);

    /// <summary>Traer al frente / enviar atrás el mueble seleccionado.</summary>
    internal async Task ReorderSelectedFurnitureAsync(FurnitureZMove move)
    {
        if (_furnitureLayer.SelectedFurniture is not { } f || _furnitureBusy || ViewModel.Plan is not { } plan)
        {
            return;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "reordenar mobiliario en esta planta"))
        {
            return;
        }

        _furnitureBusy = true;
        UpdateFurnitureSelectionUi();
        try
        {
            ViewModel.ErrorText = null;
            var ok = await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryReorderFurniture, FurnitureDisplayName(f), () => ViewModel.ReorderFurnitureAsync(f.Id, move));
            if (!ok)
            {
                ShowFurnitureFailure(ViewModel.ErrorText ?? FurnitureDisplayName(f));
            }

            await ReloadKeepingViewAsync(plan.FloorId);
        }
        finally
        {
            _furnitureBusy = false;
            UpdateFurnitureSelectionUi();
        }
    }

    /// <summary>Elimina el mueble seleccionado (Supr, menú o botón; se puede deshacer).</summary>
    internal Task DeleteSelectedFurnitureAsync() =>
        _furnitureLayer.SelectedFurniture is { } f ? DeleteFurnitureItemAsync(f) : Task.CompletedTask;

    private async Task DeleteFurnitureItemAsync(FurnitureDto f)
    {
        if (_furnitureBusy || ViewModel.Plan is not { } plan)
        {
            return;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "eliminar mobiliario de esta planta"))
        {
            return;
        }

        _furnitureBusy = true;
        try
        {
            ViewModel.ErrorText = null;
            _furnitureLayer.SelectedId = null;
            var ok = await ViewModel.ExecuteTrackedAsync(FloorPlanEditorViewModel.HistoryDeleteFurniture, FurnitureDisplayName(f), () => ViewModel.DeleteFurnitureAsync(new[] { f.Id }));
            if (ok)
            {
                ShowStructure(InfoBarSeverity.Success, UiText.Get("FloorPlanEditor_FurnitureDeletedTitle", "Mueble eliminado"), FurnitureDisplayName(f));
            }
            else
            {
                ShowFurnitureFailure(ViewModel.ErrorText ?? FurnitureDisplayName(f));
            }

            await ReloadKeepingViewAsync(plan.FloorId);
        }
        finally
        {
            _furnitureBusy = false;
            UpdateFurnitureSelectionUi();
            PlanFocusHost.Focus(FocusState.Programmatic);
        }
    }

    // ===================== Duplicar / copiar / pegar =====================

    private bool FurnitureShortcutsActive => CanUseRoomClipboardShortcuts && _furnitureCanEdit;

    /// <summary>Ctrl+D: duplica el mueble seleccionado desplazado (misma planta).</summary>
    internal Task DuplicateSelectedFurnitureAsync()
        => _furnitureLayer.SelectedFurniture is { } f
            ? CreateFurnitureCopiesAsync(new[] { FurnitureDraft.From(f) }, FloorPlanEditorViewModel.HistoryDuplicateFurniture, shift: true)
            : Task.CompletedTask;

    /// <summary>Ctrl+C: copia el mueble seleccionado al portapapeles interno.</summary>
    internal void CopySelectedFurniture()
    {
        if (_furnitureLayer.SelectedFurniture is not { } f)
        {
            return;
        }

        ViewModel.CopyFurniture(new[] { f });
        _furnitureClipboardActive = true;
        ShowStructure(
            InfoBarSeverity.Informational,
            UiText.Get("FloorPlanEditor_FurnitureCopiedTitle", "Mobiliario copiado"),
            UiText.Get("FloorPlanEditor_FurnitureCopiedBody", "1 elemento en el portapapeles · Ctrl+V para pegar"));
    }

    /// <summary>Ctrl+V: pega el mobiliario copiado, desplazado, en la planta actual.</summary>
    internal async Task PasteFurnitureAsync()
    {
        var clipboard = ViewModel.FurnitureClipboard;
        if (clipboard.Count == 0)
        {
            return;
        }

        await CreateFurnitureCopiesAsync(clipboard, FloorPlanEditorViewModel.HistoryPasteFurniture, shift: true);
        // Cada pegado se desplaza respecto al anterior para que las copias no queden apiladas.
        ViewModel.SetFurnitureClipboard(clipboard.Select(d => d with { Center = ShiftedCenter(d.Center) }).ToArray());
    }

    private static PlanPoint ShiftedCenter(PlanPoint p) => new(p.X + FloorPlanEditorViewModel.FurniturePasteOffsetPx, p.Y + FloorPlanEditorViewModel.FurniturePasteOffsetPx);

    private async Task CreateFurnitureCopiesAsync(IReadOnlyList<FurnitureDraft> source, string historyKey, bool shift)
    {
        if (_furnitureBusy || ViewModel.Plan is not { } plan)
        {
            return;
        }

        if (!await _gate.EnsureAsync(this, Permission.EditRacks, FloorTarget(), "colocar mobiliario en esta planta"))
        {
            return;
        }

        var drafts = source.Select(d => shift ? d with { Center = ShiftedCenter(d.Center), IsLocked = false } : d with { IsLocked = false }).ToArray();
        IReadOnlyList<FurnitureDto>? created = null;
        _furnitureBusy = true;
        _keepViewOnReload = true;
        try
        {
            ViewModel.ErrorText = null;
            var ok = await ViewModel.ExecuteTrackedAsync(
                historyKey,
                drafts.Length.ToString(CultureInfo.InvariantCulture),
                async () =>
                {
                    created = await ViewModel.CreateFurnitureBatchAsync(drafts, _loadCts?.Token ?? CancellationToken.None);
                    return created is not null;
                });
            await ReloadKeepingViewAsync(plan.FloorId);
            if (ok && created is { Count: > 0 })
            {
                _furnitureLayer.SelectedId = created[^1].Id;
            }
            else
            {
                ShowFurnitureFailure(ViewModel.ErrorText ?? string.Empty);
            }
        }
        finally
        {
            _keepViewOnReload = false;
            _furnitureBusy = false;
            UpdateFurnitureSelectionUi();
        }
    }

    // ===================== Inspector: manejadores =====================

    private async void FurnitureLabelBox_LostFocus(object sender, RoutedEventArgs e) => await CommitFurnitureLabelAsync();

    private async void FurnitureLabelBox_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter)
        {
            e.Handled = true;
            await CommitFurnitureLabelAsync();
            PlanFocusHost.Focus(FocusState.Programmatic);
        }
    }

    private async Task CommitFurnitureLabelAsync()
    {
        if (_syncingFurniture || _furnitureLayer.SelectedFurniture is not { } f || !FurnitureLabelBox.IsEnabled)
        {
            return;
        }

        var label = FurnitureLabelBox.Text.Trim();
        if (string.Equals(label, f.Label, StringComparison.Ordinal))
        {
            return;
        }

        await RunFurnitureActionAsync(() => CommitFurnitureAsync(f, FurnitureDraft.From(f) with { Label = label }, FloorPlanEditorViewModel.HistoryEditFurniture));
    }

    private async void FurnitureSizeBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingFurniture || _furnitureLayer.SelectedFurniture is not { } f)
        {
            return;
        }

        if (!double.IsFinite(args.NewValue))
        {
            UpdateFurnitureSelectionUi(); // texto no válido: se restaura el valor guardado
            return;
        }

        var scale = FurnitureScale;
        var circular = FurnitureCatalog.Get(f.Kind).IsCircular;
        var width = ReferenceEquals(sender, FurnitureWidthBox) ? args.NewValue * scale : (circular ? args.NewValue * scale : f.WidthPx);
        var depth = ReferenceEquals(sender, FurnitureDepthBox) ? args.NewValue * scale : (circular ? args.NewValue * scale : f.DepthPx);
        if (Math.Abs(width - f.WidthPx) < 1e-6 && Math.Abs(depth - f.DepthPx) < 1e-6)
        {
            return;
        }

        await RunFurnitureActionAsync(() => CommitFurnitureAsync(f, FurnitureDraft.From(f) with { WidthPx = width, DepthPx = depth }, FloorPlanEditorViewModel.HistoryResizeFurniture));
    }

    private async void FurnitureAngleBox_ValueChanged(NumberBox sender, NumberBoxValueChangedEventArgs args)
    {
        if (_syncingFurniture || _furnitureLayer.SelectedFurniture is not { } f)
        {
            return;
        }

        if (!double.IsFinite(args.NewValue))
        {
            UpdateFurnitureSelectionUi();
            return;
        }

        await CommitFurnitureAngleAsync(f, args.NewValue);
    }

    private async Task CommitFurnitureAngleAsync(FurnitureDto f, double angle)
    {
        var normalized = FurnitureGeometry.NormalizeDegrees(angle);
        if (Math.Abs(normalized - f.RotationDeg) < 1e-6)
        {
            return;
        }

        await RunFurnitureActionAsync(() => CommitFurnitureAsync(f, FurnitureDraft.From(f) with { RotationDeg = normalized }, FloorPlanEditorViewModel.HistoryRotateFurniture));
    }

    /// <summary>La rueda sobre «Ángulo» gira (±5°, Shift ±15°, Ctrl ±1°) sin desplazar el inspector; se confirma al pausar.</summary>
    private void FurnitureAngleBox_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(FurnitureAngleBox).Properties.MouseWheelDelta;
        ApplyFurnitureAngleWheel(delta, e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control), e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift));
        e.Handled = true;
    }

    /// <summary>Aplica una muesca de rueda al ángulo del mueble: vista previa inmediata y guardado diferido.</summary>
    /// <param name="delta">Delta de la rueda (solo cuenta el signo).</param>
    /// <param name="ctrl">Ctrl pulsado.</param>
    /// <param name="shift">Mayús pulsado.</param>
    /// <returns>Nuevo ángulo (con signo, en (-180, 180]).</returns>
    internal double ApplyFurnitureAngleWheel(int delta, bool ctrl, bool shift)
    {
        if (_furnitureLayer.SelectedFurniture is not { IsLocked: false } f || !_furnitureCanEdit)
        {
            return double.NaN;
        }

        var current = double.IsFinite(FurnitureAngleBox.Value) ? FurnitureAngleBox.Value : RoomRotationMath.NormalizeSigned(f.RotationDeg);
        var next = RoomRotationMath.WheelStep(delta, ctrl, shift, current);
        _syncingFurniture = true;
        try
        {
            FurnitureAngleBox.Value = next;
        }
        finally
        {
            _syncingFurniture = false;
        }

        _furnitureWheelAngle = next;
        _backdrop.PreviewFurniture(f with { RotationDeg = FurnitureGeometry.NormalizeDegrees(next) });
        _furnitureWheelTimer ??= CreateFurnitureWheelTimer();
        _furnitureWheelTimer.Stop();
        _furnitureWheelTimer.Start();
        return next;
    }

    private DispatcherTimer CreateFurnitureWheelTimer()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(FurnitureWheelCommitDelayMs) };
        timer.Tick += async (_, _) =>
        {
            timer.Stop();
            if (_furnitureLayer.SelectedFurniture is { } f)
            {
                await CommitFurnitureAngleAsync(f, _furnitureWheelAngle);
            }
        };
        return timer;
    }

    private async void FurnitureFlipHButton_Click(object sender, RoutedEventArgs e) => await RunFurnitureActionAsync(() => FlipSelectedFurnitureAsync(true));

    private async void FurnitureFlipVButton_Click(object sender, RoutedEventArgs e) => await RunFurnitureActionAsync(() => FlipSelectedFurnitureAsync(false));

    private async void FurnitureFrontButton_Click(object sender, RoutedEventArgs e) => await RunFurnitureActionAsync(() => ReorderSelectedFurnitureAsync(FurnitureZMove.Front));

    private async void FurnitureBackButton_Click(object sender, RoutedEventArgs e) => await RunFurnitureActionAsync(() => ReorderSelectedFurnitureAsync(FurnitureZMove.Back));

    private async void FurnitureLockSwitch_Toggled(object sender, RoutedEventArgs e)
    {
        if (_syncingFurniture || _furnitureLayer.SelectedFurniture is not { } f || f.IsLocked == FurnitureLockSwitch.IsOn)
        {
            return;
        }

        await RunFurnitureActionAsync(() => SetSelectedFurnitureLockedAsync(FurnitureLockSwitch.IsOn));
    }

    private async void DeleteFurnitureButton_Click(object sender, RoutedEventArgs e) => await RunFurnitureActionAsync(DeleteSelectedFurnitureAsync);

    // ===================== Capa «Mobiliario» =====================

    private void FurnitureVisibilityButton_Click(object sender, RoutedEventArgs e)
    {
        LayerFurnitureItem.IsChecked = FurnitureVisibilityButton.IsChecked == true;
        ApplyFurnitureVisibility();
    }

    /// <summary>Aplica «Mostrar/ocultar mobiliario»: oculta el render, desactiva el hit-test y limpia la selección.</summary>
    private void ApplyFurnitureVisibility()
    {
        var visible = LayerFurnitureItem.IsChecked;
        FurnitureVisibilityButton.IsChecked = visible;
        _furnitureLayer.ShowFurniture = visible;
        UpdateFurnitureSelectionUi();
    }

    /// <summary>Mostrar u ocultar mobiliario (AutoVerify).</summary>
    /// <param name="visible">Visibilidad.</param>
    internal void SetFurnitureVisible(bool visible)
    {
        LayerFurnitureItem.IsChecked = visible;
        ApplyFurnitureVisibility();
    }
}
