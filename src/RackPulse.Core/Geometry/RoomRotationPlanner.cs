using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Geometry;

/// <summary>Contorno de una sala usado por <see cref="RoomRotationPlanner"/> para decidir pertenencia.</summary>
/// <param name="RoomId">Identificador (GUID) de la sala.</param>
/// <param name="Outline">Contorno ORIGINAL (antes del giro).</param>
public sealed record RotationOutline(Guid RoomId, IReadOnlyList<PlanPoint> Outline);

/// <summary>
/// Planificación del giro de salas (ORC-234) compartida por el backend (<c>ISiteCommandService.RotateRoomsAsync</c>) y la
/// vista previa de la UI, para que lo que se ve al arrastrar el asa sea exactamente lo que se guarda.
/// </summary>
public static class RoomRotationPlanner
{
    /// <summary>
    /// Pertenencia de un elemento al grupo girado: el punto está dentro (o en el borde) de algún contorno ORIGINAL
    /// seleccionado y además (<paramref name="roomId"/> es nulo, o es una sala seleccionada, o ninguna sala NO
    /// seleccionada contiene el punto).
    /// </summary>
    /// <param name="p">Posición del elemento.</param>
    /// <param name="roomId">Sala asignada al elemento, o nulo para decidir solo por geometría.</param>
    /// <param name="selected">Contornos originales de las salas seleccionadas.</param>
    /// <param name="unselected">Contornos de las salas no seleccionadas (no DEFAULT).</param>
    /// <returns>Verdadero si el elemento gira con las salas.</returns>
    public static bool IsMember(PlanPoint p, Guid? roomId, IReadOnlyList<RotationOutline> selected, IReadOnlyList<RotationOutline> unselected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(unselected);

        // OPT-B1 (ORC-240): mismos pasos y mismo orden que antes, con bucles en lugar de LINQ (sin closures por punto).
        var inSelected = false;
        for (var i = 0; i < selected.Count && !inSelected; i++) inSelected = RoomGeometryHelper.PointInPolygon(selected[i].Outline, p);
        if (!inSelected) return false;
        if (roomId is not { } rid) return true;
        for (var i = 0; i < selected.Count; i++)
        {
            if (selected[i].RoomId == rid) return true;
        }

        for (var i = 0; i < unselected.Count; i++)
        {
            if (RoomGeometryHelper.PointInPolygon(unselected[i].Outline, p)) return false;
        }

        return true;
    }

    /// <summary>
    /// OPT-B1 (ORC-240) · Pertenencia con contornos ya preparados (<see cref="RotationMembership"/>): las cajas envolventes
    /// descartan sin recorrer el polígono los puntos que no pueden estar dentro ni en el borde. Mismo resultado exacto que
    /// <see cref="IsMember(PlanPoint, Guid?, IReadOnlyList{RotationOutline}, IReadOnlyList{RotationOutline})"/>.
    /// </summary>
    /// <param name="p">Posición del elemento.</param>
    /// <param name="roomId">Sala asignada, o nulo.</param>
    /// <param name="membership">Contornos preparados.</param>
    /// <returns>Verdadero si el elemento gira con las salas.</returns>
    public static bool IsMember(PlanPoint p, Guid? roomId, RotationMembership membership)
    {
        ArgumentNullException.ThrowIfNull(membership);
        return membership.IsMember(p, roomId);
    }

    /// <summary>
    /// Recalcula un tendido de cable al girar salas. Sin extremos movidos devuelve los mismos vértices; con ambos
    /// extremos movidos y un giro de 90°·k gira el trazado completo; en otro caso gira los extremos movidos y reconstruye
    /// la L ortogonal con <see cref="CableRouteBuilder.BuildL"/>. El resultado siempre es ortogonal.
    /// </summary>
    /// <param name="vertices">Vértices actuales (incluidos los extremos).</param>
    /// <param name="firstBend">Orden actual del primer tramo.</param>
    /// <param name="startMoved">El extremo inicial gira con las salas.</param>
    /// <param name="endMoved">El extremo final gira con las salas.</param>
    /// <param name="pivot">Pivote.</param>
    /// <param name="deg">Ángulo (positivo = horario en pantalla).</param>
    /// <param name="newFirstBend">Orden del primer tramo del trazado resultante.</param>
    /// <returns>Vértices recalculados.</returns>
    public static IReadOnlyList<PlanPoint> RerouteCable(
        IReadOnlyList<PlanPoint> vertices,
        CableBendOrder firstBend,
        bool startMoved,
        bool endMoved,
        PlanPoint pivot,
        double deg,
        out CableBendOrder newFirstBend)
    {
        ArgumentNullException.ThrowIfNull(vertices);
        newFirstBend = firstBend;
        if ((!startMoved && !endMoved) || vertices.Count == 0) return vertices;

        if (startMoved && endMoved && RoomRotationMath.IsQuarterTurn(deg))
        {
            var rotated = RoomRotationMath.RotatePolygon(vertices, pivot, deg);
            for (var i = 1; i < rotated.Count; i++)
            {
                var dx = Math.Abs(rotated[i].X - rotated[i - 1].X);
                var dy = Math.Abs(rotated[i].Y - rotated[i - 1].Y);
                if (dx <= CableRouteBuilder.Tolerance && dy <= CableRouteBuilder.Tolerance) continue;
                newFirstBend = dx >= dy ? CableBendOrder.HorizontalFirst : CableBendOrder.VerticalFirst;
                break;
            }
            return rotated;
        }

        var start = startMoved ? RoomRotationMath.RotatePoint(vertices[0], pivot, deg) : vertices[0];
        var end = endMoved ? RoomRotationMath.RotatePoint(vertices[^1], pivot, deg) : vertices[^1];
        return CableRouteBuilder.BuildL(start, end, firstBend);
    }

    /// <summary>
    /// Copia del plano con las salas indicadas (no DEFAULT, con contorno) giradas <paramref name="deg"/> grados alrededor de
    /// <paramref name="pivot"/>, junto con sus racks, rosetas y cables recalculados. No modifica <paramref name="plan"/>.
    /// </summary>
    /// <param name="plan">Plano original.</param>
    /// <param name="roomIds">Salas a girar.</param>
    /// <param name="deg">Ángulo (positivo = horario en pantalla).</param>
    /// <param name="pivot">Pivote.</param>
    /// <returns>Plano girado para la vista previa.</returns>
    /// <remarks>
    /// OPT-B1 (ORC-240): equivale a <c>new RoomRotationSession(plan, roomIds).Preview(deg, pivot)</c>. Durante un arrastre
    /// conviene crear la <see cref="RoomRotationSession"/> una vez (al pulsar el asa): la pertenencia de racks, rosetas y
    /// extremos de cable no depende del ángulo y queda precalculada para todos los fotogramas.
    /// </remarks>
    public static FloorPlanDto Preview(FloorPlanDto plan, IReadOnlyCollection<RoomId> roomIds, double deg, PlanPoint pivot)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(roomIds);
        if (Math.Abs(RoomRotationMath.NormalizeSigned(deg)) < RoomRotationMath.AngleEpsilon)
        {
            return plan with { }; // sin giro: ni siquiera hace falta preparar la pertenencia.
        }

        return new RoomRotationSession(plan, roomIds).Preview(deg, pivot);
    }
}

/// <summary>
/// OPT-B1 (ORC-240) · Contornos preparados para decidir la pertenencia al grupo girado: contornos ORIGINALES de las salas
/// seleccionadas y no seleccionadas con sus cajas envolventes (ampliadas con la tolerancia de borde) precalculadas.
/// </summary>
public sealed class RotationMembership
{
    // Holgura de la caja: PointInPolygon acepta puntos a ≤ Epsilon del borde (OnSegment), que pueden quedar fuera de la
    // caja exacta por esa distancia; con 4·Epsilon el descarte por caja nunca cambia el resultado.
    private const double BoxSlack = RoomGeometryHelper.Epsilon * 4;

    private readonly RotationOutline[] _selected;
    private readonly PlanRect[] _selectedBoxes;
    private readonly RotationOutline[] _unselected;
    private readonly PlanRect[] _unselectedBoxes;
    private readonly HashSet<Guid> _selectedIds;

    /// <summary>Prepara los contornos.</summary>
    /// <param name="selected">Contornos originales de las salas seleccionadas.</param>
    /// <param name="unselected">Contornos de las salas no seleccionadas (no DEFAULT).</param>
    public RotationMembership(IReadOnlyList<RotationOutline> selected, IReadOnlyList<RotationOutline> unselected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        ArgumentNullException.ThrowIfNull(unselected);
        _selected = Copy(selected);
        _unselected = Copy(unselected);
        _selectedBoxes = BoxesOf(_selected);
        _unselectedBoxes = BoxesOf(_unselected);
        _selectedIds = new HashSet<Guid>(_selected.Length);
        foreach (var s in _selected) _selectedIds.Add(s.RoomId);
    }

    /// <summary>Contornos seleccionados.</summary>
    public IReadOnlyList<RotationOutline> Selected => _selected;

    /// <summary>Contornos no seleccionados.</summary>
    public IReadOnlyList<RotationOutline> Unselected => _unselected;

    /// <summary>Pertenencia (misma regla que <see cref="RoomRotationPlanner.IsMember(PlanPoint, Guid?, IReadOnlyList{RotationOutline}, IReadOnlyList{RotationOutline})"/>).</summary>
    /// <param name="p">Posición.</param>
    /// <param name="roomId">Sala asignada, o nulo.</param>
    /// <returns>Verdadero si gira con las salas.</returns>
    public bool IsMember(PlanPoint p, Guid? roomId)
    {
        if (!AnyContains(_selected, _selectedBoxes, p)) return false;
        if (roomId is not { } rid) return true;
        if (_selectedIds.Contains(rid)) return true;
        return !AnyContains(_unselected, _unselectedBoxes, p);
    }

    private static bool AnyContains(RotationOutline[] outlines, PlanRect[] boxes, PlanPoint p)
    {
        for (var i = 0; i < outlines.Length; i++)
        {
            var b = boxes[i];
            if (p.X < b.X - BoxSlack || p.X > b.X + b.Width + BoxSlack || p.Y < b.Y - BoxSlack || p.Y > b.Y + b.Height + BoxSlack) continue;
            if (RoomGeometryHelper.PointInPolygon(outlines[i].Outline, p)) return true;
        }

        return false;
    }

    private static RotationOutline[] Copy(IReadOnlyList<RotationOutline> source)
    {
        var result = new RotationOutline[source.Count];
        for (var i = 0; i < result.Length; i++) result[i] = source[i];
        return result;
    }

    private static PlanRect[] BoxesOf(RotationOutline[] outlines)
    {
        var result = new PlanRect[outlines.Length];
        for (var i = 0; i < outlines.Length; i++) result[i] = RoomGeometryHelper.ComputeBoundingBox(outlines[i].Outline);
        return result;
    }
}

/// <summary>
/// OPT-B1 (ORC-240) · Sesión de giro de un grupo de salas (un arrastre del asa): prepara una sola vez las salas
/// seleccionadas, los contornos y la pertenencia de racks, rosetas y extremos de cable (que no dependen del ángulo), y
/// cada <see cref="Preview"/> solo gira lo que se mueve. Resultado idéntico al de <see cref="RoomRotationPlanner.Preview"/>.
/// </summary>
public sealed class RoomRotationSession
{
    private readonly bool[] _rotatingRoom;
    private readonly bool _hasSelection;
    private bool[]? _rackMoves;
    private bool[]? _outletMoves;
    private bool[]? _cableStartMoves;
    private bool[]? _cableEndMoves;
    private RotationMembership? _membership;
    private readonly List<RotationOutline> _selected;
    private readonly List<RotationOutline> _unselected;

    /// <summary>Prepara la sesión.</summary>
    /// <param name="plan">Plano original (no se modifica).</param>
    /// <param name="roomIds">Salas a girar (la DEFAULT y las salas sin contorno se ignoran).</param>
    public RoomRotationSession(FloorPlanDto plan, IReadOnlyCollection<RoomId> roomIds)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(roomIds);
        Plan = plan;
        var ids = roomIds as ISet<RoomId> ?? new HashSet<RoomId>(roomIds);
        var rooms = plan.Rooms;
        _rotatingRoom = new bool[rooms.Count];
        _selected = new List<RotationOutline>();
        _unselected = new List<RotationOutline>();
        for (var i = 0; i < rooms.Count; i++)
        {
            var r = rooms[i];
            if (r is null || r.IsDefault || r.Outline is not { Count: >= 3 }) continue; // RoomRotationMath.Rotatable
            if (ids.Contains(r.Id))
            {
                _rotatingRoom[i] = true;
                _selected.Add(new RotationOutline(r.Id.Value, r.Outline));
            }
            else
            {
                _unselected.Add(new RotationOutline(r.Id.Value, r.Outline));
            }
        }

        _hasSelection = _selected.Count > 0;
    }

    /// <summary>Plano original.</summary>
    public FloorPlanDto Plan { get; }

    /// <summary>Indica si hay alguna sala girable seleccionada.</summary>
    public bool HasSelection => _hasSelection;

    /// <summary>Contornos preparados (se crean en el primer uso).</summary>
    public RotationMembership Membership => _membership ??= new RotationMembership(_selected, _unselected);

    /// <summary>Plano girado <paramref name="deg"/> grados alrededor de <paramref name="pivot"/> (ver <see cref="RoomRotationPlanner.Preview"/>).</summary>
    /// <param name="deg">Ángulo (positivo = horario en pantalla).</param>
    /// <param name="pivot">Pivote.</param>
    /// <returns>Plano girado para la vista previa.</returns>
    public FloorPlanDto Preview(double deg, PlanPoint pivot)
    {
        var plan = Plan;
        deg = RoomRotationMath.NormalizeSigned(deg);
        if (!_hasSelection || Math.Abs(deg) < RoomRotationMath.AngleEpsilon) return plan with { };
        EnsureMembership();

        var sourceRooms = plan.Rooms;
        var rooms = new RoomDto[sourceRooms.Count];
        for (var i = 0; i < rooms.Length; i++)
        {
            var r = sourceRooms[i];
            if (!_rotatingRoom[i])
            {
                rooms[i] = r;
                continue;
            }

            var outline = RoomRotationMath.RotatePolygon(r.Outline, pivot, deg);
            rooms[i] = r with { Outline = outline, ShapeKind = RoomGeometryHelper.ShapeOf(outline) };
        }

        var sourceRacks = plan.Racks;
        var racks = new RackPlacementDto[sourceRacks.Count];
        for (var i = 0; i < racks.Length; i++)
        {
            var r = sourceRacks[i];
            racks[i] = !_rackMoves![i]
                ? r
                : r with
                {
                    Position = RoomRotationMath.RotatePoint(r.Position, pivot, deg),
                    RotationDeg = RoomRotationMath.RackOrientationAfter(r.RotationDeg, deg),
                };
        }

        var sourceOutlets = plan.Outlets;
        var outlets = new OutletPlacementDto[sourceOutlets.Count];
        for (var i = 0; i < outlets.Length; i++)
        {
            var o = sourceOutlets[i];
            outlets[i] = _outletMoves![i] ? o with { Position = RoomRotationMath.RotatePoint(o.Position, pivot, deg) } : o;
        }

        var sourceCables = plan.CableRuns;
        var cables = new CableRunDto[sourceCables.Count];
        for (var i = 0; i < cables.Length; i++)
        {
            var c = sourceCables[i];
            var startMoved = _cableStartMoves![i];
            var endMoved = _cableEndMoves![i];
            if (!startMoved && !endMoved)
            {
                cables[i] = c;
                continue;
            }

            var vertices = RoomRotationPlanner.RerouteCable(c.Vertices, c.FirstBend, startMoved, endMoved, pivot, deg, out var bend);
            cables[i] = c with { Vertices = vertices, FirstBend = bend };
        }

        return plan with { Rooms = rooms, Racks = racks, Outlets = outlets, CableRuns = cables };
    }

    /// <summary>Indica si el rack i-ésimo del plano gira con las salas.</summary>
    /// <param name="index">Índice en <see cref="FloorPlanDto.Racks"/>.</param>
    /// <returns>Verdadero si gira.</returns>
    public bool RackMoves(int index)
    {
        if (!_hasSelection) return false;
        EnsureMembership();
        return _rackMoves![index];
    }

    /// <summary>Indica si la roseta i-ésima del plano gira con las salas.</summary>
    /// <param name="index">Índice en <see cref="FloorPlanDto.Outlets"/>.</param>
    /// <returns>Verdadero si gira.</returns>
    public bool OutletMoves(int index)
    {
        if (!_hasSelection) return false;
        EnsureMembership();
        return _outletMoves![index];
    }

    /// <summary>Calcula una vez la pertenencia de racks, rosetas y extremos de cable (no depende del ángulo).</summary>
    private void EnsureMembership()
    {
        if (_rackMoves is not null) return;
        var membership = Membership;
        var plan = Plan;

        var rackMoves = new bool[plan.Racks.Count];
        for (var i = 0; i < rackMoves.Length; i++)
        {
            var r = plan.Racks[i];
            rackMoves[i] = membership.IsMember(r.Position, r.RoomId?.Value);
        }

        var outletMoves = new bool[plan.Outlets.Count];
        Dictionary<OutletId, bool>? outletMoved = plan.CableRuns.Count > 0 ? new Dictionary<OutletId, bool>(outletMoves.Length) : null;
        for (var i = 0; i < outletMoves.Length; i++)
        {
            var o = plan.Outlets[i];
            var member = membership.IsMember(o.Position, o.RoomId?.Value);
            outletMoves[i] = member;
            if (outletMoved is not null) outletMoved[o.OutletId] = member; // como antes: la última roseta con ese id manda.
        }

        var starts = new bool[plan.CableRuns.Count];
        var ends = new bool[plan.CableRuns.Count];
        for (var i = 0; i < starts.Length; i++)
        {
            var c = plan.CableRuns[i];
            if (c.Vertices is not { Count: >= 1 }) continue;
            // El plano no lleva la relación puerto → rack: el origen se decide por geometría del primer vértice.
            starts[i] = membership.IsMember(c.Vertices[0], null);
            ends[i] = c.ToOutlet is { } outlet && outletMoved is not null && outletMoved.TryGetValue(outlet, out var moved)
                ? moved
                : membership.IsMember(c.Vertices[^1], null);
        }

        _outletMoves = outletMoves;
        _cableStartMoves = starts;
        _cableEndMoves = ends;
        _rackMoves = rackMoves; // el último: marca la pertenencia como calculada.
    }
}
