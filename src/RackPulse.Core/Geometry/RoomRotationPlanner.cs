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
        if (!selected.Any(s => RoomGeometryHelper.PointInPolygon(s.Outline, p))) return false;
        if (roomId is null) return true;
        if (selected.Any(s => s.RoomId == roomId.Value)) return true;
        return !unselected.Any(u => RoomGeometryHelper.PointInPolygon(u.Outline, p));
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
    public static FloorPlanDto Preview(FloorPlanDto plan, IReadOnlyCollection<RoomId> roomIds, double deg, PlanPoint pivot)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(roomIds);
        deg = RoomRotationMath.NormalizeSigned(deg);
        var ids = roomIds.ToHashSet();
        var selectedRooms = RoomRotationMath.Rotatable(plan.Rooms).Where(r => ids.Contains(r.Id)).ToArray();
        if (selectedRooms.Length == 0 || Math.Abs(deg) < RoomRotationMath.AngleEpsilon) return plan with { };

        var selected = selectedRooms.Select(r => new RotationOutline(r.Id.Value, r.Outline)).ToArray();
        var unselected = RoomRotationMath.Rotatable(plan.Rooms).Where(r => !ids.Contains(r.Id))
            .Select(r => new RotationOutline(r.Id.Value, r.Outline)).ToArray();

        var rotatingIds = selectedRooms.Select(r => r.Id).ToHashSet();
        var rooms = plan.Rooms.Select(r =>
        {
            if (!rotatingIds.Contains(r.Id)) return r;
            var outline = RoomRotationMath.RotatePolygon(r.Outline, pivot, deg);
            return r with { Outline = outline, ShapeKind = RoomGeometryHelper.ShapeOf(outline) };
        }).ToArray();

        var racks = plan.Racks.Select(r =>
        {
            if (!IsMember(r.Position, r.RoomId?.Value, selected, unselected)) return r;
            return r with
            {
                Position = RoomRotationMath.RotatePoint(r.Position, pivot, deg),
                RotationDeg = RoomRotationMath.RackOrientationAfter(r.RotationDeg, deg),
            };
        }).ToArray();

        var outletMoved = new Dictionary<OutletId, bool>();
        var outlets = plan.Outlets.Select(o =>
        {
            var member = IsMember(o.Position, o.RoomId?.Value, selected, unselected);
            outletMoved[o.OutletId] = member;
            return member ? o with { Position = RoomRotationMath.RotatePoint(o.Position, pivot, deg) } : o;
        }).ToArray();

        var cables = plan.CableRuns.Select(c =>
        {
            if (c.Vertices is not { Count: >= 1 }) return c;
            // El plano no lleva la relación puerto → rack: el origen se decide por geometría del primer vértice.
            var startMoved = IsMember(c.Vertices[0], null, selected, unselected);
            var endMoved = c.ToOutlet is { } outlet && outletMoved.TryGetValue(outlet, out var moved)
                ? moved
                : IsMember(c.Vertices[^1], null, selected, unselected);
            if (!startMoved && !endMoved) return c;
            var vertices = RerouteCable(c.Vertices, c.FirstBend, startMoved, endMoved, pivot, deg, out var bend);
            return c with { Vertices = vertices, FirstBend = bend };
        }).ToArray();

        return plan with { Rooms = rooms, Racks = racks, Outlets = outlets, CableRuns = cables };
    }
}
