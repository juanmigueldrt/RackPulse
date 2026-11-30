using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.ViewModels.Library;

/// <summary>Puerto editable de la plantilla (copia mutable de <see cref="TemplatePortDto"/>).</summary>
public sealed partial class EditableTemplatePort : ObservableObject
{
    [ObservableProperty]
    private int _number;

    [ObservableProperty]
    private PortMedium _medium;

    [ObservableProperty]
    private RackFace _face;

    [ObservableProperty]
    private int _row;

    [ObservableProperty]
    private int _column;

    [ObservableProperty]
    private bool _poE;

    [ObservableProperty]
    private string? _label;

    /// <summary>Crea un puerto editable a partir de su DTO.</summary>
    public static EditableTemplatePort From(TemplatePortDto dto) => new()
    {
        Number = dto.Number,
        Medium = dto.Medium,
        Face = dto.Face,
        Row = dto.Row,
        Column = dto.Column,
        PoE = dto.PoE,
        Label = dto.Label,
    };

    /// <summary>Texto corto del medio: «RJ45» o «SFP+».</summary>
    public string MediumText => Medium == PortMedium.SfpPlus ? "SFP+" : "RJ45";

    /// <summary>Convierte el puerto a DTO inmutable.</summary>
    public TemplatePortDto ToDto() => new(Number, Medium, Face, Row, Column, PoE, string.IsNullOrWhiteSpace(Label) ? null : Label.Trim());

    partial void OnMediumChanged(PortMedium value) => OnPropertyChanged(nameof(MediumText));
}

/// <summary>
/// ViewModel del modal «Editor de plantilla» (ORC-190, D23/L23): ficha técnica, conmutador de cara
/// Front/Back, barra de puertos y rejilla de chasis arrastrable (<c>DeviceFaceEditorCanvas</c>).
/// Lo crea <c>DeviceTemplateEditorDialog</c>; no se registra en DI.
/// </summary>
public sealed partial class DeviceTemplateEditorViewModel : ObservableObject
{
    /// <summary>Filas de rejilla por cada U de altura.</summary>
    public const int RowsPerUnit = 2;

    /// <summary>Columnas mínimas de la rejilla (24 puertos por fila + margen para arrastrar).</summary>
    public const int MinColumns = 26;

    /// <summary>Altura máxima admitida por el editor.</summary>
    public const int MaxHeightU = 4;

    private static readonly DeviceKind[] KindValues =
    {
        DeviceKind.Switch, DeviceKind.Router, DeviceKind.PatchPanel, DeviceKind.Server,
        DeviceKind.Ups, DeviceKind.Firewall, DeviceKind.Accessory,
    };

    private readonly IDeviceLibraryService _libraryService;
    private readonly DeviceTemplateId _id;
    private readonly List<EditableTemplatePort> _ports = new();

    /// <param name="libraryService">Servicio con el que se guarda.</param>
    /// <param name="existing">Plantilla a editar, o nulo para crear una nueva.</param>
    /// <param name="draft">
    /// Borrador sin guardar con el que se reabre el editor (ORC-219: «Volver al editor» desde el aviso de impacto),
    /// o nulo para partir de <paramref name="existing"/>.
    /// </param>
    public DeviceTemplateEditorViewModel(IDeviceLibraryService libraryService, DeviceTemplateDto? existing, DeviceTemplateDto? draft = null)
    {
        _libraryService = libraryService ?? throw new ArgumentNullException(nameof(libraryService));
        IsNew = existing is null;
        _id = existing?.Id ?? default;
        var source = draft ?? existing;
        _vendor = source?.Vendor ?? string.Empty;
        _model = source?.Model ?? string.Empty;
        _kindIndex = Math.Max(0, Array.IndexOf(KindValues, source?.Kind ?? DeviceKind.Switch));
        _heightU = Math.Clamp(source?.HeightU ?? 1, 1, MaxHeightU);
        _depthMm = source?.DepthMm ?? 400;
        _powerWatts = source?.PowerWatts ?? 0;
        _notes = source?.Notes ?? string.Empty;

        if (source is not null)
        {
            _ports.AddRange(source.Ports.Select(EditableTemplatePort.From));
        }

        // Si la plantilla original es más alta que el máximo del editor, se amplía la rejilla para no perder puertos.
        if (_ports.Count > 0)
        {
            var neededU = (_ports.Max(p => p.Row) / RowsPerUnit) + 1;
            if (neededU > _heightU)
            {
                _heightU = Math.Min(neededU, MaxHeightU);
            }
        }
    }

    /// <summary>Se lanza cuando cambia la disposición de puertos de la cara activa (añadir, quitar, mover, editar).</summary>
    public event EventHandler? LayoutChanged;

    /// <summary>Indica si se está creando una plantilla nueva.</summary>
    public bool IsNew { get; }

    /// <summary>Identificador de la plantilla editada (vacío si es nueva).</summary>
    public DeviceTemplateId TemplateId => _id;

    /// <summary>Título del modal.</summary>
    public string DialogTitle => IsNew ? "Nueva plantilla" : "Editor de dispositivos";

    /// <summary>Tipos de equipo en el orden del selector.</summary>
    public IReadOnlyList<string> KindOptions { get; } = KindValues.Select(DeviceLibraryViewModel.KindDisplayName).ToArray();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private string _vendor;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private string _model;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Subtitle))]
    private int _kindIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeightUValue), nameof(GridRows), nameof(Subtitle))]
    private int _heightU;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DepthValue))]
    private int _depthMm;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PowerValue))]
    private int _powerWatts;

    [ObservableProperty]
    private string _notes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFrontActive), nameof(IsBackActive), nameof(ActiveFaceText))]
    private RackFace _activeFace = RackFace.Front;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedTitle), nameof(SelectedNumber), nameof(SelectedIsSfp),
        nameof(SelectedPoE), nameof(SelectedLabel), nameof(SelectedMediumIndex))]
    [NotifyCanExecuteChangedFor(nameof(TogglePoeCommand), nameof(RemoveSelectedCommand))]
    private EditableTemplatePort? _selectedPort;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidationMessage))]
    private string _validationMessage = string.Empty;

    [ObservableProperty]
    private bool _isSaving;

    /// <summary>Aviso no bloqueante de uso (ORC-219): «En uso por 3 equipos · 12 conexiones», o vacío.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImpactNotice))]
    private string _impactNotice = string.Empty;

    /// <summary>Hay aviso de uso que mostrar en el editor.</summary>
    public bool HasImpactNotice => ImpactNotice.Length > 0;

    /// <summary>Tipo seleccionado.</summary>
    public DeviceKind Kind => KindValues[Math.Clamp(KindIndex, 0, KindValues.Length - 1)];

    /// <summary>Subtítulo del modal: «Ubiquiti USW-Pro-48-PoE · Switch · 1U».</summary>
    public string Subtitle
    {
        get
        {
            var name = $"{Vendor} {Model}".Trim();
            return string.Create(CultureInfo.CurrentCulture,
                $"{(name.Length == 0 ? "Plantilla sin nombre" : name)} · {DeviceLibraryViewModel.KindDisplayName(Kind)} · {HeightU}U · plantilla de la librería");
        }
    }

    /// <summary>Altura para <c>NumberBox</c> (double).</summary>
    public double HeightUValue
    {
        get => HeightU;
        set
        {
            if (!double.IsNaN(value))
            {
                HeightU = Math.Clamp((int)Math.Round(value), 1, MaxHeightU);
                RaiseLayoutChanged();
            }
        }
    }

    /// <summary>Profundidad para <c>NumberBox</c> (double).</summary>
    public double DepthValue
    {
        get => DepthMm;
        set => DepthMm = double.IsNaN(value) ? 0 : Math.Max(0, (int)Math.Round(value));
    }

    /// <summary>Consumo para <c>NumberBox</c> (double).</summary>
    public double PowerValue
    {
        get => PowerWatts;
        set => PowerWatts = double.IsNaN(value) ? 0 : Math.Max(0, (int)Math.Round(value));
    }

    /// <summary>Filas de la rejilla del chasis (2 por U).</summary>
    public int GridRows => HeightU * RowsPerUnit;

    /// <summary>Columnas de la rejilla: al menos <see cref="MinColumns"/> y siempre con hueco libre a la derecha.</summary>
    public int GridColumns => Math.Max(MinColumns, _ports.Count == 0 ? 0 : _ports.Max(p => p.Column) + 3);

    /// <summary>Indica si la cara activa es la frontal.</summary>
    public bool IsFrontActive => ActiveFace == RackFace.Front;

    /// <summary>Indica si la cara activa es la trasera.</summary>
    public bool IsBackActive => ActiveFace == RackFace.Back;

    /// <summary>Nombre de la cara activa.</summary>
    public string ActiveFaceText => ActiveFace == RackFace.Front ? "Frontal (Front)" : "Trasero (Back)";

    /// <summary>Contador de puertos de la cara frontal.</summary>
    public string FrontCountText => string.Create(CultureInfo.CurrentCulture, $"Frontal (Front) · {CountOn(RackFace.Front)}");

    /// <summary>Contador de puertos de la cara trasera.</summary>
    public string BackCountText => string.Create(CultureInfo.CurrentCulture, $"Trasero (Back) · {CountOn(RackFace.Back)}");

    /// <summary>Resumen de la cara activa: «48 RJ45 · 4 SFP+ · 48 PoE».</summary>
    public string ActiveFaceSummary
    {
        get
        {
            var ports = ActivePorts.ToList();
            if (ports.Count == 0)
            {
                return "Sin puertos en esta cara. Añade RJ45 o SFP+ desde la barra de herramientas.";
            }

            var rj45 = ports.Count(p => p.Medium == PortMedium.Rj45);
            var sfp = ports.Count - rj45;
            var poe = ports.Count(p => p.PoE);
            return string.Create(CultureInfo.CurrentCulture, $"{rj45} RJ45 · {sfp} SFP+ · {poe} PoE · arrastra un puerto a otra celda para moverlo");
        }
    }

    /// <summary>Puertos de la cara activa.</summary>
    public IEnumerable<EditableTemplatePort> ActivePorts => _ports.Where(p => p.Face == ActiveFace);

    /// <summary>Hay un puerto seleccionado.</summary>
    public bool HasSelection => SelectedPort is not null;

    /// <summary>Hay un mensaje de validación que mostrar.</summary>
    public bool HasValidationMessage => ValidationMessage.Length > 0;

    /// <summary>Cabecera del panel de propiedades del puerto seleccionado.</summary>
    public string SelectedTitle => SelectedPort is { } p
        ? string.Create(CultureInfo.CurrentCulture, $"Puerto {p.Number} · {(p.Medium == PortMedium.SfpPlus ? "SFP+" : "Copper / RJ45")} · fila {p.Row + 1}, columna {p.Column + 1}")
        : "Selecciona un puerto para editar sus propiedades";

    /// <summary>Número del puerto seleccionado (para <c>NumberBox</c>).</summary>
    public double SelectedNumber
    {
        get => SelectedPort?.Number ?? double.NaN;
        set
        {
            if (SelectedPort is { } p && !double.IsNaN(value))
            {
                var number = Math.Max(1, (int)Math.Round(value));
                if (number != p.Number)
                {
                    p.Number = number;
                    OnPropertyChanged(nameof(SelectedTitle));
                    RaiseLayoutChanged();
                }
            }
        }
    }

    /// <summary>Medio del puerto seleccionado: 0 = RJ45, 1 = SFP+.</summary>
    public int SelectedMediumIndex
    {
        get => SelectedPort?.Medium == PortMedium.SfpPlus ? 1 : 0;
        set
        {
            if (SelectedPort is { } p && value >= 0)
            {
                var medium = value == 1 ? PortMedium.SfpPlus : PortMedium.Rj45;
                if (medium != p.Medium)
                {
                    p.Medium = medium;
                    if (medium == PortMedium.SfpPlus)
                    {
                        p.PoE = false;
                        OnPropertyChanged(nameof(SelectedPoE));
                    }

                    OnPropertyChanged(nameof(SelectedIsSfp));
                    OnPropertyChanged(nameof(SelectedTitle));
                    RaiseLayoutChanged();
                }
            }
        }
    }

    /// <summary>El puerto seleccionado es SFP+.</summary>
    public bool SelectedIsSfp => SelectedPort?.Medium == PortMedium.SfpPlus;

    /// <summary>PoE del puerto seleccionado.</summary>
    public bool SelectedPoE
    {
        get => SelectedPort?.PoE ?? false;
        set
        {
            if (SelectedPort is { } p && p.PoE != value)
            {
                if (value && p.Medium == PortMedium.SfpPlus)
                {
                    // PoE solo en cobre: se rechaza y se devuelve el control a «No».
                    ValidationMessage = "PoE solo está disponible en puertos RJ45.";
                    OnPropertyChanged();
                    return;
                }

                p.PoE = value;
                OnPropertyChanged();
                RaiseLayoutChanged();
            }
        }
    }

    /// <summary>Etiqueta del puerto seleccionado.</summary>
    public string SelectedLabel
    {
        get => SelectedPort?.Label ?? string.Empty;
        set
        {
            if (SelectedPort is { } p && !string.Equals(p.Label ?? string.Empty, value, StringComparison.Ordinal))
            {
                p.Label = value;
                OnPropertyChanged();
                RaiseLayoutChanged();
            }
        }
    }

    /// <summary>Opciones del selector de medio.</summary>
    public IReadOnlyList<string> MediumOptions { get; } = new[] { "Copper / RJ45", "SFP+" };

    // ------------------------------------------------------------------ cara y selección

    /// <summary>Cambia la cara activa del editor.</summary>
    [RelayCommand]
    private void SetFace(string? face)
    {
        var target = string.Equals(face, nameof(RackFace.Back), StringComparison.OrdinalIgnoreCase) ? RackFace.Back : RackFace.Front;
        if (target != ActiveFace)
        {
            ActiveFace = target;
            SelectedPort = null;
            RaiseLayoutChanged();
        }
    }

    /// <summary>Selecciona un puerto (clic en la rejilla) o nada.</summary>
    public void Select(EditableTemplatePort? port)
    {
        SelectedPort = port is not null && port.Face == ActiveFace ? port : null;
        RaiseLayoutChanged();
    }

    // ------------------------------------------------------------------ barra de herramientas

    [RelayCommand]
    private void AddRj45() => AddPorts(PortMedium.Rj45, 1);

    [RelayCommand]
    private void AddSfp() => AddPorts(PortMedium.SfpPlus, 1);

    [RelayCommand]
    private void AddTwelveRj45() => AddPorts(PortMedium.Rj45, 12);

    [RelayCommand]
    private void AddTwoSfp() => AddPorts(PortMedium.SfpPlus, 2);

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void TogglePoe()
    {
        if (SelectedPort is { } p)
        {
            if (p.Medium == PortMedium.SfpPlus)
            {
                ValidationMessage = "PoE solo está disponible en puertos RJ45.";
                return;
            }

            SelectedPoE = !p.PoE;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void RemoveSelected()
    {
        if (SelectedPort is { } p)
        {
            _ports.Remove(p);
            SelectedPort = null;
            RaiseLayoutChanged();
        }
    }

    private void AddPorts(PortMedium medium, int count)
    {
        EditableTemplatePort? last = null;
        for (var i = 0; i < count; i++)
        {
            var (row, column) = FindFreeCell(medium);
            var number = ActivePorts.Select(p => p.Number).DefaultIfEmpty(0).Max() + 1;
            last = new EditableTemplatePort
            {
                Number = number,
                Medium = medium,
                Face = ActiveFace,
                Row = row,
                Column = column,
                PoE = false,
            };
            _ports.Add(last);
        }

        ValidationMessage = string.Empty;
        SelectedPort = last;
        RaiseLayoutChanged();
    }

    /// <summary>
    /// Primera celda libre de la cara activa en orden columna a columna (como un switch: impar arriba, par abajo).
    /// Los SFP+ se colocan a continuación del último puerto existente, separados una columna.
    /// </summary>
    private (int Row, int Column) FindFreeCell(PortMedium medium)
    {
        var rows = GridRows;
        var startColumn = 0;
        if (medium == PortMedium.SfpPlus)
        {
            var rj45 = ActivePorts.Where(p => p.Medium == PortMedium.Rj45).ToList();
            if (rj45.Count > 0)
            {
                startColumn = rj45.Max(p => p.Column) + 2;
            }
        }

        for (var column = startColumn; column < startColumn + 512; column++)
        {
            for (var row = 0; row < rows; row++)
            {
                if (!IsCellOccupied(row, column, except: null))
                {
                    return (row, column);
                }
            }
        }

        return (0, GridColumns);
    }

    // ------------------------------------------------------------------ rejilla (arrastre)

    /// <summary>Indica si la celda de la cara activa está ocupada por otro puerto.</summary>
    public bool IsCellOccupied(int row, int column, EditableTemplatePort? except)
        => ActivePorts.Any(p => !ReferenceEquals(p, except) && p.Row == row && p.Column == column);

    /// <summary>Puerto de la cara activa en la celda, o nulo.</summary>
    public EditableTemplatePort? PortAt(int row, int column)
        => ActivePorts.FirstOrDefault(p => p.Row == row && p.Column == column);

    /// <summary>
    /// Mueve un puerto a la celda indicada si está dentro de la rejilla y libre.
    /// Devuelve falso (sin cambiar nada) si la celda está ocupada o fuera de rango.
    /// </summary>
    public bool TryMovePort(EditableTemplatePort port, int row, int column)
    {
        ArgumentNullException.ThrowIfNull(port);
        if (row < 0 || row >= GridRows || column < 0 || column >= GridColumns)
        {
            return false;
        }

        if (IsCellOccupied(row, column, port))
        {
            return false;
        }

        if (port.Row == row && port.Column == column)
        {
            return true;
        }

        port.Row = row;
        port.Column = column;
        SelectedPort = port;
        OnPropertyChanged(nameof(SelectedTitle));
        RaiseLayoutChanged();
        return true;
    }

    private int CountOn(RackFace face) => _ports.Count(p => p.Face == face);

    private void RaiseLayoutChanged()
    {
        OnPropertyChanged(nameof(FrontCountText));
        OnPropertyChanged(nameof(BackCountText));
        OnPropertyChanged(nameof(ActiveFaceSummary));
        OnPropertyChanged(nameof(GridColumns));
        LayoutChanged?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ guardar

    /// <summary>Valida la ficha y los puertos. Devuelve el mensaje de error o cadena vacía.</summary>
    public string Validate()
    {
        if (string.IsNullOrWhiteSpace(Vendor))
        {
            return "Indica el fabricante.";
        }

        if (string.IsNullOrWhiteSpace(Model))
        {
            return "Indica el modelo.";
        }

        if (HeightU is < 1 or > MaxHeightU)
        {
            return $"La altura debe estar entre 1U y {MaxHeightU}U.";
        }

        var outside = _ports.FirstOrDefault(p => p.Row >= GridRows);
        if (outside is not null)
        {
            return string.Create(CultureInfo.CurrentCulture,
                $"El puerto {outside.Number} ({(outside.Face == RackFace.Front ? "Front" : "Back")}) queda fuera de un chasis de {HeightU}U. Muévelo o aumenta la altura.");
        }

        var duplicate = _ports.GroupBy(p => (p.Face, p.Number)).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
        {
            return string.Create(CultureInfo.CurrentCulture,
                $"El número de puerto {duplicate.Key.Number} está repetido en la cara {(duplicate.Key.Face == RackFace.Front ? "Front" : "Back")}.");
        }

        var overlap = _ports.GroupBy(p => (p.Face, p.Row, p.Column)).FirstOrDefault(g => g.Count() > 1);
        if (overlap is not null)
        {
            return "Hay dos puertos en la misma celda de la rejilla.";
        }

        return string.Empty;
    }

    /// <summary>Construye el DTO con el estado actual del editor.</summary>
    public DeviceTemplateDto BuildDto() => new(
        _id,
        Vendor.Trim(),
        Model.Trim(),
        Kind,
        HeightU,
        DepthMm,
        PowerWatts,
        string.IsNullOrWhiteSpace(Notes) ? null : Notes.Trim(),
        _ports
            .OrderBy(p => p.Face)
            .ThenBy(p => p.Number)
            .Select(p => p.ToDto())
            .ToArray());

    /// <summary>
    /// Valida el formulario y devuelve el borrador sin guardarlo (ORC-219: al editar una plantilla existente el guardado
    /// lo decide la página tras consultar el impacto). Devuelve nulo y fija <see cref="ValidationMessage"/> si no es válido.
    /// </summary>
    public DeviceTemplateDto? TryBuildDraft()
    {
        var error = Validate();
        ValidationMessage = error;
        return error.Length > 0 ? null : BuildDto();
    }

    /// <summary>
    /// Carga el aviso de uso de una plantilla existente (ORC-219). Solo informativo: si falla, no se muestra nada.
    /// </summary>
    public async Task LoadImpactNoticeAsync(CancellationToken ct = default)
    {
        if (IsNew)
        {
            return;
        }

        try
        {
            var impact = await _libraryService.GetTemplateImpactAsync(_id, ct);
            ImpactNotice = impact is { HasImpact: true }
                ? string.Create(CultureInfo.CurrentCulture,
                    $"En uso por {impact.AffectedDeviceCount} {(impact.AffectedDeviceCount == 1 ? "equipo" : "equipos")} · {impact.AffectedConnectionCount} {(impact.AffectedConnectionCount == 1 ? "conexión" : "conexiones")}. Al guardar se pedirá confirmación.")
                : string.Empty;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or OperationCanceledException)
        {
            ImpactNotice = string.Empty;
        }
    }

    /// <summary>Valida y guarda con <see cref="IDeviceLibraryService.SaveTemplateAsync"/>. Devuelve la plantilla guardada o nulo si falla.</summary>
    public async Task<DeviceTemplateDto?> SaveAsync(CancellationToken ct = default)
    {
        var error = Validate();
        if (error.Length > 0)
        {
            ValidationMessage = error;
            return null;
        }

        ValidationMessage = string.Empty;
        IsSaving = true;
        try
        {
            return await _libraryService.SaveTemplateAsync(BuildDto(), ct);
        }
        catch (ArgumentException ex)
        {
            ValidationMessage = ex.Message;
            return null;
        }
        catch (InvalidOperationException ex)
        {
            ValidationMessage = ex.Message;
            return null;
        }
        finally
        {
            IsSaving = false;
        }
    }
}
