using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Validation;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

/// <summary>Rosetas y equipos finales.</summary>
public sealed partial class SqliteInfrastructureCommandService
{
    // =================================================================================================
    // Rosetas
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<WallOutletDto>> CreateOutletAsync(OutletDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveOutletAsync(null, draft, ct);
    }

    /// <inheritdoc />
    public Task<CommandResult<WallOutletDto>> UpdateOutletAsync(OutletId outletId, OutletDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveOutletAsync(outletId, draft, ct);
    }

    private Task<CommandResult<WallOutletDto>> SaveOutletAsync(OutletId? outletId, OutletDraft draft, CancellationToken ct)
        => CommandGuard.RunAsync(async () =>
        {
            // Edición: la roseta actual y su nueva ubicación; alta: la habitación/planta indicada o la organización.
            var place = PermissionTargets.Of(draft.RoomId) ?? PermissionTargets.Of(draft.FloorId);
            if (await _gate.CheckAsync<WallOutletDto>(Permission.EditCabling, outletId is null ? "crear rosetas aquí" : "editar esta roseta", ct,
                    outletId is { } gateOutlet ? ResourceScopeTarget.Of(gateOutlet) : place ?? ResourceScopeTarget.Organization, outletId is null ? null : place).ConfigureAwait(false) is { } denied)
                return denied;
            var code = CommandGuard.Clean(draft.Code);
            if (code is null) return CommandGuard.Required<WallOutletDto>("El código de la roseta");
            if (draft.PlanPosition is not null && draft.FloorId is null)
                return CommandGuard.Invalid<WallOutletDto>("Para colocar la roseta en un plano hace falta la planta.");

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                OutletEntity? outlet = null;
                if (outletId is { } id)
                {
                    outlet = await db.Outlets.FirstOrDefaultAsync(o => o.Id == id.Value, token).ConfigureAwait(false);
                    if (outlet is null) return CommandResult<WallOutletDto>.NotFound("La roseta no existe.", id.Value);
                }
                var selfId = outlet?.Id ?? Guid.Empty;
                if (await db.Outlets.AnyAsync(o => o.Id != selfId && o.Code == code, token).ConfigureAwait(false))
                    return CommandGuard.Conflict<WallOutletDto>($"Ya existe una roseta con el código '{code}'.");

                Guid? roomId = draft.RoomId?.Value;
                if (draft.FloorId is { } floorId)
                {
                    if (!await db.Floors.AnyAsync(f => f.Id == floorId.Value, token).ConfigureAwait(false))
                        return CommandResult<WallOutletDto>.NotFound("La planta indicada no existe.", floorId.Value);
                    if (roomId is { } r && !await db.Rooms.AnyAsync(x => x.Id == r && x.FloorId == floorId.Value, token).ConfigureAwait(false))
                        return CommandResult<WallOutletDto>.NotFound("La habitación indicada no existe en esa planta.", r);
                    if (roomId is null && draft.PlanPosition is { } pos)
                    {
                        var rooms = await db.Rooms.AsNoTracking().Where(x => x.FloorId == floorId.Value).OrderBy(x => x.SortOrder)
                            .ToListAsync(token).ConfigureAwait(false);
                        // P1 · ORC-212: fuera de toda sala dibujada → sala DEFAULT de la planta.
                        roomId = await RoomAssignment.RoomOrDefaultAsync(db, rooms, floorId.Value, pos.X, pos.Y, token).ConfigureAwait(false);
                    }
                }
                else if (roomId is { } r && !await db.Rooms.AnyAsync(x => x.Id == r, token).ConfigureAwait(false))
                {
                    return CommandResult<WallOutletDto>.NotFound("La habitación indicada no existe.", r);
                }

                var isNew = outlet is null;
                if (outlet is null)
                {
                    outlet = new OutletEntity { Id = Guid.NewGuid() };
                    db.Outlets.Add(outlet);
                }
                var previousCode = outlet.Code;
                outlet.Code = code;
                outlet.Location = draft.Location?.Trim() ?? string.Empty;
                outlet.Label = CommandGuard.Clean(draft.Label);
                outlet.Workstation = CommandGuard.Clean(draft.Workstation);
                outlet.FloorId = draft.FloorId?.Value;
                outlet.RoomId = roomId;
                outlet.PlanX = draft.PlanPosition?.X;
                outlet.PlanY = draft.PlanPosition?.Y;

                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Cable,
                    isNew ? $"Roseta creada en {outlet.Location}"
                          : previousCode != code ? $"Roseta editada (antes {previousCode})" : "Roseta editada",
                    code, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<WallOutletDto>.Ok(await OutletDtoAsync(db, outlet, token).ConfigureAwait(false));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    /// <inheritdoc />
    public Task<CommandResult> DeleteOutletAsync(OutletId outletId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditCabling, "eliminar esta roseta", ct, ResourceScopeTarget.Of(outletId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var outlet = await db.Outlets.AsNoTracking().FirstOrDefaultAsync(o => o.Id == outletId.Value, token).ConfigureAwait(false);
                if (outlet is null) return CommandResult.NotFound("La roseta no existe.", outletId.Value);
                var panelPorts = await db.Connections.Where(c => c.ToOutletId == outlet.Id && c.FromPortId != null)
                    .Select(c => c.FromPortId!.Value).ToListAsync(token).ConfigureAwait(false);
                var connections = await db.Connections.CountAsync(c => c.ToOutletId == outlet.Id || c.FromOutletId == outlet.Id, token).ConfigureAwait(false);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                // Cascada de SQLite: cableado estructurado, conexión de usuario y asignaciones; los tendidos quedan sin roseta.
                await db.Outlets.Where(o => o.Id == outlet.Id).ExecuteDeleteAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Cable,
                    connections == 0 ? "Roseta eliminada" : $"Roseta eliminada con {connections} conexión(es)", outlet.Code, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await PortStateSynchronizer.RecomputeAsync(db, panelPorts, Array.Empty<Guid>(), token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // Equipos finales
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<EndpointDeviceDto>> CreateEndpointAsync(EndpointDraft draft, OutletId? outletId = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return CommandGuard.RunAsync(async () =>
        {
            // Con roseta: el ámbito de la roseta; equipo final suelto: solo los flags.
            if (await _gate.CheckAsync<EndpointDeviceDto>(Permission.EditCabling, "crear equipos finales aquí", ct, PermissionTargets.Of(outletId)).ConfigureAwait(false) is { } denied)
                return denied;
            var name = CommandGuard.Clean(draft.Name) ?? string.Empty;
            var validation = await _validation.ValidateEndpointAsync(new EndpointValidationRequest(
                null, name, CommandGuard.Clean(draft.Ip), CommandGuard.Clean(draft.Mac), draft.PoeDrawWatts is > 0, outletId), ct).ConfigureAwait(false);
            if (!validation.IsValid) return CommandResult<EndpointDeviceDto>.Fail(validation);

            var dto = await _factory.WriteAsync(async (db, token) =>
            {
                var endpoint = new EndpointEntity { Id = Guid.NewGuid() };
                ApplyEndpoint(endpoint, name, draft);
                string? outletCode = null;

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                db.Endpoints.Add(endpoint);
                if (outletId is { } o)
                {
                    outletCode = await db.Outlets.Where(x => x.Id == o.Value).Select(x => x.Code).FirstAsync(token).ConfigureAwait(false);
                    db.Connections.Add(NewDrop(o.Value, endpoint.Id, $"{outletCode} → {endpoint.Name}"));
                }
                await CommandGuard.AddActivityAsync(db, ActivitySeverity.Info, ActivityCategory.Cable,
                    outletCode is null ? "Equipo final creado" : $"Equipo final creado y conectado a {outletCode}", endpoint.Name, validation, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                if (outletId is { } changed)
                {
                    await PortStateSynchronizer.RecomputeAsync(db, Array.Empty<Guid>(), new[] { changed.Value }, token).ConfigureAwait(false);
                    await db.SaveChangesAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return ToEndpointDto(endpoint, outletCode);
            }, ct).ConfigureAwait(false);

            InvalidateGraph();
            return CommandResult<EndpointDeviceDto>.Ok(dto, validation);
        });
    }

    /// <inheritdoc />
    public Task<CommandResult<EndpointDeviceDto>> UpdateEndpointAsync(
        EndpointId endpointId,
        EndpointDraft draft,
        EndpointOutletChange outletChange = EndpointOutletChange.Keep,
        OutletId? outletId = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (outletChange == EndpointOutletChange.Connect && outletId is null)
            return Task.FromResult(CommandGuard.Invalid<EndpointDeviceDto>("Indica la roseta a la que conectar el equipo final.", endpointId.Value));

        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<EndpointDeviceDto>(Permission.EditCabling, "editar este equipo final", ct,
                    ResourceScopeTarget.Of(endpointId), outletChange == EndpointOutletChange.Connect ? PermissionTargets.Of(outletId) : null).ConfigureAwait(false) is { } denied)
                return denied;
            var exists = await _factory.ReadAsync((db, token) => db.Endpoints.AnyAsync(e => e.Id == endpointId.Value, token), ct).ConfigureAwait(false);
            if (!exists) return CommandResult<EndpointDeviceDto>.NotFound("El equipo final no existe.", endpointId.Value);

            var name = CommandGuard.Clean(draft.Name) ?? string.Empty;
            var validation = await _validation.ValidateEndpointAsync(new EndpointValidationRequest(
                endpointId, name, CommandGuard.Clean(draft.Ip), CommandGuard.Clean(draft.Mac), draft.PoeDrawWatts is > 0,
                outletChange == EndpointOutletChange.Connect ? outletId : null), ct).ConfigureAwait(false);
            if (!validation.IsValid) return CommandResult<EndpointDeviceDto>.Fail(validation);

            var dto = await _factory.WriteAsync(async (db, token) =>
            {
                var endpoint = await db.Endpoints.FirstAsync(e => e.Id == endpointId.Value, token).ConfigureAwait(false);
                var drop = await db.Connections.FirstOrDefaultAsync(c => c.Kind == ConnectionKind.UserDrop && c.ToEndpointId == endpoint.Id, token).ConfigureAwait(false);
                var touchedOutlets = new List<Guid>();
                var previousName = endpoint.Name;
                ApplyEndpoint(endpoint, name, draft);

                string message = previousName == endpoint.Name ? "Equipo final editado" : $"Equipo final editado (antes {previousName})";
                switch (outletChange)
                {
                    case EndpointOutletChange.Disconnect when drop is not null:
                        touchedOutlets.Add(drop.FromOutletId!.Value);
                        db.Connections.Remove(drop);
                        drop = null;
                        message += " · desconectado de su roseta";
                        break;
                    case EndpointOutletChange.Connect when outletId is { } target && drop?.FromOutletId != target.Value:
                        var code = await db.Outlets.Where(o => o.Id == target.Value).Select(o => o.Code).FirstAsync(token).ConfigureAwait(false);
                        if (drop is not null)
                        {
                            touchedOutlets.Add(drop.FromOutletId!.Value);
                            drop.FromOutletId = target.Value;
                            drop.Label = $"{code} → {endpoint.Name}";
                        }
                        else
                        {
                            drop = NewDrop(target.Value, endpoint.Id, $"{code} → {endpoint.Name}");
                            db.Connections.Add(drop);
                        }
                        touchedOutlets.Add(target.Value);
                        message += $" · conectado a {code}";
                        break;
                }

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await CommandGuard.AddActivityAsync(db, ActivitySeverity.Info, ActivityCategory.Cable, message, endpoint.Name, validation, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                if (touchedOutlets.Count > 0)
                {
                    await PortStateSynchronizer.RecomputeAsync(db, Array.Empty<Guid>(), touchedOutlets, token).ConfigureAwait(false);
                    await db.SaveChangesAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);

                var outletCode = drop?.FromOutletId is { } current
                    ? await db.Outlets.Where(o => o.Id == current).Select(o => o.Code).FirstOrDefaultAsync(token).ConfigureAwait(false)
                    : null;
                return ToEndpointDto(endpoint, outletCode);
            }, ct).ConfigureAwait(false);

            InvalidateGraph();
            return CommandResult<EndpointDeviceDto>.Ok(dto, validation);
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> DeleteEndpointAsync(EndpointId endpointId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditCabling, "eliminar este equipo final", ct, ResourceScopeTarget.Of(endpointId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var endpoint = await db.Endpoints.AsNoTracking().FirstOrDefaultAsync(e => e.Id == endpointId.Value, token).ConfigureAwait(false);
                if (endpoint is null) return CommandResult.NotFound("El equipo final no existe.", endpointId.Value);
                var outlets = await db.Connections.Where(c => c.ToEndpointId == endpoint.Id && c.FromOutletId != null)
                    .Select(c => c.FromOutletId!.Value).ToListAsync(token).ConfigureAwait(false);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                await db.Endpoints.Where(e => e.Id == endpoint.Id).ExecuteDeleteAsync(token).ConfigureAwait(false); // conexión de usuario en cascada
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Cable, "Equipo final eliminado", endpoint.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await PortStateSynchronizer.RecomputeAsync(db, Array.Empty<Guid>(), outlets, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // Utilidades
    // =================================================================================================

    private static void ApplyEndpoint(EndpointEntity e, string name, EndpointDraft d)
    {
        e.Name = name;
        e.Kind = d.Kind;
        e.Ip = CommandGuard.Clean(d.Ip);
        e.Mac = CommandGuard.Clean(d.Mac);
        e.AssignedTo = CommandGuard.Clean(d.AssignedTo);
        e.PoeDrawWatts = d.PoeDrawWatts is > 0 ? d.PoeDrawWatts : null;
        e.Status = CommandGuard.Clean(d.Status);
        if (d.Vendor is not null) e.Vendor = CommandGuard.Clean(d.Vendor); // nulo = conservar (ediciones sin campo Fabricante)
    }

    private static ConnectionEntity NewDrop(Guid outletId, Guid endpointId, string label) => new()
    {
        Id = Guid.NewGuid(),
        Kind = ConnectionKind.UserDrop,
        FromOutletId = outletId,
        ToEndpointId = endpointId,
        Category = "Cat6",
        Label = label,
        Status = ConnectionStatus.Active,
    };

    private static EndpointDeviceDto ToEndpointDto(EndpointEntity e, string? outletCode)
        => new(new EndpointId(e.Id), e.Name, e.Kind, e.Ip, e.Mac, e.AssignedTo, outletCode, e.Vendor);

    /// <summary>Roseta → DTO con su panel (cableado estructurado) y su equipo final (conexión de usuario).</summary>
    private static async Task<WallOutletDto> OutletDtoAsync(RackPulseDbContext db, OutletEntity outlet, CancellationToken ct)
    {
        var panel = await db.Connections.Where(c => c.Kind == ConnectionKind.StructuredCabling && c.ToOutletId == outlet.Id)
            .Select(c => new { Name = c.FromPort!.Device!.Name, c.FromPort.Number })
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        var endpoint = await db.Connections.Where(c => c.Kind == ConnectionKind.UserDrop && c.FromOutletId == outlet.Id)
            .Select(c => c.ToEndpoint!.Name)
            .FirstOrDefaultAsync(ct).ConfigureAwait(false);
        return new WallOutletDto(new OutletId(outlet.Id), outlet.Code, outlet.Location, panel?.Name, panel?.Number, endpoint);
    }
}
