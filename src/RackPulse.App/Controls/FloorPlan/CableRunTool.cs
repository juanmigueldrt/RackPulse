using System.Diagnostics;
using System.Globalization;
using Microsoft.UI.Xaml.Input;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using Windows.System;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Tipo de extremo válido para un cable UTP en el plano.</summary>
public enum CableEndpointKind
{
    /// <summary>Rack colocado en el plano.</summary>
    Rack,

    /// <summary>Roseta de pared.</summary>
    Outlet,
}

/// <summary>Extremo (origen o destino) de un cable en el plano.</summary>
/// <param name="Kind">Rack o roseta.</param>
/// <param name="Anchor">Punto de anclaje (centro del equipo).</param>
/// <param name="Code">Código visible, p. ej. <c>RACK-CPD-01</c> o <c>A/04</c>.</param>
/// <param name="RackId">Rack, si <paramref name="Kind"/> es <see cref="CableEndpointKind.Rack"/>.</param>
/// <param name="OutletId">Roseta, si <paramref name="Kind"/> es <see cref="CableEndpointKind.Outlet"/>.</param>
public sealed record CableEndpoint(
    CableEndpointKind Kind,
    PlanPoint Anchor,
    string Code,
    RackId? RackId = null,
    OutletId? OutletId = null)
{
    /// <summary>Verdadero si ambos extremos son el mismo equipo.</summary>
    public bool IsSameEquipment(CableEndpoint? other) =>
        other is not null && other.Kind == Kind && other.RackId == RackId && other.OutletId == OutletId;
}

/// <summary>Cable terminado (y guardado si había servicio).</summary>
public sealed class CableCompletedEventArgs : EventArgs
{
    public CableCompletedEventArgs(CableRunDto run, CableEndpoint origin, CableEndpoint destination, bool saved)
    {
        Run = run;
        Origin = origin;
        Destination = destination;
        Saved = saved;
    }

    /// <summary>Tendido resultante (con el identificador asignado por el servicio si se guardó).</summary>
    public CableRunDto Run { get; }

    public CableEndpoint Origin { get; }

    public CableEndpoint Destination { get; }

    /// <summary>Verdadero si <see cref="IFloorPlanEditService.AddCableRunAsync"/> lo guardó.</summary>
    public bool Saved { get; }
}

/// <summary>
/// Herramienta de trazado UTP «clic, mover, clic» sin arrastrar (ADR-002 §11.4, D32).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>1.er clic sobre un rack o una roseta: fija el ancla y activa el trazado vivo (<see cref="IsRouting"/>).</item>
/// <item>Mover sin botón pulsado: recalcula la trayectoria viva con <see cref="OrthogonalCableRouter"/>.</item>
/// <item>Clic en zona vacía: fija un vértice y empieza un nuevo tramo en L.</item>
/// <item>Clic sobre otro rack o roseta: cierra el cable y llama a <see cref="IFloorPlanEditService.AddCableRunAsync"/>.</item>
/// <item><c>Espacio</c> invierte H→V ↔ V→H del tramo vivo; <c>Retroceso</c> quita el último vértice; <c>Esc</c> cancela.</item>
/// </list>
/// Los movimientos con el botón pulsado se ignoran: no hay arrastre mantenido.
/// </remarks>
public sealed class CableRunTool
{
    private readonly List<PlanPoint> _points = new();
    private readonly List<bool> _flips = new();
    private bool _liveFlip;
    private bool _committing;
    private PlanPoint _cursor;
    private CableEndpoint? _origin;
    private CableEndpoint? _hoverTarget;
    private CableRoute? _liveRoute;
    private bool _isActive;

    public CableRunTool(OrthogonalCableRouter? router = null)
    {
        Router = router ?? new OrthogonalCableRouter();
    }

    /// <summary>Se lanza al cambiar la trayectoria viva, el estado de trazado o el destino bajo el cursor.</summary>
    public event EventHandler? LiveRouteChanged;

    /// <summary>Se lanza al cerrar un cable sobre un destino válido.</summary>
    public event EventHandler<CableCompletedEventArgs>? CableCompleted;

    /// <summary>Se lanza si el servicio rechaza el cable (mensaje legible).</summary>
    public event EventHandler<string>? RoutingFailed;

    /// <summary>Enrutador ortogonal (lo reemplaza la capa al cargar cada plano).</summary>
    public OrthogonalCableRouter Router { get; set; }

    /// <summary>Resuelve el equipo (rack o roseta) bajo un punto del plano.</summary>
    public Func<PlanPoint, CableEndpoint?>? EndpointResolver { get; set; }

    /// <summary>Cables existentes con los que repartir carriles.</summary>
    public Func<IReadOnlyList<CableRunDto>>? ExistingRuns { get; set; }

    /// <summary>Servicio de edición; si es nulo, el cable solo se notifica con <see cref="CableCompleted"/>.</summary>
    public IFloorPlanEditService? EditService { get; set; }

    /// <summary>Planta donde se guarda el cable.</summary>
    public FloorId? FloorId { get; set; }

    /// <summary>Escala del plano para la distancia en metros.</summary>
    public double PxPerMeter { get; set; } = 1;

    /// <summary>Categoría del cable nuevo.</summary>
    public string Category { get; set; } = "Cat6A";

    /// <summary>Clave del token de color del cable nuevo (por VLAN).</summary>
    public string? ColorTokenKey { get; set; } = "RpAccentBrush";

    /// <summary>Herramienta activa (modo «Trazar cable UTP»). Al desactivarla se cancela la ruta viva.</summary>
    public bool IsActive
    {
        get => _isActive;
        set
        {
            if (_isActive == value)
            {
                return;
            }

            _isActive = value;
            if (!value)
            {
                Cancel();
            }

            RaiseChanged();
        }
    }

    /// <summary>Hay un ancla fijada y la trayectoria viva sigue al puntero.</summary>
    public bool IsRouting => _origin is not null;

    /// <summary>Origen fijado con el primer clic, o nulo.</summary>
    public CableEndpoint? Origin => _origin;

    /// <summary>Equipo válido bajo el cursor (destino si se está trazando, origen candidato si no).</summary>
    public CableEndpoint? HoverTarget => _hoverTarget;

    /// <summary>Puntos fijados: ancla y vértices intermedios.</summary>
    public IReadOnlyList<PlanPoint> FixedPoints => _points;

    /// <summary>Último punto del puntero en coordenadas del plano.</summary>
    public PlanPoint Cursor => _cursor;

    /// <summary>Trayectoria viva (vértices ortogonales), vacía si no se está trazando.</summary>
    public IReadOnlyList<PlanPoint> LivePath => _liveRoute?.Vertices ?? Array.Empty<PlanPoint>();

    /// <summary>Ruta viva detallada, o nula.</summary>
    public CableRoute? LiveRoute => _liveRoute;

    /// <summary>Orden del tramo vivo (el que sigue al ratón).</summary>
    public CableBendOrder CurrentOrder =>
        _liveRoute is { LegOrders.Count: > 0 } route ? route.LegOrders[^1] : CableBendOrder.HorizontalFirst;

    /// <summary>Verdadero si el tramo vivo está invertido a mano (<c>Espacio</c>).</summary>
    public bool IsLiveLegManuallyFlipped => _liveFlip;

    /// <summary>Verdadero si el tramo vivo se invirtió solo (obstáculo o carril ocupado).</summary>
    public bool IsLiveLegAutoFlipped =>
        _liveRoute is { LegAutoFlipped.Count: > 0 } route && route.LegAutoFlipped[^1];

    /// <summary>Longitud acumulada de la trayectoria viva en metros.</summary>
    public double LiveLengthMeters => _liveRoute is null ? 0 : _liveRoute.LengthPx / Math.Max(0.0001, PxPerMeter);

    /// <summary>Codos de 90° de la trayectoria viva.</summary>
    public int LiveBendCount => Math.Max(0, LivePath.Count - 2);

    /// <summary>«H→V» o «V→H» para el tramo vivo.</summary>
    public string OrientationText => FormatOrder(CurrentOrder);

    /// <summary>Texto del HUD: «L auto H→V · 16,4 m».</summary>
    public string HudText
    {
        get
        {
            if (!IsRouting)
            {
                return string.Empty;
            }

            var mode = _liveFlip ? "L manual" : IsLiveLegAutoFlipped ? "L invertida" : "L auto";
            var target = _hoverTarget is not null && !_hoverTarget.IsSameEquipment(_origin) ? $" → {_hoverTarget.Code}" : string.Empty;
            var warning = _liveRoute is { IsClean: false } ? " · sin carril libre" : string.Empty;
            return string.Create(CultureInfo.CurrentCulture, $"{mode} {OrientationText} · {LiveLengthMeters:0.0} m{target}{warning}");
        }
    }

    /// <summary>«H→V» / «V→H».</summary>
    public static string FormatOrder(CableBendOrder order) => order == CableBendOrder.HorizontalFirst ? "H→V" : "V→H";

    // ===================================================================== Entrada

    /// <summary>Clic (sin arrastre): ancla, vértice o destino. Devuelve <c>true</c> si consume el evento.</summary>
    public bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!_isActive || _committing)
        {
            return false;
        }

        var props = e.GetCurrentPoint(null).Properties;
        if (props.IsRightButtonPressed)
        {
            // Clic derecho = deshacer vértice (atajo de Retroceso).
            if (IsRouting)
            {
                UndoLastVertex();
                return true;
            }

            return false;
        }

        if (!props.IsLeftButtonPressed)
        {
            return false;
        }

        return Click(p);
    }

    /// <summary>Movimiento del puntero sin botón: actualiza la trayectoria viva.</summary>
    public bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e)
    {
        if (!_isActive)
        {
            return false;
        }

        var props = e.GetCurrentPoint(null).Properties;
        if (props.IsLeftButtonPressed || props.IsRightButtonPressed)
        {
            // Sin arrastre mantenido: los movimientos con botón pulsado no hacen nada.
            return IsRouting;
        }

        Move(p);
        return IsRouting;
    }

    /// <summary><c>Espacio</c> invierte, <c>Retroceso</c> deshace vértice, <c>Esc</c> cancela.</summary>
    public bool HandleKeyDown(VirtualKey key)
    {
        if (!_isActive || !IsRouting)
        {
            return false;
        }

        switch (key)
        {
            case VirtualKey.Space:
                FlipLiveLeg();
                return true;
            case VirtualKey.Back:
                UndoLastVertex();
                return true;
            case VirtualKey.Escape:
                Cancel();
                return true;
            default:
                return false;
        }
    }

    /// <summary>Clic lógico en un punto del plano (también útil para pruebas sin puntero).</summary>
    public bool Click(PlanPoint p)
    {
        if (!_isActive || _committing)
        {
            return false;
        }

        var endpoint = EndpointResolver?.Invoke(p);
        if (!IsRouting)
        {
            if (endpoint is null)
            {
                return false;
            }

            _origin = endpoint;
            _points.Clear();
            _flips.Clear();
            _points.Add(endpoint.Anchor);
            _liveFlip = false;
            _cursor = endpoint.Anchor;
            _hoverTarget = null;
            Recompute();
            return true;
        }

        if (endpoint is not null)
        {
            if (endpoint.IsSameEquipment(_origin))
            {
                return true; // El origen no puede ser destino.
            }

            _ = CompleteAsync(endpoint);
            return true;
        }

        var vertex = Snap(p);
        if (_points.Count > 0 && Math.Abs(_points[^1].X - vertex.X) < 0.5 && Math.Abs(_points[^1].Y - vertex.Y) < 0.5)
        {
            return true; // Doble clic en el mismo punto: nada que fijar.
        }

        _points.Add(vertex);
        _flips.Add(_liveFlip);
        _liveFlip = false;
        _cursor = vertex;
        Recompute();
        return true;
    }

    /// <summary>Movimiento lógico del cursor.</summary>
    public void Move(PlanPoint p)
    {
        var endpoint = EndpointResolver?.Invoke(p);
        var changedTarget = !Equals(endpoint, _hoverTarget);
        _hoverTarget = endpoint;

        if (!IsRouting)
        {
            if (changedTarget)
            {
                RaiseChanged();
            }

            return;
        }

        _cursor = endpoint is not null && !endpoint.IsSameEquipment(_origin) ? endpoint.Anchor : Snap(p);
        Recompute();
    }

    /// <summary>Invierte manualmente el orden del tramo vivo (H→V ↔ V→H).</summary>
    public void FlipLiveLeg()
    {
        if (!IsRouting)
        {
            return;
        }

        _liveFlip = !_liveFlip;
        Recompute();
    }

    /// <summary>Quita el último vértice fijado; si solo queda el ancla, cancela.</summary>
    public void UndoLastVertex()
    {
        if (!IsRouting)
        {
            return;
        }

        if (_points.Count <= 1)
        {
            Cancel();
            return;
        }

        _points.RemoveAt(_points.Count - 1);
        _liveFlip = _flips[^1];
        _flips.RemoveAt(_flips.Count - 1);
        Recompute();
    }

    /// <summary>Cancela la ruta viva.</summary>
    public void Cancel()
    {
        var wasRouting = IsRouting;
        _origin = null;
        _points.Clear();
        _flips.Clear();
        _liveFlip = false;
        _liveRoute = null;
        if (wasRouting)
        {
            RaiseChanged();
        }
    }

    // ===================================================================== Interno

    /// <summary>
    /// Redondea al píxel entero (1 px). OPT-A1: NO se fusiona con <c>GridSnap.Snap</c> a propósito: el trazado UTP necesita
    /// vértices en px enteros para garantizar la separación exacta de 1 px entre cables (carriles de
    /// <c>OrthogonalCableRouter.LanePitch</c>) con independencia del paso de rejilla y del zoom; ajustar a la rejilla
    /// movería los codos y rompería esa regla.
    /// </summary>
    private static PlanPoint Snap(PlanPoint p) => new(Math.Round(p.X), Math.Round(p.Y));

    private IReadOnlyList<CableRunDto> Existing() => ExistingRuns?.Invoke() ?? Array.Empty<CableRunDto>();

    private void Recompute()
    {
        if (!IsRouting)
        {
            _liveRoute = null;
            RaiseChanged();
            return;
        }

        var clicks = new List<PlanPoint>(_points.Count + 1);
        clicks.AddRange(_points);
        clicks.Add(_cursor);

        var flips = new List<bool>(_flips.Count + 1);
        flips.AddRange(_flips);
        flips.Add(_liveFlip);

        _liveRoute = Router.RouteDetailed(clicks, Existing(), flips);
        RaiseChanged();
    }

    private async Task CompleteAsync(CableEndpoint destination)
    {
        if (_origin is not CableEndpoint origin)
        {
            return;
        }

        var clicks = new List<PlanPoint>(_points) { destination.Anchor };
        var flips = new List<bool>(_flips) { _liveFlip };
        var route = Router.RouteDetailed(clicks, Existing(), flips);

        var toOutlet = destination.OutletId ?? origin.OutletId;
        var run = new CableRunDto(
            new CableRunId(Guid.Empty),
            null,
            toOutlet,
            route.Vertices,
            route.FirstBend,
            $"{origin.Code} → {destination.Code}",
            Category,
            ColorTokenKey);

        var saved = false;
        if (EditService is not null && FloorId is FloorId floorId)
        {
            _committing = true;
            try
            {
                run = await EditService.AddCableRunAsync(floorId, run).ConfigureAwait(true);
                saved = true;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"CableRunTool.CompleteAsync: {ex}");
                RoutingFailed?.Invoke(this, ex.Message);
                return;
            }
            finally
            {
                _committing = false;
            }
        }

        Cancel();
        _hoverTarget = destination;
        CableCompleted?.Invoke(this, new CableCompletedEventArgs(run, origin, destination, saved));
        RaiseChanged();
    }

    private void RaiseChanged() => LiveRouteChanged?.Invoke(this, EventArgs.Empty);
}
