using System.Diagnostics;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Core.Sites;

namespace RackPulse.App.ViewModels.Sites;

/// <summary>
/// «Rack en plano» (D03 / L03): plano de la planta con sus racks y cables (solo lectura) y la ficha del rack
/// seleccionado (nombre, ubicación, X/Y, orientación, giro de 90° y accesos a detalle, editor y trazado UTP).
/// </summary>
public sealed partial class RackOnPlanViewModel : ObservableObject
{
    private readonly ISiteQueryService _sites;
    private readonly IFloorPlanEditService _edit;
    private readonly IRackQueryService _racks;

    // ORC-198: el giro persiste con ISiteCommandService (valida, actividad, invalida); sin él, IFloorPlanEditService.
    private readonly ISiteCommandService? _siteCommands;
    private int _loadVersion;

    private FloorPlanDto? _plan;
    private string _siteName = string.Empty;
    private RackPlacementDto? _selectedRack;
    private RackSummaryDto? _selectedSummary;
    private IReadOnlyList<RackSummaryDto> _summaries = Array.Empty<RackSummaryDto>();
    private IReadOnlyList<CableRunId> _selectedRackRuns = Array.Empty<CableRunId>();
    private bool _isLoading;
    private string? _errorText;

    public RackOnPlanViewModel(ISiteQueryService sites, IFloorPlanEditService edit, IRackQueryService racks, ISiteCommandService? siteCommands = null)
    {
        _sites = sites;
        _edit = edit;
        _racks = racks;
        _siteCommands = siteCommands;
    }

    /// <summary>Plano cargado, o nulo.</summary>
    public FloorPlanDto? Plan
    {
        get => _plan;
        private set
        {
            if (SetProperty(ref _plan, value))
            {
                OnPropertyChanged(nameof(FloorText));
                OnPropertyChanged(nameof(SummaryText));
            }
        }
    }

    /// <summary>Rack a seleccionar al cargar (parámetro de navegación), o nulo.</summary>
    public RackId? InitialRackId { get; private set; }

    public string SiteName
    {
        get => _siteName;
        private set => SetProperty(ref _siteName, value);
    }

    public string FloorText => _plan?.FloorName ?? string.Empty;

    /// <summary>Rack seleccionado en el plano.</summary>
    public RackPlacementDto? SelectedRack
    {
        get => _selectedRack;
        private set
        {
            if (SetProperty(ref _selectedRack, value))
            {
                OnPropertyChanged(nameof(HasSelectedRack));
                OnPropertyChanged(nameof(HasNoSelectedRack));
                OnPropertyChanged(nameof(RackName));
                OnPropertyChanged(nameof(TitleText));
                OnPropertyChanged(nameof(XText));
                OnPropertyChanged(nameof(YText));
                OnPropertyChanged(nameof(RotationText));
                OnPropertyChanged(nameof(FootprintText));
                OnPropertyChanged(nameof(SummaryText));
            }
        }
    }

    /// <summary>Resumen del rack seleccionado (ubicación, U, equipos).</summary>
    public RackSummaryDto? SelectedSummary
    {
        get => _selectedSummary;
        private set
        {
            if (SetProperty(ref _selectedSummary, value))
            {
                OnPropertyChanged(nameof(LocationText));
                OnPropertyChanged(nameof(HeightText));
                OnPropertyChanged(nameof(DevicesText));
            }
        }
    }

    /// <summary>Cables cuyo extremo está en el rack seleccionado (para resaltarlos).</summary>
    public IReadOnlyList<CableRunId> SelectedRackRuns
    {
        get => _selectedRackRuns;
        private set
        {
            if (SetProperty(ref _selectedRackRuns, value))
            {
                OnPropertyChanged(nameof(CablesText));
                OnPropertyChanged(nameof(SummaryText));
            }
        }
    }

    public bool HasSelectedRack => _selectedRack is not null;

    public bool HasNoSelectedRack => _selectedRack is null;

    public string RackName => _selectedRack?.RackName ?? string.Empty;

    /// <summary>«MDF / RACK-CPD-01 — Rack en plano».</summary>
    public string TitleText => _selectedRack is null ? "Rack en plano" : $"{_selectedRack.RackName} — Rack en plano";

    public string LocationText => _selectedSummary?.Location ?? FloorText;

    public string HeightText => _selectedSummary is null ? "—" : string.Create(CultureInfo.InvariantCulture, $"{_selectedSummary.HeightU}U");

    public string DevicesText => _selectedSummary is null
        ? "—"
        : string.Create(CultureInfo.CurrentCulture, $"{_selectedSummary.DeviceCount} equipos · {_selectedSummary.UsedPorts}/{_selectedSummary.TotalPorts} puertos");

    public string XText => _selectedRack is null ? "—" : string.Create(CultureInfo.CurrentCulture, $"{_selectedRack.Position.X:0} px");

    public string YText => _selectedRack is null ? "—" : string.Create(CultureInfo.CurrentCulture, $"{_selectedRack.Position.Y:0} px");

    public string RotationText => _selectedRack is null
        ? "—"
        : string.Create(CultureInfo.CurrentCulture, $"{RackPlacementLayer.NormalizeRotation(_selectedRack.RotationDeg)}°");

    public string FootprintText => _selectedRack is null
        ? "—"
        : string.Create(CultureInfo.CurrentCulture, $"{_selectedRack.WidthPx:0} × {_selectedRack.DepthPx:0} px");

    public string CablesText => string.Create(CultureInfo.CurrentCulture, $"{_selectedRackRuns.Count} trazas UTP ortogonales 90° (L)");

    /// <summary>«RACK-CPD-01 · 6 trazas UTP ortogonales 90° (L)».</summary>
    public string SummaryText
    {
        get
        {
            if (_plan is null)
            {
                return string.Empty;
            }

            return _selectedRack is null
                ? string.Create(CultureInfo.CurrentCulture, $"{_plan.Racks.Count} racks · {_plan.CableRuns.Count} trazas UTP ortogonales 90° (L) · {_plan.Outlets.Count} rosetas")
                : $"{_selectedRack.RackName} · {CablesText}";
        }
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => SetProperty(ref _isLoading, value);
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

    /// <summary>Carga la planta del rack (<see cref="RackId"/>), la planta indicada (<see cref="FloorId"/>) o la primera con racks.</summary>
    public async Task LoadAsync(object? parameter, CancellationToken ct = default)
    {
        var version = ++_loadVersion;
        IsLoading = true;
        ErrorText = null;
        InitialRackId = parameter as RackId?;
        try
        {
            var locatedTask = PlanLocator.ResolveAsync(_sites, parameter, ct);
            var summariesTask = _racks.GetRacksAsync(ct);
            await Task.WhenAll(locatedTask, summariesTask).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            _summaries = await summariesTask.ConfigureAwait(true);
            if (await locatedTask.ConfigureAwait(true) is not { } found)
            {
                ErrorText = "No hay plantas con racks.";
                return;
            }

            SiteName = found.Site.Name;
            var plan = await _sites.GetFloorPlanAsync(found.Floor.Id, ct).ConfigureAwait(true);
            if (version != _loadVersion)
            {
                return;
            }

            Plan = plan;
            if (plan is null)
            {
                ErrorText = "La planta no tiene plano.";
                return;
            }

            InitialRackId ??= plan.Racks.FirstOrDefault()?.RackId;
            SelectRack(InitialRackId);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RackOnPlanViewModel.LoadAsync: {ex}");
            ErrorText = "No se pudo cargar el plano.";
        }
        finally
        {
            if (version == _loadVersion)
            {
                IsLoading = false;
            }
        }
    }

    /// <summary>Selecciona un rack del plano (o ninguno).</summary>
    public void SelectRack(RackId? rackId)
    {
        var placement = rackId is RackId id ? _plan?.Racks.FirstOrDefault(r => r.RackId == id) : null;
        SelectedRack = placement;
        SelectedSummary = placement is null ? null : _summaries.FirstOrDefault(s => s.Id == placement.RackId);
        SelectedRackRuns = placement is null || _plan is null
            ? Array.Empty<CableRunId>()
            : _plan.CableRuns
                .Where(r => r.Vertices.Count > 0
                    && (RackPlacementLayer.FootprintContains(placement, r.Vertices[0], 4)
                        || RackPlacementLayer.FootprintContains(placement, r.Vertices[^1], 4)))
                .Select(r => r.Id)
                .ToArray();
    }

    /// <summary>Gira 90° el rack seleccionado y guarda (<c>MoveRackAsync</c>). Devuelve la nueva colocación.</summary>
    public async Task<RackPlacementDto?> RotateSelectedAsync(CancellationToken ct = default)
    {
        if (_plan is null || _selectedRack is not RackPlacementDto rack)
        {
            return null;
        }

        var rotation = RackPlacementLayer.NormalizeRotation(rack.RotationDeg + 90);
        try
        {
            var updated = rack with { RotationDeg = rotation };
            if (_siteCommands is { } commands)
            {
                var result = await commands.PlaceRackAsync(_plan.FloorId, updated, ct).ConfigureAwait(true);
                if (result.Failed)
                {
                    ErrorText = result.ErrorMessage ?? "No se pudo girar el rack.";
                    return null;
                }
            }
            else
            {
                await _edit.MoveRackAsync(_plan.FloorId, rack.RackId, rack.Position, rotation, ct).ConfigureAwait(true);
            }

            var racks = _plan.Racks.Select(r => r.RackId == rack.RackId ? updated : r).ToArray();
            _plan = _plan with { Racks = racks };
            SelectedRack = updated;
            return updated;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"RackOnPlanViewModel.RotateSelectedAsync: {ex}");
            ErrorText = "No se pudo girar el rack.";
            return null;
        }
    }
}
