using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Resources;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Tags;
using RackPulse.Core.Tags;

namespace RackPulse.App.ViewModels.Resources;

/// <summary>Pestaña de Recursos con su contador (tab strip estilo UniFi).</summary>
public sealed class ResourceTabItem : ObservableObject
{
    private int _count;
    private bool _isSelected;
    private bool _hasCount;

    public ResourceTabItem(ResourceTab tab, string title)
    {
        Tab = tab;
        Title = title;
    }

    public ResourceTab Tab { get; }

    public string Title { get; }

    /// <summary>Número de filas de la pestaña (sin filtrar).</summary>
    public int Count
    {
        get => _count;
        set
        {
            if (SetProperty(ref _count, value))
            {
                OnPropertyChanged(nameof(CountText));
            }
        }
    }

    /// <summary>Indica si ya se conoce el contador.</summary>
    public bool HasCount
    {
        get => _hasCount;
        set => SetProperty(ref _hasCount, value);
    }

    public string CountText => _count.ToString(CultureInfo.CurrentCulture);

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (SetProperty(ref _isSelected, value))
            {
                OnPropertyChanged(nameof(TitleOpacity));
            }
        }
    }

    /// <summary>Opacidad del título: plena en la pestaña activa.</summary>
    public double TitleOpacity => _isSelected ? 1.0 : 0.68;
}

/// <summary>Chip de filtro por etiqueta (ORC-259): multi-selección con semántica AND.</summary>
public sealed class TagFilterChip : ObservableObject
{
    private bool _isSelected;

    public TagFilterChip(TagRefDto tag)
    {
        Tag = tag;
        Folded = TagQuery.Fold(tag.Name);
        Brush = Controls.FloorPlan.NetworkTokenBrushes.Resolve(tag.ColorTokenKey, null);
    }

    /// <summary>Pincel del token de color de la etiqueta.</summary>
    public Microsoft.UI.Xaml.Media.Brush Brush { get; }

    public TagRefDto Tag { get; }

    /// <summary>Nombre normalizado (el que compara <see cref="TagQuery"/>).</summary>
    public string Folded { get; }

    public string Name => Tag.Name;

    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>
/// ViewModel de «Recursos» (ORC-189, D19/D20): seis pestañas (Locales, Pisos, Habitaciones, Dispositivos,
/// Puertos y Conexiones) con contadores y búsqueda instantánea sobre la pestaña activa.
/// </summary>
public sealed partial class ResourcesViewModel : ObservableObject
{
    private static readonly IReadOnlyList<object> NoRows = Array.Empty<object>();

    private readonly IResourceQueryService _resourceService;
    private readonly ISiteQueryService _siteService;
    private readonly Dictionary<ResourceTab, TabData> _data = new();

    private ResourceTab _activeTab = ResourceTab.Devices;
    private string _searchQuery = string.Empty;
    private IReadOnlyList<object> _visibleRows = NoRows;
    private bool _isLoading;
    private bool _hasLoaded;
    private string? _errorMessage;
    private int _loadVersion;
    private IReadOnlyList<TagFilterChip> _tagChips = Array.Empty<TagFilterChip>();

    public ResourcesViewModel(IResourceQueryService resourceService, ISiteQueryService siteService)
    {
        _resourceService = resourceService ?? throw new ArgumentNullException(nameof(resourceService));
        _siteService = siteService ?? throw new ArgumentNullException(nameof(siteService));

        Tabs = new[]
        {
            new ResourceTabItem(ResourceTab.Sites, "Locales"),
            new ResourceTabItem(ResourceTab.Floors, "Pisos"),
            new ResourceTabItem(ResourceTab.Rooms, "Habitaciones"),
            new ResourceTabItem(ResourceTab.Devices, "Dispositivos"),
            new ResourceTabItem(ResourceTab.Ports, "Puertos"),
            new ResourceTabItem(ResourceTab.Connections, "Conexiones"),
        };
        UpdateTabSelection();
    }

    /// <summary>Las seis pestañas, en el orden de D19.</summary>
    public IReadOnlyList<ResourceTabItem> Tabs { get; }

    /// <summary>Pestaña activa.</summary>
    public ResourceTab ActiveTab
    {
        get => _activeTab;
        set
        {
            if (SetProperty(ref _activeTab, value))
            {
                UpdateTabSelection();
                OnPropertyChanged(nameof(ActiveTitle));
                OnPropertyChanged(nameof(BreadcrumbText));
                OnPropertyChanged(nameof(SearchPlaceholder));
                OnPropertyChanged(nameof(CreateLabel));
                OnPropertyChanged(nameof(CanCreate));
                RebuildTagChips();
                ApplyFilter();
            }
        }
    }

    /// <summary>Chips de filtro por etiqueta de la pestaña activa (solo Locales y Dispositivos; vacío en las demás).</summary>
    public IReadOnlyList<TagFilterChip> TagChips
    {
        get => _tagChips;
        private set
        {
            if (SetProperty(ref _tagChips, value))
            {
                OnPropertyChanged(nameof(HasTagChips));
            }
        }
    }

    public bool HasTagChips => _tagChips.Count > 0;

    /// <summary>Nombres normalizados de las etiquetas marcadas en los chips.</summary>
    public IReadOnlyList<string> SelectedTagNames => _tagChips.Where(c => c.IsSelected).Select(c => c.Folded).ToArray();

    /// <summary>Marca o desmarca un chip y reaplica el filtro.</summary>
    public void SetTagSelected(TagFilterChip chip, bool selected)
    {
        ArgumentNullException.ThrowIfNull(chip);
        chip.IsSelected = selected;
        ApplyFilter();
    }

    public string ActiveTitle => Tabs.First(t => t.Tab == _activeTab).Title;

    public string BreadcrumbText => $"Recursos  ›  {ActiveTitle}";

    public string SearchPlaceholder => _activeTab is ResourceTab.Sites or ResourceTab.Devices
        ? $"{BasePlaceholder} {UiText.Get("Resources_SearchTagHint", "Resources_SearchTagHint")}"
        : BasePlaceholder;

    private string BasePlaceholder => _activeTab switch
    {
        ResourceTab.Sites => "Buscar por nombre, dirección o ciudad",
        ResourceTab.Floors => "Buscar por local o planta",
        ResourceTab.Rooms => "Buscar por local, planta, habitación o categoría",
        ResourceTab.Devices => "Buscar por ID, nombre, fabricante, modelo, nº de serie o rack",
        ResourceTab.Ports => "Buscar por equipo, puerto, VLAN o destino",
        ResourceTab.Connections => "Buscar por origen, panel, roseta o destino",
        _ => "Buscar",
    };

    /// <summary>Texto de búsqueda; filtra la pestaña activa al teclear.</summary>
    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value ?? string.Empty))
            {
                ApplyFilter();
            }
        }
    }

    /// <summary>Filas visibles de la pestaña activa (DTOs de Contracts).</summary>
    public IReadOnlyList<object> VisibleRows
    {
        get => _visibleRows;
        private set
        {
            if (SetProperty(ref _visibleRows, value))
            {
                RaiseStateChanged();
            }
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RaiseStateChanged();
            }
        }
    }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set
        {
            if (SetProperty(ref _errorMessage, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError
    {
        get => _errorMessage is not null;
        set
        {
            if (!value)
            {
                ErrorMessage = null;
            }
        }
    }

    public bool IsEmpty => _hasLoaded && !_isLoading && _visibleRows.Count == 0;

    public string EmptyText => ActiveTotal == 0
        ? $"No hay {ActiveTitle.ToLower(CultureInfo.CurrentCulture)} que mostrar"
        : "Ningún resultado coincide con la búsqueda";

    /// <summary>Pie de tabla: «13 de 97 dispositivos».</summary>
    public string CountText
    {
        get
        {
            var total = ActiveTotal;
            var noun = Noun(_activeTab, total);
            return _visibleRows.Count == total
                ? string.Create(CultureInfo.CurrentCulture, $"{total} {noun}")
                : string.Create(CultureInfo.CurrentCulture, $"{_visibleRows.Count} de {total} {noun}");
        }
    }

    private int ActiveTotal => _data.TryGetValue(_activeTab, out var data) ? data.Rows.Count : 0;

    // ---- P3 · ORC-227: acciones y exportación ----

    /// <summary>Texto del botón «Crear» contextual de la pestaña activa, o nulo si la pestaña no admite altas.</summary>
    public string? CreateLabel => CreateLabelFor(_activeTab);

    /// <summary>Indica si la pestaña activa admite altas (Locales, Pisos, Habitaciones y Dispositivos).</summary>
    public bool CanCreate => CreateLabel is not null;

    /// <summary>Texto del botón «Crear» de una pestaña, o nulo.</summary>
    public static string? CreateLabelFor(ResourceTab tab) => tab switch
    {
        ResourceTab.Sites => "Nuevo local",
        ResourceTab.Floors => "Nueva planta",
        ResourceTab.Rooms => "Nueva habitación",
        ResourceTab.Devices => "Nuevo dispositivo",
        _ => null,
    };

    /// <summary>
    /// Petición de exportación de lo que ve el usuario: pestaña activa, búsqueda y las filas visibles en el orden de la
    /// tabla (<see cref="ResourceExportRequest.VisibleIds"/>), así CSV/PDF coinciden exactamente con la pantalla.
    /// </summary>
    /// <param name="format">Formato.</param>
    /// <param name="outputFilePath">Ruta del PDF, o nula (CSV).</param>
    /// <param name="culture">Cultura (ORC-222), o nula para la por defecto («es-ES»).</param>
    /// <returns>La petición.</returns>
    public ResourceExportRequest BuildExportRequest(ResourceExportFormat format, string? outputFilePath = null, string? culture = null)
    {
        var query = _searchQuery.Trim();
        var filter = new ResourceFilterDto(_activeTab, query.Length == 0 ? null : query);
        var ids = _visibleRows.Select(RowId).Where(id => id != Guid.Empty).ToArray();
        return new ResourceExportRequest(filter, format, outputFilePath, ids, culture);
    }

    /// <summary>Id estable de una fila (el de <see cref="ResourceExportRequest.VisibleIds"/>; conexiones = puerto origen).</summary>
    /// <param name="row">DTO de la fila.</param>
    /// <returns>Id, o <see cref="Guid.Empty"/>.</returns>
    public static Guid RowId(object row) => row switch
    {
        SiteDto s => s.Id.Value,
        FloorRowDto f => f.Id.Value,
        RoomRowDto r => r.Id.Value,
        DeviceRowDto d => d.Id.Value,
        PortRowDto p => p.Id.Value,
        ConnectionRowDto c => c.OriginPortId.Value,
        _ => Guid.Empty,
    };

    /// <summary>Nombre visible de una fila (mensajes y confirmaciones).</summary>
    /// <param name="row">DTO de la fila.</param>
    /// <returns>Nombre.</returns>
    public static string RowName(object row) => row switch
    {
        SiteDto s => s.Name,
        FloorRowDto f => $"{f.SiteName} · {f.Name}",
        RoomRowDto r => r.Name,
        DeviceRowDto d => d.Name,
        PortRowDto p => $"{p.DeviceName} · {PortText(p.Number)}",
        ConnectionRowDto c => c.Origin,
        _ => string.Empty,
    };

    /// <summary>Pestaña a la que pertenece una fila.</summary>
    /// <param name="row">DTO de la fila.</param>
    /// <returns>Pestaña.</returns>
    public static ResourceTab TabOf(object row) => row switch
    {
        SiteDto => ResourceTab.Sites,
        FloorRowDto => ResourceTab.Floors,
        RoomRowDto => ResourceTab.Rooms,
        DeviceRowDto => ResourceTab.Devices,
        PortRowDto => ResourceTab.Ports,
        _ => ResourceTab.Connections,
    };

    /// <summary>
    /// Acciones aplicables a una fila (<see cref="ResourceRowActions.For"/>), sin las que no tienen sentido para ella: la
    /// sala reservada <c>DEFAULT</c> nunca se edita, mueve ni borra. Los permisos los aplica la página.
    /// </summary>
    /// <param name="row">DTO de la fila.</param>
    /// <returns>Acciones en orden de menú.</returns>
    public static IReadOnlyList<ResourceRowAction> ActionsFor(object row)
    {
        var actions = ResourceRowActions.For(TabOf(row));
        if (row is RoomRowDto room && IsReservedRoomName(room.Name))
        {
            return actions.Where(a => a is not (ResourceRowAction.Edit or ResourceRowAction.Move or ResourceRowAction.Delete)).ToArray();
        }

        return actions;
    }

    /// <summary>Sala reservada <c>DEFAULT</c> (misma regla que <c>RoomEditDialog.IsReservedName</c>).</summary>
    /// <param name="name">Nombre.</param>
    /// <returns>Verdadero si es la reservada.</returns>
    public static bool IsReservedRoomName(string? name) =>
        string.Equals(name?.Trim(), "DEFAULT", StringComparison.OrdinalIgnoreCase);

    /// <summary>Fila de equipo cargada (para ir a su rack desde Puertos/Conexiones).</summary>
    /// <param name="id">Equipo.</param>
    /// <returns>Fila, o nula.</returns>
    public DeviceRowDto? FindDevice(DeviceId id) =>
        _data.TryGetValue(ResourceTab.Devices, out var data) ? data.Rows.OfType<DeviceRowDto>().FirstOrDefault(d => d.Id == id) : null;

    /// <summary>Fila de puerto cargada.</summary>
    /// <param name="id">Puerto.</param>
    /// <returns>Fila, o nula.</returns>
    public PortRowDto? FindPort(PortId id) =>
        _data.TryGetValue(ResourceTab.Ports, out var data) ? data.Rows.OfType<PortRowDto>().FirstOrDefault(p => p.Id == id) : null;

    /// <summary>Rack sugerido para un alta de equipo: el del primer equipo visible, o nulo.</summary>
    public RackId? SuggestedRackId => _visibleRows.OfType<DeviceRowDto>().Select(d => (RackId?)d.RackId).FirstOrDefault();

    /// <summary>Activa una pestaña.</summary>
    [RelayCommand]
    private void SelectTab(ResourceTab tab) => ActiveTab = tab;

    /// <summary>Carga las seis pestañas en paralelo (los contadores se muestran todos a la vez).</summary>
    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var sitesTask = _siteService.GetSitesAsync();
            var floorsTask = _resourceService.GetFloorRowsAsync();
            var roomsTask = _resourceService.GetRoomRowsAsync();
            var devicesTask = _resourceService.GetDeviceRowsAsync();
            var portsTask = _resourceService.GetPortRowsAsync();
            var connectionsTask = _resourceService.GetConnectionRowsAsync();
            await Task.WhenAll(sitesTask, floorsTask, roomsTask, devicesTask, portsTask, connectionsTask).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            Store(ResourceTab.Sites, sitesTask.Result.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase), SearchText, s => s.Tags);
            Store(ResourceTab.Floors, floorsTask.Result.OrderBy(f => f.SiteName, StringComparer.CurrentCultureIgnoreCase).ThenBy(f => f.Level), SearchText);
            Store(ResourceTab.Rooms, roomsTask.Result.OrderBy(r => r.SiteName, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.FloorName, StringComparer.CurrentCultureIgnoreCase).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase), SearchText);
            Store(ResourceTab.Devices, devicesTask.Result, SearchText, d => d.Tags);
            Store(ResourceTab.Ports, portsTask.Result, SearchText);
            Store(ResourceTab.Connections, connectionsTask.Result, SearchText);
            RebuildTagChips();
            ErrorMessage = null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or KeyNotFoundException)
        {
            ErrorMessage = ex.Message;
        }
        finally
        {
            if (version == _loadVersion)
            {
                _hasLoaded = true;
                IsLoading = false;
                ApplyFilter();
            }
        }
    }

    // ---- Formato compartido con la vista (textos de celda) ----

    public static string KindText(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => "Switch",
        DeviceKind.PatchPanel => "Patch Panel",
        DeviceKind.Router => "Router",
        DeviceKind.Server => "Servidor",
        DeviceKind.Ups => "SAI",
        DeviceKind.Firewall => "Firewall",
        DeviceKind.Accessory => "Accesorio",
        _ => kind.ToString(),
    };

    public static string MediumText(PortMedium medium) => medium switch
    {
        PortMedium.Rj45 => "RJ45",
        PortMedium.SfpPlus => "SFP+",
        _ => medium.ToString(),
    };

    public static string PortStateText(PortLinkState state) => state switch
    {
        PortLinkState.Up => UiText.Get("PortState_Connected", "Conectado"),
        PortLinkState.Down => UiText.Get("PortState_Incomplete", "Incompleto"),
        PortLinkState.Planned => UiText.Get("PortState_Planned", "Planificado"),
        PortLinkState.Faulty => UiText.Get("PortState_Faulty", "Averiado"),
        PortLinkState.Free => UiText.Get("PortState_Free", "Libre"),
        PortLinkState.Disabled => UiText.Get("PortState_Disabled", "Deshabilitado"),
        _ => state.ToString(),
    };

    public static string PortText(int number) => string.Create(CultureInfo.InvariantCulture, $"p{number}");

    public static string Num(int value) => value.ToString(CultureInfo.CurrentCulture);

    public static string Dash(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value!;

    /// <summary>Fecha de inventario en formato ISO (<c>yyyy-MM-dd</c>), o «—» si no hay (ORC-211).</summary>
    public static string DateText(DateOnly? value) =>
        value is { } d ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "—";

    public static string AreaText(double areaM2) =>
        areaM2 > 0 ? string.Create(CultureInfo.CurrentCulture, $"{areaM2:0.#} m²") : "—";

    public static string PositionText(DeviceRowDto d) => d.HeightU > 1
        ? string.Create(CultureInfo.InvariantCulture, $"U{d.PositionU}–U{d.PositionU + d.HeightU - 1}")
        : string.Create(CultureInfo.InvariantCulture, $"U{d.PositionU}");

    public static string UsageText(DeviceRowDto d) =>
        string.Create(CultureInfo.CurrentCulture, $"{d.UsedPorts} / {d.PortCount}");

    public static double UsageRatio(DeviceRowDto d) => d.PortCount <= 0 ? 0 : (double)d.UsedPorts / d.PortCount;

    /// <summary>Medio de la cadena física: velocidad y tramo (directo, panel o panel + roseta).</summary>
    public static string ConnectionMediumText(ConnectionRowDto c)
    {
        var path = (c.PatchPanel, c.Outlet) switch
        {
            (not null, not null) => "Panel + roseta",
            (not null, null) => "Panel",
            (null, not null) => "Roseta",
            _ => "Directo",
        };
        return string.IsNullOrWhiteSpace(c.Speed) ? path : $"{c.Speed} · {path}";
    }

    /// <summary>Etiqueta del cable: panel y roseta que recorre.</summary>
    public static string ConnectionLabelText(ConnectionRowDto c)
    {
        var parts = new[] { c.PatchPanel, c.Outlet }.Where(p => !string.IsNullOrWhiteSpace(p)).ToArray();
        return parts.Length == 0 ? "—" : string.Join(" / ", parts);
    }

    private static string Noun(ResourceTab tab, int count) => (tab, count == 1) switch
    {
        (ResourceTab.Sites, true) => "local",
        (ResourceTab.Sites, false) => "locales",
        (ResourceTab.Floors, true) => "planta",
        (ResourceTab.Floors, false) => "plantas",
        (ResourceTab.Rooms, true) => "habitación",
        (ResourceTab.Rooms, false) => "habitaciones",
        (ResourceTab.Devices, true) => "dispositivo",
        (ResourceTab.Devices, false) => "dispositivos",
        (ResourceTab.Ports, true) => "puerto",
        (ResourceTab.Ports, false) => "puertos",
        (ResourceTab.Connections, true) => "conexión",
        _ => "conexiones",
    };

    private static string SearchText(SiteDto s) => Join(s.Name, s.Address, s.City, s.Status);

    private static string SearchText(FloorRowDto f) => Join(f.SiteName, f.Name, f.Level.ToString(CultureInfo.InvariantCulture));

    private static string SearchText(RoomRowDto r) => Join(r.SiteName, r.FloorName, r.Name, r.Category);

    private static string SearchText(DeviceRowDto d) =>
        Join(d.Code, d.Name, KindText(d.Kind), d.Manufacturer, d.Model, d.SerialNumber, d.SiteName, d.FloorName, d.RoomName, d.RackName,
            d.PurchaseDate is null ? null : DateText(d.PurchaseDate), d.CommissionDate is null ? null : DateText(d.CommissionDate));

    private static string SearchText(PortRowDto p) =>
        Join(p.DeviceName, p.RackName, PortText(p.Number), MediumText(p.Medium), PortStateText(p.State), p.SpeedLabel, p.VlanLabel, p.ConnectedTo, p.PoE ? "PoE" : null);

    private static string SearchText(ConnectionRowDto c) =>
        Join(c.Origin, c.PatchPanel, c.Outlet, c.Destination, c.StatusLabel, c.Vlan, c.Speed);

    private static string Join(params string?[] parts) =>
        string.Join('\u001F', parts.Where(p => !string.IsNullOrEmpty(p)));

    private void Store<T>(ResourceTab tab, IEnumerable<T> rows, Func<T, string> search, Func<T, IReadOnlyList<TagRefDto>?>? tags = null)
        where T : class
    {
        var list = rows.ToList();
        var rowTags = tags is null ? null : list.Select(r => tags(r)).ToList();
        _data[tab] = new TabData(list.Cast<object>().ToList(), list.Select(search).ToList(), rowTags);
        var item = Tabs.First(t => t.Tab == tab);
        item.Count = list.Count;
        item.HasCount = true;
    }

    /// <summary>
    /// Chips de la pestaña activa: las etiquetas que usan sus filas (ORC-259). Conserva la selección de las que siguen
    /// existiendo.
    /// </summary>
    private void RebuildTagChips()
    {
        if (!_data.TryGetValue(_activeTab, out var data) || data.Tags is null)
        {
            TagChips = Array.Empty<TagFilterChip>();
            return;
        }

        var keep = _tagChips.Where(c => c.IsSelected).Select(c => c.Folded).ToHashSet(StringComparer.Ordinal);
        TagChips = data.Tags
            .Where(t => t is not null)
            .SelectMany(t => t!)
            .GroupBy(t => t.Id)
            .Select(g => g.First())
            .OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(t =>
            {
                var chip = new TagFilterChip(t);
                chip.IsSelected = keep.Contains(chip.Folded);
                return chip;
            })
            .ToArray();
    }

    /// <summary>
    /// Filtro de la pestaña activa: texto libre (subcadena) AND etiquetas (<c>#etiqueta</c>, <c>tag:</c>,
    /// <c>etiqueta:</c> y chips seleccionados, todas deben cumplirse). Las pestañas sin etiquetas usan la búsqueda tal cual.
    /// </summary>
    private void ApplyFilter()
    {
        if (!_data.TryGetValue(_activeTab, out var data))
        {
            VisibleRows = NoRows;
            return;
        }

        var raw = _searchQuery.Trim();
        var tagged = data.Tags is not null;
        var parsed = tagged ? TagQuery.Parse(raw) : new TagQueryResult(Array.Empty<string>(), raw);
        var wanted = parsed.Tags.Concat(tagged ? SelectedTagNames : Array.Empty<string>()).Distinct(StringComparer.Ordinal).ToArray();
        var text = parsed.Text.Trim();
        if (text.Length == 0 && wanted.Length == 0)
        {
            VisibleRows = data.Rows;
            return;
        }

        var visible = new List<object>();
        for (var i = 0; i < data.Rows.Count; i++)
        {
            if (wanted.Length > 0 && !TagQuery.Matches(wanted, data.Tags![i]?.Select(t => TagQuery.Fold(t.Name))))
            {
                continue;
            }

            if (text.Length == 0 || data.Search[i].Contains(text, StringComparison.CurrentCultureIgnoreCase))
            {
                visible.Add(data.Rows[i]);
            }
        }

        VisibleRows = visible;
    }

    private void UpdateTabSelection()
    {
        foreach (var tab in Tabs)
        {
            tab.IsSelected = tab.Tab == _activeTab;
        }
    }

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(CountText));
    }

    private sealed record TabData(IReadOnlyList<object> Rows, IReadOnlyList<string> Search, IReadOnlyList<IReadOnlyList<TagRefDto>?>? Tags = null);
}
