using System.Globalization;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.Web.WebView2.Core;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Maps;
using Windows.Foundation;

namespace RackPulse.App.Controls.Map;

/// <summary>Hover sobre el marcador de un local: rectángulo del marcador en coordenadas del host.</summary>
/// <param name="SiteId">Local bajo el puntero (o seleccionado tras mover el mapa).</param>
/// <param name="BoundsInHost">Rectángulo del marcador relativo a <see cref="MapLibreHost"/> (DIP).</param>
/// <param name="IsSelected">Verdadero si el marcador es el local seleccionado (tooltip fijado).</param>
public sealed record SiteHoverEventArgs(SiteId SiteId, Rect BoundsInHost, bool IsSelected);

/// <summary>El pin de un local se movió en modo ajuste (UX · ORC-235).</summary>
/// <param name="SiteId">Local.</param>
/// <param name="Location">Nueva posición WGS84 (finita y en rango).</param>
/// <param name="IsFinal">Verdadero al soltar el pin o tras un clic; falso durante el arrastre.</param>
public sealed record PinMovedEventArgs(SiteId SiteId, GeoPoint Location, bool IsFinal);

/// <summary>
/// Envoltorio WinUI 3 del mapa libre de locales (ORC-186, ADR-002 §10) sobre <see cref="WebView2"/>.
/// Carga <c>Assets/Map/maplibre-host.html</c> con un host virtual y habla con el JS exclusivamente por
/// <see cref="CoreWebView2.PostWebMessageAsJson"/> y <see cref="CoreWebView2.WebMessageReceived"/>.
/// UX · ORC-235: siempre teselas raster (OpenStreetMap o la plantilla personalizada de Ajustes, validada con
/// <see cref="MapTileTemplateValidator"/>); Mapbox y URLs inseguras se descartan. Admite el modo «ajustar pin».
/// Si falta el runtime de WebView2 o falla la carga, muestra un aviso en XAML y nunca lanza.
/// </summary>
public sealed partial class MapLibreHost : Grid
{
    private const string VirtualHost = "rackpulse-map.example";
    private const string EntryUrl = "https://" + VirtualHost + "/maplibre-host.html";

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    private readonly WebView2 _webView;
    private readonly Border _fallback;
    private readonly TextBlock _fallbackText;
    private IReadOnlyList<SiteDto> _sites = Array.Empty<SiteDto>();
    private MapSettingsDto? _settings;
    private ElementTheme _theme = ElementTheme.Default;
    private bool _initStarted;
    private bool _pageLoaded;
    private SiteId? _pendingFocus;
    private SiteId? _pinAdjustSite;

    public MapLibreHost()
    {
        _webView = new WebView2
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };

        _fallbackText = new TextBlock
        {
            TextWrapping = TextWrapping.WrapWholeWords,
            TextAlignment = TextAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            MaxWidth = 420,
        };

        _fallback = new Border
        {
            Visibility = Visibility.Collapsed,
            Padding = new Thickness(24),
            Child = _fallbackText,
        };

        Children.Add(_webView);
        Children.Add(_fallback);

        Loaded += OnLoaded;
        ActualThemeChanged += (_, _) => SetTheme(ActualTheme);
    }

    /// <summary>El puntero entra en el marcador de un local (o el local seleccionado se recoloca).</summary>
    public event EventHandler<SiteHoverEventArgs>? SiteHovered;

    /// <summary>El puntero sale del marcador, o el mapa empieza a moverse.</summary>
    public event EventHandler<SiteId>? SiteHoverEnded;

    /// <summary>Clic en el marcador de un local.</summary>
    public event EventHandler<SiteId>? SiteClicked;

    /// <summary>UX · ORC-235: el pin del local en ajuste se movió (arrastre o clic sobre el mapa).</summary>
    public event EventHandler<PinMovedEventArgs>? PinMoved;

    /// <summary>UX · ORC-235: el usuario pulsó Escape en el mapa durante el ajuste (el JS ya devolvió el pin).</summary>
    public event EventHandler? PinAdjustCancelled;

    /// <summary>El mapa terminó de cargar. El argumento es <c>"maplibre"</c> o <c>"fallback"</c> (offline).</summary>
    public event EventHandler<string>? MapReady;

    /// <summary>
    /// Motivo del último <see cref="SiteHoverEnded"/>: <c>"pointer"</c> (el puntero salió del marcador),
    /// <c>"move"</c> (el usuario arrastra el mapa) o <c>"deselect"</c> (clic en una zona vacía).
    /// </summary>
    public string LastHoverEndReason { get; private set; } = "pointer";

    /// <summary>Verdadero si el mapa se pinta en modo esquemático offline (sin MapLibre o sin red).</summary>
    public bool IsOfflineFallback { get; private set; }

    /// <summary>Fija los locales que se pintan como marcadores.</summary>
    public void SetSites(IReadOnlyList<SiteDto> sites)
    {
        _sites = sites ?? Array.Empty<SiteDto>();
        SendInit();
    }

    /// <summary>Cambia el proveedor o el estilo (MapLibre GL vector / OSM raster).</summary>
    public void SetMapSettings(MapSettingsDto settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        _settings = settings;
        SendInit();
    }

    /// <summary>Centra el mapa en un local y lo marca como seleccionado.</summary>
    public void FocusSite(SiteId siteId)
    {
        if (!_pageLoaded)
        {
            // Se envía tras el «init», cuando la página del mapa termine de cargar.
            _pendingFocus = siteId;
            return;
        }

        Post(new { type = "focusSite", siteId = Format(siteId) });
    }

    /// <summary>UX · ORC-235: activa el modo ajuste (pin arrastrable, clic para recolocar, cursor de precisión).</summary>
    /// <param name="siteId">Local cuyo pin se ajusta.</param>
    public void BeginPinAdjust(SiteId siteId)
    {
        _pinAdjustSite = siteId;
        Post(new { type = "beginPinAdjust", siteId = Format(siteId) });
    }

    /// <summary>UX · ORC-235: sale del modo ajuste.</summary>
    /// <param name="revert">Verdadero para devolver el pin a su posición original (cancelar).</param>
    public void EndPinAdjust(bool revert)
    {
        _pinAdjustSite = null;
        Post(new { type = "endPinAdjust", revert });
    }

    /// <summary>Sincroniza el tema Dark/Light (paleta Rp* resuelta en tiempo real, sin hex).</summary>
    public void SetTheme(ElementTheme theme)
    {
        _theme = theme;
        Post(new { type = "setTheme", theme = ThemeName(), palette = BuildPalette() });
        ApplyFallbackTheme();
    }

    /// <summary>Acerca o aleja el mapa (controles flotantes).</summary>
    public void Zoom(double delta) => Post(new { type = "zoom", delta });

    /// <summary>Encaja todos los locales en la vista.</summary>
    public void FitAllSites() => Post(new { type = "fitSites" });

    /// <summary>Convierte un rectángulo del host a coordenadas de ventana (para el <c>Popup</c>).</summary>
    public Rect ToWindow(Rect boundsInHost)
    {
        try
        {
            return TransformToVisual(null).TransformBounds(boundsInHost);
        }
        catch (ArgumentException)
        {
            return boundsInHost;
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        ApplyFallbackTheme();
        if (_initStarted)
        {
            return;
        }

        _initStarted = true;

        try
        {
            var userData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RackPulse", "WebView2");
            Directory.CreateDirectory(userData);
            var environment = await CoreWebView2Environment.CreateWithOptionsAsync(string.Empty, userData, new CoreWebView2EnvironmentOptions());
            await _webView.EnsureCoreWebView2Async(environment);
        }
        catch (Exception ex)
        {
            ShowFallback("No se pudo iniciar el mapa: falta el runtime de Microsoft Edge WebView2.", ex);
            return;
        }

        if (_webView.CoreWebView2 is null)
        {
            return;
        }

        try
        {
            var core = _webView.CoreWebView2;
            var folder = Path.Combine(AppContext.BaseDirectory, "Assets", "Map");
            if (!File.Exists(Path.Combine(folder, "maplibre-host.html")))
            {
                ShowFallback("No se encontró Assets/Map/maplibre-host.html junto a la aplicación.", null);
                return;
            }

            core.SetVirtualHostNameToFolderMapping(VirtualHost, folder, CoreWebView2HostResourceAccessKind.DenyCors);
            core.Settings.AreDevToolsEnabled = System.Diagnostics.Debugger.IsAttached;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreHostObjectsAllowed = false;
            core.WebMessageReceived += OnWebMessageReceived;
            core.NavigationCompleted += OnNavigationCompleted;
            core.NewWindowRequested += OnNewWindowRequested;
            core.Navigate(EntryUrl);
        }
        catch (Exception ex)
        {
            ShowFallback("No se pudo cargar el mapa de locales.", ex);
        }
    }

    private void OnNavigationCompleted(CoreWebView2 sender, CoreWebView2NavigationCompletedEventArgs args)
    {
        if (!args.IsSuccess)
        {
            ShowFallback("No se pudo cargar la página del mapa.", null);
            return;
        }

        _pageLoaded = true;
        SendInit();
        if (_pendingFocus is { } pending)
        {
            _pendingFocus = null;
            FocusSite(pending);
        }

        if (_pinAdjustSite is { } adjusting)
        {
            BeginPinAdjust(adjusting);
        }
    }

    // Los enlaces de atribución (openstreetmap.org/copyright) se abren en el navegador del sistema.
    private void OnNewWindowRequested(CoreWebView2 sender, CoreWebView2NewWindowRequestedEventArgs args)
    {
        args.Handled = true;
        if (Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps)
        {
            _ = Windows.System.Launcher.LaunchUriAsync(uri);
        }
    }

    private void OnWebMessageReceived(CoreWebView2 sender, CoreWebView2WebMessageReceivedEventArgs args)
    {
        try
        {
            using var doc = JsonDocument.Parse(args.WebMessageAsJson);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("type", out var typeProp))
            {
                return;
            }

            DispatchWebMessage(typeProp.GetString(), root);
        }
        catch (JsonException)
        {
            // Mensaje mal formado: se ignora.
        }
    }

    /// <summary>Despacha un mensaje del mapa JS a su manejador según su <c>type</c>; los tipos desconocidos se ignoran.</summary>
    private void DispatchWebMessage(string? type, JsonElement root)
    {
        switch (type)
        {
            case "mapReady":
                HandleMapReady(root);
                break;
            case "siteHover":
                HandleSiteHover(root);
                break;
            case "siteLeave":
                HandleSiteLeave(root);
                break;
            case "pinMoved":
                HandlePinMoved(root);
                break;
            case "pinAdjustCancelled":
                HandlePinAdjustCancelled();
                break;
            case "siteClick":
                HandleSiteClick(root);
                break;
        }
    }

    private void HandleMapReady(JsonElement root)
    {
        var mode = root.TryGetProperty("mode", out var m) ? m.GetString() ?? "maplibre" : "maplibre";
        IsOfflineFallback = mode == "fallback";
        MapReady?.Invoke(this, mode);
    }

    private void HandleSiteHover(JsonElement root)
    {
        if (!TryReadSiteId(root, out var hoverId))
        {
            return;
        }

        var selected = ReadTrue(root, "selected");
        SiteHovered?.Invoke(this, new SiteHoverEventArgs(hoverId, ReadRect(root), selected));
    }

    private void HandleSiteLeave(JsonElement root)
    {
        if (!TryReadSiteId(root, out var leaveId))
        {
            return;
        }

        LastHoverEndReason = root.TryGetProperty("reason", out var reason) && reason.ValueKind == JsonValueKind.String
            ? reason.GetString() ?? "pointer"
            : "pointer";
        SiteHoverEnded?.Invoke(this, leaveId);
    }

    private void HandlePinMoved(JsonElement root)
    {
        if (!TryReadSiteId(root, out var pinId)
            || !TryReadNumber(root, "lat", out var lat)
            || !TryReadNumber(root, "lon", out var lon))
        {
            return;
        }

        if (_pinAdjustSite != pinId || !IsValidCoordinate(lat, lon))
        {
            return;
        }

        var final = ReadTrue(root, "final");
        PinMoved?.Invoke(this, new PinMovedEventArgs(pinId, new GeoPoint(lat, lon), final));
    }

    private void HandlePinAdjustCancelled()
    {
        if (_pinAdjustSite is null)
        {
            return;
        }

        _pinAdjustSite = null;
        PinAdjustCancelled?.Invoke(this, EventArgs.Empty);
    }

    private void HandleSiteClick(JsonElement root)
    {
        if (!TryReadSiteId(root, out var clickId))
        {
            return;
        }

        SiteClicked?.Invoke(this, clickId);
        SiteHovered?.Invoke(this, new SiteHoverEventArgs(clickId, ReadRect(root), true));
    }

    private static bool ReadTrue(JsonElement root, string name) =>
        root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;

    private static bool TryReadNumber(JsonElement root, string name, out double value)
    {
        if (root.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.Number)
        {
            value = prop.GetDouble();
            return true;
        }

        value = 0;
        return false;
    }

    private static bool IsValidCoordinate(double lat, double lon) =>
        double.IsFinite(lat) && double.IsFinite(lon)
        && lat is >= -90 and <= 90 && lon is >= -180 and <= 180;

    private void SendInit()
    {
        if (!_pageLoaded)
        {
            return;
        }

        var settings = _settings;
        Post(new
        {
            type = "init",
            theme = ThemeName(),
            palette = BuildPalette(),
            settings = settings is null
                ? null
                : new
                {
                    // UX · ORC-235: siempre raster con plantilla y atribución validadas (el JS vuelve a validar y escapa).
                    provider = nameof(MapProvider.OsmRaster),
                    styleUrl = string.Empty,
                    tileUrlTemplate = SafeTileTemplate(settings.TileUrlTemplate),
                    attribution = SafeAttribution(settings),
                    defaultCenter = new { lat = settings.DefaultCenter.Lat, lon = settings.DefaultCenter.Lon },
                    defaultZoom = settings.DefaultZoom,
                },
            sites = _sites.Select(s => new
            {
                id = Format(s.Id),
                name = s.Name,
                address = s.Address,
                city = s.City,
                status = s.Status,
                lat = s.Location.Lat,
                lon = s.Location.Lon,
                floors = s.FloorCount,
                racks = s.RackCount,
                outlets = s.OutletCount,
            }).ToArray(),
        });
    }

    private void Post(object message)
    {
        if (!_pageLoaded || _webView.CoreWebView2 is not { } core)
        {
            return;
        }

        try
        {
            core.PostWebMessageAsJson(JsonSerializer.Serialize(message, JsonOptions));
        }
        catch (Exception)
        {
            // WebView2 cerrándose: el mensaje se pierde sin romper la UI.
        }
    }

    private string ThemeName()
    {
        var theme = _theme == ElementTheme.Default ? ActualTheme : _theme;
        return theme == ElementTheme.Light ? "Light" : "Dark";
    }

    /// <summary>Paleta Rp* resuelta del tema real, como colores CSS <c>rgba()</c> (ningún hex en código).</summary>
    private Dictionary<string, string> BuildPalette()
    {
        var p = PortBrushPalette.Resolve(this);
        var palette = new Dictionary<string, string>(StringComparer.Ordinal);
        Add(palette, "canvas", p.Canvas);
        Add(palette, "surface", p.Surface);
        Add(palette, "elevated", p.Elevated);
        Add(palette, "border", p.Border);
        Add(palette, "textPrimary", p.TextPrimary);
        Add(palette, "textSecondary", p.TextSecondary);
        Add(palette, "accent", p.Accent);
        Add(palette, "onAccent", p.OnAccent);
        Add(palette, "linkUp", p.LinkUp);
        Add(palette, "poe", p.Poe);
        Add(palette, "portFree", p.PortFree);
        if (p.UiFont?.Source is { Length: > 0 } ui)
        {
            palette["font"] = ui;
        }

        if (p.MonoFont?.Source is { Length: > 0 } mono)
        {
            palette["mono"] = mono;
        }

        return palette;

        static void Add(Dictionary<string, string> target, string key, Brush brush)
        {
            if (brush is SolidColorBrush solid)
            {
                var c = solid.Color;
                var alpha = (c.A / 255d * solid.Opacity).ToString("0.###", CultureInfo.InvariantCulture);
                target[key] = string.Create(CultureInfo.InvariantCulture, $"rgba({c.R},{c.G},{c.B},{alpha})");
            }
        }
    }

    private void ApplyFallbackTheme()
    {
        var p = PortBrushPalette.Resolve(this);
        _fallback.Background = p.Canvas;
        _fallbackText.Foreground = p.TextSecondary;
        Background = p.Canvas;
    }

    private void ShowFallback(string message, Exception? ex)
    {
        if (ex is not null)
        {
            System.Diagnostics.Debug.WriteLine($"MapLibreHost: {message} {ex}");
        }

        IsOfflineFallback = true;
        _fallbackText.Text = message + "\n© OpenStreetMap contributors";
        _fallback.Visibility = Visibility.Visible;
        _webView.Visibility = Visibility.Collapsed;
        MapReady?.Invoke(this, "fallback");
    }

    private static bool TryReadSiteId(JsonElement root, out SiteId id)
    {
        if (root.TryGetProperty("siteId", out var prop)
            && prop.ValueKind == JsonValueKind.String
            && Guid.TryParse(prop.GetString(), out var guid))
        {
            id = new SiteId(guid);
            return true;
        }

        id = default;
        return false;
    }

    private static Rect ReadRect(JsonElement root)
    {
        static double Read(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

        return new Rect(Read(root, "x"), Read(root, "y"), Math.Max(0, Read(root, "width")), Math.Max(0, Read(root, "height")));
    }

    private static string Format(SiteId id) => id.Value.ToString("D", CultureInfo.InvariantCulture);

    private static string SafeTileTemplate(string? template)
    {
        var check = MapTileTemplateValidator.ValidateTileTemplate(template);
        return check.IsValid ? check.Normalized : MapTileTemplateValidator.OsmTileTemplate;
    }

    private static string SafeAttribution(MapSettingsDto settings)
    {
        if (!MapTileTemplateValidator.ValidateTileTemplate(settings.TileUrlTemplate).IsValid)
        {
            return MapTileTemplateValidator.OsmAttribution;
        }

        var check = MapTileTemplateValidator.ValidateAttribution(MapTileTemplateValidator.ResolveAttribution(settings.Attribution));
        return check.IsValid ? check.Normalized : MapTileTemplateValidator.OsmAttribution;
    }
}
