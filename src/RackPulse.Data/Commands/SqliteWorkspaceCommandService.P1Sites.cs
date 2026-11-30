using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Geometry;
using RackPulse.Data.Entities;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

// P1 · ORC-208 (plano subido y escala) y ORC-212 (geometría de salas y sala DEFAULT).
public sealed partial class SqliteWorkspaceCommandService
{
    /// <summary>Código de aviso/error de solape entre habitaciones.</summary>
    public const string RoomOverlapCode = "RoomOverlap";

    private static readonly HashSet<string> AllowedPlanMediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "image/png", "image/jpeg", "image/bmp", "image/gif", "image/tiff", "image/webp", "image/svg+xml", "application/pdf",
    };

    // =================================================================================================
    // ORC-208 · Plano subido y escala
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<FloorDto>> UpdateFloorPlanAsync(FloorId floorId, FloorPlanImageDraft? image, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<FloorDto>(Permission.EditRacks, "cambiar el plano de esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } denied)
                return denied;
            string? path = null;
            if (image is not null)
            {
                path = CommandGuard.Clean(image.ImagePath);
                if (path is null) return CommandGuard.Required<FloorDto>("La ruta de la imagen del plano");
                if (image.MediaType is { } mt && !string.IsNullOrWhiteSpace(mt) && !AllowedPlanMediaTypes.Contains(mt.Trim()))
                    return CommandGuard.Invalid<FloorDto>($"Tipo de archivo de plano no admitido: {mt}.");
                if (image.WidthPx is <= 0 || image.HeightPx is <= 0)
                    return CommandGuard.Invalid<FloorDto>("Las dimensiones de la imagen del plano deben ser positivas.");
            }

            return await _factory.WriteAsync(async (db, token) =>
            {
                var floor = await db.Floors.Include(f => f.Site).FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<FloorDto>.NotFound("La planta no existe.", floorId.Value);

                if (image is null)
                {
                    floor.FloorPlanImagePath = null;
                    floor.FloorPlanSourceFileName = null;
                    floor.FloorPlanMediaType = null;
                    floor.FloorPlanWidthPx = null;
                    floor.FloorPlanHeightPx = null;
                }
                else
                {
                    floor.FloorPlanImagePath = path;
                    floor.FloorPlanSourceFileName = CommandGuard.Clean(image.SourceFileName);
                    floor.FloorPlanMediaType = CommandGuard.Clean(image.MediaType)?.ToLowerInvariant();
                    floor.FloorPlanWidthPx = image.WidthPx;
                    floor.FloorPlanHeightPx = image.HeightPx;
                    if (image.FitPlanToImage && image.WidthPx is { } w && image.HeightPx is { } h)
                    {
                        floor.PlanWidthPx = w;
                        floor.PlanHeightPx = h;
                    }
                }

                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    image is null ? $"Plano de fondo quitado: {floor.Name}" : $"Plano de fondo subido en {floor.Name}: {floor.FloorPlanSourceFileName ?? Path.GetFileName(path)}",
                    floor.Site?.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<FloorDto>.Ok(ToDto(floor));
            }, ct).ConfigureAwait(false);
        });

    /// <inheritdoc />
    public Task<CommandResult<FloorDto>> UpdateFloorScaleAsync(FloorId floorId, double pxPerMeter, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<FloorDto>(Permission.EditRacks, "cambiar la escala de esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } denied)
                return denied;
            if (double.IsNaN(pxPerMeter) || double.IsInfinity(pxPerMeter) || pxPerMeter <= 0)
                return CommandGuard.Invalid<FloorDto>("La escala (px/m) debe ser un número positivo.");

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var floor = await db.Floors.Include(f => f.Site).FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<FloorDto>.NotFound("La planta no existe.", floorId.Value);
                var previous = floor.PxPerMeter;
                floor.PxPerMeter = pxPerMeter;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Escala de {floor.Name}: {previous:0.##} → {pxPerMeter:0.##} px/m", floor.Site?.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<FloorDto>.Ok(ToDto(floor));
            }, ct).ConfigureAwait(false);
            // Las superficies (m²) y longitudes derivadas cambian: se invalida la caché del grafo.
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // ORC-212 · Sala DEFAULT, geometría y reasignación
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<RoomDto>> EnsureDefaultRoomAsync(FloorId floorId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
            await _factory.WriteAsync(async (db, token) =>
            {
                if (!await db.Floors.AnyAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false))
                    return CommandResult<RoomDto>.NotFound("La planta no existe.", floorId.Value);
                var (room, created) = await RoomAssignment.EnsureDefaultRoomAsync(db, floorId.Value, token).ConfigureAwait(false);
                if (created) await db.SaveChangesAsync(token).ConfigureAwait(false);
                // P3 · ORC-228: la sala DEFAULT devuelve el responsable efectivo heredado de su planta.
                var floorResponsible = await db.Floors.Where(f => f.Id == floorId.Value).Select(f => f.ResponsiblePerson)
                    .FirstOrDefaultAsync(token).ConfigureAwait(false);
                return CommandResult<RoomDto>.Ok(ToDto(room, floorResponsible));
            }, ct).ConfigureAwait(false));

    /// <inheritdoc />
    public Task<CommandResult<RoomGeometryResultDto>> UpdateRoomGeometryAsync(RoomId roomId, RoomGeometryDraft geometry, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<RoomGeometryResultDto>(Permission.EditRacks, "editar la geometría de esta habitación", ct, ResourceScopeTarget.Of(roomId)).ConfigureAwait(false) is { } denied)
                return denied;
            IReadOnlyList<PlanPoint> polygon;
            if (geometry.ShapeKind == RoomShapeKind.Rectangle)
            {
                if (geometry.Rectangle is not { IsEmpty: false } rect) return CommandGuard.Invalid<RoomGeometryResultDto>("El rectángulo de la habitación debe tener ancho y alto positivos.");
                polygon = RoomGeometryHelper.RectToPolygon(rect);
            }
            else
            {
                if (geometry.Polygon is null || geometry.Polygon.Count < 3) return CommandGuard.Invalid<RoomGeometryResultDto>("El polígono de la habitación necesita al menos 3 vértices.");
                polygon = geometry.Polygon.ToArray();
            }
            if (RoomGeometryHelper.Area(polygon) <= RoomGeometryHelper.Epsilon)
                return CommandGuard.Invalid<RoomGeometryResultDto>("La habitación no puede tener superficie nula.");

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var room = await db.Rooms.Include(r => r.Floor).FirstOrDefaultAsync(r => r.Id == roomId.Value, token).ConfigureAwait(false);
                if (room is null) return CommandResult<RoomGeometryResultDto>.NotFound("La habitación no existe.", roomId.Value);
                if (room.IsDefault) return CommandGuard.Invalid<RoomGeometryResultDto>("La sala DEFAULT no tiene geometría.", room.Id);
                var floor = room.Floor!;
                if (!PlanCoordinates.AreValid(polygon))
                    return CommandGuard.Invalid<RoomGeometryResultDto>("La habitación contiene coordenadas no válidas.", room.Id);

                var others = await db.Rooms.AsNoTracking().Where(r => r.FloorId == room.FloorId && r.Id != room.Id && !r.IsDefault)
                    .OrderBy(r => r.SortOrder).ToListAsync(token).ConfigureAwait(false);
                var overlaps = RoomGeometryHelper.FindOverlaps(polygon, others.Select(ToDto)).ToArray();
                var issues = overlaps.Select(o => geometry.RejectOverlaps
                    ? TopologyIssue.Error(RoomOverlapCode, $"«{room.Name}» se solapa con «{o.Name}».", room.Id, o.Id.Value)
                    : TopologyIssue.Warning(RoomOverlapCode, $"«{room.Name}» se solapa con «{o.Name}».", room.Id, o.Id.Value)).ToArray();
                if (geometry.RejectOverlaps && issues.Length > 0)
                    return CommandResult<RoomGeometryResultDto>.Fail(new TopologyValidationResult(issues));

                room.Outline = PlanGeometry.ToVertices(polygon);
                room.ShapeKind = geometry.ShapeKind == RoomShapeKind.Rectangle ? RoomShapeKind.Rectangle : RoomGeometryHelper.ShapeOf(polygon);
                await db.SaveChangesAsync(token).ConfigureAwait(false);

                RoomReassignmentDto? reassignment = null;
                if (geometry.ReassignElements)
                    reassignment = await RoomAssignment.ReassignAsync(db, room.FloorId, RoomReassignMode.All, token).ConfigureAwait(false);

                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                    $"Geometría de habitación editada: {room.Name} ({(room.ShapeKind == RoomShapeKind.Rectangle ? "rectángulo" : $"polígono de {polygon.Count} vértices")})"
                    + (reassignment is { } ra && ra.RacksReassigned + ra.OutletsReassigned > 0 ? $" · {ra.RacksReassigned} rack(s) y {ra.OutletsReassigned} roseta(s) reasignados" : string.Empty),
                    floor.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                var dto = new RoomGeometryResultDto(ToDto(room, floor.ResponsiblePerson), overlaps.Select(o => o.Id).ToArray(), reassignment);
                return CommandResult<RoomGeometryResultDto>.Ok(dto, issues.Length > 0 ? new TopologyValidationResult(issues) : null);
            }, ct).ConfigureAwait(false);
            // B6: este comando solo cambia el contorno de la sala (vértices/forma), que el grafo no lee, y no cambia su
            // nombre. Solo si la reasignación opcional movió racks o rosetas de sala (Rack.RoomId / Outlet.RoomId) se
            // invalida el grafo; si no, solo se sube WorkspaceDataVersion.
            if (result.Succeeded && result.Value?.Reassignment is { } geometryReassign && geometryReassign.RacksReassigned + geometryReassign.OutletsReassigned > 0) InvalidateGraph();
            else if (result.Succeeded) NotifyDataChanged();
            return result;
        });
    }

    /// <inheritdoc />
    public Task<CommandResult<RoomReassignmentDto>> ReassignRoomElementsAsync(FloorId floorId, RoomReassignMode mode = RoomReassignMode.All, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<RoomReassignmentDto>(Permission.EditRacks, "reasignar los elementos de esta planta", ct, ResourceScopeTarget.Of(floorId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var floor = await db.Floors.AsNoTracking().FirstOrDefaultAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false);
                if (floor is null) return CommandResult<RoomReassignmentDto>.NotFound("La planta no existe.", floorId.Value);
                var dto = await RoomAssignment.ReassignAsync(db, floor.Id, mode, token).ConfigureAwait(false);
                if (dto.RacksReassigned + dto.OutletsReassigned > 0)
                {
                    await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                        $"Elementos reasignados a habitaciones en {floor.Name}: {dto.RacksReassigned} rack(s), {dto.OutletsReassigned} roseta(s)", floor.Name, ct: token).ConfigureAwait(false);
                }
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<RoomReassignmentDto>.Ok(dto);
            }, ct).ConfigureAwait(false);
            if (result.Succeeded && result.Value is { } v && v.RacksReassigned + v.OutletsReassigned > 0) InvalidateGraph();
            else if (result.Succeeded) NotifyDataChanged();
            return result;
        });
}
