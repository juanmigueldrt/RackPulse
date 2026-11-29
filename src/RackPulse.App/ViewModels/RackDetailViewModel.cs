using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using RackPulse.App.Diagnostics;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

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
        StateText = port.State switch
        {
            PortLinkState.Up => "Activo",
            PortLinkState.Down => "Caído",
            PortLinkState.Disabled => "Deshabilitado",
            _ => "Libre",
        };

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

    public bool IsDown => Port.State == PortLinkState.Down;

    /// <summary>Libre o deshabilitado (punto <c>RpPortFreeBrush</c>).</summary>
    public bool IsIdle => Port.State is PortLinkState.Free or PortLinkState.Disabled;

    public bool IsPoe => Port.PoE;
}

/// <summary>
/// Estado del detalle de rack (ADR-002 §3): carga en paralelo el rack y sus trazas precalculadas,
/// expone estadísticas y el equipo seleccionado. Nunca llama a servicios durante el hover.
/// </summary>
public sealed partial class RackDetailViewModel : ObservableObject
{
    private readonly IRackQueryService _racks;
    private readonly IPortTraceTooltipService _traceService;
    private int _loadVersion;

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

    public RackDetailViewModel(IRackQueryService racks, IPortTraceTooltipService traceService)
    {
        _racks = racks;
        _traceService = traceService;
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
