using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using RackPulse.App.Controls.Chassis;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Controls.Ports;
using RackPulse.App.Controls.Rack;
using RackPulse.App.Services;
using RackPulse.App.ViewModels;
using RackPulse.App.Views;
using RackPulse.App.Views.Sites;
using RackPulse.App.Views.Users;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Canvas;
using Windows.Graphics;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// Verificación automática de M2-11 (ORC-173) sobre el <c>.exe</c> real. Solo se activa si
/// <c>RACKPULSE_PERF=1</c> y <c>RACKPULSE_AUTO_VERIFY=1</c> están definidas al arrancar; sin ellas la
/// app arranca exactamente igual que siempre (<see cref="IsRequested"/> es falso y nada se engancha).
/// </summary>
/// <remarks>
/// <para>Secuencia: (1) medición de <c>RACK-PERF-42U</c> — apertura en frío + 10 en caliente, barrido de
/// hover en Dark, cambio a Light con el rack abierto, barrido en Light y 10 aperturas en caliente en Light —;
/// (2) recorrido de todas las vistas en Dark y de las vistas clave en Light con captura PNG de la ventana
/// real (<c>PrintWindow</c> con <c>PW_RENDERFULLCONTENT</c>, que incluye WebView2 y el <c>Popup</c> del
/// tooltip; si devuelve negro se usa <see cref="RenderTargetBitmap"/>); (3) CSV por tema con
/// <see cref="PerfReport"/>, JSON de resultados y registro; (4) <see cref="Application.Exit"/>.</para>
/// <para>Rutas: capturas en <c>RACKPULSE_CAPTURE_DIR</c>; JSON y registro en su carpeta padre
/// (o en <c>RACKPULSE_REPORT_DIR</c>). Usa solo contratos y servicios de la app, nunca el mock.</para>
/// </remarks>
internal sealed partial class AutoVerifyRunner
{
    private static readonly int WarmOpens = int.TryParse(Environment.GetEnvironmentVariable("RACKPULSE_WARM_OPENS"), out var n) ? n : 10;
    // Tamaño lógico de la ventana: 1440×900 por defecto; RACKPULSE_WINDOW_SIZE=1280x800 comprueba la maqueta compacta (ORC-206).
    private static readonly (int Width, int Height) TargetSize = ParseWindowSize(Environment.GetEnvironmentVariable("RACKPULSE_WINDOW_SIZE"));
    private static int TargetWidth => TargetSize.Width;
    private static int TargetHeight => TargetSize.Height;

    private static (int Width, int Height) ParseWindowSize(string? value)
    {
        var parts = value?.Split('x', 'X');
        return parts is { Length: 2 }
            && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var w)
            && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var h)
            && w >= 800 && h >= 600
                ? (w, h)
                : (1440, 900);
    }

    private readonly Window _window;
    private readonly INavigationService _navigation;
    private readonly IThemeService _theme;
    private readonly IRackQueryService _racks;
    private readonly ISiteQueryService _sites;
    private readonly string _captureDir;
    private readonly string _reportDir;
    private readonly StringBuilder _log = new();
    private readonly Dictionary<string, object?> _results = new(StringComparer.Ordinal);
    private readonly List<Dictionary<string, object?>> _pages = new();
    private readonly List<Dictionary<string, object?>> _uiChecks = new();
    private readonly List<string> _errors = new();
    private Frame? _frame;

    private AutoVerifyRunner(Window window)
    {
        _window = window;
        _navigation = App.Services.GetRequiredService<INavigationService>();
        _theme = App.Services.GetRequiredService<IThemeService>();
        _racks = App.Services.GetRequiredService<IRackQueryService>();
        _sites = App.Services.GetRequiredService<ISiteQueryService>();

        var capture = Environment.GetEnvironmentVariable("RACKPULSE_CAPTURE_DIR");
        _captureDir = string.IsNullOrWhiteSpace(capture) ? Path.Combine(PerfReport.PerfDirectory, "screenshots") : capture;
        var report = Environment.GetEnvironmentVariable("RACKPULSE_REPORT_DIR");
        _reportDir = !string.IsNullOrWhiteSpace(report)
            ? report
            : Directory.GetParent(Path.GetFullPath(_captureDir))?.FullName ?? PerfReport.PerfDirectory;
    }

    /// <summary>Indica si se pidió la verificación automática (<c>RACKPULSE_PERF=1</c> y <c>RACKPULSE_AUTO_VERIFY=1</c>).</summary>
    public static bool IsRequested =>
        PerfProbe.IsEnabled
        && string.Equals(Environment.GetEnvironmentVariable("RACKPULSE_AUTO_VERIFY"), "1", StringComparison.Ordinal);

    /// <summary>Errores no controlados capturados durante la ejecución (los registra <c>App</c>).</summary>
    public static List<string> UnhandledErrors { get; } = new();

    /// <summary>Lanza la verificación en el hilo de UI y cierra la app al terminar.</summary>
    public static void Start(Window window)
    {
        var runner = new AutoVerifyRunner(window);
        window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            try
            {
                await runner.RunAsync();
            }
            catch (Exception ex)
            {
                runner.Error($"Fallo general: {ex}");
            }
            finally
            {
                runner.Flush();
                Application.Current.Exit();
            }
        });
    }

    private async Task RunAsync()
    {
        Directory.CreateDirectory(_captureDir);
        Directory.CreateDirectory(_reportDir);
        File.Delete(LogPath);
        Log($"AutoVerify start {DateTime.Now:O} · captura={_captureDir} · informe={_reportDir}");

        await WaitUntilAsync(() => _window.Content is FrameworkElement { IsLoaded: true, XamlRoot: not null }, 15000);
        var root = ((FrameworkElement)_window.Content).XamlRoot!;
        ResizeWindow(root.RasterizationScale);
        await DelayAsync(800);

        _frame = FindDescendant<Frame>(_window.Content, f => f.Name == "ContentFrame");
        if (_frame is null)
        {
            throw new InvalidOperationException("No se encontró ContentFrame en el shell.");
        }

        _results["environment"] = new Dictionary<string, object?>
        {
            ["os"] = Environment.OSVersion.VersionString,
            ["processorCount"] = Environment.ProcessorCount,
            ["cpu"] = ReadCpuName(),
            ["rasterizationScale"] = root.RasterizationScale,
            ["clientSizePx"] = $"{_window.AppWindow.ClientSize.Width}x{_window.AppWindow.ClientSize.Height}",
            ["logicalSize"] = $"{root.Size.Width:0}x{root.Size.Height:0}",
            ["debuggerAttached"] = System.Diagnostics.Debugger.IsAttached,
#if DEBUG
            ["configuration"] = "Debug",
#else
            ["configuration"] = "Release",
#endif
            ["processArchitecture"] = RuntimeInformation.ProcessArchitecture.ToString(),
            ["framework"] = RuntimeInformation.FrameworkDescription,
        };

        var summaries = await _racks.GetRacksAsync();
        var perf = summaries.FirstOrDefault(r => r.Name == "RACK-PERF-42U");
        var cpd = summaries.FirstOrDefault(r => r.Name == "RACK-CPD-01");
        var p1 = summaries.FirstOrDefault(r => r.Name == "RACK-P1-01");
        Log($"Racks: {string.Join(", ", summaries.Select(s => $"{s.Name}({s.HeightU}U,{s.TotalPorts}p)"))}");

        _theme.SetTheme(ElementTheme.Dark);
        await DelayAsync(300);

        if (perf is not null)
        {
            await MeasurePerfRackAsync(perf);
        }
        else
        {
            Error("No existe RACK-PERF-42U (¿RACKPULSE_PERF=1?).");
        }

        if (Environment.GetEnvironmentVariable("RACKPULSE_SKIP_TOUR") != "1")
        {
            await CaptureTourAsync(cpd, p1, perf);
        }

        _theme.SetTheme(ElementTheme.Dark);

        // OPT-B0 (ORC-240): mediciones de línea base (no añade páginas ni checks UI; no persiste nada).
        await DelayAsync(300);
        await RunOptBProbesAsync((object?)cpd?.Id);
        _results["pages"] = _pages;
        _results["uiChecks"] = _uiChecks;
        Log($"Páginas OK: {_pages.Count(p => Equals(p.GetValueOrDefault("ok"), true))}/{_pages.Count} · checks UI (ORC-230/231/232) OK: {_uiChecks.Count(p => Equals(p.GetValueOrDefault("ok"), true))}/{_uiChecks.Count}");
        Log("AutoVerify end");
    }

    // ===================== 1. Medición RACK-PERF-42U =====================

    private async Task MeasurePerfRackAsync(RackSummaryDto perf)
    {
        var detail = await _racks.GetRackAsync(perf.Id) ?? throw new InvalidOperationException("RACK-PERF-42U sin detalle.");
        var portCount = detail.Devices.Sum(d => d.Ports.Count);
        _results["perfRack"] = new Dictionary<string, object?>
        {
            ["name"] = detail.Name,
            ["heightU"] = detail.HeightU,
            ["devices"] = detail.Devices.Count,
            ["ports"] = portCount,
        };
        Log($"RACK-PERF-42U: {detail.Devices.Count} equipos, {portCount} puertos");

        // --- Dark: apertura en frío + 10 en caliente ---
        PerfProbe.Reset();
        var cold = await OpenRackAsync(perf.Id);
        Log(string.Create(CultureInfo.InvariantCulture, $"Dark cold rack.load = {cold:0.00} ms"));
        for (var i = 0; i < WarmOpens; i++)
        {
            await OpenListAsync();
            var warm = await OpenRackAsync(perf.Id);
            Log(string.Create(CultureInfo.InvariantCulture, $"Dark warm #{i + 1} rack.load = {warm:0.00} ms"));
        }

        var darkLoads = PerfProbe.SnapshotSamples();
        var page = await CurrentPageAsync<RackDetailPage>();
        await DelayAsync(500);

        // --- Dark: barrido de hover ---
        PerfProbe.Reset();
        using (PerfSweepButton.HoldFrameClock())
        {
            var f0 = PerfSweepButton.FramesRendered;
            await DelayAsync(1000);
            var fps = PerfSweepButton.FramesRendered - f0;
            _results["idleRenderingPerSecond"] = fps;
            Log($"Reloj de fotogramas en reposo: {fps} Rendering/s");
        }

        Log("Barrido Dark…");
        var darkSweep = await PerfSweepButton.RunSweepAsync(page.Canvas, detail, Log, tracePanelPort: () => page.TracePanelPortId);
        Log($"Barrido Dark: {darkSweep}");
        var darkHover = PerfProbe.SnapshotSamples();
        var darkLinkDown = CheckLinkDown(page.Canvas, ElementTheme.Dark);
        _results["hitTesting"] = CheckHitTesting(page.Canvas, detail);
        _results["realPointerHover"] = await CheckRealPointerHoverAsync(page, detail);
        await DelayAsync(300);
        await CaptureAsync("perf-42u-dark", "RACK-PERF-42U (1.616 puertos) · Dark", async () => await HoverForCaptureAsync(page, detail, "SW-PERF-01", 3));

        // --- Cambio a Light con el rack abierto (sin recargar) ---
        PerfProbe.Reset();
        _theme.SetTheme(ElementTheme.Light);
        await DelayAsync(600);
        var samePage = ReferenceEquals(_frame!.Content, page);
        var reloads = PerfProbe.SnapshotSamples().TryGetValue("rack.load", out var rl) ? rl.Count : 0;
        var themeSamples = PerfProbe.SnapshotSamples().TryGetValue("chassis.theme", out var ts) ? ts : Array.Empty<double>();
        var themeTotal = themeSamples.Sum();
        var themeMax = themeSamples.Count > 0 ? themeSamples.Max() : 0;
        _results["chassisThemeSwitch"] = new Dictionary<string, object?>
        {
            ["chassis"] = themeSamples.Count,
            ["totalMs"] = Math.Round(themeTotal, 3),
            ["maxPerChassisMs"] = Math.Round(themeMax, 3),
        };
        Log($"Cambio de tema en chasis: {themeSamples.Count} chasis, total {themeTotal:0.000} ms, máx {themeMax:0.000} ms por chasis");
        var shellLabel = App.Services.GetRequiredService<ShellViewModel>().ThemeLabel;
        var lightLinkDown = CheckLinkDown(page.Canvas, ElementTheme.Light);
        Log($"Light con rack abierto: misma página={samePage}, recargas={reloads}, canvas.ActualTheme={page.Canvas.ActualTheme}, etiqueta sidebar='{shellLabel}'");

        PerfProbe.Reset();
        Log("Barrido Light…");
        var lightSweep = await PerfSweepButton.RunSweepAsync(page.Canvas, detail, Log, tracePanelPort: () => page.TracePanelPortId);
        Log($"Barrido Light: {lightSweep}");
        var lightHover = PerfProbe.SnapshotSamples();
        await CaptureAsync("perf-42u-light", "RACK-PERF-42U (1.616 puertos) · Light", async () => await HoverForCaptureAsync(page, detail, "SW-PERF-01", 3));

        // --- Light: 10 aperturas en caliente ---
        PerfProbe.Reset();
        for (var i = 0; i < WarmOpens; i++)
        {
            await OpenListAsync();
            await OpenRackAsync(perf.Id);
        }

        var lightLoads = PerfProbe.SnapshotSamples();
        _theme.SetTheme(ElementTheme.Dark);
        await DelayAsync(300);

        var darkAll = Merge(darkLoads, darkHover);
        var lightAll = Merge(lightLoads, lightHover);
        var darkCsv = PerfReport.ExportCsv("dark", darkAll);
        var lightCsv = PerfReport.ExportCsv("light", lightAll);
        Log("Dark:\n" + PerfReport.Format(PerfReport.Summarize(darkAll)));
        Log("Light:\n" + PerfReport.Format(PerfReport.Summarize(lightAll)));
        Log($"CSV: {darkCsv} · {lightCsv}");

        // Copia de los CSV junto al informe (docs/perf) para que viajen con el repositorio.
        TryCopy(darkCsv, Path.Combine(_reportDir, "M2-11-perf-dark.csv"));
        TryCopy(lightCsv, Path.Combine(_reportDir, "M2-11-perf-light.csv"));

        _results["dark"] = BuildThemeResult(darkLoads, darkHover, darkSweep, darkLinkDown, cold, darkCsv);
        _results["light"] = BuildThemeResult(lightLoads, lightHover, lightSweep, lightLinkDown, null, lightCsv);
        _results["themeSwitchWithRackOpen"] = new Dictionary<string, object?>
        {
            ["samePageInstance"] = samePage,
            ["rackReloads"] = reloads,
            ["canvasActualTheme"] = page.Canvas.ActualTheme.ToString(),
            ["sidebarThemeLabel"] = shellLabel,
            ["sidebarLabelInSync"] = shellLabel == "Tema oscuro",
        };
    }

    private static Dictionary<string, object?> BuildThemeResult(
        IReadOnlyDictionary<string, IReadOnlyList<double>> loads,
        IReadOnlyDictionary<string, IReadOnlyList<double>> hover,
        PerfSweepResult sweep,
        Dictionary<string, object?> linkDown,
        double? cold,
        string csv)
    {
        var metrics = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var s in PerfReport.Summarize(Merge(loads, hover)))
        {
            if (s.Metric.StartsWith(PerfProbe.MarkPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            metrics[s.Metric] = new Dictionary<string, object?>
            {
                ["count"] = s.Count,
                ["min"] = Math.Round(s.Min, 3),
                ["p50"] = Math.Round(s.P50, 3),
                ["p95"] = Math.Round(s.P95, 3),
                ["max"] = Math.Round(s.Max, 3),
                ["mean"] = Math.Round(s.Mean, 3),
            };
        }

        var rackLoad = loads.TryGetValue("rack.load", out var l) ? l : Array.Empty<double>();
        var warm = cold is null ? rackLoad : rackLoad.Skip(1).ToArray();
        var warmSummary = PerfReport.Summarize("rack.load.warm", warm);
        var frame = hover.TryGetValue("hover.frame", out var hf) ? PerfReport.Summarize("hover.frame", hf) : null;
        var handler = hover.TryGetValue("hover.handler", out var hh) ? PerfReport.Summarize("hover.handler", hh) : null;

        return new Dictionary<string, object?>
        {
            ["metrics"] = metrics,
            ["rackLoadCold"] = cold is null ? null : Math.Round(cold.Value, 3),
            ["rackLoadWarm"] = new Dictionary<string, object?>
            {
                ["count"] = warmSummary.Count,
                ["p50"] = Math.Round(warmSummary.P50, 3),
                ["max"] = Math.Round(warmSummary.Max, 3),
            },
            ["loadPass"] = rackLoad.Count > 0 && rackLoad.All(v => v < PerfReport.LoadThresholdMs),
            ["hoverFramePass"] = frame is not null && frame.P95 < PerfReport.HoverP95ThresholdMs,
            ["hoverHandlerPass"] = handler is not null && handler.P95 < PerfReport.HoverP95ThresholdMs,
            ["sweep"] = new Dictionary<string, object?>
            {
                ["portsSwept"] = sweep.PortsSwept,
                ["maxOpenPopups"] = sweep.MaxOpenPopups,
                ["framesWithoutPopup"] = sweep.FramesWithoutPopup,
                ["partnerChecks"] = sweep.PartnerChecks,
                ["partnerHighlightMisses"] = sweep.PartnerHighlightMisses,
                ["tracePanelChecks"] = sweep.TracePanelChecks,
                ["tracePanelMisses"] = sweep.TracePanelMisses,
                ["elapsedMs"] = Math.Round(sweep.Elapsed.TotalMilliseconds, 1),
                ["frameWaitTimeouts"] = sweep.FrameTimeouts,
            },
            ["linkDown"] = linkDown,
            ["csv"] = csv,
        };
    }

    private async Task<double> OpenRackAsync(RackId id)
    {
        var before = Count("rack.load");
        Log($"→ RackDetail (muestras previas {before})");
        var wall = PerfProbe.Begin("rack.open.wall");
        if (!_navigation.NavigateTo(PageKeys.RackDetail, id))
        {
            Error("NavigateTo(RackDetail) devolvió false.");
            return double.NaN;
        }

        var ok = await WaitUntilAsync(() => Count("rack.load") > before, 15000);
        if (!ok)
        {
            Error("rack.load no se cerró en 15 s.");
            return double.NaN;
        }

        var samples = PerfProbe.SnapshotSamples()["rack.load"];

        // rack.open.wall (informativa): de NavigateTo hasta el primer fotograma DESPUÉS del layout inicial.
        // rack.load cierra en el Rendering que precede al primer pase de layout/render del lienzo.
        using (PerfSweepButton.HoldFrameClock())
        {
            await PerfSweepButton.NextFrameAsync(5000);
            await PerfSweepButton.NextFrameAsync(5000);
        }

        PerfProbe.End("rack.open.wall", wall);
        await DelayAsync(150);
        return samples[^1];
    }

    private async Task OpenListAsync()
    {
        Log("→ Racks");
        _navigation.NavigateTo(PageKeys.Racks);
        await WaitUntilAsync(() => _frame?.Content is RacksPage { IsLoaded: true }, 5000);
        await DelayAsync(200);
    }

    private static int Count(string metric) =>
        PerfProbe.SnapshotSamples().TryGetValue(metric, out var values) ? values.Count : 0;

    private static IReadOnlyDictionary<string, IReadOnlyList<double>> Merge(
        IReadOnlyDictionary<string, IReadOnlyList<double>> a,
        IReadOnlyDictionary<string, IReadOnlyList<double>> b)
    {
        var merged = new Dictionary<string, IReadOnlyList<double>>(StringComparer.Ordinal);
        foreach (var source in new[] { a, b })
        {
            foreach (var (metric, values) in source)
            {
                merged[metric] = merged.TryGetValue(metric, out var existing) ? existing.Concat(values).ToArray() : values;
            }
        }

        return merged;
    }

    private Dictionary<string, object?> CheckLinkDown(RackCanvas canvas, ElementTheme theme)
    {
        // Valores de ADR-002 §2 (RpLinkDownColor): Dark 255,92,92 · Light 217,54,54 (sin literales hex en C#).
        var expected = ToHex(theme == ElementTheme.Light
            ? Windows.UI.Color.FromArgb(255, 217, 54, 54)
            : Windows.UI.Color.FromArgb(255, 255, 92, 92));
        var key = theme == ElementTheme.Light ? "Light" : "Default";
        var resource = FindThemeColor(Application.Current.Resources, key, "RpLinkDownColor");
        var palette = PortBrushPalette.Resolve(canvas);
        var paletteColor = palette.LinkDown is SolidColorBrush brush ? ToHex(brush.Color) : null;
        var result = new Dictionary<string, object?>
        {
            ["expected"] = expected,
            ["resource"] = resource is { } c ? ToHex(c) : null,
            ["paletteResolved"] = paletteColor,
            ["paletteTheme"] = palette.Theme.ToString(),
        };
        result["pass"] = Equals(result["resource"], expected) && Equals(paletteColor, expected);
        Log($"RpLinkDown {theme}: {string.Join(", ", result.Select(p => $"{p.Key}={p.Value}"))}");
        return result;
    }

    private static string ToHex(Windows.UI.Color c) => $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";

    private static Windows.UI.Color? FindThemeColor(ResourceDictionary dictionary, string themeKey, string colorKey)
    {
        if (dictionary.ThemeDictionaries.TryGetValue(themeKey, out var theme)
            && theme is ResourceDictionary themeDictionary
            && themeDictionary.TryGetValue(colorKey, out var value)
            && value is Windows.UI.Color color)
        {
            return color;
        }

        foreach (var merged in dictionary.MergedDictionaries)
        {
            if (FindThemeColor(merged, themeKey, colorKey) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    // ===================== 2. Recorrido y capturas =====================

    private async Task CaptureTourAsync(RackSummaryDto? cpd, RackSummaryDto? p1, RackSummaryDto? perf)
    {
        var sites = await _sites.GetSitesAsync();
        var site = sites.FirstOrDefault();
        var cpdDetail = cpd is null ? null : await _racks.GetRackAsync(cpd.Id);

        _theme.SetTheme(ElementTheme.Dark);
        await DelayAsync(300);

        await VisitAsync("dark-01-racks", "Racks", PageKeys.Racks, null, 1200);
        if (cpd is not null && cpdDetail is not null)
        {
            await VisitAsync("dark-rack-detail-3col", "Detalle RACK-CPD-01 (42U) · 3 columnas con Traza física fijada", PageKeys.RackDetail, cpd.Id, 1200,
                async () => await HoverForCaptureAsync(await CurrentPageAsync<RackDetailPage>(), cpdDetail, "SW-Core-01", 14, pin: true));
            await UiCheckAsync("ui-trace-poe", "ORC-232 · Traza física fijada con píldora PoE (rayo 10 px) en modo embebido", PageKeys.RackDetail, cpd.Id, 1200,
                _ => CheckTracePoeAsync(cpdDetail));
        }

        if (p1 is not null)
        {
            await VisitAsync("dark-03-rack-detail-24u-p101", "Detalle RACK-P1-01 (24U)", PageKeys.RackDetail, p1.Id, 1200);
        }

        await VisitAsync("dark-04-tooltip-gallery", "Galería de tooltips: 8 casos del mock", PageKeys.TooltipGallery, null, 800, CheckGalleryAsync);
        await VisitAsync("dark-05-outlets", "Rosetas", PageKeys.Outlets, null, 1200);
        await VisitAsync("dark-06-endpoints", "Equipos finales", PageKeys.Endpoints, null, 1200);
        // ORC-270: barra de selección en lote (selecciona todo → captura → limpia).
        await UiCheckAsync("ui-orc270-batch-bar", "ORC-270 · Barra de selección en lote (Rosetas)", PageKeys.Outlets, null, 800,
            async capture =>
            {
                var page = await CurrentPageAsync<OutletsPage>();
                await WaitUntilAsync(() => !page.ViewModel.IsLoading, 5000);
                page.ViewModel.SelectAll();
                await DelayAsync(300);
                var has = page.ViewModel.HasSelection;
                var text = page.ViewModel.SelectionCountText;
                await capture();
                page.ViewModel.ClearSelection();
                return new Dictionary<string, object?>
                {
                    ["pass"] = has && !string.IsNullOrEmpty(text),
                    ["hasSelection"] = has,
                    ["selectionText"] = text,
                };
            });
        await VisitAsync("dark-07-sites-map", "Locales · mapa (WebView2)", PageKeys.Sites, null, 6000);
        // UX · ORC-235: OSM Raster por defecto, «Conectar otro mapa» y ajuste del pin (sin persistir).
        await RunOrc235ChecksAsync();
        await VisitAsync("dark-08-floor-plan", "Plano de planta", PageKeys.FloorPlan, site?.Id, 1500);
        await VisitAsync("dark-09-floor-plan-editor-utp", "Editor de plano con cables UTP en L", PageKeys.FloorPlanEditor, (object?)cpd?.Id, 1500, CheckFloorPlanEditorAsync);
        await UiCheckAsync("ui-floorplan-infinite", "ORC-230B / ORC-231 · Editor de plano: lienzo infinito + Editar/Borrar sala", PageKeys.FloorPlanEditor, (object?)cpd?.Id, 1500,
            _ => CheckFloorPlanInfiniteAsync<FloorPlanEditorPage>(checkInvariant: true));
        // ORC-252: la vista de plano es ahora el editor unificado (se abre con un SiteId).
        await UiCheckAsync("ui-floorplan-viewer", "ORC-230B / ORC-231 / ORC-252 · Plano de planta (editor unificado, SiteId): lienzo infinito + Editar/Borrar sala", PageKeys.FloorPlan, site?.Id, 1500,
            _ => CheckFloorPlanInfiniteAsync<FloorPlanEditorPage>(checkInvariant: true));
        await UiCheckAsync("ui-orc233-infinite-negative", "ORC-233 · Lienzo infinito: rejilla en coordenadas negativas", PageKeys.FloorPlanEditor, (object?)cpd?.Id, 1500,
            CheckInfiniteNegativeGridAsync);
        // ORC-234 (§4.7): giro de salas en vista previa real (no persiste nada en la BD demo).
        await UiCheckAsync("ui-orc234-rotate-room-30", "ORC-234 · Sala girada 30° (vista previa)", PageKeys.FloorPlanEditor, (object?)cpd?.Id, 1500,
            CheckRotateRoom30Async);
        await UiCheckAsync("ui-orc234-rotate-group-45", "ORC-234 · Grupo de 2 salas girado 45° (vista previa)", PageKeys.FloorPlanEditor, (object?)cpd?.Id, 1500,
            CheckRotateGroup45Async);
        // UX · ORC-236: paleta de hostelería y oficina, filtro de equipos finales y catálogos de categorías.
        await RunOrc236ChecksAsync((object?)cpd?.Id);
        // UX · ORC-237: rejilla, dibujo octilineal, asa frontal, rueda y redimensionado (solo vistas previas).
        await RunOrc237ChecksAsync((object?)cpd?.Id);
        // UX · ORC-238: atajos (A / Espacio / supresión en campos) y Deshacer/Rehacer (deja la BD demo intacta).
        await RunOrc238ChecksAsync((object?)cpd?.Id);
        // ORC-251: quitar chinchetas del plano (Supr + Deshacer) y quitar pin de locales del mapa.
        await RunOrc251ChecksAsync((object?)cpd?.Id);
        // ORC-252: paneles plegables, pestañas, opacidad/contraste, cajón DEVICES & CONNECTIONS y captura Dark.
        await RunOrc252ChecksAsync((object?)cpd?.Id);
        // ORC-253: proyectos (Crear/Editar/Exportar/Nuevo plano) y local sin plantas con contexto conservado.
        await RunOrc253ChecksAsync();
        // ORC-254/255: cabeceras Exportar/Crear/Guardar y menús ⋮ de acciones (Oscuro; solo lectura).
        await RunOrc254ChecksAsync("dark", (object?)cpd?.Id);
        await RunOrc255ChecksAsync("dark");
        // ORC-257: descubrimiento simulado (sin red real) + propuestas + InfoBadge (Oscuro).
        await RunOrc257ChecksAsync("dark");
        await RunOrc258ChecksAsync("dark");
        await RunOrc259ChecksAsync("dark");
        await RunOrc268ChecksAsync("dark", (object?)cpd?.Id);
        await RunOrc267ChecksAsync("dark", (object?)cpd?.Id);
        await VisitAsync("dark-10-rack-on-plan", "Rack en plano", PageKeys.RackOnPlan, (object?)cpd?.Id, 1500);
        await VisitAsync("dark-11-rack-editor", "Editor de rack Front/Back", PageKeys.RackEditor, (object?)cpd?.Id, 1500);
        await VisitAsync("dark-12-networks", "Redes LAN / VLAN", PageKeys.Networks, null, 1200);
        await VisitAsync("dark-13-wlan", "WLAN (Wi-Fi)", PageKeys.Wlan, null, 1200);
        await VisitAsync("dark-14-port-assignment", "Asignación de puertos", PageKeys.PortAssignment, null, 1500);
        await VisitAsync("dark-15-resources", "Recursos", PageKeys.Resources, null, 1200);
        await VisitAsync("dark-16-activity", "Actividad / Logs", PageKeys.Activity, null, 1200);
        await VisitAsync("dark-17-device-library", "Librería de dispositivos", PageKeys.Library, null, 1200);
        await VisitAsync("dark-18-projects", "Proyectos", PageKeys.Projects, null, 1200);
        await VisitAsync("dark-19-users", "Usuarios y permisos", PageKeys.Users, null, 1200);
        await UiCheckAsync("ui-adduser-dialog", "ORC-230A · Modal «Invitar usuario» (scroll con gutter, sin recorte superior)", PageKeys.Users, null, 1200,
            CheckAddUserDialogAsync);
        await VisitAsync("dark-20-settings", "Configuración", PageKeys.Settings, null, 1200);
        await VisitAsync("dark-21-billing", "Pagos y suscripciones", PageKeys.Billing, null, 1200);
        // ORC-269: Organizaciones.
        await VisitAsync("dark-22-organizations", "Organizaciones (ORC-269)", PageKeys.Organizations, null, 1200);
        // ORC-256: Ayuda y versiones (Oscuro) + pie del panel sin «v0.2 · M2».
        await RunOrc256ChecksAsync("ui-orc256-help-dark");

        _theme.SetTheme(ElementTheme.Light);
        await DelayAsync(500);
        if (cpd is not null && cpdDetail is not null)
        {
            await VisitAsync("light-rack-detail-3col", "Detalle RACK-CPD-01 (42U) · 3 columnas con Traza física fijada · Light", PageKeys.RackDetail, cpd.Id, 1200,
                async () => await HoverForCaptureAsync(await CurrentPageAsync<RackDetailPage>(), cpdDetail, "SW-Core-01", 14, pin: true));
        }

        await VisitAsync("light-02-tooltip-gallery", "Galería de tooltips · Light", PageKeys.TooltipGallery, null, 800, CheckGalleryAsync);
        await VisitAsync("light-03-sites-map", "Locales · mapa · Light", PageKeys.Sites, null, 6000);
        // ORC-252: la vista de planos unificada también en Claro (misma comprobación del cajón + captura).
        await RunOrc252LightAsync((object?)cpd?.Id);
        await RunOrc256ChecksAsync("ui-orc256-help-light");
        await RunOrc254ChecksAsync("light", (object?)cpd?.Id);
        await RunOrc255ChecksAsync("light");
        await RunOrc257ChecksAsync("light");
        await RunOrc258ChecksAsync("light");
        await RunOrc259ChecksAsync("light");
        await RunOrc268ChecksAsync("light", (object?)cpd?.Id);
        await RunOrc267ChecksAsync("light", (object?)cpd?.Id);
        await VisitAsync("light-04-racks", "Racks · Light", PageKeys.Racks, null, 1200);
        await VisitAsync("light-05-settings", "Configuración · Light", PageKeys.Settings, null, 1200);
        // ORC-269: Organizaciones · Light.
        await VisitAsync("light-06-organizations", "Organizaciones · Light (ORC-269)", PageKeys.Organizations, null, 1200);
    }

    private async Task VisitAsync(string file, string title, string pageKey, object? parameter, int settleMs, Func<Task<Dictionary<string, object?>?>>? check = null)
    {
        var entry = new Dictionary<string, object?>
        {
            ["file"] = file + ".png",
            ["title"] = title,
            ["page"] = pageKey,
            ["theme"] = _theme.CurrentTheme.ToString(),
        };
        _pages.Add(entry);
        var errorsBefore = UnhandledErrors.Count;
        try
        {
            if (!_navigation.NavigateTo(pageKey, parameter))
            {
                throw new InvalidOperationException($"NavigateTo({pageKey}) devolvió false.");
            }

            var loaded = await WaitUntilAsync(() => _frame?.Content is Page { IsLoaded: true }, 10000);
            entry["contentType"] = _frame?.Content?.GetType().Name;
            entry["loaded"] = loaded;
            await DelayAsync(settleMs);

            if (check is not null)
            {
                entry["check"] = await check();
            }

            entry["capture"] = await CaptureWindowAsync(Path.Combine(_captureDir, file + ".png"));
            entry["ok"] = loaded && UnhandledErrors.Count == errorsBefore;
        }
        catch (Exception ex)
        {
            entry["ok"] = false;
            entry["error"] = ex.ToString();
            Error($"{pageKey}: {ex}");
        }

        if (UnhandledErrors.Count > errorsBefore)
        {
            entry["unhandled"] = UnhandledErrors.Skip(errorsBefore).ToList();
        }

        Log($"[{(Equals(entry["ok"], true) ? "OK" : "FAIL")}] {file} · {entry.GetValueOrDefault("contentType")}");
    }

    private async Task CaptureAsync(string file, string title, Func<Task> prepare)
    {
        var entry = new Dictionary<string, object?> { ["file"] = file + ".png", ["title"] = title, ["page"] = PageKeys.RackDetail, ["theme"] = _theme.CurrentTheme.ToString() };
        _pages.Add(entry);
        try
        {
            await prepare();
            entry["capture"] = await CaptureWindowAsync(Path.Combine(_captureDir, file + ".png"));
            entry["ok"] = true;
        }
        catch (Exception ex)
        {
            entry["ok"] = false;
            entry["error"] = ex.ToString();
            Error($"{file}: {ex}");
        }
    }

    /// <summary>
    /// Hover real (<see cref="RackCanvas.ProbeHover"/>) sobre un puerto concreto, o fijado (clic, ORC-206) con
    /// <paramref name="pin"/>, y comprueba que el marco lateral de Traza física muestra ese puerto, completo dentro de
    /// su marco (sin salir de cuadro) y sin ningún <c>Popup</c> abierto sobre el lienzo.
    /// </summary>
    private async Task<Dictionary<string, object?>?> HoverForCaptureAsync(RackDetailPage page, RackDetailDto rack, string deviceName, int portNumber, bool pin = false)
    {
        var canvas = page.Canvas;
        var device = rack.Devices.FirstOrDefault(d => d.Name == deviceName) ?? rack.Devices.FirstOrDefault(d => d.Ports.Count > 0);
        var port = device?.Ports.FirstOrDefault(p => p.Number == portNumber) ?? device?.Ports.FirstOrDefault();
        if (port is null)
        {
            return null;
        }

        await WaitUntilAsync(() => canvas.GetPortVisual(port.Id) is not null && canvas.TryGetPortBoundsInCanvas(port.Id, out _), 5000);
        if (pin)
        {
            page.PinPortForVerification(port.Id);
        }
        else
        {
            canvas.ProbeHover(port.Id);
        }

        await PerfSweepButton.NextFrameAsync();
        await DelayAsync(400);
        var popups = CountTracePopups(canvas.XamlRoot, out var otherPopups);
        var partner = canvas.TryGetTrace(port.Id, out var trace) ? (trace.PatchPanelPortId ?? trace.PatchedDevicePortId) : null;
        var partnerHighlighted = partner is PortId p && canvas.IsPortHighlighted(p);
        var inFrame = IsInside(page.TracePanelElement, page.TraceFrame);
        var traceOk = page.TracePanelPortId == port.Id && page.IsTracePanelVisible;
        Log($"{(pin ? "Fijado" : "Hover")} {rack.Name} {device!.Name} p{port.Number}: panel={page.TracePanelPortId == port.Id}, modo={page.TraceMode}, visible={page.IsTracePanelVisible}, dentro del marco={inFrame}, popups de traza={popups} (otros: {otherPopups}), pareja resaltada={partnerHighlighted}, fijado en lienzo={canvas.PinnedPortId == port.Id}, traza={trace?.Completeness}");
        if (!traceOk || !inFrame || popups != 0)
        {
            Error($"Traza física de {device.Name} p{port.Number}: panel={traceOk}, dentro del marco={inFrame}, popups={popups}");
        }

        return new Dictionary<string, object?>
        {
            ["device"] = device.Name,
            ["port"] = port.Number,
            ["pinned"] = pin,
            ["tracePanelShowsPort"] = page.TracePanelPortId == port.Id,
            ["tracePanelMode"] = page.TraceMode.ToString(),
            ["tracePanelVisible"] = page.IsTracePanelVisible,
            ["tracePanelInsideFrame"] = inFrame,
            ["canvasPinnedPort"] = canvas.PinnedPortId == port.Id,
            ["openTracePopups"] = popups,
            ["otherOpenPopups"] = otherPopups,
            ["partnerHighlighted"] = partnerHighlighted,
            ["completeness"] = trace?.Completeness.ToString(),
            ["hops"] = trace?.Hops.Count,
        };
    }

    /// <summary>
    /// ORC-206: Popups abiertos que alojan un <c>PortTraceTooltip</c> (debe ser 0 en <c>RackDetailPage</c>: la traza vive en
    /// la columna lateral). Los demás popups (p. ej. un <c>ToolTip</c> del sistema bajo el cursor) se cuentan aparte y se
    /// registran por tipo, sin contar como fallo.
    /// </summary>
    private int CountTracePopups(XamlRoot? root, out string others)
    {
        others = string.Empty;
        if (root is null)
        {
            return -1;
        }

        var trace = 0;
        var other = new List<string>();
        foreach (var popup in VisualTreeHelper.GetOpenPopupsForXamlRoot(root))
        {
            if (popup.Child is Controls.Tooltip.PortTraceTooltip
                || FindDescendant<Controls.Tooltip.PortTraceTooltip>(popup.Child, _ => true) is not null)
            {
                trace++;
            }
            else
            {
                other.Add(popup.Child?.GetType().Name ?? "null");
            }
        }

        others = other.Count == 0 ? "0" : string.Join("+", other);
        return trace;
    }

    /// <summary>
    /// El contenido visible de <paramref name="inner"/> (recortado por su <c>ScrollViewer</c>) queda dentro de
    /// <paramref name="frame"/> y este dentro de la ventana (ORC-206: la traza no sale de cuadro).
    /// </summary>
    private bool IsInside(FrameworkElement inner, FrameworkElement frame)
    {
        try
        {
            var f = frame.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, frame.ActualWidth, frame.ActualHeight));
            var i = inner.TransformToVisual(null).TransformBounds(new Windows.Foundation.Rect(0, 0, inner.ActualWidth, inner.ActualHeight));
            var root = frame.XamlRoot?.Size ?? default;
            const double tolerance = 0.5;
            var horizontal = i.Left >= f.Left - tolerance && i.Right <= f.Right + tolerance;
            var frameInWindow = f.Left >= -tolerance && f.Top >= -tolerance && f.Right <= root.Width + tolerance && f.Bottom <= root.Height + tolerance;
            return i.Width > 0 && horizontal && i.Top >= f.Top - tolerance && frameInWindow;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Plan B (ADR-002 §7): el hit-testing matemático de cada chasis devuelve el puerto correcto en el centro de
    /// su celda, nada fuera de los puertos (oreja de montaje) y su coste por consulta.
    /// </summary>
    private Dictionary<string, object?> CheckHitTesting(RackCanvas canvas, RackDetailDto rack)
    {
        int checkedPorts = 0, misses = 0, falsePositives = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var device in rack.Devices)
        {
            var chassis = canvas.GetChassis(device.Id);
            if (chassis is null)
            {
                continue;
            }

            if (chassis.HitTestPort(new Windows.Foundation.Point(ChassisBase.EarWidth / 2, 4)) is not null)
            {
                falsePositives++;
            }

            foreach (var port in device.Ports)
            {
                checkedPorts++;
                if (!chassis.TryGetPortBounds(port.Id, out var b)
                    || chassis.HitTestPort(new Windows.Foundation.Point(b.X + (b.Width / 2), b.Y + (b.Height / 2))) != port.Id)
                {
                    misses++;
                }
            }
        }

        watch.Stop();
        var microsPerQuery = checkedPorts == 0 ? 0 : watch.Elapsed.TotalMilliseconds * 1000 / (checkedPorts + rack.Devices.Count);
        Log($"Hit-testing matemático: {checkedPorts} puertos, fallos={misses}, falsos positivos={falsePositives}, {microsPerQuery:0.00} µs/consulta");
        return new Dictionary<string, object?>
        {
            ["ports"] = checkedPorts,
            ["misses"] = misses,
            ["falsePositives"] = falsePositives,
            ["microsecondsPerQuery"] = Math.Round(microsPerQuery, 3),
        };
    }

    /// <summary>
    /// Plan B: hover con el puntero real del sistema (<c>SendInput</c>) sobre una muestra de puertos de cada
    /// tipo de chasis. Recorre el camino completo: entrada de Windows → <c>PointerMoved</c> del chasis →
    /// hit-testing matemático → <c>RackCanvas</c> → tooltip. Restaura la posición del cursor al terminar.
    /// </summary>
    private async Task<Dictionary<string, object?>> CheckRealPointerHoverAsync(RackDetailPage page, RackDetailDto rack)
    {
        var canvas = page.Canvas;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window);
        var scale = canvas.XamlRoot?.RasterizationScale ?? 1.0;
        NativeMethods.GetCursorPos(out var original);

        // La ventana debe estar encima de las demás para recibir el puntero real (sin robar el foco).
        var presenter = _window.AppWindow.Presenter as OverlappedPresenter;
        var wasOnTop = presenter?.IsAlwaysOnTop ?? false;
        if (presenter is not null)
        {
            presenter.IsAlwaysOnTop = true;
        }

        NativeMethods.SetForegroundWindow(hwnd);
        await DelayAsync(300);
        var occluded = 0;

        var samples = rack.Devices
            .Where(d => d.Ports.Count > 0)
            .GroupBy(d => d.Kind)
            .SelectMany(g => g.Take(2))
            .SelectMany(d => new[] { d.Ports[0], d.Ports[d.Ports.Count / 2], d.Ports[^1] }.Select(p => (Device: d, Port: p)))
            .ToList();

        int hits = 0, tested = 0, traceVisible = 0, maxPopups = 0;
        var failures = new List<string>();
        try
        {
            foreach (var (device, port) in samples)
            {
                var chassis = canvas.GetChassis(device.Id);
                if (chassis is null || !chassis.TryGetPortBounds(port.Id, out var b))
                {
                    continue;
                }

                var center = chassis.TransformToVisual(null).TransformPoint(new Windows.Foundation.Point(b.X + (b.Width / 2), b.Y + (b.Height / 2)));
                var screen = new NativeMethods.POINT { X = (int)Math.Round(center.X * scale), Y = (int)Math.Round(center.Y * scale) };
                NativeMethods.ClientToScreen(hwnd, ref screen);
                NativeMethods.MovePointer(screen.X, screen.Y);
                tested++;
                if (NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(screen), 2) != hwnd)
                {
                    occluded++;
                }

                // Un pequeño desplazamiento dentro de la celda garantiza un PointerMoved aunque el cursor ya estuviera allí.
                await PerfSweepButton.NextFrameAsync(500);
                NativeMethods.MovePointer(screen.X + 1, screen.Y);
                await WaitUntilAsync(() => canvas.HoveredPortId == port.Id, 1000);
                if (canvas.HoveredPortId == port.Id)
                {
                    hits++;
                }
                else
                {
                    failures.Add($"{device.Name} p{port.Number} → {canvas.HoveredPortId?.ToString() ?? "null"}");
                }

                await PerfSweepButton.NextFrameAsync(500);
                // ORC-206: la traza del puerto debe verse en el marco lateral (sin Popup flotante sobre el lienzo).
                if (page.TracePanelPortId == port.Id && page.IsTracePanelVisible && IsInside(page.TracePanelElement, page.TraceFrame))
                {
                    traceVisible++;
                }

                maxPopups = Math.Max(maxPopups, CountTracePopups(canvas.XamlRoot, out _));
            }
        }
        finally
        {
            NativeMethods.MovePointer(original.X, original.Y);
            if (presenter is not null)
            {
                presenter.IsAlwaysOnTop = wasOnTop;
            }
        }

        await DelayAsync(300);
        Log($"Hover con puntero real: {hits}/{tested} puertos detectados, traza visible en el marco lateral en {traceVisible}/{tested}, popups de traza máx. {maxPopups}, puntos tapados por otra ventana {occluded}" + (failures.Count > 0 ? $" · fallos: {string.Join("; ", failures)}" : string.Empty));
        return new Dictionary<string, object?>
        {
            ["tested"] = tested,
            ["hits"] = hits,
            ["traceVisible"] = traceVisible,
            ["maxOpenTracePopups"] = maxPopups,
            ["occludedPoints"] = occluded,
            ["failures"] = failures,
        };
    }

    private async Task<Dictionary<string, object?>?> CheckGalleryAsync()
    {
        var page = await CurrentPageAsync<Page>();
        var status = page.FindName("StatusText") as TextBlock;
        await WaitUntilAsync(() => status?.Text?.Contains("casos cargados", StringComparison.Ordinal) == true, 8000);
        await DelayAsync(400);
        var text = status?.Text;
        Log($"TooltipGallery: '{text}'");
        return new Dictionary<string, object?>
        {
            ["status"] = text,
            ["allEightCases"] = text?.StartsWith("8 de 8", StringComparison.Ordinal) == true,
        };
    }

    private async Task<Dictionary<string, object?>?> CheckFloorPlanEditorAsync()
    {
        var page = await CurrentPageAsync<FloorPlanEditorPage>();
        await WaitUntilAsync(() => !page.ViewModel.IsLoading, 5000);
        var count = page.ViewModel.Cables.Count;
        Log($"FloorPlanEditor: {count} cables UTP");
        return new Dictionary<string, object?> { ["cableRuns"] = count };
    }

    // ===================== 3. Checks UI (ORC-230 / ORC-231 / ORC-232) =====================

    /// <summary>
    /// Navega a <paramref name="pageKey"/>, ejecuta <paramref name="check"/> (que puede capturar por sí mismo con el
    /// delegado recibido, p. ej. con un diálogo abierto) y captura la ventana si el check no lo hizo. El resultado del
    /// check debe incluir <c>pass</c>. Se registran aparte de <c>pages</c> para no alterar el recuento de páginas.
    /// </summary>
    private async Task UiCheckAsync(
        string file,
        string title,
        string pageKey,
        object? parameter,
        int settleMs,
        Func<Func<Task>, Task<Dictionary<string, object?>>> check)
    {
        var entry = new Dictionary<string, object?>
        {
            ["file"] = file + ".png",
            ["title"] = title,
            ["page"] = pageKey,
            ["theme"] = _theme.CurrentTheme.ToString(),
        };
        _uiChecks.Add(entry);
        var errorsBefore = UnhandledErrors.Count;
        try
        {
            if (!_navigation.NavigateTo(pageKey, parameter))
            {
                throw new InvalidOperationException($"NavigateTo({pageKey}) devolvió false.");
            }

            var loaded = await WaitUntilAsync(() => _frame?.Content is Page { IsLoaded: true }, 10000);
            entry["contentType"] = _frame?.Content?.GetType().Name;
            await DelayAsync(settleMs);

            var path = Path.Combine(_captureDir, file + ".png");
            var captured = false;
            async Task Capture()
            {
                entry["capture"] = await CaptureWindowAsync(path);
                entry["path"] = path;
                captured = true;
            }

            var result = await check(Capture);
            if (!captured)
            {
                await Capture();
            }

            entry["check"] = result;
            var pass = Equals(result.GetValueOrDefault("pass"), true);
            entry["ok"] = loaded && pass && UnhandledErrors.Count == errorsBefore;
            if (!pass)
            {
                Error($"{file}: check UI fallido ({JsonSerializer.Serialize(result)})");
            }
        }
        catch (Exception ex)
        {
            entry["ok"] = false;
            entry["error"] = ex.ToString();
            Error($"{file}: {ex}");
        }

        if (UnhandledErrors.Count > errorsBefore)
        {
            entry["unhandled"] = UnhandledErrors.Skip(errorsBefore).ToList();
        }

        Log($"[{(Equals(entry["ok"], true) ? "OK" : "FAIL")}] {file} · {entry.GetValueOrDefault("contentType")} · {JsonSerializer.Serialize(entry.GetValueOrDefault("check"))}");
    }

    /// <summary>
    /// ORC-232: fija un puerto PoE de SW-Core-01 y comprueba en el árbol visual que la píldora «PoE» del
    /// <c>PortTraceTooltip</c> embebido es visible, que su <c>Viewbox</c> mide 9..12 px sin recorte y que
    /// <c>HeaderCaption</c> está colapsado en modo embebido.
    /// </summary>
    private async Task<Dictionary<string, object?>> CheckTracePoeAsync(RackDetailDto rack)
    {
        var page = await CurrentPageAsync<RackDetailPage>();
        var device = rack.Devices.FirstOrDefault(d => d.Name == "SW-Core-01");
        var candidates = device?.Ports.Where(p => p.PoE).OrderBy(p => p.Number).Select(p => p.Number).ToList() ?? new List<int>();
        // Preferencia: puerto 1 (traza completa PoE → PP-01 → R-101 → CAM-Entrada-01), luego 13 y el resto.
        candidates = candidates.OrderBy(n => n == 1 ? 0 : n == 13 ? 1 : 2).ThenBy(n => n).Take(12).ToList();

        Border? pill = null;
        var chosen = -1;
        Dictionary<string, object?>? hover = null;
        foreach (var number in candidates)
        {
            hover = await HoverForCaptureAsync(page, rack, "SW-Core-01", number, pin: true);
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(250);
            pill = FindDescendant<Border>(
                page.TracePanelElement,
                b => b.Name is "S0Poe" or "S1Poe" or "S2Poe" or "S3Poe" && b.Visibility == Visibility.Visible && b.ActualWidth > 0);
            if (pill is not null)
            {
                chosen = number;
                break;
            }
        }

        var viewbox = pill is null ? null : FindDescendant<Viewbox>(pill, _ => true);
        var viewboxWidth = viewbox?.ActualWidth ?? 0;
        var viewboxHeight = viewbox?.ActualHeight ?? 0;
        var unclipped = false;
        if (pill is not null && viewbox is not null)
        {
            var b = viewbox.TransformToVisual(pill).TransformBounds(new Windows.Foundation.Rect(0, 0, viewboxWidth, viewboxHeight));
            const double tol = 0.5;
            unclipped = b.Left >= -tol && b.Top >= -tol && b.Right <= pill.ActualWidth + tol && b.Bottom <= pill.ActualHeight + tol;
        }

        var tooltip = page.TracePanelElement as Controls.Tooltip.PortTraceTooltip
            ?? FindDescendant<Controls.Tooltip.PortTraceTooltip>(page.TracePanelElement, _ => true);
        var caption = FindDescendant<TextBlock>(page.TracePanelElement, t => t.Name == "HeaderCaption");
        var embedded = tooltip?.IsEmbedded == true;
        var captionCollapsed = caption?.Visibility == Visibility.Collapsed;
        // Viewbox Stretch=Uniform: su tamaño renderizado sigue la proporción del glifo (el rayo es más alto que ancho), así
        // que la caja de 10×10 se mide por su lado mayor (10 px nominales; 10,4 tras el redondeo de layout a escala 1,25).
        var viewboxSide = Math.Max(viewboxWidth, viewboxHeight);
        var pass = pill is not null && viewboxSide >= 9 && viewboxSide <= 12 && unclipped && embedded && captionCollapsed;
        Log($"ui-trace-poe: puerto={chosen}, píldora={pill?.Name}, viewbox={viewboxWidth:0.##}x{viewboxHeight:0.##}, sin recorte={unclipped}, embebido={embedded}, HeaderCaption colapsado={captionCollapsed}");
        return new Dictionary<string, object?>
        {
            ["pass"] = pass,
            ["device"] = "SW-Core-01",
            ["port"] = chosen,
            ["poePill"] = pill?.Name,
            ["poePillVisible"] = pill is not null,
            ["poeViewboxWidth"] = Math.Round(viewboxWidth, 2),
            ["poeViewboxHeight"] = Math.Round(viewboxHeight, 2),
            ["poeViewboxNominal"] = viewbox is null ? null : $"{viewbox.Width:0.##}x{viewbox.Height:0.##}",
            ["poeViewboxRenderedSide"] = Math.Round(viewboxSide, 2),
            ["poeViewboxUnclipped"] = unclipped,
            ["isEmbedded"] = embedded,
            ["headerCaptionCollapsed"] = captionCollapsed,
            ["trace"] = hover,
        };
    }

    /// <summary>
    /// ORC-230A: abre <c>AddUserDialog</c> desde <see cref="UsersPage"/> sin bloquear en <c>ShowAsync</c>, espera a
    /// <c>Opened</c> + layout, captura y comprueba gutter del <c>ScrollViewer</c> (&gt;= 16 px), que el subtítulo no queda
    /// recortado por arriba y que no quedan textos obsoletos. Cierra con <c>Hide()</c>.
    /// </summary>
    private async Task<Dictionary<string, object?>> CheckAddUserDialogAsync(Func<Task> capture)
    {
        var page = await CurrentPageAsync<UsersPage>();
        await WaitUntilAsync(() => !page.ViewModel.IsLoading, 5000);
        var dialog = page.OpenAddUserDialogForVerification();
        if (dialog is null)
        {
            return new Dictionary<string, object?> { ["pass"] = false, ["reason"] = "No se pudo abrir AddUserDialog (otro diálogo abierto o sin XamlRoot)." };
        }

        var opened = false;
        var closed = false;
        dialog.Opened += (_, _) => opened = true;
        dialog.Closed += (_, _) => closed = true;
        try
        {
            await WaitUntilAsync(() => opened || dialog.IsLoaded, 5000);
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(500);

            var scroller = dialog.Content as ScrollViewer ?? FindDescendant<ScrollViewer>(dialog, _ => true);
            var subtitle = dialog.FindName("SubtitleText") as TextBlock
                ?? FindDescendant<TextBlock>(dialog, t => t.Name == "SubtitleText");
            var paddingRight = scroller?.Padding.Right ?? 0;
            double subtitleY = double.NaN;
            if (scroller is not null && subtitle is not null)
            {
                subtitleY = subtitle.TransformToVisual(scroller).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
            }

            var text = subtitle?.Text ?? string.Empty;
            var obsolete = text.Contains("Fase 1", StringComparison.OrdinalIgnoreCase) || text.Contains("simulada", StringComparison.OrdinalIgnoreCase);
            var scrollBar = scroller?.ComputedVerticalScrollBarVisibility.ToString();
            var scrollable = scroller?.ScrollableHeight ?? 0;

            await capture();

            var pass = opened && scroller is not null && paddingRight >= 16 && subtitle is not null && subtitleY >= 0 && !obsolete;
            Log($"ui-adduser-dialog: abierto={opened}, padding.Right={paddingRight}, subtítulo Y={subtitleY:0.##}, obsoleto={obsolete}, barra vertical={scrollBar}, desplazable={scrollable:0.#} px");
            return new Dictionary<string, object?>
            {
                ["pass"] = pass,
                ["opened"] = opened,
                ["scrollViewerPaddingRight"] = paddingRight,
                ["subtitleYRelativeToScrollViewer"] = double.IsNaN(subtitleY) ? null : Math.Round(subtitleY, 2),
                ["subtitleText"] = text,
                ["subtitleHasObsoleteText"] = obsolete,
                ["verticalScrollBar"] = scrollBar,
                ["scrollableHeight"] = Math.Round(scrollable, 1),
            };
        }
        finally
        {
            dialog.Hide();
            await WaitUntilAsync(() => closed, 3000);
            await DelayAsync(200);
        }
    }

    /// <summary>
    /// ORC-230B / ORC-231: el plano usa <see cref="InfiniteCanvasHost"/> (<c>PlanCanvasHost</c>); <c>ZoomAtPoint</c> mantiene
    /// el punto de mundo bajo el cursor (±1.5 px, comprobado también con el <c>RenderTransform</c> real del lienzo) y
    /// <c>PanBy</c> lo desplaza exactamente; el panel de salas expone «Editar sala» y «Borrar sala».
    /// </summary>
    private async Task<Dictionary<string, object?>> CheckFloorPlanInfiniteAsync<TPage>(bool checkInvariant)
        where TPage : Page
    {
        const double tolerance = 1.5;
        var page = await CurrentPageAsync<TPage>();
        var host = page.FindName("PlanCanvasHost") as InfiniteCanvasHost;
        var canvas = page.FindName("PlanCanvas") as FloorPlanCanvas;
        var result = new Dictionary<string, object?> { ["hostFound"] = host is not null, ["canvasFound"] = canvas is not null };
        if (host is null || canvas is null)
        {
            result["pass"] = false;
            return result;
        }

        // ORC-233: las páginas ya no fijan WorldBounds; «Ajustar» encuadra ContentBounds del lienzo.
        await WaitUntilAsync(() => host.ActualWidth > 0 && host.ActualHeight > 0 && canvas.CurrentPlan is not null && canvas.ContentBounds.IsValid, 6000);
        await PerfSweepButton.NextFrameAsync();
        var plan = canvas.CurrentPlan;
        var fit = host.Viewport;
        var contentBounds = canvas.ContentBounds;
        result["worldBounds"] = $"{contentBounds.X:0},{contentBounds.Y:0} {contentBounds.Width:0}x{contentBounds.Height:0}";
        result["fitZoom"] = Math.Round(fit.Zoom, 4);
        result["hostSize"] = $"{host.ActualWidth:0}x{host.ActualHeight:0}";

        var invariantOk = true;
        if (checkInvariant && plan is not null)
        {
            // Cursor sobre el contenido (35 % / 60 % del plano) → punto de mundo bajo él.
            var world = new Windows.Foundation.Point(plan.PlanWidthPx * 0.35, plan.PlanHeightPx * 0.6);
            var cursor = host.WorldToScreen(world.X, world.Y);
            host.ZoomAtPoint(fit.Zoom * 1.6, cursor.X, cursor.Y);
            await PerfSweepButton.NextFrameAsync();
            var afterZoom = host.WorldToScreen(world.X, world.Y);
            var renderedZoom = canvas.TransformToVisual(host).TransformPoint(world);
            var zoomDrift = Math.Max(Distance(afterZoom.X, afterZoom.Y, cursor.X, cursor.Y), Distance(renderedZoom.X, renderedZoom.Y, cursor.X, cursor.Y));

            const double dx = 48, dy = -32;
            host.PanBy(dx, dy);
            await PerfSweepButton.NextFrameAsync();
            var afterPan = host.WorldToScreen(world.X, world.Y);
            var renderedPan = canvas.TransformToVisual(host).TransformPoint(world);
            var panDrift = Math.Max(
                Distance(afterPan.X, afterPan.Y, cursor.X + dx, cursor.Y + dy),
                Distance(renderedPan.X, renderedPan.Y, cursor.X + dx, cursor.Y + dy));
            var zoomedTo = host.Zoom;

            var scaleBar = page.FindName("ScaleBar") as PlanScaleBar;
            var scaleBarSynced = scaleBar is null || Math.Abs(scaleBar.Zoom - host.Zoom) < 0.001;

            invariantOk = zoomDrift <= tolerance && panDrift <= tolerance && zoomedTo > fit.Zoom && scaleBarSynced;
            result["zoomAtPointDriftPx"] = Math.Round(zoomDrift, 3);
            result["panByDriftPx"] = Math.Round(panDrift, 3);
            result["zoomAfter"] = Math.Round(zoomedTo, 4);
            result["scaleBarSynced"] = scaleBarSynced;

            host.FitToView();
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(200);
        }

        var edit = page.FindName("EditRoomButton") as Button;
        var delete = page.FindName("DeleteRoomButton") as Button;
        var hand = page.FindName("HandToolButton") as Microsoft.UI.Xaml.Controls.Primitives.ToggleButton;
        bool Shown(FrameworkElement? e) => e is { Visibility: Visibility.Visible, ActualWidth: > 0, ActualHeight: > 0 };
        result["editRoomButtonVisible"] = Shown(edit);
        result["deleteRoomButtonVisible"] = Shown(delete);
        result["handToolButtonVisible"] = Shown(hand);
        result["pass"] = invariantOk && Shown(edit) && Shown(delete) && Shown(hand);
        Log($"{typeof(TPage).Name} lienzo infinito: {JsonSerializer.Serialize(result)}");
        return result;
    }

    /// <summary>
    /// ORC-233 (§3.6): con el origen de mundo centrado a zoom 0.5, la rejilla infinita cubre todo el viewport (también
    /// el cuadrante X &lt; 0, Y &lt; 0), el punto (-200, -150) es visible, el fondo del host es opaco y
    /// <c>ContentBounds</c> es válido; a zoom 0.05 y 8 la rejilla sigue cubriendo la vista con un paso menor legible.
    /// Deja la vista en (0.5, origen centrado) para que la captura muestre la rejilla en coordenadas negativas.
    /// </summary>
    private async Task<Dictionary<string, object?>> CheckInfiniteNegativeGridAsync(Func<Task> capture)
    {
        _ = capture;
        var page = await CurrentPageAsync<FloorPlanEditorPage>();
        var host = page.FindName("PlanCanvasHost") as InfiniteCanvasHost;
        var canvas = page.FindName("PlanCanvas") as FloorPlanCanvas;
        var result = new Dictionary<string, object?> { ["hostFound"] = host is not null, ["canvasFound"] = canvas is not null };
        if (host is null || canvas is null)
        {
            result["pass"] = false;
            return result;
        }

        await WaitUntilAsync(() => host.ActualWidth > 0 && host.ActualHeight > 0 && canvas.CurrentPlan is not null, 6000);
        await PerfSweepButton.NextFrameAsync();
        result["hostSize"] = $"{host.ActualWidth:0}x{host.ActualHeight:0}";
        result["minZoom"] = host.MinZoom;
        result["maxZoom"] = host.MaxZoom;
        result["allowSoftClamp"] = host.AllowSoftClamp;

        async Task ApplyAsync(double zoom)
        {
            host.SetViewport(new CanvasViewport(zoom, host.ActualWidth / 2.0, host.ActualHeight / 2.0), applySoftClamp: false);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(120);
        }

        // 1) Origen centrado a zoom 0.5: rejilla, punto negativo visible, fondo opaco, ContentBounds válido.
        await ApplyAsync(0.5);
        var grid = host.Grid;
        var covers = grid.CoversViewport;
        var minorLines = grid.MinorLineCount;
        var majorLines = grid.MajorLineCount;
        var negative = canvas.TransformToVisual(host).TransformPoint(new Windows.Foundation.Point(-200, -150));
        var negativeVisible = negative.X >= 0 && negative.X <= host.ActualWidth && negative.Y >= 0 && negative.Y <= host.ActualHeight;
        var background = host.Background as SolidColorBrush;
        var opaqueBackground = background is not null && background.Color.A > 0;
        var contentBounds = canvas.ContentBounds;
        result["zoom"] = Math.Round(host.Zoom, 4);
        result["coversViewport"] = covers;
        result["minorLineCount"] = minorLines;
        result["majorLineCount"] = majorLines;
        result["negativePointScreen"] = $"{negative.X:0.#},{negative.Y:0.#}";
        result["negativePointVisible"] = negativeVisible;
        result["backgroundAlpha"] = background?.Color.A;
        result["contentBounds"] = $"{contentBounds.X:0},{contentBounds.Y:0} {contentBounds.Width:0}x{contentBounds.Height:0}";
        result["contentBoundsValid"] = contentBounds.IsValid;
        var baseOk = covers && minorLines > 0 && majorLines > 0 && negativeVisible && opaqueBackground && contentBounds.IsValid;

        // 2) Zoom extremo mínimo (0.05) y máximo (8): la rejilla sigue cubriendo la vista con un paso menor legible.
        await ApplyAsync(0.05);
        var minZoomApplied = host.Zoom;
        var minCovers = host.Grid.CoversViewport;
        var minStep = host.Grid.LastSpec.MinorStepScreen;
        result["zoomMinApplied"] = Math.Round(minZoomApplied, 4);
        result["zoomMinCovers"] = minCovers;
        result["zoomMinMinorStepScreen"] = Math.Round(minStep, 3);
        // Con zoom muy bajo el nivel de rejilla puede topar con su máximo: se admite un paso ≥ 1 px.
        var minOk = Math.Abs(minZoomApplied - 0.05) < 1e-6 && minCovers && minStep >= 1;
        result["zoomMinStepReadable"] = minStep >= 8;

        await ApplyAsync(8.0);
        var maxZoomApplied = host.Zoom;
        var maxCovers = host.Grid.CoversViewport;
        var maxStep = host.Grid.LastSpec.MinorStepScreen;
        result["zoomMaxApplied"] = Math.Round(maxZoomApplied, 4);
        result["zoomMaxCovers"] = maxCovers;
        result["zoomMaxMinorStepScreen"] = Math.Round(maxStep, 3);
        var maxOk = Math.Abs(maxZoomApplied - 8.0) < 1e-6 && maxCovers && maxStep >= 8;

        // 3) Restaura la vista de coordenadas negativas para la captura ui-orc233-infinite-negative.png.
        await ApplyAsync(0.5);
        result["restoredCoversViewport"] = host.Grid.CoversViewport;
        await DelayAsync(200);

        result["pass"] = baseOk && minOk && maxOk && host.Grid.CoversViewport;
        Log($"ORC-233 rejilla negativa: {JsonSerializer.Serialize(result)}");
        return result;
    }

    // ===================== ORC-234: giro de salas (vista previa) =====================

    /// <summary>
    /// ORC-234 (§4.7): selecciona la primera sala con contorno, muestra la vista previa de giro a +30° y comprueba asa,
    /// ángulo, un contorno girado y área conservada. Captura con la vista previa activa y después la limpia.
    /// </summary>
    private Task<Dictionary<string, object?>> CheckRotateRoom30Async(Func<Task> capture) =>
        CheckRoomRotationPreviewAsync(capture, roomCount: 1, angleDeg: 30);

    /// <summary>
    /// ORC-234 (§4.7): selecciona las dos primeras salas con contorno, muestra la vista previa a +45° y comprueba resaltado,
    /// caja común, pivote = <c>RoomRotationMath.GroupPivot</c>, dos contornos y distancia entre centroides conservada.
    /// </summary>
    private Task<Dictionary<string, object?>> CheckRotateGroup45Async(Func<Task> capture) =>
        CheckRoomRotationPreviewAsync(capture, roomCount: 2, angleDeg: 45);

    private async Task<Dictionary<string, object?>> CheckRoomRotationPreviewAsync(Func<Task> capture, int roomCount, double angleDeg)
    {
        var page = await CurrentPageAsync<FloorPlanEditorPage>();
        var host = page.FindName("PlanCanvasHost") as InfiniteCanvasHost;
        var canvas = page.FindName("PlanCanvas") as FloorPlanCanvas;
        var result = new Dictionary<string, object?> { ["hostFound"] = host is not null, ["canvasFound"] = canvas is not null };
        if (host is null || canvas is null)
        {
            result["pass"] = false;
            return result;
        }

        await WaitUntilAsync(
            () => !page.ViewModel.IsLoading && page.ViewModel.Plan is not null && canvas.CurrentPlan is not null
                && page.RoomSelection.Selection.Plan is not null && host.ActualWidth > 0 && host.ActualHeight > 0,
            8000);
        var plan = page.ViewModel.Plan;
        var rooms = plan?.Rooms.Where(r => !r.IsDefault && r.Outline.Count >= 3).Take(roomCount).ToList() ?? new List<RoomDto>();
        result["rooms"] = rooms.Select(r => r.Name).ToList();
        if (rooms.Count < roomCount)
        {
            result["pass"] = false;
            result["reason"] = $"Se necesitan {roomCount} sala(s) con contorno.";
            return result;
        }

        var rotation = page.RoomRotation;
        var selection = page.RoomSelection;
        var rotationWasEnabled = rotation.IsRotationEnabled;
        result["rotationEnabledByPage"] = rotationWasEnabled;
        try
        {
            // Encuadre cómodo: plano completo con un margen extra para el asa y los contornos girados.
            host.FitToView();
            await PerfSweepButton.NextFrameAsync();
            var vp = host.Viewport;
            const double k = 0.85;
            var cx = host.ActualWidth / 2.0;
            var cy = host.ActualHeight / 2.0;
            host.SetViewport(new CanvasViewport(vp.Zoom * k, cx - ((cx - vp.PanX) * k), cy - ((cy - vp.PanY) * k)), applySoftClamp: false);
            await PerfSweepButton.NextFrameAsync();

            // Asa visible en la captura aunque la sesión sea de solo lectura (vista previa: no se persiste nada).
            rotation.IsRotationEnabled = true;
            selection.Select(rooms.Select(r => r.Id));
            await PerfSweepButton.NextFrameAsync();
            rotation.BeginPreview(angleDeg);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(250);

            var outlines = rotation.PreviewOutlines;
            var angleOk = Math.Abs(rotation.PreviewAngle - angleDeg) < 1e-6;
            result["handleVisible"] = rotation.IsHandleVisible;
            result["previewActive"] = rotation.IsPreviewActive;
            result["previewAngle"] = Math.Round(rotation.PreviewAngle, 6);
            result["previewOutlines"] = outlines.Count;
            result["highlightedRooms"] = selection.HighlightedRoomCount;
            result["boundingBox"] = selection.HasBoundingBoxVisual;
            result["summary"] = (page.FindName("RotateSelectionSummaryText") as TextBlock)?.Text;
            result["inspectorVisible"] = (page.FindName("RotateSelectionPanel") as FrameworkElement)?.Visibility == Visibility.Visible;
            var pass = rotation.IsHandleVisible && rotation.IsPreviewActive && angleOk && outlines.Count == roomCount;

            if (roomCount == 1)
            {
                var before = RackPulse.Core.Geometry.RoomGeometryHelper.Area(rooms[0].Outline);
                var after = outlines.Count == 1 ? RackPulse.Core.Geometry.RoomGeometryHelper.Area(outlines[0]) : double.NaN;
                var relError = before > 0 ? Math.Abs(after - before) / before : double.NaN;
                result["areaBefore"] = Math.Round(before, 3);
                result["areaAfter"] = FiniteOrNull(Math.Round(after, 3));
                result["areaRelError"] = FiniteOrNull(relError);
                pass &= relError < 1e-6;
            }
            else
            {
                var expectedPivot = RackPulse.Core.Geometry.RoomRotationMath.GroupPivot(rooms);
                var pivot = rotation.PreviewPivot;
                var pivotError = Distance(pivot.X, pivot.Y, expectedPivot.X, expectedPivot.Y);
                var c0 = RackPulse.Core.Geometry.RoomRotationMath.Centroid(rooms[0].Outline);
                var c1 = RackPulse.Core.Geometry.RoomRotationMath.Centroid(rooms[1].Outline);
                var before = Distance(c0.X, c0.Y, c1.X, c1.Y);
                var after = double.NaN;
                if (outlines.Count == 2)
                {
                    var r0 = RackPulse.Core.Geometry.RoomRotationMath.Centroid(outlines[0]);
                    var r1 = RackPulse.Core.Geometry.RoomRotationMath.Centroid(outlines[1]);
                    after = Distance(r0.X, r0.Y, r1.X, r1.Y);
                }

                var relError = before > 0 ? Math.Abs(after - before) / before : double.NaN;
                result["pivot"] = $"{pivot.X:0.###},{pivot.Y:0.###}";
                result["expectedPivot"] = $"{expectedPivot.X:0.###},{expectedPivot.Y:0.###}";
                result["pivotError"] = FiniteOrNull(pivotError);
                result["centroidDistanceBefore"] = Math.Round(before, 3);
                result["centroidDistanceAfter"] = FiniteOrNull(Math.Round(after, 3));
                result["centroidDistanceRelError"] = FiniteOrNull(relError);
                pass &= selection.HighlightedRoomCount == 2
                    && selection.HasBoundingBoxVisual
                    && pivotError < 1e-6 * Math.Max(1, Math.Abs(expectedPivot.X) + Math.Abs(expectedPivot.Y))
                    && relError < 1e-6;
            }

            // El inspector vive al final del panel derecho (con scroll): se desplaza hasta él para que la captura muestre
            // los 6 botones, el NumberBox y «Aplicar giro» completos.
            if (page.FindName("RotateSelectionPanel") is FrameworkElement inspector && inspector.Visibility == Visibility.Visible)
            {
                inspector.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false, VerticalAlignmentRatio = 1.0 });
                await PerfSweepButton.NextFrameAsync();
                await DelayAsync(150);
                await PerfSweepButton.NextFrameAsync();
                result["inspectorInView"] = IsFullyInsideScrollViewport(inspector);
                pass &= result["inspectorInView"] is true;
            }

            // Captura con la vista previa activa: salas giradas, HUD «+N°», asa y panel «Girar selección».
            await capture();
            result["pass"] = pass;
            Log($"ORC-234 giro {angleDeg}° ({roomCount} sala/s): {JsonSerializer.Serialize(result)}");
            return result;
        }
        finally
        {
            rotation.ClearPreview();
            selection.Clear();
            rotation.IsRotationEnabled = rotationWasEnabled;
        }
    }

    /// <summary>Indica si el elemento cabe entero dentro del viewport de su <see cref="ScrollViewer"/> ascendiente más cercano.</summary>
    private static bool IsFullyInsideScrollViewport(FrameworkElement element)
    {
        DependencyObject? node = element;
        ScrollViewer? scroller = null;
        while ((node = VisualTreeHelper.GetParent(node)) is not null)
        {
            if (node is ScrollViewer sv)
            {
                scroller = sv;
                break;
            }
        }

        if (scroller is null || element.ActualHeight <= 0)
        {
            return false;
        }

        var bounds = element.TransformToVisual(scroller).TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
        return bounds.Top >= -0.5 && bounds.Left >= -0.5
            && bounds.Bottom <= scroller.ViewportHeight + 0.5 && bounds.Right <= scroller.ViewportWidth + 0.5;
    }

    /// <summary>Valor serializable en JSON (NaN / infinito → nulo).</summary>
    private static object? FiniteOrNull(double value) => double.IsFinite(value) ? value : null;

    private static double Distance(double x1, double y1, double x2, double y2) =>Math.Sqrt(((x1 - x2) * (x1 - x2)) + ((y1 - y2) * (y1 - y2)));

    private async Task<T> CurrentPageAsync<T>()
        where T : Page
    {
        await WaitUntilAsync(() => _frame?.Content is T { IsLoaded: true }, 10000);
        return _frame?.Content as T ?? throw new InvalidOperationException($"La página actual no es {typeof(T).Name} ({_frame?.Content?.GetType().Name}).");
    }

    // ===================== Captura de ventana =====================

    private async Task<Dictionary<string, object?>> CaptureWindowAsync(string path)
    {
        await PerfSweepButton.NextFrameAsync();
        await PerfSweepButton.NextFrameAsync();
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(_window);
        var (pixels, width, height) = PrintWindowPixels(hwnd);
        var method = "PrintWindow(PW_RENDERFULLCONTENT)";
        if (pixels is null || IsBlank(pixels))
        {
            var content = (UIElement)_window.Content;
            var rtb = new RenderTargetBitmap();
            await rtb.RenderAsync(content);
            var buffer = await rtb.GetPixelsAsync();
            pixels = System.Runtime.InteropServices.WindowsRuntime.WindowsRuntimeBufferExtensions.ToArray(buffer);
            width = rtb.PixelWidth;
            height = rtb.PixelHeight;
            method = "RenderTargetBitmap";
        }

        using (var stream = new InMemoryRandomAccessStream())
        {
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
            encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, (uint)width, (uint)height, 96, 96, pixels);
            await encoder.FlushAsync();
            stream.Seek(0);
            var bytes = new byte[stream.Size];
            using var reader = new DataReader(stream.GetInputStreamAt(0));
            await reader.LoadAsync((uint)stream.Size);
            reader.ReadBytes(bytes);
            await File.WriteAllBytesAsync(path, bytes);
        }

        return new Dictionary<string, object?> { ["method"] = method, ["size"] = $"{width}x{height}" };
    }

    private static bool IsBlank(byte[] bgra)
    {
        long sum = 0;
        var step = Math.Max(4, (bgra.Length / 4 / 4096) * 4);
        for (var i = 0; i + 2 < bgra.Length; i += step)
        {
            sum += bgra[i] + bgra[i + 1] + bgra[i + 2];
        }

        return sum == 0;
    }

    private static (byte[]? Pixels, int Width, int Height) PrintWindowPixels(IntPtr hwnd)
    {
        if (!NativeMethods.GetClientRect(hwnd, out var rect))
        {
            return (null, 0, 0);
        }

        var width = rect.Right - rect.Left;
        var height = rect.Bottom - rect.Top;
        if (width <= 0 || height <= 0)
        {
            return (null, 0, 0);
        }

        var screen = NativeMethods.GetDC(IntPtr.Zero);
        var memDc = NativeMethods.CreateCompatibleDC(screen);
        var info = new NativeMethods.BITMAPINFO
        {
            biSize = Marshal.SizeOf<NativeMethods.BITMAPINFO>(),
            biWidth = width,
            biHeight = -height,
            biPlanes = 1,
            biBitCount = 32,
        };
        var bitmap = NativeMethods.CreateDIBSection(memDc, ref info, 0, out var bits, IntPtr.Zero, 0);
        var old = NativeMethods.SelectObject(memDc, bitmap);
        try
        {
            const uint PwClientOnly = 0x1;
            const uint PwRenderFullContent = 0x2;
            if (!NativeMethods.PrintWindow(hwnd, memDc, PwClientOnly | PwRenderFullContent))
            {
                return (null, 0, 0);
            }

            var pixels = new byte[width * height * 4];
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (var i = 3; i < pixels.Length; i += 4)
            {
                pixels[i] = 255;
            }

            return (pixels, width, height);
        }
        finally
        {
            NativeMethods.SelectObject(memDc, old);
            NativeMethods.DeleteObject(bitmap);
            NativeMethods.DeleteDC(memDc);
            NativeMethods.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private void ResizeWindow(double scale)
    {
        try
        {
            var width = (int)Math.Round(TargetWidth * scale);
            var height = (int)Math.Round(TargetHeight * scale);
            var area = DisplayArea.GetFromWindowId(_window.AppWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            width = Math.Min(width, area.Width);
            height = Math.Min(height, area.Height);
            _window.AppWindow.MoveAndResize(new RectInt32(area.X, area.Y, width, height));
            _window.AppWindow.ResizeClient(new SizeInt32(Math.Min(width, area.Width), Math.Min(height, area.Height)));
            Log($"Ventana: escala {scale:0.##}, cliente {_window.AppWindow.ClientSize.Width}x{_window.AppWindow.ClientSize.Height} px, área de trabajo {area.Width}x{area.Height}");
        }
        catch (Exception ex)
        {
            Error($"ResizeWindow: {ex.Message}");
        }
    }

    // ===================== Utilidades =====================

    private static async Task<bool> WaitUntilAsync(Func<bool> condition, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
            {
                return false;
            }

            await Task.Delay(16);
        }

        return true;
    }

    private static Task DelayAsync(int ms) => Task.Delay(ms);

    private static T? FindDescendant<T>(DependencyObject? root, Func<T, bool> predicate)
        where T : DependencyObject
    {
        if (root is null)
        {
            return null;
        }

        if (root is T match && predicate(match))
        {
            return match;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (FindDescendant(VisualTreeHelper.GetChild(root, i), predicate) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static string? ReadCpuName()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return key?.GetValue("ProcessorNameString") as string;
        }
        catch
        {
            return null;
        }
    }

    private void TryCopy(string from, string to)
    {
        try
        {
            File.Copy(from, to, overwrite: true);
        }
        catch (Exception ex)
        {
            Error($"Copia de {from}: {ex.Message}");
        }
    }

    private void Log(string message)
    {
        var line = string.Create(CultureInfo.InvariantCulture, $"[{DateTime.Now:HH:mm:ss.fff}] {message}");
        _log.AppendLine(line);
        System.Diagnostics.Debug.WriteLine(message);
        try
        {
            File.AppendAllText(LogPath, line + Environment.NewLine, new UTF8Encoding(false));
        }
        catch
        {
            // El registro es best-effort.
        }
    }

    private string LogPath => Path.Combine(_reportDir, "M2-11-autoverify.log");

    private void Error(string message)
    {
        _errors.Add(message);
        Log("ERROR " + message);
    }

    private void Flush()
    {
        try
        {
            _results["errors"] = _errors;
            _results["unhandledExceptions"] = UnhandledErrors;
            _results["finishedAt"] = DateTime.Now.ToString("O", CultureInfo.InvariantCulture);
            var json = JsonSerializer.Serialize(_results, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(_reportDir, "M2-11-resultados.json"), json, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"AutoVerify.Flush: {ex}");
        }
    }

    private static class NativeMethods
    {
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct BITMAPINFO
        {
            public int biSize;
            public int biWidth;
            public int biHeight;
            public short biPlanes;
            public short biBitCount;
            public int biCompression;
            public int biSizeImage;
            public int biXPelsPerMeter;
            public int biYPelsPerMeter;
            public int biClrUsed;
            public int biClrImportant;
            public int bmiColors;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetCursorPos(out POINT point);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool ClientToScreen(IntPtr hwnd, ref POINT point);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern IntPtr WindowFromPoint(POINT point);

        [DllImport("user32.dll")]
        public static extern int GetSystemMetrics(int index);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern uint SendInput(uint count, INPUT[] inputs, int size);

        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT
        {
            public uint Type;
            public MOUSEINPUT Mouse;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT
        {
            public int Dx;
            public int Dy;
            public uint MouseData;
            public uint Flags;
            public uint Time;
            public IntPtr ExtraInfo;
        }

        /// <summary>Mueve el puntero del sistema con entrada real (<c>SendInput</c>, absoluto sobre el escritorio virtual).</summary>
        public static void MovePointer(int x, int y)
        {
            const uint MouseEventMove = 0x0001, MouseEventAbsolute = 0x8000, MouseEventVirtualDesk = 0x4000;
            var left = GetSystemMetrics(76);
            var top = GetSystemMetrics(77);
            var width = Math.Max(2, GetSystemMetrics(78));
            var height = Math.Max(2, GetSystemMetrics(79));
            var input = new INPUT
            {
                Type = 0,
                Mouse = new MOUSEINPUT
                {
                    Dx = (int)Math.Round((x - left) * 65535.0 / (width - 1)),
                    Dy = (int)Math.Round((y - top) * 65535.0 / (height - 1)),
                    Flags = MouseEventMove | MouseEventAbsolute | MouseEventVirtualDesk,
                },
            };
            SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
        }

        [DllImport("user32.dll")]
        public static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool GetClientRect(IntPtr hwnd, out RECT rect);

        [DllImport("user32.dll")]
        public static extern IntPtr GetDC(IntPtr hwnd);

        [DllImport("user32.dll")]
        public static extern int ReleaseDC(IntPtr hwnd, IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll")]
        public static extern IntPtr CreateDIBSection(IntPtr hdc, ref BITMAPINFO info, uint usage, out IntPtr bits, IntPtr section, uint offset);

        [DllImport("gdi32.dll")]
        public static extern IntPtr SelectObject(IntPtr hdc, IntPtr obj);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteObject(IntPtr obj);

        [DllImport("gdi32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DeleteDC(IntPtr hdc);
    }
}
