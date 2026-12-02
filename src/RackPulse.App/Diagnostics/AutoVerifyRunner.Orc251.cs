using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.App.Views.Sites;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using Windows.System;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-251 · Quitar chinchetas: en el editor se selecciona un rack y una roseta, Supr los saca del plano y Deshacer los
/// devuelve (huella idéntica, la BD demo queda intacta); en el mapa de locales existen los controles de quitar pin y
/// <c>SetSites</c> deja fuera a los locales sin ubicación.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    /// <summary>Ejecuta los checks UI de ORC-251.</summary>
    /// <param name="floorPlanEditorParameter">Parámetro de navegación del editor de plano.</param>
    /// <returns>Tarea.</returns>
    private async Task RunOrc251ChecksAsync(object? floorPlanEditorParameter)
    {
        await UiCheckAsync("ui-orc251-remove-rack", "ORC-251 · Supr quita el rack seleccionado del plano y Deshacer lo devuelve",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, capture => CheckOrc251RemovePinAsync(capture, rack: true));
        await UiCheckAsync("ui-orc251-remove-outlet", "ORC-251 · Supr quita la roseta seleccionada del plano y Deshacer la devuelve",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, capture => CheckOrc251RemovePinAsync(capture, rack: false));
        await UiCheckAsync("ui-orc251-site-pin", "ORC-251 · Mapa de locales: controles de quitar pin y SetSites sin locales sin ubicación",
            PageKeys.Sites, null, 4000, CheckOrc251SitePinAsync);
    }

    private async Task<Dictionary<string, object?>> CheckOrc251RemovePinAsync(Func<Task> capture, bool rack)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            result["pass"] = false;
            return result;
        }

        var page = ctx.Page;
        var commands = App.Services.GetService<ISiteCommandService>();
        var removeButton = page.FindName("RemovePinButton") as Button;
        var panel = page.FindName("PinSelectionPanel") as FrameworkElement;
        var focusHost = page.FindName("PlanFocusHost") as Control;
        result["removeButton"] = removeButton is not null;
        if (commands is null || removeButton is null || panel is null)
        {
            result["reason"] = "Sin comandos SQLite o sin controles de quitar chincheta.";
            result["pass"] = false;
            return result;
        }

        var floorId = ctx.Plan.FloorId;
        var initial = await commands.CaptureFloorPlanSnapshotAsync(floorId);
        if (initial.Failed || initial.Value is null)
        {
            result["reason"] = initial.ErrorMessage;
            result["pass"] = false;
            return result;
        }

        var initialHash = FloorPlanSnapshotHasher.Compute(initial.Value);
        var restoredAtEnd = false;
        try
        {
            page.ViewModel.ClearHistory();
            page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false); // el check de cables deja activa la herramienta Cable
            await PerfSweepButton.NextFrameAsync();
            var rackId = ctx.Plan.Racks.FirstOrDefault()?.RackId;
            var outletId = ctx.Plan.Outlets.FirstOrDefault()?.OutletId;
            if (rack ? rackId is null : outletId is null)
            {
                result["reason"] = "La planta demo no tiene el elemento necesario.";
                result["pass"] = false;
                return result;
            }

            // 1) Seleccionar la chincheta: aparece el bloque «Selección» con el botón de quitar habilitado.
            if (rack)
            {
                page.RackLayer.SelectedRackId = rackId;
            }
            else
            {
                page.BackdropLayer.SelectedOutletId = outletId;
            }

            focusHost?.Focus(FocusState.Programmatic);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            result["panelVisible"] = panel.Visibility == Visibility.Visible;
            result["removeEnabled"] = removeButton.IsEnabled;
            await capture();

            // 2) Supr: la chincheta sale del plano.
            result["guardSuppresses"] = EditorKeyboardGuard.ShouldSuppress(page.XamlRoot);
            result["racksInteractive"] = page.RackLayer.IsInteractive;
            result["racksEditable"] = page.RackLayer.IsEditable;
            result["backdropEditable"] = page.BackdropLayer.IsEditable;
            result["tool"] = page.ViewModel.Tool.ToString();
            var handled = page.SimulateShortcutKey(VirtualKey.Delete);
            result["deleteHandled"] = handled;
            await WaitUntilAsync(() => page.ViewModel.History.CanUndo, 8000);
            await WaitUntilAsync(() => page.ViewModel.Plan is { } p
                && (rack ? p.Racks.All(r => r.RackId != rackId) : p.Outlets.All(o => o.OutletId != outletId)), 8000);
            await PerfSweepButton.NextFrameAsync();
            var plan = page.ViewModel.Plan!;
            var gone = rack ? plan.Racks.All(r => r.RackId != rackId) : plan.Outlets.All(o => o.OutletId != outletId);
            var removed = await commands.CaptureFloorPlanSnapshotAsync(floorId);
            var removedHash = removed.Value is { } r1 ? FloorPlanSnapshotHasher.Compute(r1) : null;
            result["goneFromPlan"] = gone;
            result["panelHiddenAfter"] = panel.Visibility != Visibility.Visible;
            result["removedHash"] = removedHash;

            // 3) Deshacer: la chincheta vuelve y la huella es la original.
            var undo = await page.UndoAsync();
            await PerfSweepButton.NextFrameAsync();
            var after = await commands.CaptureFloorPlanSnapshotAsync(floorId);
            var afterHash = after.Value is { } u1 ? FloorPlanSnapshotHasher.Compute(u1) : null;
            restoredAtEnd = afterHash == initialHash;
            result["undoOutcome"] = undo.Outcome.ToString();
            result["afterUndoHash"] = afterHash;
            result["demoDatabaseIntact"] = restoredAtEnd;

            result["pass"] = result["panelVisible"] is true && result["removeEnabled"] is true && handled && gone
                && removedHash is not null && removedHash != initialHash
                && undo.Outcome == PlanHistoryOutcome.Applied && restoredAtEnd;
        }
        finally
        {
            page.RackLayer.SelectedRackId = null;
            page.BackdropLayer.SelectedOutletId = null;
            if (!restoredAtEnd)
            {
                // Último recurso: la BD demo no debe quedar modificada.
                await page.UndoAsync();
            }
        }

        Log($"ORC-251 {(rack ? "rack" : "outlet")}: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc251SitePinAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        var page = await CurrentPageAsync<SitesMapPage>();
        await WaitUntilAsync(() => !page.ViewModel.IsLoading && page.ViewModel.Sites.Count > 0, 8000);
        await DelayAsync(300);

        var button = page.FindName("RemoveSitePinButton") as Button;
        var flyout = page.Resources["SiteCardActionsFlyout"] as MenuFlyout;
        var menuItem = flyout?.Items.OfType<MenuFlyoutItem>().FirstOrDefault(i => Equals(i.Tag, "remove-pin"));
        result["button"] = button is not null;
        result["menuItem"] = menuItem is not null;

        // SetSites recibe solo locales con ubicación (el filtro es el mismo que usa OnSitesChanged).
        var first = page.ViewModel.Sites.FirstOrDefault()?.Site;
        var excluded = false;
        var included = false;
        if (first is not null)
        {
            var unlocated = first with { Id = new RackPulse.Contracts.SiteId(Guid.NewGuid()), HasLocation = false };
            var pinned = page.PinnedSites(new[] { first, unlocated });
            included = pinned.Any(s => s.Id == first.Id);
            excluded = pinned.All(s => s.Id != unlocated.Id);
        }

        result["locatedIncluded"] = included;
        result["unlocatedExcluded"] = excluded;
        await capture();
        result["pass"] = button is not null && menuItem is not null && included && excluded;
        Log($"ORC-251 site-pin: {JsonSerializer.Serialize(result)}");
        return result;
    }
}
