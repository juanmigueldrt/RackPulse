using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Controls.Tooltip;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Resources;
using RackPulse.App.Views;
using RackPulse.App.Views.Resources;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-271 · Estado documentado de puerto. Crea en RACK-CPD-01 tres latiguillos temporales switch → panel (Activo hacia un
/// panel sin roseta ⇒ «Incompleto», Planificado ⇒ «Planificado», Averiado ⇒ «Averiado») y comprueba/captura: leyenda de
/// 6 estados + pie «Estado documentado · sin telemetría», puerto Faulty real con <c>RpLinkDown</c> y traza fijada;
/// <see cref="PortEditDialog"/> (solo Habilitado / Deshabilitado); <see cref="PortWiringDialog"/> (Activo / Planificado /
/// Averiado) y la pestaña Puertos de <see cref="ResourcesPage"/>. Al terminar desconecta los tres cables (la BD de
/// verificación queda como estaba).
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    private sealed record Orc271Port(RackDeviceDto Device, PortDto Port);

    private sealed record Orc271Scene(RackDeviceDto Switch, int Incomplete, int Planned, int Faulty, List<Guid> Connections);

    /// <summary>Ejecuta los checks UI de ORC-271 en el tema actual.</summary>
    /// <param name="theme">Sufijo de tema («dark» / «light»).</param>
    /// <param name="cpd">Rack RACK-CPD-01.</param>
    private async Task RunOrc271ChecksAsync(string theme, RackSummaryDto? cpd)
    {
        if (cpd is null)
        {
            Error($"ORC-271 {theme}: falta RACK-CPD-01.");
            return;
        }

        var commands = App.Services.GetRequiredService<IInfrastructureCommandService>();
        var scene = await SetupOrc271SceneAsync(commands, cpd.Id);
        if (scene is null)
        {
            return;
        }

        try
        {
            await UiCheckAsync($"ui-orc271-rack-detail-{theme}", "ORC-271 · Detalle de rack: leyenda de 6 estados, Incompleto / Planificado / Averiado y traza fijada",
                PageKeys.RackDetail, cpd.Id, 1500, capture => CheckOrc271RackDetailAsync(capture, cpd.Id, scene, theme));
            await UiCheckAsync($"ui-orc271-port-edit-{theme}", "ORC-271 · Editar puerto: solo Habilitado / Deshabilitado",
                PageKeys.RackDetail, cpd.Id, 1500, capture => CheckOrc271PortEditAsync(capture, commands, cpd.Id, scene));
            await UiCheckAsync($"ui-orc271-port-wiring-{theme}", "ORC-271 · Cablear puerto: estado del cable Activo / Planificado / Averiado",
                PageKeys.RackDetail, cpd.Id, 1500, capture => CheckOrc271PortWiringAsync(capture, commands, cpd.Id, scene));
            await UiCheckAsync($"ui-orc271-resources-{theme}", "ORC-271 · Recursos · Puertos: Incompleto (ámbar), Planificado (atención), Averiado (rojo)",
                PageKeys.Resources, null, 1200, capture => CheckOrc271ResourcesAsync(capture, scene));
        }
        finally
        {
            foreach (var id in scene.Connections)
            {
                var r = await commands.DisconnectConnectionAsync(id);
                if (r.Failed)
                {
                    Error($"ORC-271 {theme}: no se pudo desconectar el cable temporal {id}: {r.ErrorMessage}");
                }
            }

            Log($"ORC-271 {theme}: {scene.Connections.Count} cables temporales desconectados");
        }
    }

    /// <summary>Tres latiguillos temporales de un switch a puertos libres de un panel (o de otro equipo si no hay panel libre).</summary>
    private async Task<Orc271Scene?> SetupOrc271SceneAsync(IInfrastructureCommandService commands, RackId rackId)
    {
        var rack = await _racks.GetRackAsync(rackId);
        if (rack is null)
        {
            Error("ORC-271: no se pudo leer RACK-CPD-01.");
            return null;
        }

        static List<PortDto> Free(RackDeviceDto d) => d.Ports.Where(p => p.State == PortLinkState.Free).OrderBy(p => p.Number).ToList();
        var sw = rack.Devices.Where(d => d.Kind == DeviceKind.Switch).OrderByDescending(d => Free(d).Count).FirstOrDefault();
        var partner = rack.Devices.Where(d => d.Kind == DeviceKind.PatchPanel && Free(d).Count >= 3).FirstOrDefault()
            ?? rack.Devices.Where(d => d.Id != sw?.Id && Free(d).Count >= 3).FirstOrDefault();
        if (sw is null || Free(sw).Count < 3 || partner is null)
        {
            Error($"ORC-271: RACK-CPD-01 no tiene 3 puertos libres en un switch y en un panel (switch={sw?.Name}, pareja={partner?.Name}).");
            return null;
        }

        // Tres puertos consecutivos si los hay, para que la captura de Recursos los muestre juntos.
        var free = Free(sw);
        var start = Enumerable.Range(0, Math.Max(0, free.Count - 2)).FirstOrDefault(i => free[i + 2].Number - free[i].Number == 2, 0);
        var swPorts = free.Skip(start).Take(3).ToList();
        var partnerPorts = Free(partner).Take(3).ToList();
        var statuses = new[] { CableStatus.Active, CableStatus.Planned, CableStatus.Faulty };
        var created = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var result = await commands.CreateConnectionAsync(new CreateConnectionCommand(
                TopologyConnectionKind.PatchCable,
                TopologyNodeRef.Port(swPorts[i].Id),
                TopologyNodeRef.Port(partnerPorts[i].Id),
                Attributes: new CableAttributes(Label: $"AV-ORC271-{statuses[i]}", Status: statuses[i])));
            if (result.Failed || result.Value is null)
            {
                Error($"ORC-271: no se pudo crear el cable {statuses[i]} {sw.Name} p{swPorts[i].Number} → {partner.Name} p{partnerPorts[i].Number}: {result.ErrorMessage}");
                foreach (var id in created)
                {
                    await commands.DisconnectConnectionAsync(id);
                }

                return null;
            }

            created.Add(result.Value.Id);
        }

        Log($"ORC-271: cables temporales {sw.Name} p{swPorts[0].Number}/p{swPorts[1].Number}/p{swPorts[2].Number} → {partner.Name} p{partnerPorts[0].Number}/p{partnerPorts[1].Number}/p{partnerPorts[2].Number}");
        return new Orc271Scene(sw, swPorts[0].Number, swPorts[1].Number, swPorts[2].Number, created);
    }

    private async Task<(RackDetailDto Rack, Orc271Port Incomplete, Orc271Port Planned, Orc271Port Faulty)?> LoadOrc271PortsAsync(RackId rackId, Orc271Scene scene)
    {
        var rack = await _racks.GetRackAsync(rackId);
        var device = rack?.Devices.FirstOrDefault(d => d.Id == scene.Switch.Id);
        PortDto? P(int n) => device?.Ports.FirstOrDefault(p => p.Number == n);
        if (rack is null || device is null || P(scene.Incomplete) is not { } a || P(scene.Planned) is not { } b || P(scene.Faulty) is not { } c)
        {
            return null;
        }

        return (rack, new Orc271Port(device, a), new Orc271Port(device, b), new Orc271Port(device, c));
    }

    private async Task<Dictionary<string, object?>> CheckOrc271RackDetailAsync(Func<Task> capture, RackId rackId, Orc271Scene scene, string theme)
    {
        var result = new Dictionary<string, object?>();
        var page = await CurrentPageAsync<RackDetailPage>();
        await WaitUntilAsync(() => !page.ViewModel.IsLoading, 8000);
        if (await LoadOrc271PortsAsync(rackId, scene) is not { } ports)
        {
            result["pass"] = false;
            result["reason"] = "No se encontraron los puertos temporales.";
            return result;
        }

        result["incompleteState"] = ports.Incomplete.Port.State.ToString();
        result["plannedState"] = ports.Planned.Port.State.ToString();
        result["faultyState"] = ports.Faulty.Port.State.ToString();
        var statesOk = ports.Incomplete.Port.State == PortLinkState.Down
            && ports.Planned.Port.State == PortLinkState.Planned
            && ports.Faulty.Port.State == PortLinkState.Faulty;

        // Leyenda: 6 estados + 3 marcas de cable/fijado + pie; ningún texto de «caído» / «link down».
        var legend = page.FindName("LegendBar") as FrameworkElement;
        var texts = legend is null
            ? new List<string>()
            : FindDescendants<TextBlock>(legend).Where(t => t.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(t.Text)).Select(t => t.Text).ToList();
        result["legend"] = texts;
        var forbidden = texts.Any(t => t.Contains("caído", StringComparison.OrdinalIgnoreCase) || t.Contains("down", StringComparison.OrdinalIgnoreCase));
        var legendOk = texts.Count >= 10 && !forbidden;

        // RpLinkDown sobre un puerto Faulty real del rack.
        var linkDown = CheckLinkDown(page.Canvas, theme == "light" ? ElementTheme.Light : ElementTheme.Dark, ports.Rack);
        result["linkDown"] = linkDown;
        var linkDownOk = Equals(linkDown.GetValueOrDefault("pass"), true) && linkDown.GetValueOrDefault("faultyPort") is not null;

        await WaitUntilAsync(() => page.Canvas.GetPortVisual(ports.Faulty.Port.Id) is not null, 5000);
        var hover = await HoverForCaptureAsync(page, ports.Rack, scene.Switch.Name, scene.Faulty, pin: true);
        page.Canvas.TryGetTrace(ports.Faulty.Port.Id, out var trace);
        var warning = TraceHopPresenter.LocalizeWarning(trace?.WarningMessage);
        result["traceWarning"] = warning;
        result["hover"] = hover;
        var faultyText = UiText.Get("Trace_FaultyCable", "Cable averiado");
        var traceOk = hover is not null && Equals(hover.GetValueOrDefault("tracePanelShowsPort"), true) && warning is not null && warning.Contains(faultyText, StringComparison.Ordinal);
        await DelayAsync(300);
        await capture();

        result["statesOk"] = statesOk;
        result["legendOk"] = legendOk;
        result["linkDownOk"] = linkDownOk;
        result["traceOk"] = traceOk;
        result["pass"] = statesOk && legendOk && linkDownOk && traceOk;
        Log($"ORC-271 rack detail: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc271PortEditAsync(Func<Task> capture, IInfrastructureCommandService commands, RackId rackId, Orc271Scene scene)
    {
        var result = new Dictionary<string, object?>();
        var page = await CurrentPageAsync<RackDetailPage>();
        await WaitUntilAsync(() => !page.ViewModel.IsLoading, 8000);
        if (await LoadOrc271PortsAsync(rackId, scene) is not { } ports)
        {
            result["pass"] = false;
            return result;
        }

        var dialog = new PortEditDialog(commands, ports.Faulty.Device, ports.Faulty.Port, page.ActualTheme) { XamlRoot = page.XamlRoot };
        var show = CommandFeedback.ShowSafeAsync(dialog);
        try
        {
            await WaitUntilAsync(() => dialog.IsLoaded, 5000);
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(900); // animación de entrada del ContentDialog
            var combo = dialog.FindName("StateCombo") as ComboBox;
            var items = combo?.Items.OfType<ComboBoxItem>().Select(i => (Text: i.Content as string ?? string.Empty, Tag: i.Tag as PortLinkState?)).ToList() ?? new();
            result["options"] = items.Select(i => i.Text).ToList();
            result["selected"] = (combo?.SelectedItem as ComboBoxItem)?.Content as string;
            await capture();
            result["pass"] = items.Count == 2
                && items[0].Tag != PortLinkState.Disabled && items[1].Tag == PortLinkState.Disabled
                && combo!.SelectedIndex == 0
                && items.All(i => !i.Text.Contains("down", StringComparison.OrdinalIgnoreCase) && !i.Text.Contains("caído", StringComparison.OrdinalIgnoreCase) && !string.Equals(i.Text, "Up", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            dialog.Hide();
            await show;
            await DelayAsync(200);
        }

        Log($"ORC-271 port edit: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc271PortWiringAsync(Func<Task> capture, IInfrastructureCommandService commands, RackId rackId, Orc271Scene scene)
    {
        var result = new Dictionary<string, object?>();
        var page = await CurrentPageAsync<RackDetailPage>();
        await WaitUntilAsync(() => !page.ViewModel.IsLoading, 8000);
        if (await LoadOrc271PortsAsync(rackId, scene) is not { } ports)
        {
            result["pass"] = false;
            return result;
        }

        await WaitUntilAsync(() => page.Canvas.TryGetTrace(ports.Faulty.Port.Id, out _), 5000);
        page.Canvas.TryGetTrace(ports.Faulty.Port.Id, out var trace);
        var locations = await LocationBreadcrumbFormatter.LoadIndexAsync(App.Services.GetService<ISiteQueryService>());
        var source = WiringSource.ForPort(ports.Rack, ports.Faulty.Device, ports.Faulty.Port, locations.ForRack(ports.Rack.Id));
        var dialog = new PortWiringDialog(commands, _racks, source, trace, page.ActualTheme, locations) { XamlRoot = page.XamlRoot };
        var show = CommandFeedback.ShowSafeAsync(dialog);
        try
        {
            await WaitUntilAsync(() => dialog.IsLoaded, 5000);
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(900);
            var combo = dialog.FindName("StatusCombo") as ComboBox;
            var tags = combo?.Items.OfType<ComboBoxItem>().Select(i => i.Tag as CableStatus?).ToList() ?? new();
            result["options"] = combo?.Items.OfType<ComboBoxItem>().Select(i => i.Content as string).ToList();
            var selected = (combo?.SelectedItem as ComboBoxItem)?.Tag as CableStatus?;
            result["selected"] = selected?.ToString();
            if (combo is not null)
            {
                // Sin desplegar: con el desplegable abierto el elemento seleccionado vive en el popup y la captura lo pierde.
                combo.StartBringIntoView();
                await PerfSweepButton.NextFrameAsync();
                await DelayAsync(500);
            }

            await capture();
            result["pass"] = tags.SequenceEqual(new CableStatus?[] { CableStatus.Active, CableStatus.Planned, CableStatus.Faulty })
                && selected == CableStatus.Faulty;
        }
        finally
        {
            dialog.Hide();
            await show;
            await DelayAsync(200);
        }

        Log($"ORC-271 port wiring: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc271ResourcesAsync(Func<Task> capture, Orc271Scene scene)
    {
        var result = new Dictionary<string, object?>();
        var page = await CurrentPageAsync<ResourcesPage>();
        var vm = page.ViewModel;
        await WaitUntilAsync(() => !vm.IsLoading, 8000);
        vm.ActiveTab = ResourceTab.Ports;
        vm.SearchQuery = scene.Switch.Name;
        await WaitUntilAsync(() => vm.VisibleRows.OfType<PortRowDto>().Any(p => p.DeviceId == scene.Switch.Id && p.State == PortLinkState.Faulty), 5000);
        await PerfSweepButton.NextFrameAsync();
        if (FindDescendant<ListView>(page.FindName("Table") as DependencyObject, _ => true) is { } list
            && vm.VisibleRows.OfType<PortRowDto>().Where(p => p.DeviceId == scene.Switch.Id && p.Number >= scene.Incomplete).OrderBy(p => p.Number).FirstOrDefault() is { } first)
        {
            list.ScrollIntoView(first, ScrollIntoViewAlignment.Leading);
        }

        await DelayAsync(400);
        var rows = vm.VisibleRows.OfType<PortRowDto>().Where(p => p.DeviceId == scene.Switch.Id).ToList();
        PortLinkState? StateOf(int n) => rows.FirstOrDefault(p => p.Number == n)?.State;
        result["incomplete"] = StateOf(scene.Incomplete)?.ToString();
        result["planned"] = StateOf(scene.Planned)?.ToString();
        result["faulty"] = StateOf(scene.Faulty)?.ToString();
        result["labels"] = new[] { PortLinkState.Down, PortLinkState.Planned, PortLinkState.Faulty }.Select(ResourcesViewModel.PortStateText).ToList();
        await capture();
        result["pass"] = StateOf(scene.Incomplete) == PortLinkState.Down && StateOf(scene.Planned) == PortLinkState.Planned && StateOf(scene.Faulty) == PortLinkState.Faulty;
        vm.SearchQuery = string.Empty;
        Log($"ORC-271 resources: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private static IEnumerable<T> FindDescendants<T>(DependencyObject root)
        where T : DependencyObject
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T t)
            {
                yield return t;
            }

            foreach (var d in FindDescendants<T>(child))
            {
                yield return d;
            }
        }
    }
}
