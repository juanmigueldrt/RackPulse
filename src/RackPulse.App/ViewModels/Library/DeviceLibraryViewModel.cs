using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Collections;

namespace RackPulse.App.ViewModels.Library;

/// <summary>Fila de la tabla de la librería (D22/L22): una plantilla con sus textos ya formateados.</summary>
public sealed class DeviceTemplateRowItem
{
    public DeviceTemplateRowItem(DeviceTemplateDto template)
    {
        Template = template ?? throw new ArgumentNullException(nameof(template));
    }

    /// <summary>Plantilla original.</summary>
    public DeviceTemplateDto Template { get; }

    public string Vendor => Template.Vendor;

    public string Model => Template.Model;

    /// <summary>Notas (primera línea de descripción bajo el modelo).</summary>
    public string NotesText => Template.Notes ?? string.Empty;

    public bool HasNotes => !string.IsNullOrWhiteSpace(Template.Notes);

    public string KindText => DeviceLibraryViewModel.KindDisplayName(Template.Kind);

    public string HeightText => string.Create(CultureInfo.CurrentCulture, $"{Template.HeightU}U");

    public string DepthText => string.Create(CultureInfo.CurrentCulture, $"{Template.DepthMm} mm");

    public string PowerText => string.Create(CultureInfo.CurrentCulture, $"{Template.PowerWatts} W");

    public string FrontTotalText => Count(RackFace.Front).ToString(CultureInfo.CurrentCulture);

    public string BackTotalText => Count(RackFace.Back).ToString(CultureInfo.CurrentCulture);

    /// <summary>Desglose de la cara frontal: «48 RJ45 · 4 SFP+».</summary>
    public string FrontDetailText => Detail(RackFace.Front);

    /// <summary>Desglose de la cara trasera: «24 RJ45».</summary>
    public string BackDetailText => Detail(RackFace.Back);

    /// <summary>Algún puerto da PoE (pill «PoE+»).</summary>
    public bool HasPoe => Template.Ports.Any(p => p.PoE);

    /// <summary>Algún puerto es SFP+ (pill «10G»).</summary>
    public bool HasSfp => Template.Ports.Any(p => p.Medium == PortMedium.SfpPlus);

    /// <summary>Texto accesible de la fila.</summary>
    public string AutomationName => $"{Vendor} {Model}, {KindText}, {HeightText}";

    /// <summary>Coincide con la búsqueda (fabricante, modelo o notas).</summary>
    public bool Matches(string query) =>
        query.Length == 0
        || Template.Vendor.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || Template.Model.Contains(query, StringComparison.CurrentCultureIgnoreCase)
        || (Template.Notes?.Contains(query, StringComparison.CurrentCultureIgnoreCase) ?? false);

    private int Count(RackFace face) => Template.Ports.Count(p => p.Face == face);

    private string Detail(RackFace face)
    {
        var ports = Template.Ports.Where(p => p.Face == face).ToList();
        if (ports.Count == 0)
        {
            return "—";
        }

        var rj45 = ports.Count(p => p.Medium == PortMedium.Rj45);
        var sfp = ports.Count - rj45;
        return (rj45, sfp) switch
        {
            (> 0, > 0) => string.Create(CultureInfo.CurrentCulture, $"{rj45} RJ45 · {sfp} SFP+"),
            (> 0, _) => string.Create(CultureInfo.CurrentCulture, $"{rj45} RJ45"),
            _ => string.Create(CultureInfo.CurrentCulture, $"{sfp} SFP+"),
        };
    }
}

/// <summary>ViewModel de «Librería de dispositivos» (ORC-190, D22/L22): búsqueda, filtro por tipo, duplicar y eliminar.</summary>
public sealed partial class DeviceLibraryViewModel : ObservableObject
{
    /// <summary>Filtro por tipo, en el orden del selector (null = Todos).</summary>
    private static readonly DeviceKind?[] KindFilterValues =
    {
        null, DeviceKind.Switch, DeviceKind.Router, DeviceKind.PatchPanel, DeviceKind.Server,
        DeviceKind.Ups, DeviceKind.Firewall, DeviceKind.Accessory,
    };

    private readonly IDeviceLibraryService _libraryService;
    private List<DeviceTemplateRowItem> _all = new();
    private string _searchQuery = string.Empty;
    private int _kindFilterIndex;
    private bool _isLoading;
    private bool _hasLoaded;
    private string? _errorMessage;
    private int _loadVersion;

    public DeviceLibraryViewModel(IDeviceLibraryService libraryService)
    {
        _libraryService = libraryService ?? throw new ArgumentNullException(nameof(libraryService));
    }

    /// <summary>Nombre en español de un tipo de equipo.</summary>
    public static string KindDisplayName(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => "Switch",
        DeviceKind.Router => "Router",
        DeviceKind.PatchPanel => "Patch Panel",
        DeviceKind.Server => "Servidor",
        DeviceKind.Ups => "UPS",
        DeviceKind.Firewall => "Firewall",
        DeviceKind.Accessory => "Accesorio",
        _ => kind.ToString(),
    };

    /// <summary>Servicio de librería (lo usa <c>DeviceTemplateEditorDialog</c> para guardar).</summary>
    public IDeviceLibraryService LibraryService => _libraryService;

    /// <summary>Filas visibles tras búsqueda y filtro.</summary>
    public ObservableCollection<DeviceTemplateRowItem> Templates { get; } = new();

    /// <summary>Opciones del filtro por tipo.</summary>
    public IReadOnlyList<string> KindFilters { get; } =
        KindFilterValues.Select(k => k is { } kind ? KindDisplayName(kind) : "Todos").ToArray();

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

    /// <summary>Índice de <see cref="KindFilters"/>; 0 = Todos.</summary>
    public int KindFilterIndex
    {
        get => _kindFilterIndex;
        set
        {
            if (SetProperty(ref _kindFilterIndex, Math.Clamp(value, 0, KindFilterValues.Length - 1)))
            {
                ApplyFilter();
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
                OnPropertyChanged(nameof(IsEmpty));
            }
        }
    }

    /// <summary>Último error (InfoBar), o nulo.</summary>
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

    public bool IsEmpty => _hasLoaded && !_isLoading && Templates.Count == 0;

    public string EmptyText => _all.Count == 0
        ? "La librería no tiene plantillas. Crea la primera con «Nueva plantilla»."
        : "Ninguna plantilla coincide con la búsqueda o el filtro";

    /// <summary>Contador de cabecera: «11 modelos».</summary>
    public string HeaderCountText => string.Create(CultureInfo.CurrentCulture, $"{_all.Count} {(_all.Count == 1 ? "modelo" : "modelos")}");

    /// <summary>Pie de tabla: «1–11 de 11».</summary>
    public string CountText => Templates.Count == 0
        ? string.Create(CultureInfo.CurrentCulture, $"0 de {_all.Count}")
        : string.Create(CultureInfo.CurrentCulture, $"1–{Templates.Count} de {_all.Count}");

    [RelayCommand]
    private async Task LoadAsync()
    {
        var version = ++_loadVersion;
        IsLoading = true;
        try
        {
            var templates = await _libraryService.GetTemplatesAsync();
            if (version != _loadVersion)
            {
                return;
            }

            _all = templates.Select(t => new DeviceTemplateRowItem(t)).ToList();
            ErrorMessage = null;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OperationCanceledException)
        {
            ErrorMessage = $"No se pudo cargar la librería: {ex.Message}";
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

    /// <summary>Inserta o sustituye una plantilla recién guardada por el editor.</summary>
    public void Upsert(DeviceTemplateDto saved)
    {
        ArgumentNullException.ThrowIfNull(saved);
        var index = _all.FindIndex(r => r.Template.Id == saved.Id);
        var row = new DeviceTemplateRowItem(saved);
        if (index >= 0)
        {
            _all[index] = row;
        }
        else
        {
            _all.Add(row);
        }

        ApplyFilter();
    }

    /// <summary>
    /// Impacto de editar o borrar una plantilla (ORC-219). Devuelve nulo si la plantilla ya no existe o si la consulta
    /// falla (en ese caso fija <see cref="ErrorMessage"/> y devuelve <c>Failed = true</c>).
    /// </summary>
    public async Task<(TemplateImpactSummaryDto? Impact, bool Failed)> GetImpactAsync(DeviceTemplateId templateId, CancellationToken ct = default)
    {
        try
        {
            return (await _libraryService.GetTemplateImpactAsync(templateId, ct), false);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OperationCanceledException)
        {
            ErrorMessage = $"No se pudo comprobar el uso de la plantilla: {ex.Message}";
            return (null, true);
        }
    }

    /// <summary>
    /// Guarda una plantilla existente editada (ORC-219: tras confirmar el aviso de impacto, o directamente si no hay
    /// equipos montados). Devuelve la plantilla guardada, o nulo si falla (fija <see cref="ErrorMessage"/>).
    /// </summary>
    public async Task<DeviceTemplateDto?> SaveEditedAsync(DeviceTemplateDto draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        try
        {
            var saved = await _libraryService.SaveTemplateAsync(draft, ct);
            Upsert(saved);
            ErrorMessage = null;
            return saved;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            ErrorMessage = $"No se pudo guardar la plantilla: {ex.Message}";
            return null;
        }
    }

    /// <summary>Duplica una plantilla con un identificador nuevo y el modelo «… (copia)».</summary>
    public async Task DuplicateAsync(DeviceTemplateRowItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        try
        {
            var copy = row.Template with
            {
                Id = default,
                Model = UniqueCopyModel(row.Template),
                Ports = row.Template.Ports.ToArray(),
            };
            var saved = await _libraryService.SaveTemplateAsync(copy);
            Upsert(saved);
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            ErrorMessage = $"No se pudo duplicar la plantilla: {ex.Message}";
        }
    }

    /// <summary>Elimina una plantilla con <see cref="IDeviceLibraryService.DeleteTemplateAsync"/>.</summary>
    public async Task DeleteAsync(DeviceTemplateRowItem row)
    {
        ArgumentNullException.ThrowIfNull(row);
        try
        {
            await _libraryService.DeleteTemplateAsync(row.Template.Id);
            _all.RemoveAll(r => r.Template.Id == row.Template.Id);
            ApplyFilter();
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException)
        {
            ErrorMessage = $"No se pudo eliminar la plantilla: {ex.Message}";
        }
    }

    private string UniqueCopyModel(DeviceTemplateDto template)
    {
        var baseName = $"{template.Model} (copia)";
        var candidate = baseName;
        var n = 2;
        while (_all.Any(r => string.Equals(r.Template.Vendor, template.Vendor, StringComparison.CurrentCultureIgnoreCase)
                             && string.Equals(r.Template.Model, candidate, StringComparison.CurrentCultureIgnoreCase)))
        {
            candidate = string.Create(CultureInfo.CurrentCulture, $"{template.Model} (copia {n++})");
        }

        return candidate;
    }

    private void ApplyFilter()
    {
        var query = _searchQuery.Trim();
        var kind = KindFilterValues[Math.Clamp(_kindFilterIndex, 0, KindFilterValues.Length - 1)];
        var visible = _all
            .Where(r => kind is null || r.Template.Kind == kind)
            .Where(r => r.Matches(query))
            .OrderBy(r => r.Template.Kind)
            .ThenBy(r => r.Vendor, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Model, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        // OPT-B2 · B5: las filas son las mismas instancias de _all → sincronización incremental (sin Clear()).
        ObservableCollectionSync.Sync(Templates, visible);

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(HeaderCountText));
        OnPropertyChanged(nameof(CountText));
    }
}
