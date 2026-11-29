using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using RackPulse.App.Controls.Rack;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Validation;

namespace RackPulse.App.Views;

/// <summary>
/// Acciones reales del detalle de rack (M3-06 / ORC-198): refresco inmediato por invalidación de trazas, acciones rápidas
/// del tooltip interactivo (ORC-203), menú contextual de puerto (clic derecho con el hit-testing O(1) del Plan B),
/// barra de acciones del rack y ficha del equipo. Todo persiste en SQLite con <see cref="IInfrastructureCommandService"/>;
/// los errores bloqueantes se quedan en los diálogos y los avisos PoE / IP / MAC salen en la InfoBar ámbar.
/// </summary>
public sealed partial class RackDetailPage
{
    // ===================== Refresco inmediato (M3-06 / ORC-198) =====================

    /// <summary>
    /// El ViewModel recargó rack y trazas: se reconstruye el lienzo (LED / estado de los puertos y caché de trazas) y,
    /// si había un tooltip visible, se vuelve a mostrar con la traza nueva del mismo puerto.
    /// </summary>
    private void ViewModel_Refreshed(object? sender, EventArgs e)
    {
        if (!_canvasAttached || ViewModel.Rack is not { } rack)
        {
            return;
        }

        var tooltipPort = _tooltipHost?.IsOpen == true ? _tooltipPortId : null;
        var pinned = _tooltipHost?.IsPinned == true;

        RackCanvasControl.Load(rack, ViewModel.Traces ?? new Dictionary<PortId, PortTraceDto>());
        RackCanvasControl.SelectedDeviceId = ViewModel.SelectedDeviceId;

        if (tooltipPort is not PortId portId)
        {
            return;
        }

        // Los chasis recién creados se maquetan en este pase: el tooltip se recoloca justo después.
        var queue = DispatcherQueue;
        if (queue is null || !queue.TryEnqueue(DispatcherQueuePriority.Low, () => RefreshVisibleTooltip(portId, pinned)))
        {
            RefreshVisibleTooltip(portId, pinned);
        }
    }

    private void RefreshVisibleTooltip(PortId portId, bool pinned)
    {
        if (_tooltipHost is null || !_canvasAttached)
        {
            return;
        }

        var anchor = RackCanvasControl.GetPortVisual(portId);
        if (anchor is null || !RackCanvasControl.TryGetPortBounds(portId, out var bounds))
        {
            // El puerto ya no está en este rack (equipo borrado o movido).
            CloseTooltipNow();
            return;
        }

        if (!RackCanvasControl.TryGetTrace(portId, out var trace))
        {
            trace = new PortTraceDto(portId, Array.Empty<TraceHopDto>(), TraceCompleteness.Free, null);
        }

        RackCanvasControl.SetPortHighlight(portId, true);
        _tooltipPortId = portId;
        if (pinned)
        {
            _tooltipHost.ShowPinned(trace, anchor, bounds);
        }
        else
        {
            // Show() supone el puntero sobre el puerto; RequestHide() lo corrige: si el puntero está sobre la tarjeta
            // (p. ej. tras pulsar «Liberar») el tooltip sigue abierto; si no, se cierra con los 80 ms habituales.
            _tooltipHost.Show(trace, anchor, bounds);
            _tooltipHost.RequestHide();
        }
    }

    /// <summary>Muestra el resultado en la InfoBar y fuerza una relectura (se agrupa con la de la invalidación).</summary>
    private async Task ApplyCommandResultAsync(CommandResult result, string successMessage, IEnumerable<TopologyIssue>? extraWarnings = null)
    {
        CommandFeedback.ShowResult(StatusInfoBar, result, successMessage, extraWarnings);
        if (result.Succeeded)
        {
            await ViewModel.RefreshAsync();
        }
    }

    // ===================== Tooltip interactivo (ORC-203) =====================

    private void TooltipHost_WirePortRequested(object? sender, Guid portId)
    {
        // Diálogo modal: el tooltip se cierra limpiamente antes de abrirlo.
        CloseTooltipNow();
        _ = OpenWiringDialogAsync(new PortId(portId));
    }

    // «Liberar» desde el tooltip: acción directa; el tooltip sigue abierto y se refresca al instante a «Libre».
    private void TooltipHost_FreePortRequested(object? sender, Guid portId) => _ = FreePortAsync(new PortId(portId), fromMenu: false);

    // ===================== Menú contextual (clic derecho) =====================

    private void RackCanvasControl_ContextRequested(object? sender, RackContextRequestedEventArgs e)
    {
        CloseTooltipNow();
        var device = ViewModel.FindDevice(e.DeviceId);
        if (device is null)
        {
            return;
        }

        var flyout = new MenuFlyout();
        if (e.PortId is PortId portId && ViewModel.FindPort(portId) is { } hit)
        {
            var connected = IsPortConnected(hit.Port);
            var medium = hit.Port.Medium == PortMedium.SfpPlus ? "SFP+" : "RJ-45";
            flyout.Items.Add(new MenuFlyoutItem
            {
                Text = string.Create(CultureInfo.CurrentCulture, $"{hit.Device.Name} · p{hit.Port.Number} · {medium}"),
                IsEnabled = false,
            });
            flyout.Items.Add(new MenuFlyoutSeparator());
            flyout.Items.Add(CreateMenuItem(connected ? "Editar conexión…" : "Cablear…", "", () => _ = OpenWiringDialogAsync(portId)));
            var free = CreateMenuItem("Liberar puerto", "", () => _ = FreePortAsync(portId, fromMenu: true));
            free.IsEnabled = connected;
            flyout.Items.Add(free);
            flyout.Items.Add(CreateMenuItem("Editar puerto (VLAN / PoE / estado)…", "", () => _ = OpenPortEditAsync(portId)));
            flyout.Items.Add(new MenuFlyoutSeparator());
        }

        flyout.Items.Add(CreateMenuItem("Editar / mover equipo…", "", () => _ = OpenDeviceEditAsync(device)));
        flyout.Items.Add(CreateMenuItem("Eliminar equipo", "", () => _ = DeleteDeviceAsync(device)));
        flyout.ShowAt(RackCanvasControl, new FlyoutShowOptions { Position = e.Position });
    }

    private static MenuFlyoutItem CreateMenuItem(string text, string glyph, Action action)
    {
        var item = new MenuFlyoutItem { Text = text, Icon = new FontIcon { Glyph = glyph } };
        item.Click += (_, _) => action();
        return item;
    }

    private bool IsPortConnected(PortDto port) =>
        port.State != PortLinkState.Free
        || (RackCanvasControl.TryGetTrace(port.Id, out var trace) && trace.Completeness != TraceCompleteness.Free);

    // ===================== Barra del rack y ficha del equipo =====================

    private void AddDeviceButton_Click(object sender, RoutedEventArgs e) => _ = OpenDeviceEditAsync(null);

    private void EditRackMenuItem_Click(object sender, RoutedEventArgs e) => _ = OpenRackEditAsync();

    private void ExportRackMenuItem_Click(object sender, RoutedEventArgs e) => _ = ExportRackAsync();

    private void DeviceInfo_EditDeviceRequested(object? sender, EventArgs e)
    {
        if (ViewModel.SelectedDevice is { } device)
        {
            _ = OpenDeviceEditAsync(device);
        }
    }

    private void DeviceInfo_DeleteDeviceRequested(object? sender, EventArgs e)
    {
        if (ViewModel.SelectedDevice is { } device)
        {
            _ = DeleteDeviceAsync(device);
        }
    }

    // ===================== Diálogos =====================

    /// <summary>Abre un diálogo (uno a la vez) con el tooltip cerrado y el <c>XamlRoot</c> de la página.</summary>
    private async Task<bool> ShowDialogAsync(ContentDialog dialog)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return false;
        }

        _dialogOpen = true;
        CloseTooltipNow();
        try
        {
            dialog.XamlRoot = XamlRoot;
            await CommandFeedback.ShowSafeAsync(dialog);
            return true;
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task<bool> ConfirmAsync(string title, string message, string confirmText)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return false;
        }

        _dialogOpen = true;
        CloseTooltipNow();
        try
        {
            return await CommandFeedback.ConfirmAsync(XamlRoot, ActualTheme, title, message, confirmText);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return false;
        }
        finally
        {
            _dialogOpen = false;
        }
    }

    private async Task OpenWiringDialogAsync(PortId portId)
    {
        if (ViewModel.Rack is not { } rack || ViewModel.FindPort(portId) is not { } hit)
        {
            return;
        }

        RackCanvasControl.TryGetTrace(portId, out var trace);
        var dialog = new PortWiringDialog(_commands, _rackQuery, WiringSource.ForPort(rack, hit.Device, hit.Port), trace, ActualTheme);
        if (await ShowDialogAsync(dialog) && dialog.Result is { } result)
        {
            await ApplyCommandResultAsync(result, dialog.SuccessMessage);
        }
    }

    private async Task FreePortAsync(PortId portId, bool fromMenu)
    {
        if (ViewModel.FindPort(portId) is not { } hit)
        {
            return;
        }

        var name = string.Create(CultureInfo.CurrentCulture, $"{hit.Device.Name} · p{hit.Port.Number}");
        var isPanel = hit.Device.Kind == DeviceKind.PatchPanel;
        if (fromMenu && !await ConfirmAsync(
                "Liberar puerto",
                isPanel
                    ? $"Se eliminarán las conexiones de {name} en ambas caras (latiguillo frontal y cableado trasero). ¿Continuar?"
                    : $"Se eliminará la conexión de {name}. ¿Continuar?",
                "Liberar"))
        {
            return;
        }

        try
        {
            // Sin cara: la del propio puerto (frontal en el rack). Desde el menú, en un patch panel, también la trasera.
            var result = await _commands.FreePortAsync(portId);
            if (result.Succeeded && isPanel && fromMenu)
            {
                var back = await _commands.FreePortAsync(portId, RackFace.Back);
                if (back.Succeeded)
                {
                    result = CommandResult<int>.Ok(result.Value + back.Value, result.Validation.Merge(back.Validation));
                }
            }

            await ApplyCommandResultAsync(result, result.Value == 0 ? $"{name} ya estaba libre" : $"Puerto liberado: {name}");
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "No se pudo liberar el puerto", ex.Message);
        }
    }

    private async Task OpenPortEditAsync(PortId portId)
    {
        if (ViewModel.FindPort(portId) is not { } hit)
        {
            return;
        }

        var dialog = new PortEditDialog(_commands, hit.Device, hit.Port, ActualTheme);
        if (await ShowDialogAsync(dialog) && dialog.Result is { } result)
        {
            await ApplyCommandResultAsync(result, $"Puerto actualizado: {hit.Device.Name} · p{hit.Port.Number}");
        }
    }

    private async Task OpenDeviceEditAsync(RackDeviceDto? device)
    {
        if (ViewModel.Rack is not { } rack)
        {
            return;
        }

        IReadOnlyList<RackSummaryDto> racks;
        try
        {
            racks = await _rackQuery.GetRacksAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"RackDetailPage: no se pudo leer la lista de racks: {ex.Message}");
            racks = Array.Empty<RackSummaryDto>();
        }

        var dialog = new DeviceEditDialog(_commands, _library, racks, rack, device, ActualTheme);
        if (await ShowDialogAsync(dialog) && dialog.Result is { } result)
        {
            var name = result.Value?.Name ?? device?.Name ?? "equipo";
            await ApplyCommandResultAsync(result, device is null ? $"Equipo añadido: {name}" : $"Equipo actualizado: {name}");
            if (result.Value is { } saved && ViewModel.FindDevice(saved.Id) is not null)
            {
                ViewModel.SelectDevice(saved.Id);
            }
        }
    }

    private async Task DeleteDeviceAsync(RackDeviceDto device)
    {
        if (!await ConfirmAsync(
                "Eliminar equipo",
                $"Se eliminará {device.Name} (U{device.PositionU} · {device.HeightU}U) con sus {device.Ports.Count} puertos y todas sus conexiones. Esta acción no se puede deshacer.",
                "Eliminar"))
        {
            return;
        }

        try
        {
            var result = await _commands.DeleteDeviceAsync(device.Id);
            if (result.Succeeded && ViewModel.SelectedDeviceId == device.Id)
            {
                ViewModel.SelectDevice(null);
            }

            await ApplyCommandResultAsync(result, $"Equipo eliminado: {device.Name}");
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "No se pudo eliminar el equipo", ex.Message);
        }
    }

    private async Task OpenRackEditAsync()
    {
        if (ViewModel.Rack is not { } rack)
        {
            return;
        }

        var dialog = new RackEditDialog(_commands, (rack.Id, rack.Name, rack.Location, rack.HeightU), ActualTheme);
        if (await ShowDialogAsync(dialog) && dialog.Result is { } result)
        {
            await ApplyCommandResultAsync(result, $"Rack actualizado: {result.Value?.Name ?? rack.Name}");
        }
    }

    private async Task ExportRackAsync()
    {
        if (ViewModel.Rack is not { } rack)
        {
            return;
        }

        if (_jsonPort is null)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "Exportación no disponible", "El servicio de exportación JSON no está registrado.");
            return;
        }

        try
        {
            var file = await _jsonPicker.PickSaveFileAsync(NativeJsonFilePickerService.SuggestRackFileName(rack.Name));
            if (file is null)
            {
                return;
            }

            var json = await _jsonPort.ExportRackToJsonAsync(rack.Id.Value);
            await NativeJsonFilePickerService.WriteTextAsync(file, json);
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Success, "Rack exportado", file.Path);
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "No se pudo exportar el rack", ex.Message);
        }
    }
}
