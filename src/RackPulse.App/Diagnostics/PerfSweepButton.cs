using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Controls.Rack;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Diagnostics;

/// <summary>Resultado de un barrido automático de hover (ADR-002 §9, paso 2).</summary>
public sealed record PerfSweepResult(
    int PortsSwept,
    int MaxOpenPopups,
    int FramesWithoutPopup,
    int PartnerChecks,
    int PartnerHighlightMisses,
    TimeSpan Elapsed,
    int FrameTimeouts,
    int TracePanelChecks = 0,
    int TracePanelMisses = 0);

/// <summary>
/// Botón oculto «Barrido de hover» (ORC-173). Solo se inserta en <c>RackDetailPage.PerfToolbarSlot</c>
/// cuando <see cref="PerfProbe.IsEnabled"/>. Llama a <see cref="RackCanvas.ProbeHover"/> para cada puerto
/// del rack en orden de rejilla y después en orden aleatorio (semilla 42), esperando un
/// <see cref="CompositionTarget.Rendering"/> entre puertos, y vuelca resumen + CSV con <see cref="PerfReport"/>.
/// </summary>
public sealed partial class PerfSweepButton : Button
{
    /// <summary>Semilla fija del orden aleatorio (ADR-002 §9).</summary>
    public const int RandomSeed = 42;

    private readonly RackCanvas _canvas;
    private readonly Func<RackDetailDto?> _rack;
    private bool _running;

    /// <summary>Crea el botón para el lienzo dado; <paramref name="rack"/> devuelve el rack cargado.</summary>
    public PerfSweepButton(RackCanvas canvas, Func<RackDetailDto?> rack)
    {
        _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
        _rack = rack ?? throw new ArgumentNullException(nameof(rack));
        Content = "Barrido de hover";
        VerticalAlignment = VerticalAlignment.Center;
        if (Application.Current.Resources.TryGetValue("RpSubtleButtonStyle", out var style) && style is Style s)
        {
            Style = s;
        }

        ToolTipService.SetToolTip(this, "M2-11: barrido automático de hover (RACKPULSE_PERF=1)");
        Click += OnClick;
    }

    /// <summary>Último resultado del barrido manual, o nulo.</summary>
    public PerfSweepResult? LastResult { get; private set; }

    /// <summary>
    /// Veces que <see cref="NextFrameAsync"/> agotó su espera sin recibir <see cref="CompositionTarget.Rendering"/>
    /// (WinUI 3 no produce fotogramas si no hay nada que redibujar).
    /// </summary>
    public static int FrameTimeouts { get; private set; }

    /// <summary>
    /// Espera al siguiente <see cref="CompositionTarget.Rendering"/> (hilo de UI). Si no llega en
    /// <paramref name="timeoutMs"/> (no había nada que redibujar), continúa igualmente y lo cuenta en
    /// <see cref="FrameTimeouts"/>.
    /// </summary>
    public static async Task NextFrameAsync(int timeoutMs = 250)
    {
        // Nunca se quita un manejador desde dentro de Rendering: se usa siempre el reloj persistente.
        if (clockRefs == 0)
        {
            permanentLease ??= HoldFrameClock();
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        frameWaiters.Add(tcs);
        var finished = await Task.WhenAny(tcs.Task, Task.Delay(timeoutMs));
        if (finished != tcs.Task)
        {
            frameWaiters.Remove(tcs);
            FrameTimeouts++;
        }
    }

    /// <summary>Fotogramas contados por el reloj de fotogramas mientras está retenido.</summary>
    public static long FramesRendered { get; private set; }

    /// <summary>
    /// Mantiene una suscripción persistente a <see cref="CompositionTarget.Rendering"/> durante el barrido.
    /// Con una suscripción de un solo uso que se quita a sí misma, WinUI 3 se salta a veces el resto de
    /// manejadores del mismo fotograma (p. ej. el de <c>PerfProbe.EndOnNextFrame</c>) y no vuelve a
    /// pintar si nada cambia; la suscripción persistente garantiza un evento por fotograma.
    /// </summary>
    public static IDisposable HoldFrameClock()
    {
        if (clockRefs++ == 0)
        {
            CompositionTarget.Rendering += OnClockRendering;
        }

        return new ClockLease();
    }

    private static int clockRefs;
    private static IDisposable? permanentLease;
    private static readonly List<TaskCompletionSource> frameWaiters = new();

    private static void OnClockRendering(object? sender, object e)
    {
        FramesRendered++;
        if (frameWaiters.Count == 0)
        {
            return;
        }

        var waiters = frameWaiters.ToArray();
        frameWaiters.Clear();
        foreach (var waiter in waiters)
        {
            waiter.TrySetResult();
        }
    }

    private sealed class ClockLease : IDisposable
    {
        private bool disposed;

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            if (--clockRefs == 0)
            {
                CompositionTarget.Rendering -= OnClockRendering;
            }
        }
    }

    /// <summary>Puertos del rack en orden de rejilla: equipos de arriba abajo y, dentro, fila y columna.</summary>
    public static IReadOnlyList<PortDto> GridOrder(RackDetailDto rack) =>
        rack.Devices
            .OrderByDescending(d => d.PositionU)
            .SelectMany(d => d.Ports.OrderBy(p => p.Row).ThenBy(p => p.Column).ThenBy(p => p.Number))
            .ToList();

    /// <summary>Permutación de Fisher–Yates con semilla fija.</summary>
    public static IReadOnlyList<PortDto> RandomOrder(IReadOnlyList<PortDto> ports, int seed = RandomSeed)
    {
        var copy = ports.ToArray();
        var random = new Random(seed);
        for (var i = copy.Length - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (copy[i], copy[j]) = (copy[j], copy[i]);
        }

        return copy;
    }

    /// <summary>
    /// Barrido completo (rejilla + aleatorio) sobre <paramref name="canvas"/>. Comprueba en cada puerto que
    /// hay como mucho un <c>Popup</c> abierto (<see cref="VisualTreeHelper.GetOpenPopupsForXamlRoot"/>) y que
    /// la pareja del panel queda resaltada. Al terminar suspende y reanuda el hover para cerrar el tooltip.
    /// </summary>
    /// <remarks>
    /// ORC-206: con <paramref name="tracePanelPort"/> (puerto que expone el marco lateral de Traza física de
    /// <c>RackDetailPage</c>) se comprueba además, tras cada fotograma, que el marco muestra exactamente el puerto barrido.
    /// </remarks>
    public static async Task<PerfSweepResult> RunSweepAsync(RackCanvas canvas, RackDetailDto rack, Action<string>? progress = null, CancellationToken ct = default, Func<PortId?>? tracePanelPort = null)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(rack);

        var started = System.Diagnostics.Stopwatch.StartNew();
        var grid = GridOrder(rack);
        var order = grid.Concat(RandomOrder(grid)).ToList();
        if (int.TryParse(Environment.GetEnvironmentVariable("RACKPULSE_SWEEP_LIMIT"), out var limit) && limit > 0 && limit < order.Count)
        {
            order = order.Take(limit).ToList();
        }

        var maxPopups = 0;
        var framesWithoutPopup = 0;
        var partnerChecks = 0;
        var partnerMisses = 0;
        var swept = 0;
        var panelChecks = 0;
        var panelMisses = 0;

        var timeoutsBefore = FrameTimeouts;
        using var clock = HoldFrameClock();
        await NextFrameAsync();
        foreach (var port in order)
        {
            ct.ThrowIfCancellationRequested();
            canvas.ProbeHover(port.Id);
            swept++;
            if (progress is not null && swept % 200 == 0)
            {
                progress($"{swept}/{order.Count} puertos · {started.ElapsedMilliseconds} ms · esperas agotadas {FrameTimeouts - timeoutsBefore}");
            }

            // Pareja (resaltado inmediato, sin esperar fotograma).
            if (canvas.TryGetTrace(port.Id, out var trace)
                && (trace.PatchPanelPortId ?? trace.PatchedDevicePortId) is PortId partner
                && canvas.GetChassisForPort(partner) is not null)
            {
                partnerChecks++;
                if (!canvas.IsPortHighlighted(partner) || !canvas.IsPortHighlighted(port.Id))
                {
                    partnerMisses++;
                }
            }

            var waitStart = PerfProbe.Begin("sweep.frame.wait");
            await NextFrameAsync(1000);
            PerfProbe.End("sweep.frame.wait", waitStart);

            if (tracePanelPort is not null)
            {
                panelChecks++;
                if (tracePanelPort() != port.Id)
                {
                    panelMisses++;
                }
            }

            if (canvas.XamlRoot is { } root)
            {
                var open = VisualTreeHelper.GetOpenPopupsForXamlRoot(root).Count;
                maxPopups = Math.Max(maxPopups, open);
                if (open == 0)
                {
                    framesWithoutPopup++;
                }
            }
        }

        canvas.SuspendHover();
        canvas.ResumeHover();
        started.Stop();
        return new PerfSweepResult(swept, maxPopups, framesWithoutPopup, partnerChecks, partnerMisses, started.Elapsed, FrameTimeouts - timeoutsBefore, panelChecks, panelMisses);
    }

    private async void OnClick(object sender, RoutedEventArgs e)
    {
        if (_running || _rack() is not { } rack)
        {
            return;
        }

        _running = true;
        IsEnabled = false;
        try
        {
            Content = "Barriendo…";
            var result = await RunSweepAsync(_canvas, rack);
            LastResult = result;
            var summaries = PerfReport.Summarize();
            var path = PerfReport.ExportCsv(_canvas.ActualTheme.ToString());
            System.Diagnostics.Debug.WriteLine(PerfReport.Format(summaries));
            System.Diagnostics.Debug.WriteLine($"PerfSweep: {result} → {path}");

            var frame = summaries.FirstOrDefault(s => s.Metric == "hover.frame");
            Content = frame is null
                ? "Barrido de hover"
                : string.Create(System.Globalization.CultureInfo.CurrentCulture, $"hover.frame p95 {frame.P95:0.0} ms");
            ToolTipService.SetToolTip(this, $"{result.PortsSwept} puertos · popups máx. {result.MaxOpenPopups} · CSV: {path}");
        }
        catch (Exception ex)
        {
            Content = "Barrido: error";
            ToolTipService.SetToolTip(this, ex.Message);
        }
        finally
        {
            _running = false;
            IsEnabled = true;
        }
    }
}
