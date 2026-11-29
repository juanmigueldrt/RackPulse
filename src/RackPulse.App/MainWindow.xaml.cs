using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Search;
using RackPulse.Contracts.Search;
using Windows.Foundation;
using Windows.Graphics;

namespace RackPulse.App;

/// <summary>
/// Ventana principal. Aloja el shell de navegación y, en la barra de título personalizada, la búsqueda global
/// <c>Ctrl+K</c> (ORC-201).
/// </summary>
public sealed partial class MainWindow : Window
{
    /// <summary>Espera tras la última pulsación antes de consultar (evita consultas redundantes al teclear).</summary>
    private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(130);

    private const int MaxResultsPerCategory = 6;

    private CancellationTokenSource? _searchCts;
    private string? _rowsQuery;

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Title = "RackPulse";
        AppWindow.SetIcon("Assets/AppIcon.ico");
        AppWindow.Resize(new SizeInt32(1360, 860));

        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        SetTitleBar(AppTitleBar);

        // La caja de búsqueda vive dentro de la zona de arrastre: hay que declararla «Passthrough» y
        // recalcularla cada vez que cambia su rectángulo o la escala del monitor.
        AppTitleBar.SizeChanged += (_, _) => UpdateTitleBarLayout();
        AppTitleBar.Loaded += AppTitleBar_Loaded;

        App.Services.GetRequiredService<IThemeService>().Initialize(this, RootGrid);
    }

    // ===================== Barra de título =====================

    private void AppTitleBar_Loaded(object sender, RoutedEventArgs e)
    {
        AppTitleBar.Loaded -= AppTitleBar_Loaded;
        if (AppTitleBar.XamlRoot is { } root)
        {
            root.Changed += (_, _) => UpdateTitleBarLayout();
        }

        UpdateTitleBarLayout();
    }

    private void GlobalSearchBox_SizeChanged(object sender, SizeChangedEventArgs e) => UpdateTitleBarLayout();

    /// <summary>
    /// Reserva los huecos de los botones del sistema y marca el <c>AutoSuggestBox</c> como región interactiva
    /// (<see cref="NonClientRegionKind.Passthrough"/>): el resto de la barra sigue arrastrando la ventana.
    /// </summary>
    private void UpdateTitleBarLayout()
    {
        if (AppTitleBar.XamlRoot is not { } root)
        {
            return;
        }

        var scale = root.RasterizationScale;
        if (scale <= 0)
        {
            return;
        }

        var titleBar = AppWindow.TitleBar;
        LeftInsetColumn.Width = new GridLength(Math.Max(0, titleBar.LeftInset / scale));
        RightInsetColumn.Width = new GridLength(Math.Max(0, titleBar.RightInset / scale));

        if (GlobalSearchBox.ActualWidth <= 0 || GlobalSearchBox.ActualHeight <= 0)
        {
            return;
        }

        try
        {
            var bounds = GlobalSearchBox.TransformToVisual(null)
                .TransformBounds(new Rect(0, 0, GlobalSearchBox.ActualWidth, GlobalSearchBox.ActualHeight));
            var rect = new RectInt32(
                (int)Math.Round(bounds.X * scale),
                (int)Math.Round(bounds.Y * scale),
                (int)Math.Round(bounds.Width * scale),
                (int)Math.Round(bounds.Height * scale));

            InputNonClientPointerSource.GetForWindowId(AppWindow.Id)
                .SetRegionRects(NonClientRegionKind.Passthrough, new[] { rect });
        }
        catch (ArgumentException)
        {
            // La caja aún no está en el árbol visual: se recalcula en el siguiente SizeChanged.
        }
    }

    // ===================== Búsqueda global (Ctrl+K) =====================

    /// <summary>Ctrl+K desde cualquier página: enfoca la búsqueda y selecciona el texto actual.</summary>
    private void SearchAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        GlobalSearchBox.Focus(FocusState.Keyboard);

        if (FindDescendant<TextBox>(GlobalSearchBox) is { } textBox)
        {
            textBox.SelectAll();
        }

        if (!string.IsNullOrWhiteSpace(GlobalSearchBox.Text) && _rowsQuery == GlobalSearchBox.Text)
        {
            GlobalSearchBox.IsSuggestionListOpen = true;
        }
    }

    /// <summary>Escape: primero cierra el desplegable; después limpia y devuelve el foco a la página.</summary>
    private void SearchEscape_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        if (GlobalSearchBox.IsSuggestionListOpen)
        {
            GlobalSearchBox.IsSuggestionListOpen = false;
            return;
        }

        ResetSearch();
        Shell.Focus(FocusState.Programmatic);
    }

    /// <summary>Consulta con debounce; cada pulsación cancela la consulta anterior.</summary>
    private async void GlobalSearchBox_TextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
        {
            return;
        }

        var text = sender.Text;
        var cts = RestartSearch();
        if (string.IsNullOrWhiteSpace(text))
        {
            sender.ItemsSource = null;
            _rowsQuery = null;
            sender.IsSuggestionListOpen = false;
            return;
        }

        try
        {
            await Task.Delay(SearchDebounce, cts.Token).ConfigureAwait(true);
            var rows = await RunSearchAsync(text, cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested || sender.Text != text)
            {
                return;
            }

            ShowRows(rows, text);
        }
        catch (OperationCanceledException)
        {
            // Se escribió otra letra: la consulta nueva sustituye a esta.
        }
    }

    /// <summary>
    /// Enter o clic. Un resultado navega; un encabezado o mensaje no hace nada (el desplegable sigue abierto).
    /// Enter sin elegir fila salta al resultado más relevante.
    /// </summary>
    private async void GlobalSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is GlobalSearchResultSuggestion chosen)
        {
            NavigateTo(chosen.Result);
            return;
        }

        if (args.ChosenSuggestion is not null)
        {
            // Encabezado de grupo o mensaje: no navega; se reabre la lista tras el cierre automático del control.
            DispatcherQueue.TryEnqueue(() => sender.IsSuggestionListOpen = true);
            return;
        }

        var text = args.QueryText;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        IReadOnlyList<GlobalSearchSuggestion>? rows = _rowsQuery == text ? sender.ItemsSource as IReadOnlyList<GlobalSearchSuggestion> : null;
        if (rows is null)
        {
            // Enter antes de que venza el debounce: se consulta ya.
            var cts = RestartSearch();
            try
            {
                rows = await RunSearchAsync(text, cts.Token).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            if (cts.IsCancellationRequested || sender.Text != text)
            {
                return;
            }
        }

        var best = rows.OfType<GlobalSearchResultSuggestion>()
            .OrderByDescending(r => r.Result.MatchScore)
            .FirstOrDefault();
        if (best is not null)
        {
            NavigateTo(best.Result);
        }
        else
        {
            ShowRows(rows, text);
        }
    }

    private CancellationTokenSource RestartSearch()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        return _searchCts;
    }

    private static async Task<IReadOnlyList<GlobalSearchSuggestion>> RunSearchAsync(string text, CancellationToken ct)
    {
        // El registro en DI llega con el cierre de la ola (ServiceCollectionExtensions): sin él, se avisa sin romper.
        var service = App.Services.GetService<IGlobalSearchService>();
        if (service is null)
        {
            return new GlobalSearchSuggestion[] { new GlobalSearchMessageSuggestion("La búsqueda global no está disponible") };
        }

        try
        {
            var groups = await service.SearchAsync(text, MaxResultsPerCategory, ct).ConfigureAwait(true);
            return GlobalSearchSuggestion.Flatten(groups, text);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"MainWindow: búsqueda global fallida: {ex}");
            return new GlobalSearchSuggestion[] { new GlobalSearchMessageSuggestion("No se pudo completar la búsqueda") };
        }
    }

    private void ShowRows(IReadOnlyList<GlobalSearchSuggestion> rows, string query)
    {
        GlobalSearchBox.ItemsSource = rows;
        _rowsQuery = query;
        // Si el usuario ya se fue de la caja mientras llegaba la respuesta, no se le abre el desplegable encima.
        GlobalSearchBox.IsSuggestionListOpen = rows.Count > 0 && IsSearchBoxFocused();
    }

    /// <summary>
    /// Indica si el foco está dentro de la búsqueda. <c>AutoSuggestBox.FocusState</c> no sirve: el foco real lo
    /// tiene su <c>TextBox</c> interno (o una fila del desplegable, que vive en un <c>Popup</c>).
    /// </summary>
    private bool IsSearchBoxFocused()
    {
        if (GlobalSearchBox.XamlRoot is not { } root || FocusManager.GetFocusedElement(root) is not DependencyObject focused)
        {
            return false;
        }

        if (focused is ListViewItem { Content: GlobalSearchSuggestion })
        {
            return true;
        }

        for (var current = focused; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, GlobalSearchBox))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Salto al destino: rack con puerto resaltado y tooltip abierto, rack con equipo seleccionado o, si el elemento
    /// no llega a ningún rack, su página de lista ya filtrada.
    /// </summary>
    private void NavigateTo(GlobalSearchResultDto result)
    {
        var navigation = App.Services.GetRequiredService<INavigationService>();
        var navigated = result switch
        {
            { TargetRackId: Guid rackId } => navigation.NavigateTo(
                PageKeys.RackDetail,
                RackNavigationRequest.FromIds(rackId, result.TargetPortId, result.TargetDeviceId, openTooltip: result.TargetPortId is not null)),
            { Category: GlobalSearchCategory.Outlet } => navigation.NavigateTo(PageKeys.Outlets, new ListFilterRequest(result.Title)),
            { Category: GlobalSearchCategory.Endpoint } => navigation.NavigateTo(PageKeys.Endpoints, new ListFilterRequest(result.Title)),
            _ => navigation.NavigateTo(PageKeys.Racks),
        };

        if (!navigated)
        {
            Debug.WriteLine($"MainWindow: no se pudo navegar al resultado '{result.Title}'.");
        }

        ResetSearch();
        Shell.Focus(FocusState.Programmatic);
    }

    private void ResetSearch()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _rowsQuery = null;
        GlobalSearchBox.IsSuggestionListOpen = false;
        GlobalSearchBox.ItemsSource = null;
        GlobalSearchBox.Text = string.Empty;
    }

    private static T? FindDescendant<T>(DependencyObject root)
        where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
            {
                return match;
            }

            if (FindDescendant<T>(child) is { } nested)
            {
                return nested;
            }
        }

        return null;
    }
}
