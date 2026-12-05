using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Naming;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Traceability;
using RackPulse.Data.Entities;
using RackPulse.Data.Naming;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

/// <summary>
/// <see cref="IInfrastructureCommandService"/> sobre SQLite. Patrón de cada comando:
/// <list type="number">
/// <item>Comprobaciones baratas de entrada (campos obligatorios, rangos).</item>
/// <item><see cref="ITopologyValidationService"/> sobre la topología actual; si hay errores → <see cref="CommandResult.Fail(TopologyValidationResult)"/> sin tocar SQLite.</item>
/// <item>Unidad de trabajo en transacción: cambio + recálculo de <see cref="PortEntity.State"/> de la cadena afectada
/// (<see cref="PortStateSynchronizer"/>) + entrada de Actividad.</item>
/// <item><see cref="ITraceabilityGraphService.Invalidate"/> y resultado con los avisos de la validación.</item>
/// </list>
/// Esta clase está repartida en tres archivos parciales: racks/equipos/puertos, cableado y rosetas/equipos finales.
/// </summary>
public sealed partial class SqliteInfrastructureCommandService : IInfrastructureCommandService
{
    private const int MaxRackHeightU = 60;

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly ITopologyValidationService _validation;
    private readonly ITraceabilityGraphService _graph;
    private readonly PermissionGate _gate;
    private readonly INamingSchemeService? _naming;
    private readonly IActiveOrganizationContext? _activeOrg;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="validation">Validación topológica.</param>
    /// <param name="graph">Motor de trazabilidad (se invalida tras cada cambio).</param>
    /// <param name="permissions">Permisos en cascada (P1 · ORC-210); nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual (arranque de la sesión por defecto).</param>
    /// <param name="naming">Esquema de nombres configurable (P3 · ORC-224); nulo = prefijos por defecto (<see cref="NamingSchemeDefaults"/>).</param>
    /// <param name="activeOrg">Organización activa (P3 · ORC-229): dueña de los racks creados sin planta; nulo = organización por defecto.</param>
    public SqliteInfrastructureCommandService(
        IDbContextFactory<RackPulseDbContext> factory,
        ITopologyValidationService validation,
        ITraceabilityGraphService graph,
        IPermissionService? permissions = null,
        ICurrentUserService? session = null,
        INamingSchemeService? naming = null,
        IActiveOrganizationContext? activeOrg = null)
    {
        _naming = naming;
        _activeOrg = activeOrg;
        _gate = new PermissionGate(permissions, session);
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _validation = validation ?? throw new ArgumentNullException(nameof(validation));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
    }

    /// <summary>
    /// OPT-B2 · B4: tras una escritura confirmada sube <see cref="WorkspaceDataVersion"/> (caché de búsqueda Ctrl+K) e
    /// invalida el grafo de trazabilidad.
    /// </summary>
    private void InvalidateGraph()
    {
        WorkspaceDataVersion.Bump();
        _graph.Invalidate();
    }

    // =================================================================================================
    // Racks
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<RackSummaryDto>> CreateRackAsync(CreateRackCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return CommandGuard.RunAsync(async () =>
        {
            // Rack en una planta → ámbito de la planta; rack suelto → organización.
            if (await _gate.CheckAsync<RackSummaryDto>(Permission.EditRacks, "crear racks aquí", ct,
                    command.FloorId is { } gateFloor ? ResourceScopeTarget.Of(gateFloor) : ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;
            var name = CommandGuard.Clean(command.Name);
            if (name is null) return CommandGuard.Required<RackSummaryDto>("El nombre del rack");
            if (command.HeightU is < 1 or > MaxRackHeightU)
                return CommandResult<RackSummaryDto>.Fail(TopologyRuleCode.RackUOutOfBounds, $"La altura del rack debe estar entre 1U y {MaxRackHeightU}U.");
            if (command.FloorId is not null && command.PlanPosition is null)
                return CommandGuard.Invalid<RackSummaryDto>("Para colocar el rack en un plano hace falta su posición.");

            // P3 · ORC-229: un rack sin planta pertenece a la organización activa (los colocados heredan la de su sitio).
            Guid? looseOrganization = command.FloorId is null
                ? (await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false)).Id
                : null;

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                if (await db.Racks.AnyAsync(r => r.Name == name, token).ConfigureAwait(false))
                    return CommandGuard.Conflict<RackSummaryDto>($"Ya existe un rack llamado '{name}'.");
                string? floorName = null;
                if (command.FloorId is { } floorId)
                {
                    floorName = await db.Floors.Where(f => f.Id == floorId.Value).Select(f => f.Name).FirstOrDefaultAsync(token).ConfigureAwait(false);
                    if (floorName is null) return CommandResult<RackSummaryDto>.NotFound("La planta indicada no existe.", floorId.Value);
                }

                var rack = new RackEntity
                {
                    Id = Guid.NewGuid(),
                    Name = name,
                    Location = command.Location?.Trim() ?? string.Empty,
                    HeightU = command.HeightU,
                    FloorId = command.FloorId?.Value,
                    PlanX = command.PlanPosition?.X,
                    PlanY = command.PlanPosition?.Y,
                    RotationDeg = command.RotationDeg,
                    OrganizationId = looseOrganization,
                };
                db.Racks.Add(rack);
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                    $"Rack creado ({rack.HeightU}U){(floorName is null ? string.Empty : $" en {floorName}")}", rack.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<RackSummaryDto>.Ok(new RackSummaryDto(new RackId(rack.Id), rack.Name, rack.Location, rack.HeightU, 0, 0, 0));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });
    }

    /// <inheritdoc />
    public Task<CommandResult<RackSummaryDto>> UpdateRackAsync(UpdateRackCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<RackSummaryDto>(Permission.EditRacks, "editar este rack", ct, ResourceScopeTarget.Of(command.RackId)).ConfigureAwait(false) is { } denied)
                return denied;
            var name = CommandGuard.Clean(command.Name);
            if (name is null) return CommandGuard.Required<RackSummaryDto>("El nombre del rack");
            if (command.HeightU is < 1 or > MaxRackHeightU)
                return CommandResult<RackSummaryDto>.Fail(TopologyRuleCode.RackUOutOfBounds, $"La altura del rack debe estar entre 1U y {MaxRackHeightU}U.", command.RackId.Value);

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == command.RackId.Value, token).ConfigureAwait(false);
                if (rack is null) return CommandResult<RackSummaryDto>.NotFound("El rack no existe.", command.RackId.Value);
                if (await db.Racks.AnyAsync(r => r.Id != rack.Id && r.Name == name, token).ConfigureAwait(false))
                    return CommandGuard.Conflict<RackSummaryDto>($"Ya existe un rack llamado '{name}'.", rack.Id);

                var outside = await db.Devices.Where(d => d.RackId == rack.Id && d.PositionU + d.HeightU - 1 > command.HeightU)
                    .Select(d => d.Name).FirstOrDefaultAsync(token).ConfigureAwait(false);
                if (outside is not null)
                    return CommandResult<RackSummaryDto>.Fail(TopologyRuleCode.RackUOutOfBounds,
                        $"No se puede reducir el rack a {command.HeightU}U: el equipo '{outside}' quedaría fuera.", rack.Id);

                var changes = new List<string>();
                if (rack.Name != name) changes.Add($"renombrado de {rack.Name}");
                if (rack.HeightU != command.HeightU) changes.Add($"altura {rack.HeightU}U → {command.HeightU}U");
                rack.Name = name;
                rack.Location = command.Location?.Trim() ?? string.Empty;
                rack.HeightU = command.HeightU;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                    changes.Count == 0 ? "Rack editado" : $"Rack editado: {string.Join(", ", changes)}", rack.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return CommandResult<RackSummaryDto>.Ok(await SummaryAsync(db, rack, token).ConfigureAwait(false));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> DeleteRackAsync(RackId rackId, bool cascade = false, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditRacks, "eliminar este rack", ct, ResourceScopeTarget.Of(rackId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var rack = await db.Racks.AsNoTracking().FirstOrDefaultAsync(r => r.Id == rackId.Value, token).ConfigureAwait(false);
                if (rack is null) return CommandResult.NotFound("El rack no existe.", rackId.Value);
                var deviceCount = await db.Devices.CountAsync(d => d.RackId == rack.Id, token).ConfigureAwait(false);
                if (deviceCount > 0 && !cascade)
                    return CommandResult.Fail(CommandErrorCode.InUse,
                        $"El rack '{rack.Name}' tiene {deviceCount} equipo(s) montado(s). Desmóntalos o confirma el borrado en cascada.", rack.Id);

                var portIds = await db.Ports.Where(p => p.Device!.RackId == rack.Id).Select(p => p.Id).ToListAsync(token).ConfigureAwait(false);
                var remote = await RemotePartnersAsync(db, portIds, token).ConfigureAwait(false);
                var connections = await CountConnectionsAsync(db, portIds, token).ConfigureAwait(false);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                // Cascada de SQLite: equipos → puertos → conexiones, asignaciones y vínculos de proyecto; tendidos quedan sin puerto.
                await db.Racks.Where(r => r.Id == rack.Id).ExecuteDeleteAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Rack,
                    deviceCount == 0 ? "Rack eliminado" : $"Rack eliminado con {deviceCount} equipo(s) y {connections} conexión(es)", rack.Name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await PortStateSynchronizer.RecomputeAsync(db, remote, Array.Empty<Guid>(), token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // Equipos
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<RackDeviceDto>> CreateDeviceAsync(CreateDeviceCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<RackDeviceDto>(Permission.EditRacks, "montar equipos en este rack", ct, ResourceScopeTarget.Of(command.RackId)).ConfigureAwait(false) is { } denied)
                return denied;

            if (!TryNormalizeManagementIp(command.ManagementIp, out _))
                return CommandGuard.Invalid<RackDeviceDto>("La IP de gestión no es una dirección IP válida.");

            // 1) Datos de partida: rack, plantilla y nombre.
            var plan = await LoadDevicePlanAsync(command, ct).ConfigureAwait(false);
            if (plan is null) return CommandResult<RackDeviceDto>.NotFound("El rack no existe.", command.RackId.Value);
            if (plan.TemplateMissing) return CommandResult<RackDeviceDto>.NotFound("La plantilla indicada no existe.", command.TemplateId?.Value);

            var kindEff = plan.Template?.Kind ?? command.Kind;
            var height = plan.Template?.HeightU ?? command.HeightU;

            // 2) Validación topológica: límites de U, solapamiento y nombre duplicado.
            var validation = await _validation.ValidateDevicePlacementAsync(
                new DevicePlacementValidationRequest(command.RackId, command.PositionU, height, plan.Name), ct).ConfigureAwait(false);
            if (!validation.IsValid) return CommandResult<RackDeviceDto>.Fail(validation);

            // 3) Puertos generados.
            var deviceId = Guid.NewGuid();
            var (ports, model) = BuildDevicePorts(command, plan, deviceId, kindEff, height);

            // 4) Persistencia atómica: equipo + puertos + actividad.
            var dto = await PersistNewDeviceAsync(command, plan, deviceId, kindEff, height, ports, model, validation, ct).ConfigureAwait(false);

            InvalidateGraph();
            return CommandResult<RackDeviceDto>.Ok(dto, validation);
        });
    }

    /// <summary>
    /// Rack, plantilla (con sus puertos) y nombre efectivo del equipo nuevo; nulo si el rack no existe y
    /// <see cref="DevicePlan.TemplateMissing"/> si la plantilla indicada no existe.
    /// </summary>
    private Task<DevicePlan?> LoadDevicePlanAsync(CreateDeviceCommand command, CancellationToken ct)
        => _factory.ReadAsync<DevicePlan?>(async (db, token) =>
        {
            var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == command.RackId.Value, token).ConfigureAwait(false);
            if (rack is null) return null;
            DeviceTemplateEntity? template = null;
            List<TemplatePortEntity> templatePorts = new();
            if (command.TemplateId is { } tid)
            {
                template = await db.DeviceTemplates.FirstOrDefaultAsync(t => t.Id == tid.Value, token).ConfigureAwait(false);
                if (template is null) return new DevicePlan(rack, null, templatePorts, string.Empty, TemplateMissing: true);
                templatePorts = await db.TemplatePorts.Where(p => p.TemplateId == tid.Value).ToListAsync(token).ConfigureAwait(false);
            }

            var name = CommandGuard.Clean(command.Name)
                ?? await NextAutoDeviceNameAsync(db, rack, template?.Kind ?? command.Kind, token).ConfigureAwait(false);
            return new DevicePlan(rack, template, templatePorts, name, TemplateMissing: false);
        }, ct);

    /// <summary>P3 · ORC-224: nombre automático según el esquema configurable (por defecto «SW-CPD-01»).</summary>
    private async Task<string> NextAutoDeviceNameAsync(RackPulseDbContext db, RackEntity rack, DeviceKind kind, CancellationToken ct)
    {
        var names = await db.Devices.Where(d => d.RackId == rack.Id).Select(d => d.Name).ToListAsync(ct).ConfigureAwait(false);
        return await AutoDeviceNaming.NextDeviceNameAsync(_naming, rack.Id, rack.Name, kind, names, ct).ConfigureAwait(false);
    }

    /// <summary>Puertos y modelo del equipo: los de la plantilla o los del perfil (con recuentos RJ45/SFP opcionales).</summary>
    private static (List<PortEntity> Ports, string Model) BuildDevicePorts(
        CreateDeviceCommand command,
        DevicePlan plan,
        Guid deviceId,
        DeviceKind kind,
        int height)
    {
        if (plan.Template is { } t)
        {
            return (
                DevicePortFactory.FromTemplate(deviceId, t.Kind, plan.TemplatePorts),
                CommandGuard.Clean(command.Model) ?? $"{t.Vendor} {t.Model}");
        }

        var profile = DevicePortFactory.Resolve(kind, height, command.PortProfile);
        var (rj, sfp) = DevicePortFactory.DefaultCounts(profile);
        rj = command.Rj45Count ?? rj;
        sfp = command.SfpCount ?? sfp;
        return (
            DevicePortFactory.FromProfile(deviceId, profile, rj, sfp, command.PoE),
            CommandGuard.Clean(command.Model) ?? DevicePortFactory.DefaultModel(profile, rj, sfp, command.PoE));
    }

    /// <summary>Inserta el equipo con sus puertos y registra la actividad en una sola escritura.</summary>
    private Task<RackDeviceDto> PersistNewDeviceAsync(
        CreateDeviceCommand command,
        DevicePlan plan,
        Guid deviceId,
        DeviceKind kind,
        int height,
        List<PortEntity> ports,
        string model,
        TopologyValidationResult validation,
        CancellationToken ct)
        => _factory.WriteAsync(async (db, token) =>
        {
            var device = new DeviceEntity
            {
                Id = deviceId,
                RackId = plan.Rack.Id,
                Name = plan.Name,
                Kind = kind,
                Model = model,
                PositionU = command.PositionU,
                HeightU = height,
                TemplateId = plan.Template?.Id,
                PoeBudgetWatts = command.PoeBudgetWatts,
                Notes = CommandGuard.Clean(command.Notes),
                // P3 · ORC-228: nulo o vacío = sin responsable propio (hereda de la planta del rack).
                ResponsiblePerson = ResponsiblePersonResolver.Normalize(command.ResponsiblePerson),
                Ports = ports,
            };
            if (TryNormalizeManagementIp(command.ManagementIp, out var managementIp)) device.ManagementIp = managementIp;
            if (command.SnmpProfileId is { } profileId)
            {
                if (!await db.SnmpProfiles.AnyAsync(p => p.Id == profileId, token).ConfigureAwait(false))
                    throw new ArgumentException("El perfil SNMP no existe.");
                device.SnmpProfileId = profileId;
            }
            // P1 · ORC-211: el fabricante se persiste (antes solo se concatenaba en el modelo).
            DeviceInventory.Apply(device, command.Inventory ?? new DeviceInventoryDto(plan.Template?.Vendor ?? string.Empty));
            db.Devices.Add(device);
            var front = ports.Count(p => p.Face == RackFace.Front);
            var back = ports.Count - front;
            await CommandGuard.AddActivityAsync(db, ActivitySeverity.Info, ActivityCategory.Rack,
                SqliteWorkspaceCommandService.WithResponsibleNote(
                    $"Montado {model} ({height}U) en U{command.PositionU} como {device.Name} · {front} puertos frontales, {back} traseros",
                    null, device.ResponsiblePerson, inheritsFromFloor: true),
                plan.Rack.Name, validation, token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return ToDeviceDto(device, await SqliteRackQueryService.FloorResponsibleOfRackAsync(db, device.RackId, token).ConfigureAwait(false));
        }, ct);

    /// <summary>Normaliza la IP de gestión: vacía → nulo; inválida → <c>false</c>.</summary>
    private static bool TryNormalizeManagementIp(string? text, out string? normalized)
    {
        normalized = null;
        var t = text?.Trim();
        if (string.IsNullOrEmpty(t)) return true;
        if (t.Length > 45 || !(t.Contains('.') || t.Contains(':')) || !System.Net.IPAddress.TryParse(t, out var ip)) return false;
        normalized = ip.ToString();
        return true;
    }

    /// <inheritdoc />
    public Task<CommandResult<RackDeviceDto>> UpdateDeviceAsync(UpdateDeviceCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return CommandGuard.RunAsync(async () =>
        {
            // Origen (el equipo) y, si se mueve a otro rack, también el destino.
            if (await _gate.CheckAsync<RackDeviceDto>(Permission.EditRacks, "editar este equipo", ct,
                    ResourceScopeTarget.Of(command.DeviceId), PermissionTargets.Of(command.TargetRackId)).ConfigureAwait(false) is { } denied)
                return denied;
            var current = await _factory.ReadAsync((db, token) =>
                db.Devices.Where(d => d.Id == command.DeviceId.Value)
                    .Select(d => new { d.RackId, d.Name })
                    .FirstOrDefaultAsync(token), ct).ConfigureAwait(false);
            if (current is null) return CommandResult<RackDeviceDto>.NotFound("El equipo no existe.", command.DeviceId.Value);

            if (!TryNormalizeManagementIp(command.ManagementIp, out var managementIp))
                return CommandGuard.Invalid<RackDeviceDto>("La IP de gestión no es una dirección IP válida.", command.DeviceId.Value);

            var name = CommandGuard.Clean(command.Name) ?? string.Empty;
            var targetRack = command.TargetRackId ?? new RackId(current.RackId);
            var validation = await _validation.ValidateDevicePlacementAsync(
                new DevicePlacementValidationRequest(targetRack, command.PositionU, command.HeightU, name, ExcludeDeviceId: command.DeviceId), ct).ConfigureAwait(false);
            if (!validation.IsValid) return CommandResult<RackDeviceDto>.Fail(validation);

            var dto = await _factory.WriteAsync(async (db, token) =>
            {
                var device = await db.Devices.FirstAsync(d => d.Id == command.DeviceId.Value, token).ConfigureAwait(false);
                var fromRack = await db.Racks.Where(r => r.Id == device.RackId).Select(r => r.Name).FirstAsync(token).ConfigureAwait(false);
                var toRack = targetRack.Value == device.RackId
                    ? fromRack
                    : await db.Racks.Where(r => r.Id == targetRack.Value).Select(r => r.Name).FirstAsync(token).ConfigureAwait(false);

                var changes = new List<string>();
                if (device.RackId != targetRack.Value) changes.Add($"movido de {fromRack} U{device.PositionU} a {toRack} U{command.PositionU}");
                else if (device.PositionU != command.PositionU) changes.Add($"movido de U{device.PositionU} a U{command.PositionU}");
                if (device.Name != name) changes.Add($"renombrado de {device.Name}");
                if (device.HeightU != command.HeightU) changes.Add($"altura {device.HeightU}U → {command.HeightU}U");
                // P3 · ORC-228: nulo = conservar; vacío = quitar (hereda de la planta del rack); otro valor = recortado.
                var responsible = ResponsiblePersonResolver.ApplyEdit(device.ResponsiblePerson, command.ResponsiblePerson);
                if (!string.Equals(ResponsiblePersonResolver.Normalize(device.ResponsiblePerson), responsible, StringComparison.Ordinal))
                    changes.Add(responsible is null ? "responsable quitado (hereda de la planta)" : $"responsable: {responsible}");

                device.RackId = targetRack.Value;
                device.Name = name;
                device.Model = command.Model?.Trim() ?? device.Model;
                device.PositionU = command.PositionU;
                device.HeightU = command.HeightU;
                device.PoeBudgetWatts = command.PoeBudgetWatts;
                device.Notes = CommandGuard.Clean(command.Notes);
                device.ResponsiblePerson = responsible;
                if (command.Inventory is { } inventory) DeviceInventory.Apply(device, inventory);
                // ORC-258: nulo = conservar; vacío = quitar; otro valor = IP normalizada. El perfil nunca viaja con su community.
                if (command.ManagementIp is not null && device.ManagementIp != managementIp)
                {
                    changes.Add(managementIp is null ? "IP de gestión quitada" : $"IP de gestión {managementIp}");
                    device.ManagementIp = managementIp;
                }
                if (command.ClearSnmpProfile && device.SnmpProfileId is not null)
                {
                    device.SnmpProfileId = null;
                    changes.Add("perfil SNMP quitado");
                }
                else if (command.SnmpProfileId is { } profileId && device.SnmpProfileId != profileId)
                {
                    if (!await db.SnmpProfiles.AnyAsync(p => p.Id == profileId, token).ConfigureAwait(false))
                        throw new ArgumentException("El perfil SNMP no existe.");
                    device.SnmpProfileId = profileId;
                    changes.Add("perfil SNMP asignado");
                }
                await CommandGuard.AddActivityAsync(db, ActivitySeverity.Info, ActivityCategory.Rack,
                    changes.Count == 0 ? $"{device.Name} editado" : $"{device.Name} {string.Join(", ", changes)}", toRack, validation, token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                device.Ports = await db.Ports.AsNoTracking().Where(p => p.DeviceId == device.Id).ToListAsync(token).ConfigureAwait(false);
                return ToDeviceDto(device, await SqliteRackQueryService.FloorResponsibleOfRackAsync(db, device.RackId, token).ConfigureAwait(false));
            }, ct).ConfigureAwait(false);

            InvalidateGraph();
            return CommandResult<RackDeviceDto>.Ok(dto, validation);
        });
    }

    /// <inheritdoc />
    public Task<CommandResult<RackDeviceDto>> MoveDeviceAsync(DeviceId deviceId, int positionU, RackId? targetRackId = null, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            var current = await _factory.ReadAsync((db, token) => db.Devices.FirstOrDefaultAsync(d => d.Id == deviceId.Value, token), ct).ConfigureAwait(false);
            if (current is null) return CommandResult<RackDeviceDto>.NotFound("El equipo no existe.", deviceId.Value);
            return await UpdateDeviceAsync(new UpdateDeviceCommand(
                deviceId, current.Name, current.Model, positionU, current.HeightU,
                targetRackId ?? new RackId(current.RackId), current.PoeBudgetWatts, current.Notes), ct).ConfigureAwait(false);
        });

    /// <inheritdoc />
    public Task<CommandResult> DeleteDeviceAsync(DeviceId deviceId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditRacks, "desmontar este equipo", ct, ResourceScopeTarget.Of(deviceId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var device = await db.Devices.Where(d => d.Id == deviceId.Value)
                    .Select(d => new { d.Id, d.Name, d.PositionU, RackName = d.Rack!.Name })
                    .FirstOrDefaultAsync(token).ConfigureAwait(false);
                if (device is null) return CommandResult.NotFound("El equipo no existe.", deviceId.Value);

                var portIds = await db.Ports.Where(p => p.DeviceId == device.Id).Select(p => p.Id).ToListAsync(token).ConfigureAwait(false);
                var remote = await RemotePartnersAsync(db, portIds, token).ConfigureAwait(false);
                var connections = await CountConnectionsAsync(db, portIds, token).ConfigureAwait(false);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                // Cascada de SQLite: puertos → conexiones y asignaciones; tendidos del plano quedan sin puerto.
                await db.Devices.Where(d => d.Id == device.Id).ExecuteDeleteAsync(token).ConfigureAwait(false);
                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Rack,
                    connections == 0
                        ? $"{device.Name} desmontado de U{device.PositionU}"
                        : $"{device.Name} desmontado de U{device.PositionU} · {connections} conexión(es) eliminada(s)",
                    device.RackName, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await PortStateSynchronizer.RecomputeAsync(db, remote, Array.Empty<Guid>(), token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });

    // =================================================================================================
    // Puertos
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<PortDto>> UpdatePortAsync(UpdatePortCommand command, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<PortDto>(Permission.EditRacks, "editar este puerto", ct, ResourceScopeTarget.Of(command.PortId)).ConfigureAwait(false) is { } denied)
                return denied;
            var result = await _factory.WriteAsync(async (db, token) =>
            {
                var port = await db.Ports.FirstOrDefaultAsync(p => p.Id == command.PortId.Value, token).ConfigureAwait(false);
                if (port is null) return CommandResult<PortDto>.NotFound("El puerto no existe.", command.PortId.Value);
                var device = await db.Devices.Where(d => d.Id == port.DeviceId)
                    .Select(d => new { d.Name, RackName = d.Rack!.Name }).FirstAsync(token).ConfigureAwait(false);

                // ORC-271: el estado es documentado y se deriva del cableado; el puerto solo se deshabilita o se habilita.
                var wasDisabled = port.State == PortLinkState.Disabled;
                var disable = command.State is { } req ? req == PortLinkState.Disabled : wasDisabled;
                var changes = new List<string>();
                if (disable != wasDisabled) changes.Add(disable ? "puerto deshabilitado" : "puerto habilitado");
                var vlan = CommandGuard.Clean(command.VlanLabel);
                if (vlan != port.VlanLabel) changes.Add($"VLAN {port.VlanLabel ?? "—"} → {vlan ?? "—"}");
                if (command.PoE != port.PoE) changes.Add(command.PoE ? "PoE activado" : "PoE desactivado");
                var label = CommandGuard.Clean(command.Label);
                if (label != port.Label) changes.Add($"etiqueta «{label ?? "—"}»");
                var speed = CommandGuard.Clean(command.SpeedLabel);
                if (speed != port.SpeedLabel) changes.Add($"velocidad {speed ?? "—"}");

                port.Label = label;
                port.VlanLabel = vlan;
                port.PoE = command.PoE;
                port.SpeedLabel = speed;
                if (disable) port.State = PortLinkState.Disabled;
                else if (wasDisabled) port.State = PortLinkState.Free; // se recalcula desde el cableado justo debajo

                await ActivityRecorder.Add(db, disable ? ActivitySeverity.Warning : ActivitySeverity.Info, ActivityCategory.Rack,
                    $"{device.Name} p{port.Number} ({FaceLabel(port.Face)}): {(changes.Count == 0 ? "sin cambios" : string.Join(", ", changes))}",
                    device.RackName, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                if (!disable && wasDisabled)
                {
                    await PortStateSynchronizer.RecomputeAsync(db, [port.Id], [], token).ConfigureAwait(false);
                    await db.SaveChangesAsync(token).ConfigureAwait(false);
                }

                return CommandResult<PortDto>.Ok(SqliteRackQueryService.ToPortDto(port));
            }, ct).ConfigureAwait(false);
            if (result.Succeeded) InvalidateGraph();
            return result;
        });
    }

    // =================================================================================================
    // Utilidades compartidas
    // =================================================================================================

    private sealed record DevicePlan(RackEntity Rack, DeviceTemplateEntity? Template, List<TemplatePortEntity> TemplatePorts, string Name, bool TemplateMissing);

    /// <summary>Equipo → DTO con los puertos de ambas caras (frontal primero, por número).</summary>
    /// <param name="device">Equipo.</param>
    /// <param name="floorResponsible">Responsable de la planta del rack (P3 · ORC-228), o nulo.</param>
    internal static RackDeviceDto ToDeviceDto(DeviceEntity device, string? floorResponsible = null)
    {
        device.Ports = device.Ports.OrderBy(p => p.Face).ThenBy(p => p.Number).ToList();
        return SqliteRackQueryService.ToDeviceDto(device, floorResponsible: floorResponsible);
    }

    /// <summary>Resumen de uso de un rack (cara frontal, igual que <c>RackRepository.GetUsageAsync</c>).</summary>
    private static async Task<RackSummaryDto> SummaryAsync(RackPulseDbContext db, RackEntity rack, CancellationToken ct)
    {
        var devices = await db.Devices.CountAsync(d => d.RackId == rack.Id, ct).ConfigureAwait(false);
        var front = db.Ports.Where(p => p.Device!.RackId == rack.Id && p.Face == RackFace.Front);
        var total = await front.CountAsync(ct).ConfigureAwait(false);
        var used = await front.CountAsync(p => p.State != PortLinkState.Free, ct).ConfigureAwait(false);
        return new RackSummaryDto(new RackId(rack.Id), rack.Name, rack.Location, rack.HeightU, devices, used, total);
    }

    /// <summary>Puertos ajenos al conjunto unidos por latiguillo a alguno de sus puertos (hay que recalcularlos tras borrar).</summary>
    private static async Task<List<Guid>> RemotePartnersAsync(RackPulseDbContext db, IReadOnlyCollection<Guid> portIds, CancellationToken ct)
    {
        if (portIds.Count == 0) return new List<Guid>();
        var set = portIds.Select(p => (Guid?)p).ToList();
        var pairs = await db.Connections.AsNoTracking()
            .Where(c => c.Kind == ConnectionKind.PatchCable && (set.Contains(c.FromPortId) || set.Contains(c.ToPortId)))
            .Select(c => new { c.FromPortId, c.ToPortId })
            .ToListAsync(ct).ConfigureAwait(false);
        var own = portIds.ToHashSet();
        return pairs.SelectMany(p => new[] { p.FromPortId, p.ToPortId })
            .Where(p => p is { } g && !own.Contains(g))
            .Select(p => p!.Value)
            .Distinct()
            .ToList();
    }

    private static Task<int> CountConnectionsAsync(RackPulseDbContext db, IReadOnlyCollection<Guid> portIds, CancellationToken ct)
    {
        var set = portIds.Select(p => (Guid?)p).ToList();
        return db.Connections.CountAsync(c => set.Contains(c.FromPortId) || set.Contains(c.ToPortId), ct);
    }

    private static string StateLabel(PortLinkState s) => s switch
    {
        PortLinkState.Up => "Conectado",
        PortLinkState.Down => "Incompleto",
        PortLinkState.Planned => "Planificado",
        PortLinkState.Faulty => "Averiado",
        PortLinkState.Disabled => "Deshabilitado",
        _ => "Libre",
    };

    private static string FaceLabel(RackFace face) => face == RackFace.Back ? "trasera" : "frontal";
}
