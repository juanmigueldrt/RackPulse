using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Connections;

namespace RackPulse.App.ViewModels.Racks;

/// <summary>Plantilla de la paleta del editor de rack.</summary>
public sealed class RackTemplateItem
{
    public RackTemplateItem(DeviceTemplateDto template)
    {
        Template = template;
        Title = $"{template.Vendor} {template.Model}";
        Subtitle = string.Create(CultureInfo.CurrentCulture, $"{KindText(template.Kind)} · {template.HeightU}U · {template.Ports.Count} puertos");
    }

    public DeviceTemplateDto Template { get; }

    public DeviceTemplateId Id => Template.Id;

    public int HeightU => Math.Max(1, Template.HeightU);

    public string Title { get; }

    public string Subtitle { get; }

    internal static string KindText(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => "Switch",
        DeviceKind.PatchPanel => "Patch panel",
        DeviceKind.Router => "Router",
        DeviceKind.Server => "Servidor",
        DeviceKind.Ups => "SAI",
        DeviceKind.Firewall => "Firewall",
        _ => "Accesorio",
    };
}

/// <summary>Fila de la tabla «Dispositivos» del editor.</summary>
public sealed class RackDeviceRow
{
    public RackDeviceRow(RackDeviceDto device, RackFace face)
    {
        Device = device;
        Name = device.Name;
        FaceText = face == RackFace.Front ? "Frontal" : "Trasera";
        UnitText = device.HeightU > 1
            ? string.Create(CultureInfo.InvariantCulture, $"U{device.PositionU}–U{device.PositionU + device.HeightU - 1}")
            : string.Create(CultureInfo.InvariantCulture, $"U{device.PositionU}");
        KindText = RackTemplateItem.KindText(device.Kind);
        PortsText = device.Ports.Count.ToString(CultureInfo.InvariantCulture);
    }

    public RackDeviceDto Device { get; }

    public DeviceId Id => Device.Id;

    public string Name { get; }

    public string FaceText { get; }

    public string UnitText { get; }

    public string KindText { get; }

    public string PortsText { get; }
}

/// <summary>
/// Editor de rack por caras (D04 Frontal / D05 Trasera): carga la cara con
/// <see cref="IRackLayoutEditService.GetRackFaceAsync"/>, mueve, monta desde la librería y desmonta equipos.
/// </summary>
public sealed partial class RackEditorViewModel : ObservableObject
{
    private readonly IRackLayoutEditService _layout;
    private readonly IDeviceLibraryService _library;
    private readonly IRackQueryService _racks;

    // ORC-198: las escrituras (montar / mover / desmontar) pasan por IRackCommandService, que valida el solape de U con
    // ITopologyValidationService, registra la actividad e invalida el grafo; las lecturas por cara siguen en _layout.
    private readonly IRackCommandService? _commands;
    private string? _lastWarnings;
    private int _loadVersion;

    private RackId? _rackId;
    private RackFace _face = RackFace.Front;
    private RackFaceDto? _faceData;
    private RackSummaryDto? _summary;
    private RackTemplateItem? _selectedTemplate;
    private RackDeviceDto? _selectedDevice;
    private double _targetU = 1;
    private string _statusText = string.Empty;
    private string? _errorText;
    private bool _isLoading;
    private bool _isBusy;

    // ORC-221: cableado arrastrando de puerto a puerto (validación previa + alta con PermissionGate en backend).
    private readonly PortDragWiringCoordinator _wiring;

    public RackEditorViewModel(
        IRackLayoutEditService layout,
        IDeviceLibraryService library,
        IRackQueryService racks,
        IRackCommandService? commands = null,
        ITopologyValidationService? validation = null,
        IConnectionCommandService? connections = null,
        IPermissionService? permissions = null)
    {
        _layout = layout;
        _library = library;
        _racks = racks;
        _commands = commands;
        _wiring = new PortDragWiringCoordinator(
            validation,
            connections,
            permissions is null ? null : (required, target, ct) => permissions.CanAsync(required, target, ct));
    }

    /// <summary>Verdadero si el editor puede cablear arrastrando (hay servicios de validación y de cableado).</summary>
    public bool CanWirePorts => _wiring.IsAvailable;

    /// <summary>
    /// ORC-221: conecta dos puertos soltados en el lienzo. Delega en <see cref="PortDragWiringCoordinator"/> (mismo puerto,
    /// permiso <c>EditRacks | EditCabling</c> sobre el rack, <c>ITopologyValidationService</c>, <c>CreateConnectionAsync</c>)
    /// y, si se crea, recarga la cara para pintar los puertos ocupados. Rellena <see cref="StatusText"/> o <see cref="ErrorText"/>.
    /// </summary>
    /// <param name="sourcePortId">Puerto origen.</param>
    /// <param name="targetPortId">Puerto destino.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El resultado con su mensaje para la InfoBar.</returns>
    public async Task<PortDragWiringResult> TryConnectPortsByDragAsync(PortId sourcePortId, PortId targetPortId, CancellationToken ct = default)
    {
        if (_isBusy)
        {
            return new PortDragWiringResult(PortDragWiringOutcome.Failed, "Hay otra operación en curso; vuelve a intentarlo.");
        }

        IsBusy = true;
        ErrorText = null;
        try
        {
            var scope = _rackId is RackId rackId ? ResourceScopeTarget.Of(rackId) : null;
            var result = await _wiring.TryConnectAsync(sourcePortId, targetPortId, scope, FindPortInfo, ct).ConfigureAwait(true);
            if (result.Succeeded)
            {
                await LoadFaceAsync(ct).ConfigureAwait(true);
                StatusText = result.Message;
            }
            else if (result.Outcome != PortDragWiringOutcome.SamePort)
            {
                ErrorText = result.Message;
            }

            return result;
        }
        catch (OperationCanceledException)
        {
            return new PortDragWiringResult(PortDragWiringOutcome.Failed, "Operación cancelada.");
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RackEditorViewModel.TryConnectPortsByDragAsync: {ex}");
            var message = $"No se pudo crear la conexión: {ex.Message}";
            ErrorText = message;
            return new PortDragWiringResult(PortDragWiringOutcome.Failed, message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private PortDragEndpointInfo? FindPortInfo(PortId id)
    {
        if (_faceData is null)
        {
            return null;
        }

        foreach (var device in _faceData.Devices)
        {
            foreach (var port in device.Ports)
            {
                if (port.Id == id)
                {
                    return new PortDragEndpointInfo(id, device.Name, port.Number, device.Kind);
                }
            }
        }

        return null;
    }

    /// <summary>Convierte un fallo de comando en excepción (RunEditAsync la muestra en ErrorText) y guarda los avisos.</summary>
    private void Ensure(CommandResult result)
    {
        if (result.Failed)
        {
            throw new InvalidOperationException(string.Join(" ", result.Errors.Select(e => e.Message).DefaultIfEmpty(result.ErrorMessage ?? "Operación rechazada.")));
        }

        _lastWarnings = result.WarningMessage;
    }

    /// <summary>Plantillas de la librería.</summary>
    public ObservableCollection<RackTemplateItem> Templates { get; } = new();

    /// <summary>Equipos de la cara mostrada.</summary>
    public ObservableCollection<RackDeviceRow> DeviceRows { get; } = new();

    /// <summary>Cara cargada, o nula.</summary>
    public RackFaceDto? FaceData
    {
        get => _faceData;
        private set
        {
            if (SetProperty(ref _faceData, value))
            {
                OnPropertyChanged(nameof(RackName));
                OnPropertyChanged(nameof(TitleText));
                OnPropertyChanged(nameof(HeightText));
                OnPropertyChanged(nameof(HasRack));
                OnPropertyChanged(nameof(MaxU));
            }
        }
    }

    /// <summary>Cara mostrada.</summary>
    public RackFace Face
    {
        get => _face;
        private set
        {
            if (SetProperty(ref _face, value))
            {
                OnPropertyChanged(nameof(IsFront));
                OnPropertyChanged(nameof(IsBack));
                OnPropertyChanged(nameof(FaceHintText));
            }
        }
    }

    public bool IsFront => _face == RackFace.Front;

    public bool IsBack => _face == RackFace.Back;

    public RackId? CurrentRackId => _rackId;

    public bool HasRack => _faceData is not null;

    public string RackName => _faceData?.RackName ?? string.Empty;

    /// <summary>«RACK-CPD-01 — Editor de Rack».</summary>
    public string TitleText => _faceData is null ? "Editor de Rack" : $"{_faceData.RackName} — Editor de Rack";

    public string LocationText => _summary?.Location ?? string.Empty;

    public string HeightText => _faceData is null ? string.Empty : string.Create(CultureInfo.InvariantCulture, $"{_faceData.HeightU}U");

    public double MaxU => _faceData?.HeightU ?? 42;

    /// <summary>Texto de ayuda de la cara activa.</summary>
    public string FaceHintText => IsFront
        ? "Vista frontal · clic en un equipo para seleccionarlo, clic en una U libre para moverlo · arrastra plantillas a una U libre · arrastra de un puerto a otro para cablear"
        : "Vista trasera · PSU A/B, ventilación y regletas IDC · PDU-A / PDU-B";

    /// <summary>Plantilla elegida en la paleta.</summary>
    public RackTemplateItem? SelectedTemplate
    {
        get => _selectedTemplate;
        set
        {
            if (SetProperty(ref _selectedTemplate, value))
            {
                OnPropertyChanged(nameof(HasSelectedTemplate));
            }
        }
    }

    public bool HasSelectedTemplate => _selectedTemplate is not null;

    /// <summary>Equipo seleccionado.</summary>
    public RackDeviceDto? SelectedDevice
    {
        get => _selectedDevice;
        private set
        {
            if (SetProperty(ref _selectedDevice, value))
            {
                OnPropertyChanged(nameof(HasSelectedDevice));
                OnPropertyChanged(nameof(HasNoSelectedDevice));
                OnPropertyChanged(nameof(SelectedDeviceName));
                OnPropertyChanged(nameof(SelectedDeviceDetail));
                OnPropertyChanged(nameof(SelectedDevicePositionText));
            }
        }
    }

    public bool HasSelectedDevice => _selectedDevice is not null;

    public bool HasNoSelectedDevice => _selectedDevice is null;

    public string SelectedDeviceName => _selectedDevice?.Name ?? string.Empty;

    public string SelectedDeviceDetail => _selectedDevice is null
        ? string.Empty
        : string.Create(CultureInfo.CurrentCulture, $"{RackTemplateItem.KindText(_selectedDevice.Kind)} · {_selectedDevice.Model} · {_selectedDevice.Ports.Count} puertos en esta cara");

    public string SelectedDevicePositionText => _selectedDevice is null
        ? string.Empty
        : string.Create(CultureInfo.InvariantCulture, $"U{_selectedDevice.PositionU} · {_selectedDevice.HeightU}U");

    /// <summary>U de destino para montar una plantilla (NumberBox).</summary>
    public double TargetU
    {
        get => _targetU;
        set => SetProperty(ref _targetU, double.IsNaN(value) ? 1 : Math.Round(value));
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public string? ErrorText
    {
        get => _errorText;
        private set
        {
            if (SetProperty(ref _errorText, value))
            {
                OnPropertyChanged(nameof(HasError));
            }
        }
    }

    public bool HasError => !string.IsNullOrEmpty(_errorText);

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Hay una operación de edición en curso.</summary>
    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    /// <summary>Carga el rack (parámetro <see cref="RackId"/>; si falta, el primero) y la librería.</summary>
    public async Task LoadAsync(object? parameter, CancellationToken ct = default)
    {
        var version = ++_loadVersion;
        IsLoading = true;
        ErrorText = null;
        try
        {
            var summariesTask = _racks.GetRacksAsync(ct);
            var templatesTask = _library.GetTemplatesAsync(ct);
            await Task.WhenAll(summariesTask, templatesTask).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            var summaries = await summariesTask.ConfigureAwait(true);
            Templates.Clear();
            foreach (var template in (await templatesTask.ConfigureAwait(true)).OrderBy(t => t.Kind).ThenBy(t => t.Model, StringComparer.CurrentCulture))
            {
                Templates.Add(new RackTemplateItem(template));
            }

            _rackId = (parameter as RackId?) ?? summaries.FirstOrDefault()?.Id;
            _summary = _rackId is RackId id ? summaries.FirstOrDefault(s => s.Id == id) : null;
            OnPropertyChanged(nameof(LocationText));
            if (_rackId is null)
            {
                ErrorText = "No hay racks que editar.";
                return;
            }

            await LoadFaceAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RackEditorViewModel.LoadAsync: {ex}");
            ErrorText = "No se pudo cargar el rack.";
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
            }
        }
    }

    /// <summary>Conmuta Frontal / Trasero.</summary>
    public async Task SetFaceAsync(RackFace face, CancellationToken ct = default)
    {
        if (face == _face && _faceData is not null)
        {
            return;
        }

        Face = face;
        try
        {
            await LoadFaceAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RackEditorViewModel.SetFaceAsync: {ex}");
            ErrorText = "No se pudo cargar la cara del rack.";
        }
    }

    /// <summary>Selecciona un equipo de la cara (o ninguno).</summary>
    public void SelectDevice(DeviceId? id) =>
        SelectedDevice = id is DeviceId deviceId ? _faceData?.Devices.FirstOrDefault(d => d.Id == deviceId) : null;

    /// <summary>Mueve el equipo seleccionado a otra U (su U más baja).</summary>
    public async Task<bool> MoveSelectedToAsync(int positionU, CancellationToken ct = default)
    {
        if (_rackId is not RackId rackId || _selectedDevice is not RackDeviceDto device)
        {
            return false;
        }

        if (!IsRangeFree(positionU, device.HeightU, device.Id))
        {
            ErrorText = string.Create(CultureInfo.CurrentCulture, $"U{positionU} no está libre para {device.Name} ({device.HeightU}U).");
            return false;
        }

        return await RunEditAsync(
            _commands is { } commands
                ? async () => Ensure(await commands.MoveDeviceAsync(device.Id, positionU, null, ct).ConfigureAwait(true))
                : () => _layout.MoveDeviceAsync(new RackDevicePlacementDto(rackId, device.Id, positionU, _face), ct),
            string.Create(CultureInfo.CurrentCulture, $"{device.Name} movido de U{device.PositionU} a U{positionU}"),
            device.Id,
            ct).ConfigureAwait(true);
    }

    /// <summary>Sube (+1) o baja (−1) el equipo seleccionado, buscando la siguiente U libre.</summary>
    public async Task<bool> NudgeSelectedAsync(int direction, CancellationToken ct = default)
    {
        if (_faceData is null || _selectedDevice is not RackDeviceDto device || direction == 0)
        {
            return false;
        }

        var step = Math.Sign(direction);
        for (var u = device.PositionU + step; u >= 1 && u + device.HeightU - 1 <= _faceData.HeightU; u += step)
        {
            if (IsRangeFree(u, device.HeightU, device.Id))
            {
                return await MoveSelectedToAsync(u, ct).ConfigureAwait(true);
            }
        }

        ErrorText = step > 0 ? "No hay U libre por encima." : "No hay U libre por debajo.";
        return false;
    }

    /// <summary>Monta la plantilla en <paramref name="positionU"/> (o en <see cref="TargetU"/>).</summary>
    public async Task<bool> AddTemplateAsync(RackTemplateItem? template = null, int? positionU = null, CancellationToken ct = default)
    {
        template ??= _selectedTemplate;
        if (_rackId is not RackId rackId || template is null)
        {
            ErrorText = "Elige una plantilla de la paleta.";
            return false;
        }

        var u = positionU ?? (int)_targetU;
        if (!IsRangeFree(u, template.HeightU, null))
        {
            ErrorText = string.Create(CultureInfo.CurrentCulture, $"U{u} no está libre para {template.Title} ({template.HeightU}U).");
            return false;
        }

        DeviceId? created = null;
        var ok = await RunEditAsync(
            async () =>
            {
                if (_commands is { } commands)
                {
                    var result = await commands.CreateDeviceAsync(
                        new CreateDeviceCommand(rackId, template.Template.Kind, u, template.HeightU, TemplateId: template.Id), ct).ConfigureAwait(true);
                    Ensure(result);
                    created = result.Value?.Id;
                    return;
                }

                var device = await _layout.AddDeviceFromTemplateAsync(rackId, template.Id, u, _face, ct).ConfigureAwait(true);
                created = device.Id;
            },
            string.Create(CultureInfo.CurrentCulture, $"{template.Title} montado en U{u}"),
            null,
            ct).ConfigureAwait(true);

        if (ok && created is DeviceId id)
        {
            SelectDevice(id);
        }

        return ok;
    }

    /// <summary>Desmonta el equipo seleccionado del rack (sale de ambas caras).</summary>
    public async Task<bool> RemoveSelectedAsync(CancellationToken ct = default)
    {
        if (_rackId is not RackId rackId || _selectedDevice is not RackDeviceDto device)
        {
            return false;
        }

        return await RunEditAsync(
            _commands is { } commands
                ? async () => Ensure(await commands.DeleteDeviceAsync(device.Id, ct).ConfigureAwait(true))
                : () => _layout.RemoveDeviceAsync(rackId, device.Id, _face, ct),
            $"{device.Name} retirado del rack",
            null,
            ct).ConfigureAwait(true);
    }

    /// <summary>Validación de colisiones en la cara cargada.</summary>
    public bool IsRangeFree(int bottomU, int heightU, DeviceId? ignore)
    {
        if (_faceData is null || heightU < 1 || bottomU < 1 || bottomU + heightU - 1 > _faceData.HeightU)
        {
            return false;
        }

        var top = bottomU + heightU - 1;
        return !_faceData.Devices.Any(d =>
            (ignore is not DeviceId skip || d.Id != skip)
            && bottomU <= d.PositionU + Math.Max(1, d.HeightU) - 1
            && d.PositionU <= top);
    }

    private async Task<bool> RunEditAsync(Func<Task> edit, string success, DeviceId? reselect, CancellationToken ct)
    {
        if (_isBusy)
        {
            return false;
        }

        IsBusy = true;
        ErrorText = null;
        _lastWarnings = null;
        try
        {
            await edit().ConfigureAwait(true);
            await LoadFaceAsync(ct, reselect).ConfigureAwait(true);
            StatusText = string.IsNullOrWhiteSpace(_lastWarnings) ? success : $"{success} · Aviso: {_lastWarnings}";
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RackEditorViewModel.RunEditAsync: {ex}");
            ErrorText = ex.Message;
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task LoadFaceAsync(CancellationToken ct, DeviceId? reselect = null)
    {
        if (_rackId is not RackId rackId)
        {
            return;
        }

        var keep = reselect ?? _selectedDevice?.Id;
        var face = await _layout.GetRackFaceAsync(rackId, _face, ct).ConfigureAwait(true);
        FaceData = face;
        DeviceRows.Clear();
        if (face is null)
        {
            ErrorText = "El rack no existe.";
            SelectedDevice = null;
            return;
        }

        foreach (var device in face.Devices.OrderByDescending(d => d.PositionU))
        {
            DeviceRows.Add(new RackDeviceRow(device, face.Face));
        }

        SelectDevice(keep);
    }
}
