using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Naming;
using Windows.ApplicationModel.DataTransfer;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Qué crea un elemento de la paleta al colocarse en el plano (P3 · ORC-224).</summary>
public enum DevicePalettePlacement
{
    /// <summary>Rack colocado en el plano (nombre «RACK-NN»).</summary>
    Rack,

    /// <summary>Toma de red / roseta en el punto (código «R-NNN»).</summary>
    Outlet,

    /// <summary>Equipo final (PC, AP, cámara…): roseta nueva en el punto + equipo conectado a ella.</summary>
    Endpoint,

    /// <summary>Equipo de rack (switch, router…): se monta en el rack sobre el que se suelta.</summary>
    RackDevice,

    /// <summary>Mobiliario o elemento arquitectónico en el punto (ORC-268).</summary>
    Furniture,
}

/// <summary>Elemento de la paleta de dispositivos del plano.</summary>
public sealed class DevicePaletteItem
{
    /// <summary>Prefijo del texto que viaja en el arrastre («rackpulse-palette:&lt;clave&gt;»).</summary>
    public const string DragTextPrefix = "rackpulse-palette:";

    /// <summary>Clave de la propiedad del <see cref="DataPackage"/> con la clave del elemento.</summary>
    public const string DragPropertyKey = "RackPulsePaletteKey";

    private DevicePaletteItem(string key, string group, string displayName, string description, string iconKey,
        DevicePalettePlacement placement, string namingCategory, DeviceKind? deviceKind = null, EndpointKind? endpointKind = null,
        int heightU = 1, string keywords = "", FurnitureKind? furnitureKind = null)
    {
        FurnitureKind = furnitureKind;
        Key = key;
        Group = group;
        DisplayName = displayName;
        Description = description;
        IconKey = iconKey;
        Placement = placement;
        NamingCategory = namingCategory;
        DeviceKind = deviceKind;
        EndpointKind = endpointKind;
        HeightU = heightU;
        Keywords = keywords;
    }

    /// <summary>Clave estable.</summary>
    public string Key { get; }

    /// <summary>Grupo («Red», «Puestos y periféricos», «Infraestructura»).</summary>
    public string Group { get; }

    /// <summary>Nombre visible.</summary>
    public string DisplayName { get; }

    /// <summary>Descripción corta (pista de colocación).</summary>
    public string Description { get; }

    /// <summary>Clave del icono en <c>Icons.xaml</c>.</summary>
    public string IconKey { get; }

    /// <summary>Tipo de colocación.</summary>
    public DevicePalettePlacement Placement { get; }

    /// <summary>Categoría del esquema de nombres (<see cref="Contracts.Naming.NamingCategory"/>).</summary>
    public string NamingCategory { get; }

    /// <summary>Tipo de equipo de rack, si aplica.</summary>
    public DeviceKind? DeviceKind { get; }

    /// <summary>Tipo de equipo final, si aplica.</summary>
    public EndpointKind? EndpointKind { get; }

    /// <summary>Tipo de mobiliario, si el elemento es de la pestaña «Mobiliario» (ORC-268).</summary>
    public FurnitureKind? FurnitureKind { get; }

    /// <summary>Elemento de la pestaña «Mobiliario».</summary>
    public bool IsFurniture => FurnitureKind is not null;

    /// <summary>Altura en U (equipos de rack) o altura del rack (42U).</summary>
    public int HeightU { get; }

    /// <summary>Sinónimos para el filtro.</summary>
    public string Keywords { get; }

    /// <summary>Clave estable (no localizada) del grupo «Hostelería y oficina» (ORC-236).</summary>
    public const string HospitalityGroupKey = "Catalog_PaletteGroupHospitality";

    /// <summary>Texto del grupo «Hostelería y oficina» en el idioma activo (ORC-236).</summary>
    public static string HospitalityGroupName { get; } = UiText.Get(HospitalityGroupKey, "Hostelería y oficina");

    /// <summary>Catálogo completo, agrupado y en orden de presentación.</summary>
    public static IReadOnlyList<DevicePaletteItem> All { get; } = Build();

    /// <summary>Elementos del grupo «Hostelería y oficina» (ORC-236: los 8 tipos de <see cref="EndpointKindCatalog.Hospitality"/>).</summary>
    public static IReadOnlyList<DevicePaletteItem> Hospitality => All.Where(i => i.Group == HospitalityGroupName).ToArray();

    /// <summary>Busca un elemento por clave.</summary>
    /// <param name="key">Clave.</param>
    /// <returns>Elemento, o nulo.</returns>
    public static DevicePaletteItem? Find(string? key) =>
        string.IsNullOrWhiteSpace(key) ? null : All.FirstOrDefault(i => string.Equals(i.Key, key, StringComparison.OrdinalIgnoreCase));

    /// <summary>Extrae la clave de un texto de arrastre (o nulo si no es de la paleta).</summary>
    /// <param name="text">Texto.</param>
    /// <returns>Clave, o nulo.</returns>
    public static string? KeyFromDragText(string? text) =>
        text is not null && text.StartsWith(DragTextPrefix, StringComparison.Ordinal) ? text[DragTextPrefix.Length..] : null;

    /// <summary>¿Coincide con el filtro (nombre, grupo, sinónimos)?</summary>
    /// <param name="filter">Texto de búsqueda.</param>
    /// <returns>Verdadero si coincide o el filtro está vacío.</returns>
    public bool Matches(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        var f = filter.Trim();
        return DisplayName.Contains(f, StringComparison.CurrentCultureIgnoreCase)
            || Group.Contains(f, StringComparison.CurrentCultureIgnoreCase)
            || Keywords.Contains(f, StringComparison.CurrentCultureIgnoreCase);
    }

    // ORC-236: equipo final descrito por el catálogo único (etiqueta localizada, icono, categoría de nombres y sinónimos es/en).
    private static DevicePaletteItem EndpointItem(string key, string group, EndpointKind kind, string description, string extraKeywords = "")
    {
        var info = EndpointKindCatalog.Get(kind);
        var keywords = string.Join(' ', info.Keywords.Append(info.LabelEs).Append(info.LabelEn).Append(extraKeywords));
        return new DevicePaletteItem(key, group, info.Label(UiCulture.CurrentLanguage), description, info.IconKey, DevicePalettePlacement.Endpoint,
            Contracts.Naming.NamingCategory.ForEndpoint(kind), endpointKind: kind, keywords: keywords);
    }

    /// <summary>Texto del grupo de mobiliario de una categoría en el idioma activo (ORC-268).</summary>
    /// <param name="category">Categoría.</param>
    /// <returns>Nombre del grupo.</returns>
    public static string FurnitureGroupName(FurnitureCategory category) => category switch
    {
        FurnitureCategory.Architecture => UiText.Get("Furniture_Category_Architecture", "Arquitectura y accesos"),
        FurnitureCategory.Hospitality => UiText.Get("Furniture_Category_Hospitality", "Hostelería"),
        _ => UiText.Get("Furniture_Category_Office", "Oficina y espacios comunes"),
    };

    private static IEnumerable<DevicePaletteItem> BuildFurniture()
    {
        var hint = UiText.Get("Furniture_PlaceHint", "Clic en el plano o arrastra para colocar");
        foreach (var info in FurnitureCatalog.All)
        {
            var name = UiText.Get(info.ResourceKey, info.LabelEs);
            yield return new DevicePaletteItem(info.Key, FurnitureGroupName(info.Category), name, hint, string.Empty,
                DevicePalettePlacement.Furniture, string.Empty, furnitureKind: info.Kind,
                keywords: info.Keywords + " " + info.LabelEs + " " + info.LabelEn);
        }
    }

    private static IReadOnlyList<DevicePaletteItem> Build()
    {
        const string net = "Red";
        const string desk = "Puestos y periféricos";
        const string infra = "Infraestructura";
        const string onRack = "Suelta sobre un rack del plano";
        const string onPoint = "Crea toma + equipo en el punto";
        var hospitality = HospitalityGroupName;
        return new[]
        {
            new DevicePaletteItem("switch", net, "Switch", onRack, "RpIconSwitch", DevicePalettePlacement.RackDevice,
                Contracts.Naming.NamingCategory.ForDevice(Contracts.DeviceKind.Switch), Contracts.DeviceKind.Switch, keywords: "sw conmutador"),
            new DevicePaletteItem("router", net, "Router", onRack, "RpIconRouter", DevicePalettePlacement.RackDevice,
                Contracts.Naming.NamingCategory.ForDevice(Contracts.DeviceKind.Router), Contracts.DeviceKind.Router, keywords: "rt enrutador"),
            new DevicePaletteItem("patchpanel", net, "Patch panel", onRack, "RpIconPatchPanel", DevicePalettePlacement.RackDevice,
                Contracts.Naming.NamingCategory.ForDevice(Contracts.DeviceKind.PatchPanel), Contracts.DeviceKind.PatchPanel, keywords: "pp panel parcheo"),
            new DevicePaletteItem("firewall", net, "Firewall", onRack, "RpIconDevices", DevicePalettePlacement.RackDevice,
                Contracts.Naming.NamingCategory.ForDevice(Contracts.DeviceKind.Firewall), Contracts.DeviceKind.Firewall, keywords: "fw cortafuegos"),
            EndpointItem("ap", net, Contracts.EndpointKind.AccessPoint, onPoint),

            EndpointItem("pc", desk, Contracts.EndpointKind.Pc, onPoint),
            EndpointItem("camera", desk, Contracts.EndpointKind.IpCamera, onPoint),
            EndpointItem("printer", desk, Contracts.EndpointKind.Printer, onPoint),
            new DevicePaletteItem("outlet", desk, "Toma de red", "Roseta RJ45 en el punto", "RpIconWallOutlet", DevicePalettePlacement.Outlet,
                Contracts.Naming.NamingCategory.Outlet, keywords: "roseta toma rj45 punto"),
            EndpointItem("other", desk, Contracts.EndpointKind.Other, onPoint),

            // ORC-236 · Hostelería y oficina (8 tipos; prefijos TPV, IMC, PDA, DAT, KDS, ALT, TV, TEL).
            EndpointItem("pos", hospitality, Contracts.EndpointKind.PosTerminal, onPoint, "hosteleria restaurante bar"),
            EndpointItem("kitchenprinter", hospitality, Contracts.EndpointKind.KitchenPrinter, onPoint, "hosteleria restaurante"),
            EndpointItem("handheld", hospitality, Contracts.EndpointKind.OrderHandheld, onPoint, "hosteleria restaurante bar"),
            EndpointItem("payment", hospitality, Contracts.EndpointKind.PaymentTerminal, onPoint, "hosteleria tienda"),
            EndpointItem("kds", hospitality, Contracts.EndpointKind.KitchenDisplay, onPoint, "hosteleria restaurante"),
            EndpointItem("speaker", hospitality, Contracts.EndpointKind.IpSpeaker, onPoint, "hosteleria oficina"),
            EndpointItem("signage", hospitality, Contracts.EndpointKind.DigitalSignage, onPoint, "hosteleria oficina"),
            EndpointItem("voip", hospitality, Contracts.EndpointKind.VoipPhone, onPoint, "oficina office"),

            new DevicePaletteItem("rack", infra, "Rack", "Armario 42U en el punto", "RpIconRack", DevicePalettePlacement.Rack,
                Contracts.Naming.NamingCategory.Rack, heightU: 42, keywords: "armario bastidor"),
            new DevicePaletteItem("server", infra, "Servidor", onRack, "RpIconDevices", DevicePalettePlacement.RackDevice,
                Contracts.Naming.NamingCategory.ForDevice(Contracts.DeviceKind.Server), Contracts.DeviceKind.Server, heightU: 2, keywords: "srv servidor"),
            new DevicePaletteItem("ups", infra, "SAI / UPS", onRack, "RpIconDevices", DevicePalettePlacement.RackDevice,
                Contracts.Naming.NamingCategory.ForDevice(Contracts.DeviceKind.Ups), Contracts.DeviceKind.Ups, heightU: 2, keywords: "ups sai bateria"),
        }.Concat(BuildFurniture()).ToArray();
    }
}

/// <summary>
/// Paleta lateral de dispositivos del editor de plano (P3 · ORC-224). Solo presenta y selecciona: la página decide qué
/// hacer con <see cref="SelectedItemChanged"/> (modo «clic en paleta → clic en plano») y con el arrastre (el
/// <see cref="DataPackage"/> lleva <see cref="DevicePaletteItem.DragTextPrefix"/> + clave).
/// </summary>
public sealed partial class DevicePalettePanel : UserControl
{
    private readonly Dictionary<string, Border> _rows = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<(string Group, TextBlock Header)> _headers = new();

    /// <summary>Filas construidas por clave de elemento (ORC-236: comprobaciones de AutoVerify).</summary>
    internal IReadOnlyDictionary<string, Border> RowsByKey => _rows;

    /// <summary>Cabeceras de grupo construidas (ORC-236: comprobaciones de AutoVerify).</summary>
    internal IReadOnlyList<(string Group, TextBlock Header)> GroupHeaders => _headers;
    private readonly List<(Viewbox Host, FurnitureKind Kind)> _thumbnails = new();
    private bool _furnitureMode;
    private DevicePaletteItem? _selected;
    private bool _isPlacementEnabled = true;
    private bool _isExpanded = true;
    private string? _disabledReason;

    public DevicePalettePanel()
    {
        InitializeComponent();
        BuildItems();
        ActualThemeChanged += (_, _) =>
        {
            RefreshRowVisuals();
            RefreshThumbnails();
        };
    }

    /// <summary>Modo «Mobiliario» activo (ORC-268; AutoVerify).</summary>
    internal bool IsFurnitureMode => _furnitureMode;

    /// <summary>Cambia de modo (Dispositivos / Mobiliario) y reaplica el filtro de búsqueda.</summary>
    /// <param name="furniture">Verdadero para «Mobiliario».</param>
    internal void SetMode(bool furniture)
    {
        if (furniture)
        {
            FurnitureModeItem.IsSelected = true;
        }
        else
        {
            DevicesModeItem.IsSelected = true;
        }

        ApplyMode(furniture);
    }

    /// <summary>Escribe un texto de búsqueda (AutoVerify).</summary>
    /// <param name="text">Texto.</param>
    internal void SetSearchText(string text)
    {
        SearchBox.Text = text;
        ApplyFilter(); // TextChanged llega de forma asíncrona: se aplica ya para que el estado sea determinista.
    }

    private void ModeBar_SelectionChanged(SelectorBar sender, SelectorBarSelectionChangedEventArgs args) =>
        ApplyMode(ReferenceEquals(sender.SelectedItem, FurnitureModeItem));

    private void ApplyMode(bool furniture)
    {
        if (_furnitureMode == furniture)
        {
            return;
        }

        _furnitureMode = furniture;
        LibrarySubtitleText.Text = furniture
            ? UiText.Get("FloorPlanEditor_LibrarySubtitleFurniture", "Arrastra un mueble o puerta al plano para colocarlo.")
            : UiText.Get("FloorPlanEditor_LibrarySubtitle.Text", "Arrastra un dispositivo a una sala para añadirlo.");
        SearchBox.PlaceholderText = furniture
            ? UiText.Get("FloorPlanEditor_LibrarySearchFurniture", "Buscar (mesa, barra, puerta…)")
            : UiText.Get("FloorPlanEditor_LibrarySearch.PlaceholderText", "Buscar (switch, AP, rack…)");
        ApplyFilter();
    }

    private void RefreshThumbnails()
    {
        var palette = PortBrushPalette.Resolve(this);
        foreach (var (host, kind) in _thumbnails)
        {
            host.Child = FurnitureRenderer.CreateThumbnail(kind, palette, 24);
        }
    }

    /// <summary>Cambia el elemento seleccionado (nulo = sin modo colocación).</summary>
    public event EventHandler<DevicePaletteItem?>? SelectedItemChanged;

    /// <summary>Cambia el estado expandido/contraído.</summary>
    public event EventHandler<bool>? ExpandedChanged;

    /// <summary>Elemento seleccionado para colocar, o nulo.</summary>
    public DevicePaletteItem? SelectedItem => _selected;

    /// <summary>Indica si la paleta está expandida.</summary>
    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            ExpandedChanged?.Invoke(this, value); // la página pliega/despliega su columna (ORC-252)
        }
    }

    /// <summary>
    /// Permite colocar (falso en solo lectura: sin selección ni arrastre). Al desactivarlo se anula la selección.
    /// </summary>
    public bool IsPlacementEnabled
    {
        get => _isPlacementEnabled;
        set
        {
            if (_isPlacementEnabled == value) return;
            _isPlacementEnabled = value;
            if (!value) ClearSelection();
            foreach (var row in _rows.Values)
            {
                row.CanDrag = value;
                row.Opacity = value ? 1.0 : 0.45;
                row.IsTapEnabled = value;
            }
            UpdateFooter();
        }
    }

    /// <summary>Motivo de solo lectura que se muestra al pie (o nulo).</summary>
    public string? DisabledReason
    {
        get => _disabledReason;
        set
        {
            _disabledReason = value;
            UpdateFooter();
        }
    }

    /// <summary>Selecciona un elemento (o nulo) y notifica.</summary>
    /// <param name="item">Elemento.</param>
    public void Select(DevicePaletteItem? item)
    {
        if (item is not null && !_isPlacementEnabled) item = null;
        if (ReferenceEquals(item, _selected)) return;
        _selected = item;
        RefreshRowVisuals();
        PlacementBanner.Visibility = item is null ? Visibility.Collapsed : Visibility.Visible;
        PlacementBannerText.Text = item is null ? string.Empty : $"Colocando {item.DisplayName}: clic en el plano";
        SelectedItemChanged?.Invoke(this, item);
    }

    /// <summary>Enfoca el cuadro de búsqueda (botón «+ Device», ORC-252).</summary>
    public void FocusSearch() => SearchBox.Focus(FocusState.Programmatic);

    /// <summary>Anula el modo colocación.</summary>
    public void ClearSelection() => Select(null);

    // ===================== Construcción =====================

    private void BuildItems()
    {
        ItemsHost.Children.Clear();
        _rows.Clear();
        _headers.Clear();
        _thumbnails.Clear();
        foreach (var group in DevicePaletteItem.All.GroupBy(i => i.Group))
        {
            var header = new TextBlock
            {
                Text = group.Key.ToUpperInvariant(),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Margin = new Thickness(2, _headers.Count == 0 ? 0 : 6, 0, 0),
                Opacity = 0.75,
            };
            if (Application.Current.Resources.TryGetValue("DsCaptionTextStyle", out var style) && style is Style s) header.Style = s;
            _headers.Add((group.Key, header));
            ItemsHost.Children.Add(header);
            foreach (var item in group)
            {
                var row = BuildRow(item);
                _rows[item.Key] = row;
                ItemsHost.Children.Add(row);
            }
        }
        RefreshRowVisuals();
        ApplyFilter();
    }

    private Border BuildRow(DevicePaletteItem item)
    {
        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        // Iconos de 20x20 → < 20 px siempre dentro de Viewbox (ORC-232).
        Viewbox icon;
        if (item.FurnitureKind is { } furnitureKind)
        {
            // ORC-268: miniatura cenital generada con las mismas primitivas que el lienzo (un único renderer).
            icon = new Viewbox { Width = 28, Height = 28, VerticalAlignment = VerticalAlignment.Center };
            icon.Child = FurnitureRenderer.CreateThumbnail(furnitureKind, PortBrushPalette.Resolve(this), 24);
            _thumbnails.Add((icon, furnitureKind));
        }
        else
        {
            icon = new Viewbox { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
            if (CreateGeometry(item.IconKey) is { } geometry)
            {
                icon.Child = new PathIcon { Data = geometry };
            }
        }

        grid.Children.Add(icon);

        var name = new TextBlock { Text = item.DisplayName, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        if (Application.Current.Resources.TryGetValue("DsBodyTextStyle", out var body) && body is Style bs) name.Style = bs;
        Grid.SetColumn(name, 1);
        grid.Children.Add(name);

        var row = new Border
        {
            Child = grid,
            Padding = new Thickness(10, 7, 10, 7),
            CornerRadius = ResourceCornerRadius("DsControlCornerRadius"),
            BorderThickness = new Thickness(1),
            Background = ResourceBrush("DsBgCardDefaultBrush"),
            BorderBrush = ResourceBrush("DsStrokeCardDefaultBrush"),
            CanDrag = true,
            Tag = item,
        };
        AutomationPropertiesHelper(row, item);
        ToolTipService.SetToolTip(row, $"{item.DisplayName} — {item.Description}. Clic para colocar con clic en el plano, o arrástralo al plano.");
        row.Tapped += Row_Tapped;
        row.DragStarting += Row_DragStarting;
        row.PointerEntered += (_, _) => { if (!ReferenceEquals(row.Tag, _selected) && _isPlacementEnabled) row.Background = ResourceBrush("DsBgCardSecondaryBrush"); };
        row.PointerExited += (_, _) => RefreshRowVisuals();
        return row;
    }

    private static void AutomationPropertiesHelper(Border row, DevicePaletteItem item) =>
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, $"Colocar {item.DisplayName}");

    private static Geometry? CreateGeometry(string key)
    {
        try
        {
            if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is string data)
            {
                return XamlBindingHelper.ConvertValue(typeof(Geometry), data) as Geometry;
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DevicePalettePanel: icono «{key}» no disponible: {ex.Message}");
        }

        return null;
    }

    private static CornerRadius ResourceCornerRadius(string key) =>
        Application.Current.Resources.TryGetValue(key, out var value) && value is CornerRadius radius ? radius : new CornerRadius(4);

    private Brush ResourceBrush(string key)
    {
        // Recursos de tema: primero los del árbol (respetan ThemeDictionaries), luego los de la aplicación.
        if (Resources.TryGetValue(key, out var local) && local is Brush lb) return lb;
        if (Application.Current.Resources.TryGetValue(key, out var value) && value is Brush b) return b;
        // ORC-252: sin colores literales; el respaldo sale del acento del sistema (tokens Ds*) o es transparente.
        var fallback = key switch
        {
            "RpAccentBrush" => "DsFillAccentDefaultBrush",
            "RpElevatedBrush" or "RpSurfaceHoverBrush" => "DsFillAccentTertiaryBrush",
            _ => null,
        };
        if (fallback is not null
            && Application.Current.Resources.TryGetValue(fallback, out var alt) && alt is Brush ab)
        {
            return ab;
        }

        return new SolidColorBrush(Colors.Transparent);
    }

    private void RefreshRowVisuals()
    {
        foreach (var row in _rows.Values)
        {
            var selected = ReferenceEquals(row.Tag, _selected);
            row.Background = selected ? ResourceBrush("DsBgCardSecondaryBrush") : ResourceBrush("DsBgCardDefaultBrush");
            row.BorderBrush = selected ? ResourceBrush("DsFillAccentDefaultBrush") : ResourceBrush("DsStrokeCardDefaultBrush");
        }
    }

    private void UpdateFooter()
    {
        FooterText.Text = _isPlacementEnabled
            ? string.Empty
            : "Solo lectura: " + (_disabledReason ?? "no tienes permiso para colocar dispositivos en esta planta.");
    }

    // ===================== Eventos =====================

    private void Row_Tapped(object sender, TappedRoutedEventArgs e)
    {
        if (!_isPlacementEnabled || sender is not Border { Tag: DevicePaletteItem item }) return;
        // Segundo clic sobre el elemento activo = salir del modo colocación.
        Select(ReferenceEquals(item, _selected) ? null : item);
        e.Handled = true;
    }

    private void Row_DragStarting(UIElement sender, DragStartingEventArgs args)
    {
        if (!_isPlacementEnabled || sender is not Border { Tag: DevicePaletteItem item })
        {
            args.Cancel = true;
            return;
        }

        args.Data.RequestedOperation = DataPackageOperation.Copy;
        args.Data.SetText(DevicePaletteItem.DragTextPrefix + item.Key);
        args.Data.Properties[DevicePaletteItem.DragPropertyKey] = item.Key;
        args.Data.Properties.Title = item.DisplayName;
        args.AllowedOperations = DataPackageOperation.Copy;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e) => ApplyFilter();

    /// <summary>Muestra solo los elementos del modo activo que coinciden con la búsqueda (ORC-268).</summary>
    private void ApplyFilter()
    {
        var filter = SearchBox.Text;
        var visibleGroups = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in _rows.Values)
        {
            var item = (DevicePaletteItem)row.Tag;
            var match = item.IsFurniture == _furnitureMode && item.Matches(filter);
            row.Visibility = match ? Visibility.Visible : Visibility.Collapsed;
            if (match) visibleGroups.Add(item.Group);
        }

        foreach (var (group, header) in _headers)
        {
            header.Visibility = visibleGroups.Contains(group) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void CollapseButton_Click(object sender, RoutedEventArgs e) => IsExpanded = false;

    private void CancelPlacementButton_Click(object sender, RoutedEventArgs e) => ClearSelection();
}

/// <summary>Petición de colocación (clic o soltar) en coordenadas del plano.</summary>
public sealed class PalettePlacementRequestedEventArgs : EventArgs
{
    public PalettePlacementRequestedEventArgs(DevicePaletteItem item, PlanPoint position)
    {
        Item = item;
        Position = position;
    }

    /// <summary>Elemento a colocar.</summary>
    public DevicePaletteItem Item { get; }

    /// <summary>Punto en coordenadas de mundo del plano (no de viewport).</summary>
    public PlanPoint Position { get; }
}

/// <summary>
/// Capa superior del <see cref="FloorPlanCanvas"/> para el modo «clic en paleta → clic en plano» (P3 · ORC-224). Recibe
/// el punto ya en coordenadas del plano (el lienzo descuenta la transformación de <c>InfiniteCanvasHost</c>), dibuja un
/// fantasma que sigue al puntero y consume el clic solo mientras hay un elemento activo; inactiva no consume eventos.
/// Esc cancela.
/// </summary>
public sealed partial class PalettePlacementLayer : FloorPlanLayer
{
    private const double GhostSize = 28;
    private readonly Rectangle _ghost = new()
    {
        Width = GhostSize,
        Height = GhostSize,
        RadiusX = 4,
        RadiusY = 4,
        StrokeThickness = 1.5,
        StrokeDashArray = new DoubleCollection { 3, 2 },
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private DevicePaletteItem? _item;

    public PalettePlacementLayer()
    {
        IsHitTestVisible = false;
        Children.Add(_ghost);
        ApplyBrushes();
    }

    /// <summary>Clic en el plano con un elemento activo.</summary>
    public event EventHandler<PalettePlacementRequestedEventArgs>? PlacementRequested;

    /// <summary>Esc con un elemento activo.</summary>
    public event EventHandler? Canceled;

    /// <summary>Elemento activo, o nulo (capa inactiva).</summary>
    public DevicePaletteItem? Item
    {
        get => _item;
        set
        {
            _item = value;
            if (value is null) _ghost.Visibility = Visibility.Collapsed;
        }
    }

    /// <summary>Hay un elemento activo.</summary>
    public bool IsActive => _item is not null;

    /// <summary>Muestra el fantasma en un punto (también lo usa el arrastre desde la paleta).</summary>
    /// <param name="p">Punto del plano, o nulo para ocultarlo.</param>
    public void ShowGhost(PlanPoint? p)
    {
        if (p is not { } point)
        {
            _ghost.Visibility = Visibility.Collapsed;
            return;
        }

        SetLeft(_ghost, point.X - (GhostSize / 2));
        SetTop(_ghost, point.Y - (GhostSize / 2));
        _ghost.Visibility = Visibility.Visible;
    }

    public override bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!IsActive) return false;
        ShowGhost(p);
        return true;
    }

    public override bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (_item is not { } item) return false;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return false; // botón central: pan del host.
        PlacementRequested?.Invoke(this, new PalettePlacementRequestedEventArgs(item, p));
        return true;
    }

    public override bool HandlePointerReleased(PlanPoint p, PointerRoutedEventArgs e) => IsActive;

    public override bool HandleKeyDown(Windows.System.VirtualKey key)
    {
        if (key != Windows.System.VirtualKey.Escape || !IsActive) return false;
        Item = null;
        Canceled?.Invoke(this, EventArgs.Empty);
        return true;
    }

    public override void OnThemeChanged() => ApplyBrushes();

    private void ApplyBrushes()
    {
        if (Application.Current?.Resources is not { } res) return;
        if (res.TryGetValue("RpAccentBrush", out var accent) && accent is Brush a) _ghost.Stroke = a;
        if (res.TryGetValue("DsFillAccentDefaultBrush", out var fill) && fill is Brush f) _ghost.Fill = RoomDrawingLayer.Translucent(f, 0.19);
    }
}
