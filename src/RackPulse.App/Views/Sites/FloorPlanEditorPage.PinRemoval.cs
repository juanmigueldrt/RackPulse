using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using Windows.Foundation;

namespace RackPulse.App.Views.Sites;

// ORC-251 · Quitar del plano / eliminar definitivamente la chincheta seleccionada (rack o roseta / endpoint).
public sealed partial class FloorPlanEditorPage
{
    private bool _pinBusy;
    private bool _pinCanRacks;
    private bool _pinCanCable;

    // ===================== Selección =====================

    private void Backdrop_SelectedOutletChanged(object? sender, OutletPlacementDto? outlet)
    {
        // Selección mutuamente exclusiva entre las chinchetas de racks y las de rosetas.
        if (outlet is not null && _racks.SelectedRackId is not null)
        {
            _racks.SelectedRackId = null;
        }

        if (outlet is not null)
        {
            _furnitureLayer.SelectedId = null; // ORC-268: selección exclusiva con el mobiliario.
        }

        if (outlet is not null && ViewModel.IsSelectTool)
        {
            ViewModel.StatusText = string.Create(
                CultureInfo.CurrentCulture,
                $"{PinOutletName(outlet)} · ({outlet.Position.X:0}, {outlet.Position.Y:0}) — Supr la quita del plano");
        }

        UpdatePinSelectionUi();
    }

    /// <summary>Quita la selección de chinchetas (antes de recargar el plano, para no pintar ids que ya no existen).</summary>
    private void ClearPinSelection()
    {
        _racks.SelectedRackId = null;
        _backdrop.SelectedOutletId = null;
        _backdrop.HighlightedOutletId = null;
    }

    private static string PinOutletName(OutletPlacementDto outlet) =>
        string.IsNullOrWhiteSpace(outlet.EndpointName) ? outlet.Code : outlet.EndpointName!;

    /// <summary>Muestra / oculta el bloque «Selección» del inspector y habilita sus botones según permisos.</summary>
    private void UpdatePinSelectionUi()
    {
        SyncDrawerSelection(); // ORC-252: la fila del cajón sigue a la chincheta seleccionada
        var rack = _racks.SelectedPlacement;
        var outlet = _backdrop.SelectedOutlet;
        if (rack is null && outlet is null)
        {
            PinSelectionPanel.Visibility = Visibility.Collapsed;
            return;
        }

        PinSelectionPanel.Visibility = Visibility.Visible;
        PinRackRow.Visibility = rack is not null ? Visibility.Visible : Visibility.Collapsed;
        PinRotateRow.Visibility = outlet is not null ? Visibility.Visible : Visibility.Collapsed;
        if (rack is not null)
        {
            PinSelectionNameText.Text = rack.RackName;
            PinSelectionKindText.Text = UiText.Get("FloorPlanEditor_PinKindRack", "Rack");
            PinSelectionDetailText.Text = string.Create(CultureInfo.CurrentCulture, $"({rack.Position.X:0}, {rack.Position.Y:0}) · {rack.RotationDeg:0}°");
        }
        else
        {
            PinSelectionNameText.Text = PinOutletName(outlet!);
            PinSelectionKindText.Text = outlet!.EndpointKind is null
                ? UiText.Get("FloorPlanEditor_PinKindOutlet", "Roseta")
                : UiText.Get("FloorPlanEditor_PinKindEndpoint", "Equipo final");
            PinSelectionDetailText.Text = string.Create(CultureInfo.CurrentCulture, $"({outlet.Position.X:0}, {outlet.Position.Y:0})");
        }

        var allowed = !_pinBusy && (rack is not null ? _pinCanRacks : _pinCanCable);
        RemovePinButton.IsEnabled = allowed;
        DeletePinButton.IsEnabled = allowed;
        RotatePinButton.IsEnabled = allowed && outlet is not null;
        AutoPinButton.IsEnabled = allowed && outlet is not null;
    }

    // ===================== Eventos de las capas =====================

    private async void Racks_RemoveRequested(object? sender, RackPlacementDto rack)
    {
        try
        {
            await RemoveRackFromPlanAsync(rack);
        }
        catch (Exception ex)
        {
            ReportPinFailure(ex);
        }
    }

    private async void Backdrop_OutletRemoveRequested(object? sender, OutletPlacementDto outlet)
    {
        try
        {
            await RemoveOutletFromPlanAsync(outlet);
        }
        catch (Exception ex)
        {
            ReportPinFailure(ex);
        }
    }

    private void Racks_ContextMenuRequested(object? sender, (RackPlacementDto Rack, Point Anchor) e) =>
        DispatcherQueue.TryEnqueue(() => ShowPinContextMenu(
            e.Anchor,
            () => RemoveRackFromPlanAsync(e.Rack),
            () => DeleteRackPermanentlyAsync(e.Rack)));

    private void Backdrop_OutletContextMenuRequested(object? sender, (OutletPlacementDto Outlet, Point Anchor) e) =>
        DispatcherQueue.TryEnqueue(() => ShowPinContextMenu(
            e.Anchor,
            () => RemoveOutletFromPlanAsync(e.Outlet),
            () => DeleteOutletPermanentlyAsync(e.Outlet)));

    private async void RemovePinButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_racks.SelectedPlacement is { } rack)
            {
                await RemoveRackFromPlanAsync(rack);
            }
            else if (_backdrop.SelectedOutlet is { } outlet)
            {
                await RemoveOutletFromPlanAsync(outlet);
            }
        }
        catch (Exception ex)
        {
            ReportPinFailure(ex);
        }
    }

    private async void DeletePinButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_racks.SelectedPlacement is { } rack)
            {
                await DeleteRackPermanentlyAsync(rack);
            }
            else if (_backdrop.SelectedOutlet is { } outlet)
            {
                await DeleteOutletPermanentlyAsync(outlet);
            }
        }
        catch (Exception ex)
        {
            ReportPinFailure(ex);
        }
    }

    // ===================== Acciones =====================

    private void ShowPinContextMenu(Point anchor, Func<Task> remove, Func<Task> delete)
    {
        var enabled = !_pinBusy && (_racks.SelectedPlacement is not null ? _pinCanRacks : _pinCanCable);
        var removeItem = new MenuFlyoutItem
        {
            Text = UiText.Get("FloorPlanEditor_MenuRemoveFromPlan", "Quitar del plano"),
            Icon = new SymbolIcon(Symbol.Delete),
            KeyboardAcceleratorTextOverride = "Supr",
            IsEnabled = enabled,
        };
        removeItem.Click += async (_, _) => await RunPinActionAsync(remove);
        var deleteItem = new MenuFlyoutItem
        {
            Text = UiText.Get("FloorPlanEditor_MenuDeletePermanently", "Eliminar definitivamente…"),
            IsEnabled = enabled,
        };
        deleteItem.Click += async (_, _) => await RunPinActionAsync(delete);

        var flyout = new MenuFlyout();
        flyout.Items.Add(removeItem);
        flyout.Items.Add(deleteItem);
        flyout.ShowAt(PlanCanvas, new FlyoutShowOptions { Position = anchor });
    }

    private async Task RunPinActionAsync(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            ReportPinFailure(ex);
        }
    }

    private void ReportPinFailure(Exception ex)
    {
        System.Diagnostics.Debug.WriteLine($"FloorPlanEditorPage (ORC-251): {ex}");
        ShowStructure(
            InfoBarSeverity.Error,
            UiText.Get("FloorPlanEditor_PinRemoveFailedTitle", "No se pudo quitar la chincheta"),
            ex.Message);
    }

    private Task RemoveRackFromPlanAsync(RackPlacementDto rack) =>
        RunPinCommandAsync(
            Permission.EditRacks,
            "quitar este rack del plano",
            FloorPlanEditorViewModel.HistoryRemoveRackFromPlan,
            rack.RackName,
            tracked: true,
            () => ViewModel.RemoveRackFromPlanAsync(rack.RackId));

    private Task RemoveOutletFromPlanAsync(OutletPlacementDto outlet) =>
        RunPinCommandAsync(
            Permission.EditCabling,
            "quitar esta roseta del plano",
            FloorPlanEditorViewModel.HistoryRemoveOutletFromPlan,
            PinOutletName(outlet),
            tracked: true,
            () => ViewModel.RemoveOutletFromPlanAsync(outlet.OutletId));

    private async Task DeleteRackPermanentlyAsync(RackPlacementDto rack)
    {
        if (!await ConfirmDeletePinAsync(rack.RackName))
        {
            return;
        }

        await RunPinCommandAsync(
            Permission.EditRacks,
            "eliminar este rack",
            string.Empty,
            rack.RackName,
            tracked: false,
            () => ViewModel.DeleteRackPermanentlyAsync(rack.RackId));
    }

    private async Task DeleteOutletPermanentlyAsync(OutletPlacementDto outlet)
    {
        if (!await ConfirmDeletePinAsync(PinOutletName(outlet)))
        {
            return;
        }

        await RunPinCommandAsync(
            Permission.EditCabling,
            "eliminar esta roseta",
            string.Empty,
            PinOutletName(outlet),
            tracked: false,
            () => ViewModel.DeleteOutletPermanentlyAsync(outlet.OutletId));
    }

    /// <summary>
    /// Permiso → limpiar selección → comando (rastreado en el historial si procede) → recarga → foco al lienzo.
    /// Los fallos se muestran en el <c>InfoBar</c> de la página.
    /// </summary>
    private async Task RunPinCommandAsync(Permission permission, string action, string historyKey, string name, bool tracked, Func<Task<bool>> command)
    {
        if (_pinBusy || ViewModel.Plan is not { } plan)
        {
            return;
        }

        if (!await _gate.EnsureAsync(this, permission, FloorTarget(), action))
        {
            return;
        }

        _pinBusy = true;
        try
        {
            var floorId = plan.FloorId;
            ClearPinSelection();
            UpdatePinSelectionUi();
            ViewModel.ErrorText = null;
            var ok = tracked
                ? await ViewModel.ExecuteTrackedAsync(historyKey, name, command)
                : await command();
            if (ok)
            {
                ShowStructure(
                    InfoBarSeverity.Success,
                    UiText.Get("FloorPlanEditor_PinRemovedTitle", "Chincheta retirada"),
                    name);
            }
            else
            {
                ShowStructure(
                    InfoBarSeverity.Error,
                    UiText.Get("FloorPlanEditor_PinRemoveFailedTitle", "No se pudo quitar la chincheta"),
                    ViewModel.ErrorText ?? name);
            }

            await ReloadKeepingViewAsync(floorId);
        }
        finally
        {
            _pinBusy = false;
            UpdatePinSelectionUi();
            PlanFocusHost.Focus(FocusState.Programmatic);
        }
    }

    private async Task<bool> ConfirmDeletePinAsync(string name)
    {
        var dialog = new ContentDialog
        {
            XamlRoot = XamlRoot,
            RequestedTheme = ActualTheme,
            Title = UiText.Get("FloorPlanEditor_DeletePinConfirmTitle", "Eliminar definitivamente"),
            Content = new TextBlock
            {
                Text = string.Format(
                    CultureInfo.CurrentCulture,
                    UiText.Get("FloorPlanEditor_DeletePinConfirmBody", "«{0}» se eliminará del inventario y no se podrá deshacer. Para conservarlo, usa «Quitar del plano»."),
                    name),
                TextWrapping = TextWrapping.WrapWholeWords,
                Style = (Style)Application.Current.Resources["RpBodyTextStyle"],
            },
            PrimaryButtonText = UiText.Get("FloorPlanEditor_DeletePinConfirmPrimary", "Eliminar"),
            CloseButtonText = UiText.Get("FloorPlanEditor_DeletePinConfirmClose", "Cancelar"),
            DefaultButton = ContentDialogButton.Close,
            PrimaryButtonStyle = (Style)Application.Current.Resources["RpSubtleButtonStyle"],
            CloseButtonStyle = (Style)Application.Current.Resources["RpPrimaryButtonStyle"],
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
        };

        return await Dialogs.CommandFeedback.ShowSafeAsync(dialog) == ContentDialogResult.Primary;
    }
}
