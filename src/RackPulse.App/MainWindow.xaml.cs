using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Search;
using RackPulse.Contracts.CommandPalette;
using RackPulse.Contracts.Search;
using RackPulse.Core.CommandPalette;
using RackPulse.Core.Windowing;
using Windows.Foundation;
using Windows.Graphics;
using Windows.UI.ViewManagement;

namespace RackPulse.App;

/// <summary>
/// Ventana principal. Aloja el shell de navegación y, en la barra de título personalizada, la búsqueda global
/// <c>Ctrl+K</c> (ORC-201), que también es la paleta de comandos ejecutable (P3 · ORC-226): con el prefijo «&gt;» solo
/// muestra acciones; sin él, añade la sección «Acciones» encima de los resultados de entidades.
/// </summary>
public sealed partial class MainWindow : Window
{
    /// <summary>Espera tras la última pulsación antes de consultar (evita consultas redundantes al teclear).</summary>
    private static readonly TimeSpan SearchDebounce = TimeSpan.FromMilliseconds(130);

    private const int MaxResultsPerCategory = 6;

    /// <summary>Máximo de acciones mostradas en la búsqueda combinada (sin «&gt;»).</summary>
    private const int MaxActionsInSearch = 5;

    private CancellationTokenSource? _searchCts;
    private string? _rowsQuery;
    private readonly UISettings _uiSettings = new();

    public MainWindow()
    {
        InitializeComponent();
        AppWindow.Title = "RackPulse";
        AppWindow.SetIcon("Assets/AppIcon.ico");
        ApplyInitialPlacement();

        ExtendsContentIntoTitleBar = true;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Tall;
        SetTitleBar(AppTitleBar);

        // La caja de búsqueda vive dentro de la zona de arrastre: hay que declararla «Passthrough» y
        // recalcularla cada vez que cambia su rectángulo o la escala del monitor.
        AppTitleBar.SizeChanged += (_, _) => UpdateTitleBarLayout();
        AppTitleBar.Loaded += AppTitleBar_Loaded;

        App.Services.GetRequiredService<IThemeService>().Initialize(this, RootGrid);

        // ORC-248: Mica si el sistema lo soporta y no hay alto contraste; si no, fondo sólido temático.
        ApplyBackdrop();
        _uiSettings.ColorValuesChanged += UiSettings_ColorValuesChanged;
        Closed += (_, _) => _uiSettings.ColorValuesChanged -= UiSettings_ColorValuesChanged;
        // ORC-257: al cerrar la app se cancela el barrido de descubrimiento en curso (sin bloquear el hilo de interfaz).
        Closed += (_, _) => _ = App.Services.GetService<RackPulse.Data.Discovery.SqliteNetworkDiscoveryService>()?.DisposeAsync();
        // ORC-258: igual con la importación SNMP en curso (sin esto la tarea seguiría viva hasta su propio timeout).
        Closed += (_, _) => _ = App.Services.GetService<RackPulse.Data.Snmp.SqliteSnmpTopologyImportService>()?.DisposeAsync();

        // P3 · ORC-222: LanguageChanged llega en este hilo; la caja Ctrl+K (x:Uid «Shell_Search») se repinta en caliente.
        if (App.Services.GetService<LocalizationService>() is { } localization)
        {
            localization.AttachDispatcher(DispatcherQueue);
            localization.LanguageChanged += Localization_LanguageChanged;
            Closed += (_, _) => localization.LanguageChanged -= Localization_LanguageChanged;
        }
    }

    /// <summary>P3 · ORC-222 — Textos de la barra de título en el idioma nuevo (el resto lo refresca el shell).</summary>
    private void Localization_LanguageChanged(object? sender, RackPulse.Contracts.Localization.LanguageChangedEventArgs e)
    {
        if (sender is not RackPulse.Contracts.Localization.ILocalizationService localization)
        {
            return;
        }

        GlobalSearchBox.PlaceholderText = localization.GetString("Shell_Search.PlaceholderText");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(GlobalSearchBox, localization.GetString("Shell_Search.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name"));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(GlobalSearchBox, localization.GetString("Shell_Search.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.HelpText"));
        ResetSearch();
    }

    // ===================== Material (Mica + fallback) =====================

    // ColorValuesChanged llega fuera del hilo de UI y también al cambiar el alto contraste.
    private void UiSettings_ColorValuesChanged(UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(ApplyBackdrop);

    /// <summary>
    /// Mica Base (MicaBackdrop gestiona foco y tema claro/oscuro) con <see cref="MicaController.IsSupported"/> y sin alto
    /// contraste. Sin Mica (Windows 10, RDP/GPU sin soporte) o con alto contraste: sin backdrop y con el fondo sólido
    /// del Design System (<c>SolidBackdropFallback</c>, reactivo a Light/Dark/HighContrast vía ThemeResource).
    /// </summary>
    private void ApplyBackdrop()
    {
        var useMica = MicaController.IsSupported() && !ThemeService.IsHighContrast();
        SystemBackdrop = useMica ? new MicaBackdrop { Kind = MicaKind.Base } : null;
        
        Debug.WriteLine($"MainWindow: material {(useMica ? "Mica" : "fondo sólido (fallback)")}");
    }

    // ===================== Colocación inicial =====================

    /// <summary>Tamaño lógico de la ventana cuando se abre centrada (se multiplica por la escala del monitor).</summary>
    private static readonly SizeInt32 CenteredLogicalSize = new(1360, 860);

    /// <summary>
    /// Colocación al arrancar según la resolución física del monitor: mayor que Full HD (1920×1080) en alguna
    /// dimensión y no menor en la otra → ventana centrada en el área de trabajo; Full HD o menor → maximizada.
    /// El tamaño centrado se fija siempre primero: es el que recupera la ventana al dejar de estar maximizada.
    /// La autoverificación (<c>RACKPULSE_AUTO_VERIFY=1</c>) fija después su propio tamaño y no puede hacerlo sobre
    /// una ventana maximizada, así que en ese modo nunca se maximiza.
    /// </summary>
    private void ApplyInitialPlacement()
    {
        var area = DisplayArea.GetFromWindowId(AppWindow.Id, DisplayAreaFallback.Primary);
        var placement = WindowPlacementPolicy.Decide(area.OuterBounds.Width, area.OuterBounds.Height);
        var autoVerify = Environment.GetEnvironmentVariable("RACKPULSE_AUTO_VERIFY") == "1";

        var scale = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this)) / 96.0;
        if (scale <= 0)
        {
            scale = 1;
        }

        var work = area.WorkArea;
        var size = WindowPlacementPolicy.FitCentered(
            (int)Math.Round(CenteredLogicalSize.Width * scale),
            (int)Math.Round(CenteredLogicalSize.Height * scale),
            work.Width,
            work.Height);
        AppWindow.MoveAndResize(new RectInt32(
            work.X + ((work.Width - size.Width) / 2),
            work.Y + ((work.Height - size.Height) / 2),
            size.Width,
            size.Height));

        if (placement == InitialWindowPlacement.Maximized && !autoVerify && AppWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.Maximize();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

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

    /// <summary>
    /// P3 · ORC-226 — Ctrl+Shift+P: enfoca la caja en modo acciones («&gt; ») y lista todas las acciones disponibles.
    /// </summary>
    private async void CommandPaletteAccelerator_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        GlobalSearchBox.Focus(FocusState.Keyboard);
        if (!CommandPaletteQuery.Parse(GlobalSearchBox.Text).ActionsOnly)
        {
            GlobalSearchBox.Text = CommandPaletteQuery.ActionPrefix + " ";
        }

        if (FindDescendant<TextBox>(GlobalSearchBox) is { } textBox)
        {
            textBox.Select(textBox.Text.Length, 0);
        }

        var text = GlobalSearchBox.Text;
        var cts = RestartSearch();
        try
        {
            var rows = await RunSearchAsync(text, cts.Token).ConfigureAwait(true);
            if (!cts.IsCancellationRequested && GlobalSearchBox.Text == text)
            {
                ShowRows(rows, text);
            }
        }
        catch (OperationCanceledException)
        {
            // Se escribió otra letra: la consulta nueva sustituye a esta.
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
    /// Enter o clic. Un resultado navega; una acción (ORC-226) se ejecuta; un encabezado o mensaje no hace nada (el
    /// desplegable sigue abierto). Enter sin elegir fila salta al resultado más relevante o, en modo «&gt;» (o si no hay
    /// entidades), ejecuta la primera acción.
    /// </summary>
    private async void GlobalSearchBox_QuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is not null)
        {
            await SubmitChosenSuggestionAsync(sender, args.ChosenSuggestion);
            return;
        }

        var text = args.QueryText;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var rows = await GetSubmittedRowsAsync(sender, text);
        if (rows is null)
        {
            return;
        }

        if (CommandPaletteQuery.Parse(text).ActionsOnly)
        {
            await SubmitActionsOnlyAsync(rows, text);
            return;
        }

        await SubmitBestRowAsync(rows, text);
    }

    /// <summary>Fila elegida explícitamente: navega al resultado, ejecuta la acción o reabre la lista (encabezados/mensajes).</summary>
    private async Task SubmitChosenSuggestionAsync(AutoSuggestBox sender, object chosen)
    {
        switch (chosen)
        {
            case GlobalSearchResultSuggestion result:
                NavigateTo(result.Result);
                break;
            case GlobalSearchActionSuggestion action:
                await ExecuteActionAsync(action.Action);
                break;
            default:
                // Encabezado de grupo o mensaje: no navega; se reabre la lista tras el cierre automático del control.
                DispatcherQueue.TryEnqueue(() => sender.IsSuggestionListOpen = true);
                break;
        }
    }

    /// <summary>
    /// Filas para <paramref name="text"/>: las ya mostradas si corresponden a esa consulta o, si Enter llega antes de que
    /// venza el debounce, una consulta inmediata. Devuelve <c>null</c> si la consulta se cancela o el texto cambió.
    /// </summary>
    private async Task<IReadOnlyList<GlobalSearchSuggestion>?> GetSubmittedRowsAsync(AutoSuggestBox sender, string text)
    {
        if (_rowsQuery == text && sender.ItemsSource is IReadOnlyList<GlobalSearchSuggestion> shown)
        {
            return shown;
        }

        var cts = RestartSearch();
        IReadOnlyList<GlobalSearchSuggestion> rows;
        try
        {
            rows = await RunSearchAsync(text, cts.Token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return null;
        }

        return cts.IsCancellationRequested || sender.Text != text ? null : rows;
    }

    /// <summary>Modo «&gt;»: ejecuta la primera acción o, si no hay ninguna, muestra las filas.</summary>
    private async Task SubmitActionsOnlyAsync(IReadOnlyList<GlobalSearchSuggestion> rows, string text)
    {
        var firstAction = rows.OfType<GlobalSearchActionSuggestion>().FirstOrDefault();
        if (firstAction is not null)
        {
            await ExecuteActionAsync(firstAction.Action);
            return;
        }

        ShowRows(rows, text);
    }

    /// <summary>Navega al resultado más relevante; si no hay entidades, ejecuta la primera acción; si tampoco, muestra las filas.</summary>
    private async Task SubmitBestRowAsync(IReadOnlyList<GlobalSearchSuggestion> rows, string text)
    {
        var best = rows.OfType<GlobalSearchResultSuggestion>()
            .OrderByDescending(r => r.Result.MatchScore)
            .FirstOrDefault();
        if (best is not null)
        {
            NavigateTo(best.Result);
            return;
        }

        var firstAction = rows.OfType<GlobalSearchActionSuggestion>().FirstOrDefault();
        if (firstAction is not null)
        {
            await ExecuteActionAsync(firstAction.Action);
            return;
        }

        ShowRows(rows, text);
    }

    /// <summary>
    /// P3 · ORC-226 — Ejecuta una acción de la paleta: cierra el desplegable y limpia la caja antes (la acción puede abrir
    /// un diálogo o navegar); si falla, vuelve a la caja con el motivo en el desplegable. Nunca lanza.
    /// </summary>
    private async Task ExecuteActionAsync(CommandPaletteActionDto action)
    {
        var palette = App.Services.GetService<ICommandPaletteService>();
        ResetSearch();
        Shell.Focus(FocusState.Programmatic);
        if (palette is null)
        {
            return;
        }

        bool executed;
        try
        {
            executed = await palette.ExecuteAsync(action.Id).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"MainWindow: acción '{action.Id}' fallida: {ex}");
            executed = false;
        }

        if (executed)
        {
            return;
        }

        var reason = (palette as CommandPaletteService)?.LastFailure?.Message ?? CommandPaletteStrings.ActionUnavailable;
        var message = string.Format(System.Globalization.CultureInfo.CurrentCulture, CommandPaletteStrings.ExecutionFailedFormat, action.Title, reason);
        GlobalSearchBox.Focus(FocusState.Programmatic);
        GlobalSearchBox.ItemsSource = new GlobalSearchSuggestion[] { new GlobalSearchMessageSuggestion(message) };
        _rowsQuery = null;
        GlobalSearchBox.IsSuggestionListOpen = true;
    }

    private CancellationTokenSource RestartSearch()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        return _searchCts;
    }

    /// <summary>
    /// Consulta combinada: con «&gt;» solo acciones de la paleta; sin él, acciones que casen (sección «Acciones») +
    /// resultados de la búsqueda global de entidades.
    /// </summary>
    internal static async Task<IReadOnlyList<GlobalSearchSuggestion>> RunSearchAsync(string text, CancellationToken ct)
    {
        // OPT-B0 (ORC-240): search.query solo con RACKPULSE_PERF=1.
        var perfStart = RackPulse.App.Diagnostics.PerfProbe.Begin("search.query");
        try
        {
            return await RunSearchCoreAsync(text, ct).ConfigureAwait(true);
        }
        finally
        {
            RackPulse.App.Diagnostics.PerfProbe.End("search.query", perfStart);
        }
    }

    private static async Task<IReadOnlyList<GlobalSearchSuggestion>> RunSearchCoreAsync(string text, CancellationToken ct)
    {
        var parsed = CommandPaletteQuery.Parse(text);
        var actions = await QueryActionsAsync(text, parsed.ActionsOnly ? int.MaxValue : MaxActionsInSearch, ct).ConfigureAwait(true);
        if (parsed.ActionsOnly)
        {
            return GlobalSearchSuggestion.ActionsOnly(actions, parsed.Term);
        }

        // El registro en DI llega con el cierre de la ola (ServiceCollectionExtensions): sin él, se avisa sin romper.
        var service = App.Services.GetService<IGlobalSearchService>();
        if (service is null)
        {
            return actions.Count > 0
                ? GlobalSearchSuggestion.ActionsOnly(actions, parsed.Term)
                : new GlobalSearchSuggestion[] { new GlobalSearchMessageSuggestion("La búsqueda global no está disponible") };
        }

        try
        {
            var groups = await service.SearchAsync(text, MaxResultsPerCategory, ct).ConfigureAwait(true);
            return GlobalSearchSuggestion.Combine(actions, groups, text);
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

    /// <summary>Acciones de la paleta que casan con el texto (vacío si la paleta no está registrada o falla).</summary>
    private static async Task<IReadOnlyList<CommandPaletteActionDto>> QueryActionsAsync(string text, int max, CancellationToken ct)
    {
        if (App.Services.GetService<ICommandPaletteService>() is not { } palette)
        {
            return Array.Empty<CommandPaletteActionDto>();
        }

        try
        {
            return await palette.QueryAsync(text, max, ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"MainWindow: paleta de comandos fallida: {ex}");
            return Array.Empty<CommandPaletteActionDto>();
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
            // ORC-259: VLAN/LAN → página de redes con la búsqueda ya aplicada.
            { Category: GlobalSearchCategory.Network } => navigation.NavigateTo(PageKeys.Networks, new ListFilterRequest(result.Title)),
            { Category: GlobalSearchCategory.Endpoint } => navigation.NavigateTo(PageKeys.Endpoints, new ListFilterRequest(result.Title)),
            // ORC-236: sala → plano de su planta; local → mapa de locales enfocando el local.
            { Category: GlobalSearchCategory.Room, TargetFloorId: Guid floorId } => navigation.NavigateTo(PageKeys.FloorPlan, new RackPulse.Contracts.FloorId(floorId)),
            { Category: GlobalSearchCategory.Site or GlobalSearchCategory.Room, TargetSiteId: Guid siteId } => navigation.NavigateTo(PageKeys.Sites, new RackPulse.Contracts.SiteId(siteId)),
            _ => navigation.NavigateTo(PageKeys.Racks),
        };

        if (!navigated)
        {
            Debug.WriteLine($"MainWindow: no se pudo navegar al resultado '{result.Title}'.");
        }

        ResetSearch();
        Shell.Focus(FocusState.Programmatic);
    }

    /// <summary>
    /// ORC-259 — Escribe <paramref name="text"/> en la caja de Ctrl+K y lanza la búsqueda (la usa la acción «#etiqueta»:
    /// el cambio programático de texto no dispara <c>TextChanged</c> de usuario). Hilo de UI.
    /// </summary>
    public async void ApplySearchText(string text)
    {
        try
        {
            GlobalSearchBox.Text = text;
            GlobalSearchBox.Focus(FocusState.Programmatic);
            var cts = RestartSearch();
            var rows = await RunSearchAsync(text, cts.Token).ConfigureAwait(true);
            if (!cts.IsCancellationRequested && GlobalSearchBox.Text == text)
            {
                ShowRows(rows, text);
            }
        }
        catch (OperationCanceledException)
        {
            // Una consulta posterior sustituye a esta.
        }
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
