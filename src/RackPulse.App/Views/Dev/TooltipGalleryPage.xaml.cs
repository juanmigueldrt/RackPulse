using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Controls.Tooltip;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Views.Dev;

/// <summary>
/// Página de desarrollo para GATE-01: muestra los 8 casos de traza del mock lado a lado
/// con <see cref="PortTraceTooltip"/>, y permite alternar Dark/Light en la propia página.
/// Solo usa <see cref="IRackQueryService"/> e <see cref="IPortTraceTooltipService"/>.
/// </summary>
public sealed partial class TooltipGalleryPage : Page
{
    private static readonly GalleryCase[] Cases =
    {
        new("1. Cadena completa", "SW-Core-01 p14 → PP-01 p14 → R-114 → PC-REC-002", "SW-Core-01", 14,
            t => t.Completeness == TraceCompleteness.Complete && t.Hops.Count == 4 && t.PatchedDevicePortId is null && !HasPoe(t)),
        new("2. MissingPatchCord", "PP-02 p5 sin latiguillo hacia switch", "PP-02", 5,
            t => t.Completeness == TraceCompleteness.MissingPatchCord),
        new("3. NoWallOutlet", "SW-Core-01 p24 → PP-01 p24 sin roseta", "SW-Core-01", 24,
            t => t.Completeness == TraceCompleteness.NoWallOutlet),
        new("4. NoEndpoint", "SW-Core-01 p20 → PP-01 p20 → R-120 sin equipo", "SW-Core-01", 20,
            t => t.Completeness == TraceCompleteness.NoEndpoint),
        new("5. Free", "SW-Core-01 p29 sin cable", "SW-Core-01", 29,
            t => t.Completeness == TraceCompleteness.Free),
        new("6. Uplink SFP+", "SW-Core-01 p49 ↔ SW-Core-02 p49 (10GbE)", "SW-Core-01", 49,
            t => t.Hops.Count == 2 && t.Hops[0].Kind == TraceHopKind.RackDevice && t.Hops[1].Kind == TraceHopKind.RackDevice),
        new("7. PoE", "SW-Core-01 p1 PoE → PP-01 p1 → R-101 → CAM-Entrada-01", "SW-Core-01", 1,
            t => t.Completeness == TraceCompleteness.Complete && t.Hops.Count == 4 && HasPoe(t)),
        new("8. Simetría desde Patch Panel", "PP-01 p14 devuelve los mismos saltos que SW-Core-01 p14", "PP-01", 14,
            t => t.Completeness == TraceCompleteness.Complete && t.Hops.Count == 4 && t.PatchedDevicePortId is not null),
    };

    private readonly IRackQueryService _racks;
    private readonly IPortTraceTooltipService _traces;
    private bool _loaded;

    /// <summary>Crea la página resolviendo los servicios de contratos desde el contenedor.</summary>
    public TooltipGalleryPage()
    {
        _racks = App.Services.GetRequiredService<IRackQueryService>();
        _traces = App.Services.GetRequiredService<IPortTraceTooltipService>();
        InitializeComponent();
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        UpdateThemeButton();
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        try
        {
            await LoadAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = $"Error al cargar las trazas: {ex.Message}";
        }
    }

    private async Task LoadAsync()
    {
        // Índice (equipo, número de puerto) → PortId y todas las trazas de todos los racks.
        var portIndex = new Dictionary<(string Device, int Number), PortId>();
        var allTraces = new List<PortTraceDto>();

        var summaries = await _racks.GetRacksAsync();
        foreach (var summary in summaries)
        {
            var detailTask = _racks.GetRackAsync(summary.Id);
            var tracesTask = _traces.GetTracesForRackAsync(summary.Id);
            await Task.WhenAll(detailTask, tracesTask);

            if (detailTask.Result is { } detail)
            {
                foreach (var device in detail.Devices)
                {
                    foreach (var port in device.Ports)
                    {
                        portIndex.TryAdd((device.Name, port.Number), port.Id);
                    }
                }
            }

            allTraces.AddRange(tracesTask.Result.Values);
        }

        // Orden estable para el respaldo por predicado.
        allTraces.Sort(static (a, b) => string.CompareOrdinal(a.Hops.Count > 0 ? a.Hops[0].Title : string.Empty, b.Hops.Count > 0 ? b.Hops[0].Title : string.Empty));

        var found = 0;
        for (var i = 0; i < Cases.Length; i++)
        {
            var c = Cases[i];
            PortTraceDto? trace = null;

            if (portIndex.TryGetValue((c.Device, c.PortNumber), out var portId))
            {
                trace = await _traces.GetTraceAsync(portId);
            }

            // Respaldo si el seed cambia: primer caso que cumpla el patrón.
            trace ??= allTraces.FirstOrDefault(c.Fallback);
            if (trace is not null)
            {
                found++;
            }

            (i < 4 ? RowA : RowB).Children.Add(BuildCard(c, trace));
        }

        StatusText.Text = $"{found} de {Cases.Length} casos cargados · {summaries.Count} rack(s) · tema {ActualTheme}";
    }

    private static FrameworkElement BuildCard(GalleryCase c, PortTraceDto? trace)
    {
        var panel = new StackPanel { Spacing = 4, Width = 320 };
        panel.Children.Add(new TextBlock
        {
            Text = c.Label,
            Style = (Style)Application.Current.Resources["RpSubtitleTextStyle"],
        });
        panel.Children.Add(new TextBlock
        {
            Text = c.Description,
            Style = (Style)Application.Current.Resources["RpCaptionTextStyle"],
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8),
        });

        if (trace is null)
        {
            panel.Children.Add(new TextBlock
            {
                Text = "Caso no encontrado en el mock.",
                Style = (Style)Application.Current.Resources["RpCaptionTextStyle"],
            });
            return panel;
        }

        var tooltip = new PortTraceTooltip { HorizontalAlignment = HorizontalAlignment.Left };
        tooltip.SetTrace(trace);
        panel.Children.Add(tooltip);
        return panel;
    }

    private void ThemeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        RequestedTheme = ActualTheme == ElementTheme.Light ? ElementTheme.Dark : ElementTheme.Light;
        UpdateThemeButton();
        StatusText.Text = $"Tema de la página: {RequestedTheme}";
    }

    private void UpdateThemeButton()
    {
        var current = RequestedTheme == ElementTheme.Default ? ActualTheme : RequestedTheme;
        ThemeToggleButton.Content = current == ElementTheme.Light ? "Cambiar a Dark" : "Cambiar a Light";
    }

    private static bool HasPoe(PortTraceDto trace) =>
        trace.Hops.Count > 0 && trace.Hops[0].Details.Contains("PoE");

    private sealed record GalleryCase(
        string Label,
        string Description,
        string Device,
        int PortNumber,
        Func<PortTraceDto, bool> Fallback);
}
