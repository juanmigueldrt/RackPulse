using System.Diagnostics;
using System.Reflection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// OPT-B0 (ORC-240): cierra la métrica <c>nav.&lt;PageKey&gt;</c> de <see cref="PerfProbe"/> en el primer fotograma
/// posterior a <c>Loaded</c> de la página en el que su ViewModel ya no está cargando (<c>IsLoading == false</c>, si la
/// página expone <c>ViewModel.IsLoading</c>). Solo se usa con <c>RACKPULSE_PERF=1</c>; sin la sonda no se engancha nada.
/// </summary>
/// <remarks>
/// Todo ocurre en el hilo de UI. Una navegación nueva descarta la medición pendiente de la anterior (no se registra), y
/// tras <see cref="TimeoutMs"/> se registra igualmente para no dejar el manejador de fotograma colgado.
/// </remarks>
internal static class NavigationPerfTracker
{
    /// <summary>Tope de espera de la carga tras <c>Loaded</c>.</summary>
    public const int TimeoutMs = 20000;

    private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;
    private static int generation;

    /// <summary>Empieza a seguir la página recién navegada en <paramref name="frame"/>.</summary>
    /// <param name="frame">Frame de contenido (su <c>Content</c> ya es la página nueva).</param>
    /// <param name="pageKey">Clave de la página.</param>
    /// <param name="startTimestamp">Marca de <see cref="PerfProbe.Begin"/> tomada antes de <c>Frame.Navigate</c>.</param>
    public static void Track(Frame frame, string pageKey, long startTimestamp)
    {
        if (!PerfProbe.IsEnabled || startTimestamp == 0)
        {
            return;
        }

        var current = ++generation;
        var metric = "nav." + pageKey;
        if (frame.Content is not FrameworkElement page)
        {
            PerfProbe.EndOnNextFrame(metric, startTimestamp);
            return;
        }

        if (page.IsLoaded)
        {
            WaitForIdleFrame(page, metric, startTimestamp, current);
            return;
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            page.Loaded -= OnLoaded;
            WaitForIdleFrame(page, metric, startTimestamp, current);
        }

        page.Loaded += OnLoaded;
    }

    private static void WaitForIdleFrame(FrameworkElement page, string metric, long startTimestamp, int current)
    {
        var viewModel = page.GetType().GetProperty("ViewModel", BindingFlags.Public | BindingFlags.Instance)?.GetValue(page)
            ?? page.DataContext;
        var isLoading = viewModel?.GetType().GetProperty("IsLoading", BindingFlags.Public | BindingFlags.Instance);
        if (isLoading is not null && isLoading.PropertyType != typeof(bool))
        {
            isLoading = null;
        }

        void OnRendering(object? sender, object e)
        {
            if (current != generation)
            {
                CompositionTarget.Rendering -= OnRendering;
                return;
            }

            var loading = isLoading is not null && isLoading.GetValue(viewModel) is true;
            var elapsedMs = (Stopwatch.GetTimestamp() - startTimestamp) * TicksToMs;
            if (loading && elapsedMs < TimeoutMs)
            {
                return;
            }

            CompositionTarget.Rendering -= OnRendering;
            PerfProbe.End(metric, startTimestamp);
        }

        CompositionTarget.Rendering += OnRendering;
    }
}
