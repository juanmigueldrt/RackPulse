using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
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
using RackPulse.Contracts.Services;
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
    /// El ViewModel recargó rack y trazas: se reconstruye el lienzo (LED / estado de los puertos y caché de trazas); el
    /// lienzo conserva el puerto fijado si sigue en el rack y la columna de Traza física se refresca con la traza nueva
    /// (ORC-206). Si el puerto fijado desapareció (equipo borrado o movido), la columna vuelve al estado vacío.
    /// </summary>
    private void ViewModel_Refreshed(object? sender, EventArgs e)
    {
        if (!_canvasAttached || ViewModel.Rack is not { } rack)
        {
            return;
        }

        RackCanvasControl.Load(rack, ViewModel.Traces ?? new Dictionary<PortId, PortTraceDto>());
        RackCanvasControl.SelectedDeviceId = ViewModel.SelectedDeviceId;

        // La reconstrucción termina el hover: queda el puerto fijado (con su traza nueva) o el estado vacío.
        EndTracePreview();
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

    // ===================== Acciones rápidas de la Traza física (ORC-203 / ORC-206) =====================

    private void TracePanel_WirePortRequested(object? sender, Guid portId) => _ = OpenWiringDialogAsync(new PortId(portId));

    // «Liberar» desde la columna de traza: acción directa; la traza fijada se refresca al instante a «Libre».
    private void TracePanel_FreePortRequested(object? sender, Guid portId) => _ = FreePortAsync(new PortId(portId), fromMenu: false);

    // ===================== Menú contextual (clic derecho) =====================

    private void RackCanvasControl_ContextRequested(object? sender, RackContextRequestedEventArgs e)
    {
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

    private async void MoveRackMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Rack is not { } rack || XamlRoot is null)
        {
            return;
        }

        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(StatusInfoBar);
            return;
        }

        if (await presenter.MoveRackToRoomAsync(XamlRoot, rack.Id, rack.Name, null, StatusInfoBar) is not null)
        {
            await ViewModel.RefreshAsync();
        }
    }

    private async void DeleteRackMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel.Rack is not { } rack || !await EnsureAllowedAsync(Permission.EditRacks, "eliminar este rack"))
        {
            return;
        }

        var cascade = rack.Devices.Count > 0;
        if (!await ConfirmAsync(
                UiText.Get("RackDetail_DeleteConfirmTitle", "Eliminar rack"),
                cascade
                    ? string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.Get("RackDetail_DeleteConfirmCascade", "Se eliminará {0} con sus {1} equipos, sus puertos y todas sus conexiones. Esta acción no se puede deshacer."), rack.Name, rack.Devices.Count)
                    : string.Format(System.Globalization.CultureInfo.CurrentCulture, UiText.Get("RackDetail_DeleteConfirmBody", "Se eliminará {0}. Esta acción no se puede deshacer."), rack.Name),
                UiText.Get("Common_Delete", "Eliminar")))
        {
            return;
        }

        try
        {
            var result = await _commands.DeleteRackAsync(rack.Id, cascade);
            if (result.Succeeded)
            {
                _navigation.GoBack();
            }
            else
            {
                CommandFeedback.ShowResult(StatusInfoBar, result, string.Empty);
            }
        }
        catch (Exception ex)
        {
            CommandFeedback.Show(StatusInfoBar, InfoBarSeverity.Error, "No se pudo eliminar el rack", ex.Message);
        }
    }

    private async void DeviceInfo_MoveDeviceRequested(object? sender, EventArgs e)
    {
        if (ViewModel.SelectedDevice is not { } device || XamlRoot is null || !await EnsureAllowedAsync(Permission.EditRacks, "mover equipos de este rack"))
        {
            return;
        }

        if (HierarchyMovePresenter.TryResolve() is not { } presenter)
        {
            HierarchyMovePresenter.ShowUnavailable(StatusInfoBar);
            return;
        }

        if (await presenter.MoveDeviceToRackAsync(XamlRoot, device.Id, device.Name, device.HeightU, ViewModel.CurrentRackId, StatusInfoBar) is not null)
        {
            ViewModel.SelectDevice(null);
            await ViewModel.RefreshAsync();
        }
    }

    // ORC-255: exportación del equipo seleccionado (JSON / CSV de sus puertos).
    private async void DeviceInfo_ExportDeviceRequested(object? sender, bool json)
    {
        if (ViewModel.SelectedDevice is not { } device)
        {
            return;
        }

        var content = json
            ? System.Text.Json.JsonSerializer.Serialize(new
            {
                device.Name,
                Kind = device.Kind.ToString(),
                device.Model,
                device.PositionU,
                device.HeightU,
                Ports = device.Ports.Select(p => new { p.Number, Medium = p.Medium.ToString(), State = p.State.ToString(), p.SpeedLabel, p.VlanLabel, p.PoE }),
            }, new System.Text.Json.JsonSerializerOptions { WriteIndented = true })
            : "Puerto;Medio;Estado;Velocidad;VLAN;PoE\r\n" + string.Join("\r\n", device.Ports.Select(p => string.Join(';', p.Number, p.Medium, p.State, p.SpeedLabel, p.VlanLabel, p.PoE ? "Sí" : "No")));
        await FileSaveUiHelper.SaveBytesAsync(StatusInfoBar, device.Name, json ? ".json" : ".csv", json ? "JSON" : "CSV", new System.Text.UTF8Encoding(json ? false : true).GetPreamble().Concat(System.Text.Encoding.UTF8.GetBytes(content)).ToArray());
    }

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

    /// <summary>Abre un diálogo (uno a la vez) sin vista previa de hover y con el <c>XamlRoot</c> de la página.</summary>
    private async Task<bool> ShowDialogAsync(ContentDialog dialog)
    {
        if (_dialogOpen || XamlRoot is null)
        {
            return false;
        }

        _dialogOpen = true;
        EndTracePreview();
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
        EndTracePreview();
        try
        {
            return await CommandFeedback.ConfirmAsync(XamlRoot, ActualTheme, title, message, confirmText);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or System.Runtime.InteropServices.COMException)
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
        if (!await EnsureAllowedAsync(Permission.EditCabling, "cablear este puerto"))
        {
            return;
        }

        if (ViewModel.Rack is not { } rack || ViewModel.FindPort(portId) is not { } hit)
        {
            return;
        }

        RackCanvasControl.TryGetTrace(portId, out var trace);

        // ORC-220: migas «Sitio › Planta › Sala» del rack (RackDetailDto no las trae; nulo si no está en ningún plano).
        var locations = await LocationBreadcrumbFormatter.LoadIndexAsync(App.Services.GetService<ISiteQueryService>());
        var source = WiringSource.ForPort(rack, hit.Device, hit.Port, locations.ForRack(rack.Id));
        var dialog = new PortWiringDialog(_commands, _rackQuery, source, trace, ActualTheme, locations);
        if (await ShowDialogAsync(dialog) && dialog.Result is { } result)
        {
            await ApplyCommandResultAsync(result, dialog.SuccessMessage);
        }
    }

    private async Task FreePortAsync(PortId portId, bool fromMenu)
    {
        if (!await EnsureAllowedAsync(Permission.EditCabling, "liberar este puerto"))
        {
            return;
        }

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
        if (!await EnsureAllowedAsync(Permission.EditRacks, "editar este puerto"))
        {
            return;
        }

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
        if (!await EnsureAllowedAsync(Permission.EditRacks, "añadir o editar equipos de este rack"))
        {
            return;
        }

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

        // P3 · ORC-228: responsable de la planta del rack (lo hereda el equipo si no tiene uno propio).
        var floorResponsible = await ResolveFloorResponsibleAsync(rack.Id);
        var dialog = new DeviceEditDialog(_commands, _library, racks, rack, device, ActualTheme, floorResponsible);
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
        if (!await EnsureAllowedAsync(Permission.EditRacks, "eliminar equipos de este rack"))
        {
            return;
        }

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
        if (!await EnsureAllowedAsync(Permission.EditRacks, "editar este rack"))
        {
            return;
        }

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
        if (!await EnsureAllowedAsync(Permission.ImportExport, "exportar este rack"))
        {
            return;
        }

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

    /// <summary>
    /// Responsable de la planta donde está colocado el rack (P3 · ORC-228), o nulo si el rack no está en ningún plano o la
    /// planta no tiene responsable. Recorre las plantas de la organización activa (pocas); nunca lanza.
    /// </summary>
    private static async Task<string?> ResolveFloorResponsibleAsync(RackId rackId)
    {
        if (App.Services.GetService<ISiteQueryService>() is not { } sites)
        {
            return null;
        }

        try
        {
            foreach (var site in await sites.GetSitesAsync())
            {
                foreach (var floor in await sites.GetFloorsAsync(site.Id))
                {
                    if (await sites.GetFloorPlanAsync(floor.Id) is { } plan && plan.Racks.Any(r => r.RackId == rackId))
                    {
                        return floor.ResponsiblePerson;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"RackDetailPage: no se pudo resolver el responsable de la planta: {ex.Message}");
        }

        return null;
    }
}
