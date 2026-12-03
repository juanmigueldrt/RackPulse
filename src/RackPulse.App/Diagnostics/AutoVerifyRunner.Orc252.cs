using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media.Imaging;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.App.Views.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Services;
using RackPulse.Core.Canvas;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-252 · Vista y editor de planos unificados: paneles plegables (el lienzo crece y decrece), pestañas de planta,
/// opacidad y contraste del plano (aplicados en vivo y persistidos), cajón «DEVICES &amp; CONNECTIONS» con selección
/// bidireccional, insignia «Saved» y capturas Claro/Oscuro para comparar con la referencia. Todo lo que se toca en la
/// BD demo se restaura al final.
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    private const string Orc252DarkShot = "ui-orc252-floorplan-dark";
    private const string Orc252LightShot = "ui-orc252-floorplan-light";

    /// <summary>Ejecuta los checks UI de ORC-252 (tema Oscuro).</summary>
    /// <param name="floorPlanParameter">Parámetro de navegación del editor (un rack colocado).</param>
    /// <returns>Tarea.</returns>
    private async Task RunOrc252ChecksAsync(object? floorPlanParameter)
    {
        await UiCheckAsync("ui-orc252-panes", "ORC-252 · DEVICE LIBRARY y FLOOR SETTINGS se pliegan y el lienzo crece y decrece",
            PageKeys.FloorPlan, floorPlanParameter, 1500, CheckOrc252PanesAsync);
        await UiCheckAsync("ui-orc252-floor-tabs", "ORC-252 · Las pestañas de planta cambian ViewModel.Plan.FloorId",
            PageKeys.FloorPlan, floorPlanParameter, 1500, CheckOrc252FloorTabsAsync);
        await UiCheckAsync("ui-orc252-appearance", "ORC-252 · Opacidad y contraste del plano: vivo, persistido y real sobre los píxeles",
            PageKeys.FloorPlan, floorPlanParameter, 1500, CheckOrc252AppearanceAsync);
        await UiCheckAsync(Orc252DarkShot, "ORC-252 · Cajón DEVICES & CONNECTIONS con selección bidireccional · Dark",
            PageKeys.FloorPlan, floorPlanParameter, 1500, CheckOrc252DrawerAsync);
    }

    /// <summary>Check del tema Claro: mismo recorrido del cajón y captura para comparar con la referencia.</summary>
    /// <param name="floorPlanParameter">Parámetro de navegación del editor.</param>
    /// <returns>Tarea.</returns>
    private async Task RunOrc252LightAsync(object? floorPlanParameter)
    {
        await UiCheckAsync(Orc252LightShot, "ORC-252 · Cajón DEVICES & CONNECTIONS con selección bidireccional · Light",
            PageKeys.FloorPlan, floorPlanParameter, 1500, CheckOrc252DrawerAsync);
    }

    private static async Task InvokeAsync(Button button, int frames = 3)
    {
        var peer = new ButtonAutomationPeer(button);
        (peer.GetPattern(PatternInterface.Invoke) as IInvokeProvider)?.Invoke();
        for (var i = 0; i < frames; i++)
        {
            await PerfSweepButton.NextFrameAsync();
        }
    }

    private async Task<Dictionary<string, object?>> CheckOrc252PanesAsync(Func<Task> capture)
    {
        _ = capture;
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            result["pass"] = false;
            return result;
        }

        var page = ctx.Page;
        var host = ctx.Host;
        Button? Named(string name) => page.FindName(name) as Button;
        var names = new[]
        {
            "InfoButton", "EditFloorButton", "LayersButton", "ShortcutsButton", "HelpButton", "NewFloorButton", "AddDeviceButton",
            "LibraryRailButton", "SettingsRailButton", "DrawerToggleButton", "UploadPlanButton", "CalibrateScaleButton",
        };
        var missing = names.Where(n => page.FindName(n) is null).ToList();
        result["missingControls"] = missing;

        await PerfSweepButton.NextFrameAsync();
        var w0 = host.ActualWidth;

        // DEVICE LIBRARY: el carril la pliega (el lienzo crece) y de nuevo la despliega (decrece).
        await InvokeAsync(Named("LibraryRailButton")!);
        var w1 = host.ActualWidth;
        var leftClosed = !page.IsLeftPaneOpen;
        await InvokeAsync(Named("LibraryRailButton")!);
        var w2 = host.ActualWidth;
        result["canvasWidths_left"] = $"{w0:0} → {w1:0} → {w2:0}";

        // FLOOR SETTINGS: ídem con el carril derecho.
        await InvokeAsync(Named("SettingsRailButton")!);
        var w3 = host.ActualWidth;
        var rightClosed = !page.IsRightPaneOpen;
        await InvokeAsync(Named("SettingsRailButton")!);

        // Botón neutro de cabecera (junto a «+ Device»): alterna el panel derecho cerrado → abierto → cerrado → abierto.
        var headerToggle = Named("ToggleSettingsPaneButton");
        var toggleSynced = false;
        if (headerToggle is not null)
        {
            await InvokeAsync(headerToggle);
            var closedByHeader = !page.IsRightPaneOpen;
            await InvokeAsync(headerToggle);
            toggleSynced = closedByHeader && page.IsRightPaneOpen;
        }
        var w4 = host.ActualWidth;
        result["canvasWidths_right"] = $"{w0:0} → {w3:0} → {w4:0}";

        // «+ Device»: despliega la biblioteca (si estaba plegada) y enfoca Search.
        page.SetLeftPaneOpen(false);
        await PerfSweepButton.NextFrameAsync();
        await InvokeAsync(Named("AddDeviceButton")!);
        var searchFocused = FocusManager.GetFocusedElement(page.XamlRoot) is TextBox { PlaceholderText.Length: > 0 };

        var expectedLeft = (double)Application.Current.Resources["DsLeftPaneWidth"];
        var expectedRight = (double)Application.Current.Resources["DsRightPaneWidth"];
        result["leftClosed"] = leftClosed;
        result["rightClosed"] = rightClosed;
        result["toggleSynced"] = toggleSynced;
        result["addDeviceOpensLibraryAndFocusesSearch"] = page.IsLeftPaneOpen && searchFocused;

        // Insignia «Saved» reactiva al guardado real.
        page.ViewModel.BeginSaving();
        await PerfSweepButton.NextFrameAsync();
        var savingText = page.SavedBadgeCurrentText;
        page.ViewModel.EndSaving();
        await PerfSweepButton.NextFrameAsync();
        var savedText = page.SavedBadgeCurrentText;
        result["savedBadge"] = $"{savingText} → {savedText}";

        result["pass"] = missing.Count == 0
            && leftClosed && w1 > w0 + (expectedLeft * 0.8) && Math.Abs(w2 - w0) < 3
            && rightClosed && toggleSynced && w3 > w0 + (expectedRight * 0.8) && Math.Abs(w4 - w0) < 3
            && page.IsLeftPaneOpen && searchFocused
            && savingText != savedText && savedText == UiText.Get("FloorPlanEditor_Saved", "Guardado");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc252FloorTabsAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx || App.Services.GetService<ISiteCommandService>() is not { } commands)
        {
            result["pass"] = false;
            return result;
        }

        var page = ctx.Page;
        var original = page.ViewModel.SelectedFloor!;
        FloorId? tempFloor = null;
        try
        {
            if (page.ViewModel.Floors.Count < 2)
            {
                var maxLevel = page.ViewModel.Floors.Max(f => f.Floor.Level);
                var created = await commands.CreateFloorAsync(new FloorDraft(original.Floor.SiteId, "ORC252-tmp", maxLevel + 1, 800, 600, 20));
                if (created.Failed || created.Value is null)
                {
                    result["reason"] = created.ErrorMessage;
                    result["pass"] = false;
                    return result;
                }

                tempFloor = created.Value.Id;
                await page.AutoVerifyReloadAsync(original.Floor.Id);
            }

            var other = page.ViewModel.Floors.First(f => f.Floor.Id != original.Floor.Id);
            result["tabs"] = string.Join(",", page.ViewModel.Floors.Select(f => f.TabText));
            await page.SelectFloorTabAsync(other);
            await WaitUntilAsync(() => page.ViewModel.Plan?.FloorId == other.Floor.Id && !page.ViewModel.IsLoading, 8000);
            await PerfSweepButton.NextFrameAsync();
            var switched = page.ViewModel.Plan?.FloorId == other.Floor.Id && other.IsActive && !original.IsActive;
            result["switchedTo"] = other.TabText;
            result["activeFlags"] = $"{other.IsActive}/{original.IsActive}";
            var tabsAfterSwitch = FloorTabsMatchPlan(page, result, "afterSwitch");
            await capture(); // captura con la otra planta abierta: su pestaña lleva la pastilla

            var back = page.ViewModel.Floors.First(f => f.Floor.Id == original.Floor.Id);
            await page.SelectFloorTabAsync(back);
            await WaitUntilAsync(() => page.ViewModel.Plan?.FloorId == original.Floor.Id && !page.ViewModel.IsLoading, 8000);
            await PerfSweepButton.NextFrameAsync();
            var returned = page.ViewModel.Plan?.FloorId == original.Floor.Id;
            var tabsAfterReturn = FloorTabsMatchPlan(page, result, "afterReturn");
            result["pass"] = switched && returned && tabsAfterSwitch && tabsAfterReturn;
        }
        finally
        {
            if (tempFloor is { } temp)
            {
                await commands.DeleteFloorAsync(temp, force: true);
                await page.AutoVerifyReloadAsync(original.Floor.Id);
            }
        }

        return result;
    }

    /// <summary>
    /// ORC-252: las pestañas de planta muestran todas las plantas del local con texto visible y una sola pastilla de acento,
    /// la de <c>ViewModel.Plan.FloorId</c>.
    /// </summary>
    private static bool FloorTabsMatchPlan(FloorPlanEditorPage page, Dictionary<string, object?> result, string stage)
    {
        var accent = Application.Current.Resources["DsAccentButtonStyle"];
        var tabs = (page.FindName("FloorTabs") as Panel)?.Children.OfType<Button>().ToList() ?? new List<Button>();
        var active = tabs.Where(b => ReferenceEquals(b.Style, accent)).ToList();
        var texts = tabs.Select(b => b.Content as string ?? string.Empty).ToList();
        var allVisible = tabs.All(b => b.Visibility == Visibility.Visible && b.ActualWidth > 0 && b.ActualHeight > 0)
            && texts.All(t => t.Length > 0);
        var expected = page.ViewModel.Floors.Select(f => f.TabText).ToList();
        var planFloor = page.ViewModel.Plan?.FloorId;
        var activeMatches = active.Count == 1 && (active[0].Tag as FloorOption)?.Floor.Id == planFloor
            && ReferenceEquals(page.ActiveFloorTabOption, active[0].Tag);
        // El resto de la cabecera y el lienzo muestran la misma planta que la pastilla.
        var activeText = active.Count == 1 ? active[0].Content as string ?? string.Empty : string.Empty;
        var header = (page.FindName("FloorHeaderText") as TextBlock)?.Text ?? string.Empty;
        var idBox = (page.FindName("FloorIdBox") as TextBox)?.Text ?? string.Empty;
        var canvasFloor = (page.FindName("PlanCanvas") as FloorPlanCanvas)?.CurrentPlan?.FloorId;
        var restMatches = header.EndsWith("/" + activeText, StringComparison.Ordinal) && idBox == activeText && canvasFloor == planFloor;
        result[$"tabs_{stage}"] = string.Join(",", texts);
        result[$"activeTab_{stage}"] = activeText;
        result[$"header_{stage}"] = $"{header} · id={idBox} · canvasMatches={canvasFloor == planFloor}";
        var ok = tabs.Count == expected.Count && texts.SequenceEqual(expected) && allVisible && activeMatches && restMatches;
        result[$"tabsOk_{stage}"] = ok;
        return ok;
    }

    private async Task<Dictionary<string, object?>> CheckOrc252AppearanceAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx
            || App.Services.GetService<ISiteCommandService>() is not { } commands
            || App.Services.GetService<ISiteQueryService>() is not { } query)
        {
            result["pass"] = false;
            return result;
        }

        var page = ctx.Page;
        var canvas = (FloorPlanCanvas)page.FindName("PlanCanvas");
        var floorId = ctx.Plan.FloorId;
        var hadImage = ctx.Plan.PlanImage is not null;
        var tempPng = Path.Combine(Path.GetTempPath(), $"rackpulse-orc252-{Guid.NewGuid():N}.png");
        try
        {
            // Sin plano de fondo: opacidad / contraste siguen visibles pero deshabilitados, con la pista debajo.
            var noImageLayoutOk = true;
            if (!hadImage)
            {
                var row = (FrameworkElement)page.FindName("AppearanceRow");
                var hint = (TextBlock)page.FindName("AppearanceHintText");
                noImageLayoutOk = row.Visibility == Visibility.Visible
                    && !((NumberBox)page.FindName("PlanOpacityBox")).IsEnabled
                    && !((NumberBox)page.FindName("PlanContrastBox")).IsEnabled
                    && hint.Visibility == Visibility.Visible && hint.Text.Length > 0;
            }

            result["noImageLayoutOk"] = noImageLayoutOk;
            if (!hadImage)
            {
                await WriteGradientPngAsync(tempPng);
                var set = await commands.UpdateFloorPlanAsync(floorId, new FloorPlanImageDraft(tempPng, "orc252.png", "image/png"));
                if (set.Failed)
                {
                    result["reason"] = set.ErrorMessage;
                    result["pass"] = false;
                    return result;
                }

                await page.AutoVerifyReloadAsync(floorId);
            }

            await WaitUntilAsync(() => canvas.HasPlanImage, 8000);
            var opacityBox = (NumberBox)page.FindName("PlanOpacityBox");
            var contrastBox = (NumberBox)page.FindName("PlanContrastBox");
            result["hasPlanImage"] = canvas.HasPlanImage;

            // 1) Vivo: opacidad 50 % y contraste 150 % se aplican de inmediato (contraste = WriteableBitmap con píxeles procesados).
            opacityBox.Value = 50;
            contrastBox.Value = 150;
            var processed = await WaitUntilAsync(() => canvas.PlanImageSource is WriteableBitmap && Math.Abs(canvas.PlanImageContrast - 1.5) < 0.001, 10000);
            var opacityLive = Math.Abs(canvas.PlanImageOpacity - 0.5) < 0.001;
            var pixelOk = !hadImage ? PixelsMatch(canvas.PlanImageSource as WriteableBitmap, 32, 224) : processed;
            result["liveOpacity"] = canvas.PlanImageOpacity;
            result["liveContrast"] = canvas.PlanImageContrast;
            result["contrastSourceIsWriteableBitmap"] = processed;
            result["pixelsProcessed"] = pixelOk;
            await PerfSweepButton.NextFrameAsync();
            var tabsOk = FloorTabsMatchPlan(page, result, "appearance");
            var enabledWithImage = ((NumberBox)page.FindName("PlanOpacityBox")).IsEnabled && ((NumberBox)page.FindName("PlanContrastBox")).IsEnabled;
            result["appearanceEnabledWithImage"] = enabledWithImage;
            await capture();

            // 2) Persistido: se guarda tras el debounce (aquí se fuerza) y se relee de la BD.
            await page.FlushAppearanceAsync();
            var stored = await query.GetFloorPlanAsync(floorId);
            var persisted = stored is not null
                && Math.Abs((stored.PlanOpacity ?? -1) - 0.5) < 0.001
                && Math.Abs((stored.PlanContrast ?? -1) - 1.5) < 0.001;
            result["persisted"] = persisted;

            // 3) Tras recargar la página (otra instancia) las cajas muestran lo guardado.
            _navigation.NavigateTo(PageKeys.Racks);
            await DelayAsync(800);
            _navigation.NavigateTo(PageKeys.FloorPlan, floorId);
            var reopened = await CurrentPageAsync<FloorPlanEditorPage>();
            await WaitUntilAsync(() => !reopened.ViewModel.IsLoading && reopened.ViewModel.Plan?.FloorId == floorId, 8000);
            await PerfSweepButton.NextFrameAsync();
            var reOpacity = ((NumberBox)reopened.FindName("PlanOpacityBox")).Value;
            var reContrast = ((NumberBox)reopened.FindName("PlanContrastBox")).Value;
            var reloaded = Math.Abs(reOpacity - 50) < 0.5 && Math.Abs(reContrast - 150) < 0.5;
            result["afterReload"] = $"{reOpacity}% / {reContrast}%";

            // 4) Contraste 100 %: vuelve al BitmapImage directo.
            var reCanvas = (FloorPlanCanvas)reopened.FindName("PlanCanvas");
            await reCanvas.SetPlanImageContrastAsync(1.0);
            var direct = reCanvas.PlanImageSource is BitmapImage;
            result["contrast100UsesBitmapImage"] = direct;

            result["pass"] = opacityLive && processed && pixelOk && persisted && reloaded && direct && noImageLayoutOk && tabsOk && enabledWithImage;
        }
        finally
        {
            // Restaurar la BD demo: apariencia por defecto y, si se puso, quitar el plano temporal.
            await commands.SetFloorPlanAppearanceAsync(floorId, null, null);
            if (!hadImage)
            {
                await commands.UpdateFloorPlanAsync(floorId, null);
            }

            result["demoDatabaseRestored"] = true;
            try
            {
                if (File.Exists(tempPng))
                {
                    File.Delete(tempPng);
                }
            }
            catch (IOException)
            {
                // El archivo temporal puede seguir abierto un instante; no afecta a la BD.
            }
        }

        return result;
    }

    private static bool PixelsMatch(WriteableBitmap? bitmap, int expectedFirst, int expectedLast)
    {
        if (bitmap is null)
        {
            return false;
        }

        var bytes = bitmap.PixelBuffer.ToArray();
        var width = bitmap.PixelWidth;
        var first = bytes[0];
        var last = bytes[((width - 1) * 4)];
        return Math.Abs(first - expectedFirst) <= 2 && Math.Abs(last - expectedLast) <= 2;
    }

    /// <summary>Degradado horizontal de gris (64..192) con alfa opaco, para comprobar el contraste píxel a píxel.</summary>
    private static async Task WriteGradientPngAsync(string path)
    {
        const int w = 96, h = 64;
        var pixels = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = ((y * w) + x) * 4;
                var v = (byte)(64 + (x * 128 / (w - 1)));
                pixels[i] = pixels[i + 1] = pixels[i + 2] = v;
                pixels[i + 3] = 255;
            }
        }

        using var stream = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, w, h, 96, 96, pixels);
        await encoder.FlushAsync();
        stream.Seek(0);
        var bytes = new byte[stream.Size];
        await stream.ReadAsync(bytes.AsBuffer(), (uint)stream.Size, InputStreamOptions.None);
        await File.WriteAllBytesAsync(path, bytes);
    }

    private async Task<Dictionary<string, object?>> CheckOrc252DrawerAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            result["pass"] = false;
            return result;
        }

        var page = ctx.Page;
        var host = ctx.Host;
        var plan = ctx.Plan;
        var devices = (ListView)page.FindName("DrawerDevicesList");
        var connections = (ListView)page.FindName("CableList");
        var content = (FrameworkElement)page.FindName("DrawerContent");
        var rackId = plan.Racks.FirstOrDefault()?.RackId;
        var outletId = plan.Outlets.FirstOrDefault()?.OutletId;
        if (rackId is null || outletId is null)
        {
            result["reason"] = "La planta demo no tiene racks y rosetas colocados.";
            result["pass"] = false;
            return result;
        }

        try
        {
            page.HandleShortcut(EditorShortcut.SelectTool, isRepeat: false);
            page.RackLayer.SelectedRackId = null;
            page.BackdropLayer.SelectedOutletId = null;

            // Expandir el cajón con el botón (UI real) y comprobar que lista lo mismo que ViewModel.Plan.
            await InvokeAsync((Button)page.FindName("DrawerToggleButton")!);
            var opened = page.IsDrawerOpen && content.Visibility == Visibility.Visible && content.ActualHeight > 0;
            var expectedHeight = (double)Application.Current.Resources["DsBottomDrawerHeight"];
            result["drawerOpen"] = opened;
            result["drawerHeight"] = content.ActualHeight;
            var listsPlan = page.ViewModel.Equipment.Count == plan.Racks.Count + plan.Outlets.Count && devices.Items.Count == page.ViewModel.Equipment.Count;
            result["devicesListed"] = $"{devices.Items.Count}/{plan.Racks.Count + plan.Outlets.Count}";

            // Fila → lienzo: selecciona la chincheta del rack y centra la vista.
            var rackRow = page.ViewModel.Equipment.First(i => i.RackId == rackId);
            devices.SelectedItem = rackRow;
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            var rackSelected = page.RackLayer.SelectedRackId == rackId;
            var rackPos = plan.Racks.First(r => r.RackId == rackId).Position;
            var screen = host.WorldToScreen(rackPos.X, rackPos.Y);
            var centerDrift = Math.Sqrt(Math.Pow(screen.X - (host.ActualWidth / 2), 2) + Math.Pow(screen.Y - (host.ActualHeight / 2), 2));
            result["rackRowSelectsPin"] = rackSelected;
            result["centerDriftPx"] = Math.Round(centerDrift, 1);

            // Lienzo → fila: seleccionar una roseta resalta su fila (y deselecciona el rack: exclusivo).
            page.BackdropLayer.SelectedOutletId = outletId;
            await PerfSweepButton.NextFrameAsync();
            var outletRowSelected = devices.SelectedItem is PlanEquipmentItem { OutletId: { } oid } && oid == outletId;
            var exclusive = page.RackLayer.SelectedRackId is null;
            result["canvasSelectsRow"] = outletRowSelected;
            result["exclusiveSelection"] = exclusive;

            // Rack elegido en el lienzo → su fila.
            page.RackLayer.SelectedRackId = rackId;
            await PerfSweepButton.NextFrameAsync();
            var rackRowSelected = devices.SelectedItem is PlanEquipmentItem { RackId: { } rid } && rid == rackId;
            result["canvasRackSelectsRow"] = rackRowSelected;

            // Conexiones: la lista sincroniza con ViewModel.Plan y sus filas seleccionan el cable.
            page.SetDrawerTab(connections: true);
            await PerfSweepButton.NextFrameAsync();
            var cablesMatch = connections.Items.Count == page.ViewModel.Cables.Count && page.ViewModel.Cables.Count == plan.CableRuns.Count;
            var cableSelected = true;
            if (page.ViewModel.Cables.Count > 0)
            {
                connections.SelectedItem = page.ViewModel.Cables[0];
                await PerfSweepButton.NextFrameAsync();
                cableSelected = page.ViewModel.SelectedCable == page.ViewModel.Cables[0];
            }

            result["connectionsListed"] = $"{connections.Items.Count}/{plan.CableRuns.Count}";
            result["cableRowSelects"] = cableSelected;

            // Captura: dispositivos con el rack elegido (bloque «Selección» visible) y el cajón abierto.
            page.SetDrawerTab(connections: false);
            page.RackLayer.SelectedRackId = rackId;
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            await capture();

            result["pass"] = opened && Math.Abs(content.ActualHeight - expectedHeight) < 2 && listsPlan && rackSelected && centerDrift <= 12
                && outletRowSelected && exclusive && rackRowSelected && cablesMatch && cableSelected;
        }
        finally
        {
            page.RackLayer.SelectedRackId = null;
            page.BackdropLayer.SelectedOutletId = null;
            page.SetDrawerOpen(false);
            page.SetDrawerTab(connections: false);
        }

        return result;
    }
}
