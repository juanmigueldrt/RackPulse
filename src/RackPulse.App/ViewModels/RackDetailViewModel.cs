using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.UI.Dispatching;
using RackPulse.App.Diagnostics;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Traceability;

namespace RackPulse.App.ViewModels;

/// <summary>Fila ligera de la lista de puertos de la ficha de equipo (texto ya calculado, sin pinceles).</summary>
public sealed class DevicePortItem
{
    public DevicePortItem(PortDto port)
    {
        Port = port;
        NumberText = port.Number.ToString(CultureInfo.InvariantCulture);
        MediumText = port.Medium switch
        {
            PortMedium.SfpPlus => "SFP+",
            _ => "RJ-45",
        };
        StateText = Resources.ResourcesViewModel.PortStateText(port.State);

        var parts = new List<string>(2);
        if (!string.IsNullOrWhiteSpace(port.VlanLabel))
        {
            parts.Add(port.VlanLabel);
        }

        if (!string.IsNullOrWhiteSpace(port.SpeedLabel))
        {
            parts.Add(port.SpeedLabel);
        }

        DetailText = parts.Count == 0 ? "—" : string.Join(" · ", parts);
    }

    public PortDto Port { get; }

    public string NumberText { get; }

    public string MediumText { get; }

    public string StateText { get; }

    /// <summary>VLAN y velocidad, o «—».</summary>
    public string DetailText { get; }

    public bool IsUp => Port.State == PortLinkState.Up;

    /// <summary>Incompleto (<see cref="PortLinkState.Down"/>): punto ámbar <c>RpPoeBrush</c>.</summary>
    public bool IsIncomplete => Port.State == PortLinkState.Down;

    /// <summary>Planificado: punto con contorno de atención.</summary>
    public bool IsPlanned => Port.State == PortLinkState.Planned;

    /// <summary>Averiado (anotado): punto <c>RpLinkDownBrush</c>.</summary>
    public bool IsFaulty => Port.State == PortLinkState.Faulty;

    /// <summary>Libre o deshabilitado (punto <c>RpPortFreeBrush</c>).</summary>
    public bool IsIdle => Port.State is PortLinkState.Free or PortLinkState.Disabled;

    public bool IsPoe => Port.PoE;
}

/// <summary>
/// Estado del detalle de rack (ADR-002 §3): carga en paralelo el rack y sus trazas precalculadas,
/// expone estadísticas y el equipo seleccionado. Nunca llama a servicios durante el hover.
/// </summary>
/// <remarks>
/// Refresco inmediato (M3-06 / ORC-198): con <see cref="StartListening"/> se suscribe a
/// <see cref="IPortTraceInvalidationSource.TracesInvalidated"/>; cada invalidación salta al hilo de UI, vuelve a leer el
/// rack y sus trazas (descartando respuestas antiguas por <see cref="IPortTraceInvalidationSource.Version"/>) y lanza
/// <see cref="Refreshed"/> para que la página recargue el lienzo y el tooltip visible. <see cref="StopListening"/> se
/// desuscribe al salir de la página (sin fugas: el origen es un singleton).
/// </remarks>
public sealed partial class RackDetailViewModel : ObservableObject
{
    private const int MaxStaleRetries = 3;

    private readonly IRackQueryService _racks;
    private readonly IPortTraceTooltipService _traceService;
    private readonly IPortTraceInvalidationSource? _invalidation;
    private int _loadVersion;
    private RackId? _currentRackId;
    private DispatcherQueue? _dispatcher;
    private bool _listening;
    private bool _refreshRunning;
    private bool _refreshPending;

    private RackDetailDto? _rack;
    private IReadOnlyDictionary<PortId, PortTraceDto>? _traces;
    private RackDeviceDto? _selectedDevice;
    private DeviceId? _selectedDeviceId;
    private IReadOnlyList<DevicePortItem> _selectedDevicePorts = Array.Empty<DevicePortItem>();
    private bool _isLoading;
    private bool _notFound;
    private int _totalPorts;
    private int _usedPorts;
    private int _freePorts;
    private int _poePorts;
    private int _deviceCount;

    public RackDetailViewModel(
        IRackQueryService racks,
        IPortTraceTooltipService traceService,
        IPortTraceInvalidationSource? invalidation = null)
    {
        _racks = racks;
        _traceService = traceService;
        _invalidation = invalidation ?? traceService as IPortTraceInvalidationSource;
    }

    /// <summary>
    /// Se lanza en el hilo de UI cuando <see cref="Rack"/> y <see cref="Traces"/> se han recargado tras una invalidación
    /// o un <see cref="RefreshAsync"/> (no tras la carga inicial de <see cref="LoadAsync"/>).
    /// </summary>
    public event EventHandler? Refreshed;

    /// <summary>Rack abierto (el de la última <see cref="LoadAsync"/>), o nulo.</summary>
    public RackId? CurrentRackId => _currentRackId;

    /// <summary>Indica si hay origen de invalidación (SQLite); el mock de la Fase 1 no lo tiene.</summary>
    public bool SupportsLiveRefresh => _invalidation is not null;

    /// <summary>Se suscribe a las invalidaciones de trazas. Idempotente.</summary>
    public void StartListening(DispatcherQueue dispatcher)
    {
        ArgumentNullException.ThrowIfNull(dispatcher);
        _dispatcher = dispatcher;
        if (_listening || _invalidation is null)
        {
            return;
        }

        _listening = true;
        _invalidation.TracesInvalidated += OnTracesInvalidated;
    }

    /// <summary>Se desuscribe de las invalidaciones de trazas. Idempotente.</summary>
    public void StopListening()
    {
        if (!_listening || _invalidation is null)
        {
            return;
        }

        _listening = false;
        _refreshPending = false;
        _invalidation.TracesInvalidated -= OnTracesInvalidated;
    }

    // Puede llegar desde cualquier hilo (quien hizo el comando): siempre se salta al hilo de UI.
    private void OnTracesInvalidated(object? sender, EventArgs e)
    {
        var dispatcher = _dispatcher;
        if (!_listening || dispatcher is null)
        {
            return;
        }

        if (dispatcher.HasThreadAccess)
        {
            _ = RefreshAsync();
        }
        else
        {
            dispatcher.TryEnqueue(() => _ = RefreshAsync());
        }
    }

    /// <summary>
    /// Vuelve a leer el rack abierto y sus trazas manteniendo la selección. Las peticiones que llegan mientras otra está
    /// en curso se agrupan en una sola relectura posterior; una respuesta que se quedó antigua (cambió
    /// <see cref="IPortTraceInvalidationSource.Version"/> mientras se esperaba) se descarta y se vuelve a pedir.
    /// </summary>
    public async Task RefreshAsync()
    {
        if (_currentRackId is not RackId rackId)
        {
            return;
        }

        if (_refreshRunning || IsLoading)
        {
            _refreshPending = true;
            return;
        }

        _refreshRunning = true;
        try
        {
            do
            {
                _refreshPending = false;
                var loadVersion = _loadVersion;
                for (var attempt = 0; attempt < MaxStaleRetries; attempt++)
                {
                    var traceVersion = _invalidation?.Version ?? 0;
                    var rackTask = _racks.GetRackAsync(rackId);
                    var tracesTask = _traceService.GetTracesForRackAsync(rackId);
                    await Task.WhenAll(rackTask, tracesTask).ConfigureAwait(true);

                    // Una navegación nueva (LoadAsync) manda sobre este refresco.
                    if (loadVersion != _loadVersion || _currentRackId != rackId)
                    {
                        return;
                    }

                    var stale = _invalidation is not null && _invalidation.Version != traceVersion;
                    if (stale && attempt < MaxStaleRetries - 1)
                    {
                        continue;
                    }

                    var selected = SelectedDeviceId;
                    var rack = await rackTask.ConfigureAwait(true);
                    Traces = await tracesTask.ConfigureAwait(true);
                    Rack = rack;
                    NotFound = rack is null;
                    ComputeStats(rack);
                    SelectDevice(selected);
                    Refreshed?.Invoke(this, EventArgs.Empty);
                    break;
                }
            }
            while (_refreshPending);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RackDetailViewModel.RefreshAsync: {ex}");
        }
        finally
        {
            _refreshRunning = false;
        }
    }

    /// <summary>Equipo del rack abierto por id, o nulo.</summary>
    public RackDeviceDto? FindDevice(DeviceId id) => Rack?.Devices.FirstOrDefault(d => d.Id == id);

    /// <summary>Equipo y puerto del rack abierto, o nulo.</summary>
    public (RackDeviceDto Device, PortDto Port)? FindPort(PortId portId)
    {
        if (Rack is null)
        {
            return null;
        }

        foreach (var device in Rack.Devices)
        {
            foreach (var port in device.Ports)
            {
                if (port.Id == portId)
                {
                    return (device, port);
                }
            }
        }

        return null;
    }

    /// <summary>Detalle del rack cargado, o nulo.</summary>
    public RackDetailDto? Rack
    {
        get => _rack;
        private set
        {
            if (SetProperty(ref _rack, value))
            {
                OnPropertyChanged(nameof(RackName));
                OnPropertyChanged(nameof(RackLocation));
                OnPropertyChanged(nameof(HeightText));
                OnPropertyChanged(nameof(HasRack));
            }
        }
    }

    /// <summary>Trazas precalculadas del rack, indexadas por puerto (ADR-002 §3).</summary>
    public IReadOnlyDictionary<PortId, PortTraceDto>? Traces
    {
        get => _traces;
        private set => SetProperty(ref _traces, value);
    }

    /// <summary>Equipo seleccionado, o nulo.</summary>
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
                OnPropertyChanged(nameof(SelectedDeviceModel));
                OnPropertyChanged(nameof(SelectedDeviceKindText));
                OnPropertyChanged(nameof(SelectedDevicePositionText));
                OnPropertyChanged(nameof(SelectedDevicePortsTitle));
            }
        }
    }

    /// <summary>Identificador del equipo seleccionado (se sincroniza con <c>RackCanvas.SelectedDeviceId</c>).</summary>
    public DeviceId? SelectedDeviceId
    {
        get => _selectedDeviceId;
        private set => SetProperty(ref _selectedDeviceId, value);
    }

    /// <summary>Puertos del equipo seleccionado, ordenados por número.</summary>
    public IReadOnlyList<DevicePortItem> SelectedDevicePorts
    {
        get => _selectedDevicePorts;
        private set => SetProperty(ref _selectedDevicePorts, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
    }

    /// <summary>Verdadero si la carga terminó sin rack (id desconocido o error).</summary>
    public bool NotFound
    {
        get => _notFound;
        private set => SetProperty(ref _notFound, value);
    }

    public int TotalPorts
    {
        get => _totalPorts;
        private set => SetProperty(ref _totalPorts, value);
    }

    /// <summary>Puertos con cable (cualquier estado distinto de libre).</summary>
    public int UsedPorts
    {
        get => _usedPorts;
        private set => SetProperty(ref _usedPorts, value);
    }

    public int FreePorts
    {
        get => _freePorts;
        private set => SetProperty(ref _freePorts, value);
    }

    public int PoePorts
    {
        get => _poePorts;
        private set => SetProperty(ref _poePorts, value);
    }

    public int DeviceCount
    {
        get => _deviceCount;
        private set => SetProperty(ref _deviceCount, value);
    }

    public bool HasRack => Rack is not null;

    public string RackName => Rack?.Name ?? string.Empty;

    public string RackLocation => Rack?.Location ?? string.Empty;

    /// <summary>Badge de altura, p. ej. «42U».</summary>
    public string HeightText => Rack is null ? string.Empty : $"{Rack.HeightU}U";

    public bool HasSelectedDevice => SelectedDevice is not null;

    public bool HasNoSelectedDevice => SelectedDevice is null;

    public string SelectedDeviceName => SelectedDevice?.Name ?? string.Empty;

    public string SelectedDeviceModel => SelectedDevice?.Model ?? string.Empty;

    /// <summary>«U12 · 2U».</summary>
    public string SelectedDevicePositionText =>
        SelectedDevice is null ? string.Empty : $"U{SelectedDevice.PositionU} · {SelectedDevice.HeightU}U";

    public string SelectedDeviceKindText => SelectedDevice?.Kind switch
    {
        DeviceKind.Switch => "Switch",
        DeviceKind.PatchPanel => "Patch panel",
        DeviceKind.Router => "Router",
        DeviceKind.Server => "Servidor",
        DeviceKind.Ups => "SAI / UPS",
        DeviceKind.Firewall => "Firewall",
        DeviceKind.Accessory => "Accesorio",
        _ => string.Empty,
    };

    /// <summary>«Puertos · 52».</summary>
    public string SelectedDevicePortsTitle =>
        SelectedDevice is null ? string.Empty : $"Puertos · {SelectedDevice.Ports.Count}";

    /// <summary>
    /// Carga el rack y sus trazas en paralelo (<c>Task.WhenAll</c>) e instrumenta <c>rack.load.data</c>.
    /// </summary>
    public async Task LoadAsync(RackId rackId, CancellationToken ct = default)
    {
        var version = ++_loadVersion;
        _currentRackId = rackId;
        var probe = PerfProbe.Begin("rack.load.data");
        IsLoading = true;
        NotFound = false;
        try
        {
            var rackTask = _racks.GetRackAsync(rackId, ct);
            var tracesTask = _traceService.GetTracesForRackAsync(rackId, ct);
            await Task.WhenAll(rackTask, tracesTask).ConfigureAwait(true);
            PerfProbe.End("rack.load.data", probe);

            if (version != _loadVersion)
            {
                return;
            }

            var rack = await rackTask.ConfigureAwait(true);
            Traces = await tracesTask.ConfigureAwait(true);
            Rack = rack;
            NotFound = rack is null;
            ComputeStats(rack);
            SelectDevice(null);
        }
        catch (OperationCanceledException)
        {
            // La página se abandonó durante la carga.
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RackDetailViewModel.LoadAsync: {ex}");
            if (version == _loadVersion)
            {
                NotFound = true;
            }
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;

                // Invalidaciones llegadas durante la carga inicial: una relectura al terminar.
                if (_refreshPending && _listening)
                {
                    _ = RefreshAsync();
                }
            }
        }
    }

    /// <summary>Selecciona un equipo del rack (o ninguno con <c>null</c>).</summary>
    public void SelectDevice(DeviceId? id)
    {
        RackDeviceDto? device = null;
        if (id is DeviceId deviceId && Rack is not null)
        {
            foreach (var candidate in Rack.Devices)
            {
                if (candidate.Id == deviceId)
                {
                    device = candidate;
                    break;
                }
            }
        }

        SelectedDevice = device;
        SelectedDeviceId = device?.Id;
        SelectedDevicePorts = device is null
            ? Array.Empty<DevicePortItem>()
            : device.Ports.OrderBy(p => p.Number).Select(p => new DevicePortItem(p)).ToArray();
    }

    /// <summary>Equipo del rack cargado que contiene <paramref name="portId"/>, o nulo (salto de <c>Ctrl+K</c>, ORC-201).</summary>
    public DeviceId? FindDeviceForPort(PortId portId)
    {
        if (Rack is null)
        {
            return null;
        }

        foreach (var device in Rack.Devices)
        {
            foreach (var port in device.Ports)
            {
                if (port.Id == portId)
                {
                    return device.Id;
                }
            }
        }

        return null;
    }

    private void ComputeStats(RackDetailDto? rack)
    {
        int total = 0, used = 0, free = 0, poe = 0;
        if (rack is not null)
        {
            foreach (var device in rack.Devices)
            {
                foreach (var port in device.Ports)
                {
                    total++;
                    if (port.State == PortLinkState.Free)
                    {
                        free++;
                    }
                    else
                    {
                        used++;
                    }

                    if (port.PoE)
                    {
                        poe++;
                    }
                }
            }
        }

        TotalPorts = total;
        UsedPorts = used;
        FreePorts = free;
        PoePorts = poe;
        DeviceCount = rack?.Devices.Count ?? 0;
    }
}
