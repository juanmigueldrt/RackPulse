using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Organizations;

/// <summary>
/// Organizaciones sobre SQLite (P3 · ORC-229 / ORC-269): lecturas, organización activa persistida y CRUD completo.
/// <list type="bullet">
/// <item>Altas, ediciones y borrados exigen <see cref="Permission.ManageUsers"/> sobre
/// <see cref="ResourceScopeTarget.Organization"/> (<see cref="PermissionGate"/>) antes de abrir la unidad de trabajo.</item>
/// <item>Nombre obligatorio y único (sin distinguir mayúsculas), slug normalizado con
/// <see cref="OrganizationDefaults.Slugify"/> y único; el slug autogenerado se desambigua con <c>-2</c>, <c>-3</c>…</item>
/// <item>El borrado es en cascada (ORC-269): se eliminan todos los datos de la organización en una transacción atómica.
/// Solo se bloquea si es la última organización (<see cref="CommandErrorCode.InvalidInput"/>).
/// Si es la organización por defecto se promueve otra; si es la activa se reconfigura <c>AppSettings</c>.</item>
/// <item>Cada escritura (y cada cambio de organización activa) deja su entrada de Actividad en el mismo
/// <c>SaveChanges</c> (<see cref="ActivityRecorder.Add"/>).</item>
/// </list>
/// </summary>
public sealed class SqliteOrganizationService : IOrganizationService
{
    private const string ManageAction = "gestionar organizaciones";

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="permissions">Permisos, o nulo (sin control, p. ej. pruebas).</param>
    /// <param name="session">Sesión, o nula.</param>
    public SqliteOrganizationService(IDbContextFactory<RackPulseDbContext> factory, IPermissionService? permissions = null, ICurrentUserService? session = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _gate = new PermissionGate(permissions, session);
    }

    // ───────────────────────────── Lecturas ─────────────────────────────

    /// <inheritdoc />
    public Task<IReadOnlyList<OrganizationDto>> GetOrganizationsAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<OrganizationDto>>(async (db, token) =>
        {
            var rows = await db.Organizations
                .Select(o => new { Org = o, Sites = db.Sites.Count(s => s.OrganizationId == o.Id) })
                .ToListAsync(token).ConfigureAwait(false);
            return rows.OrderByDescending(r => r.Org.IsDefault).ThenBy(r => r.Org.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(r => ToDto(r.Org, r.Sites)).ToList();
        }, ct);

    /// <inheritdoc />
    public Task<OrganizationDto?> GetOrganizationAsync(OrganizationId id, CancellationToken ct = default)
        => _factory.ReadAsync(async (db, token) =>
        {
            var org = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id.Value, token).ConfigureAwait(false);
            if (org is null) return null;
            var sites = await db.Sites.CountAsync(s => s.OrganizationId == org.Id, token).ConfigureAwait(false);
            return (OrganizationDto?)ToDto(org, sites);
        }, ct);

    /// <inheritdoc />
    public async Task<OrganizationDto> GetDefaultOrganizationAsync(CancellationToken ct = default)
    {
        var all = await GetOrganizationsAsync(ct).ConfigureAwait(false);
        var found = all.FirstOrDefault(o => o.IsDefault) ?? all.FirstOrDefault(o => o.Id == OrganizationDefaults.DefaultOrganizationId);
        if (found is not null) return found;

        // Base sin organización por defecto (no debería ocurrir tras P3DataUpgrade): se repara y se vuelve a leer.
        await _factory.WriteAsync(async (db, token) => await P3DataUpgrade.ApplyAsync(db, token).ConfigureAwait(false), ct).ConfigureAwait(false);
        all = await GetOrganizationsAsync(ct).ConfigureAwait(false);
        return all.First(o => o.IsDefault);
    }

    /// <summary>
    /// Uso de cada organización (sitios, racks y proyectos) para la pantalla de gestión. Los racks colocados cuentan por
    /// su sitio (Rack → Floor → Site); los racks sin colocar y los proyectos por su <c>OrganizationId</c> (nulo = por
    /// defecto). No forma parte de <see cref="IOrganizationService"/>: la UI lo usa si el servicio es el de SQLite.
    /// </summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Uso por organización (las que no aparecen tienen todo a cero).</returns>
    public Task<IReadOnlyDictionary<OrganizationId, OrganizationUsage>> GetUsageAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyDictionary<OrganizationId, OrganizationUsage>>(async (db, token) =>
        {
            var defaultId = await DefaultIdAsync(db, token).ConfigureAwait(false);
            var orgIds = await db.Organizations.Select(o => o.Id).ToListAsync(token).ConfigureAwait(false);
            // Proyecciones planas y agregado en memoria (decenas de filas): evita GroupBy sobre claves nulas en SQLite.
            var siteOrgs = await db.Sites.Select(s => s.OrganizationId).ToListAsync(token).ConfigureAwait(false);
            var placedRackOrgs = await (
                from r in db.Racks
                join f in db.Floors on r.FloorId equals (Guid?)f.Id
                join s in db.Sites on f.SiteId equals s.Id
                select s.OrganizationId).ToListAsync(token).ConfigureAwait(false);
            var looseRackOrgs = await db.Racks.Where(r => r.FloorId == null).Select(r => r.OrganizationId).ToListAsync(token).ConfigureAwait(false);
            var projectOrgs = await db.Projects.Select(p => p.OrganizationId).ToListAsync(token).ConfigureAwait(false);

            Guid Resolve(Guid? key) => key ?? defaultId;
            var result = new Dictionary<OrganizationId, OrganizationUsage>();
            foreach (var id in orgIds)
            {
                result[new OrganizationId(id)] = new OrganizationUsage(
                    siteOrgs.Count(o => o == id),
                    placedRackOrgs.Count(o => o == id) + looseRackOrgs.Count(o => Resolve(o) == id),
                    projectOrgs.Count(o => Resolve(o) == id));
            }
            return result;
        }, ct);

    // ───────────────────────────── Comandos ─────────────────────────────

    /// <inheritdoc />
    public async Task<CommandResult<OrganizationDto>> CreateOrganizationAsync(CreateOrganizationRequest request, CancellationToken ct = default)
    {
        if (request is null) return CommandGuard.Invalid<OrganizationDto>("Faltan los datos de la organización.");
        if (await _gate.CheckAsync<OrganizationDto>(Permission.ManageUsers, ManageAction, ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
            return denied;

        var name = NormalizeName(request.Name);
        if (ValidateName(name) is { } nameError) return CommandGuard.Invalid<OrganizationDto>(nameError);
        if (ValidateDescription(request.Description) is { } descError) return CommandGuard.Invalid<OrganizationDto>(descError);

        return await CommandGuard.RunAsync(() => _factory.WriteAsync(async (db, token) =>
        {
            var existing = await db.Organizations.Select(o => new { o.Id, o.Name, o.Slug }).ToListAsync(token).ConfigureAwait(false);
            if (existing.Any(o => SameName(o.Name, name)))
                return CommandGuard.Conflict<OrganizationDto>($"Ya existe una organización llamada «{name}».");

            string slug;
            if (!string.IsNullOrWhiteSpace(request.Slug))
            {
                slug = OrganizationDefaults.Slugify(request.Slug);
                if (existing.Any(o => string.Equals(o.Slug, slug, StringComparison.OrdinalIgnoreCase)))
                    return CommandGuard.Conflict<OrganizationDto>($"El identificador «{slug}» ya lo usa otra organización.");
            }
            else
            {
                slug = UniqueSlug(OrganizationDefaults.Slugify(name), existing.Select(o => o.Slug));
            }

            var now = DateTimeOffset.UtcNow;
            var entity = new OrganizationEntity
            {
                Id = Guid.NewGuid(),
                Name = name,
                Slug = slug,
                Description = CommandGuard.Clean(request.Description),
                IsDefault = false,
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            };

            await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
            db.Organizations.Add(entity);
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                $"Organización creada: {name}", name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            if (request.MakeDefault)
                await MakeDefaultAsync(db, entity, token).ConfigureAwait(false);
            await tx.CommitAsync(token).ConfigureAwait(false);
            return CommandResult.Ok(ToDto(entity, 0));
        }, ct)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CommandResult<OrganizationDto>> UpdateOrganizationAsync(OrganizationId id, UpdateOrganizationRequest request, CancellationToken ct = default)
    {
        if (request is null) return CommandGuard.Invalid<OrganizationDto>("Faltan los datos de la organización.", id.Value);
        if (await _gate.CheckAsync<OrganizationDto>(Permission.ManageUsers, ManageAction, ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
            return denied;

        var name = NormalizeName(request.Name);
        if (ValidateName(name) is { } nameError) return CommandGuard.Invalid<OrganizationDto>(nameError, id.Value);
        if (ValidateDescription(request.Description) is { } descError) return CommandGuard.Invalid<OrganizationDto>(descError, id.Value);

        return await CommandGuard.RunAsync(() => _factory.WriteAsync(async (db, token) =>
        {
            var entity = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id.Value, token).ConfigureAwait(false);
            if (entity is null) return CommandResult<OrganizationDto>.NotFound("No existe la organización.", id.Value);

            var others = await db.Organizations.Where(o => o.Id != entity.Id)
                .Select(o => new { o.Name, o.Slug }).ToListAsync(token).ConfigureAwait(false);
            if (others.Any(o => SameName(o.Name, name)))
                return CommandGuard.Conflict<OrganizationDto>($"Ya existe una organización llamada «{name}».", id.Value);

            var slug = string.IsNullOrWhiteSpace(request.Slug) ? entity.Slug : OrganizationDefaults.Slugify(request.Slug);
            if (others.Any(o => string.Equals(o.Slug, slug, StringComparison.OrdinalIgnoreCase)))
                return CommandGuard.Conflict<OrganizationDto>($"El identificador «{slug}» ya lo usa otra organización.", id.Value);

            var description = CommandGuard.Clean(request.Description);
            var makeDefault = request.MakeDefault && !entity.IsDefault;
            var changed = !string.Equals(entity.Name, name, StringComparison.Ordinal)
                || !string.Equals(entity.Slug, slug, StringComparison.Ordinal)
                || !string.Equals(entity.Description, description, StringComparison.Ordinal);
            var sites = await db.Sites.CountAsync(s => s.OrganizationId == entity.Id, token).ConfigureAwait(false);
            if (!changed && !makeDefault) return CommandResult.Ok(ToDto(entity, sites));

            var previousName = entity.Name;
            await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
            if (changed)
            {
                entity.Name = name;
                entity.Slug = slug;
                entity.Description = description;
                entity.UpdatedAtUtc = DateTimeOffset.UtcNow;
                var message = string.Equals(previousName, name, StringComparison.Ordinal)
                    ? $"Organización editada: {name}"
                    : $"Organización renombrada: {previousName} → {name}";
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings, message, name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
            }
            if (makeDefault)
                await MakeDefaultAsync(db, entity, token).ConfigureAwait(false);
            await tx.CommitAsync(token).ConfigureAwait(false);
            return CommandResult.Ok(ToDto(entity, sites));
        }, ct)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<OrganizationDeleteSummary?> GetDeleteSummaryAsync(OrganizationId id, CancellationToken ct = default)
        => await _factory.ReadAsync(async (db, token) =>
        {
            var entity = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id.Value, token).ConfigureAwait(false);
            if (entity is null) return null;

            var siteIds = await db.Sites.Where(s => s.OrganizationId == entity.Id).Select(s => s.Id).ToListAsync(token).ConfigureAwait(false);
            var floorIds = await db.Floors.Where(f => siteIds.Contains(f.SiteId)).Select(f => f.Id).ToListAsync(token).ConfigureAwait(false);
            var placedRackIds = await db.Racks.Where(r => r.FloorId.HasValue && floorIds.Contains(r.FloorId!.Value)).Select(r => r.Id).ToListAsync(token).ConfigureAwait(false);
            var unplacedRackIds = await db.Racks.Where(r => !r.FloorId.HasValue && r.OrganizationId == entity.Id).Select(r => r.Id).ToListAsync(token).ConfigureAwait(false);
            var allRackIds = placedRackIds.Concat(unplacedRackIds).ToList();
            var deviceIds = await db.Devices.Where(d => allRackIds.Contains(d.RackId)).Select(d => d.Id).ToListAsync(token).ConfigureAwait(false);
            var portIds = await db.Ports.Where(p => deviceIds.Contains(p.DeviceId)).Select(p => p.Id).ToListAsync(token).ConfigureAwait(false);
            var outletIds = await db.Outlets.Where(o => o.FloorId.HasValue && floorIds.Contains(o.FloorId!.Value)).Select(o => o.Id).ToListAsync(token).ConfigureAwait(false);

            var rooms = await db.Rooms.CountAsync(r => floorIds.Contains(r.FloorId), token).ConfigureAwait(false);
            var furniture = await db.Furniture.CountAsync(f => floorIds.Contains(f.FloorId), token).ConfigureAwait(false);
            var cableRuns = await db.CableRuns.CountAsync(c => floorIds.Contains(c.FloorId), token).ConfigureAwait(false);
            var portAssignments = await db.PortAssignments.CountAsync(a => floorIds.Contains(a.FloorId), token).ConfigureAwait(false);
            var connections = await db.Connections.CountAsync(c =>
                (c.FromPortId.HasValue && portIds.Contains(c.FromPortId.Value)) ||
                (c.ToPortId.HasValue && portIds.Contains(c.ToPortId.Value)) ||
                (c.FromOutletId.HasValue && outletIds.Contains(c.FromOutletId.Value)) ||
                (c.ToOutletId.HasValue && outletIds.Contains(c.ToOutletId.Value)),
                token).ConfigureAwait(false);
            var projects = await db.Projects.CountAsync(
                p => p.OrganizationId == entity.Id || (entity.IsDefault && p.OrganizationId == null), token).ConfigureAwait(false);
            var tags = await db.Tags.CountAsync(t => t.OrganizationId == entity.Id, token).ConfigureAwait(false);
            var discoveryRuns = await db.DiscoveryScanRuns.CountAsync(r => r.OrganizationId == entity.Id, token).ConfigureAwait(false);
            var snmpProfiles = await db.SnmpProfiles.CountAsync(p => p.OrganizationId == entity.Id, token).ConfigureAwait(false);
            var invitations = await db.UserInvitations.CountAsync(i => i.OrganizationId == entity.Id, token).ConfigureAwait(false);
            var floorPlans = await db.Floors.CountAsync(f => floorIds.Contains(f.Id) && f.FloorPlanImagePath != null, token).ConfigureAwait(false);

            return (OrganizationDeleteSummary?)new OrganizationDeleteSummary(
                Sites: siteIds.Count, Floors: floorIds.Count, Rooms: rooms, Furniture: furniture,
                Racks: allRackIds.Count, Devices: deviceIds.Count, Ports: portIds.Count,
                Outlets: outletIds.Count, Connections: connections, CableRuns: cableRuns, PortAssignments: portAssignments,
                Projects: projects, Tags: tags,
                DiscoveryRuns: discoveryRuns, SnmpProfiles: snmpProfiles, Invitations: invitations,
                FloorPlans: floorPlans);
        }, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<CommandResult> DeleteOrganizationAsync(OrganizationId id, CancellationToken ct = default)
    {
        if (await _gate.CheckAsync(Permission.ManageUsers, ManageAction, ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
            return denied;

        List<string>? floorPlanPaths = null;
        var result = await CommandGuard.RunAsync(() => _factory.WriteAsync(async (db, token) =>
        {
            var entity = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id.Value, token).ConfigureAwait(false);
            if (entity is null) return CommandResult.NotFound("No existe la organización.", id.Value);

            var orgCount = await db.Organizations.CountAsync(token).ConfigureAwait(false);
            if (orgCount <= 1)
                return CommandResult.Fail(CommandErrorCode.InvalidInput,
                    "No se puede eliminar la única organización.", id.Value);

            await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);

            // Recoger IDs antes de borrar nada.
            var siteIds = await db.Sites.Where(s => s.OrganizationId == entity.Id).Select(s => s.Id).ToListAsync(token).ConfigureAwait(false);
            var floorIds = await db.Floors.Where(f => siteIds.Contains(f.SiteId)).Select(f => f.Id).ToListAsync(token).ConfigureAwait(false);
            var placedRackIds = await db.Racks.Where(r => r.FloorId.HasValue && floorIds.Contains(r.FloorId!.Value)).Select(r => r.Id).ToListAsync(token).ConfigureAwait(false);
            floorPlanPaths = await db.Floors
                .Where(f => floorIds.Contains(f.Id) && f.FloorPlanImagePath != null)
                .Select(f => f.FloorPlanImagePath!).ToListAsync(token).ConfigureAwait(false);

            // Rosetas: SetNull en Floor/Room → quedarían huérfanas tras borrar los pisos; borrar antes.
            var outlets = await db.Outlets.Where(o => o.FloorId.HasValue && floorIds.Contains(o.FloorId!.Value)).ToListAsync(token).ConfigureAwait(false);
            db.Outlets.RemoveRange(outlets); // → Connections en cascada (EF + SQLite FK)

            // Racks colocados: FloorId → SetNull al borrar el piso → quedarían huérfanos; borrar antes.
            if (placedRackIds.Count > 0)
            {
                var placedRacks = await db.Racks.Where(r => placedRackIds.Contains(r.Id)).ToListAsync(token).ConfigureAwait(false);
                db.Racks.RemoveRange(placedRacks); // → Devices → Ports → Connections en cascada
            }

            // Racks sueltos (sin piso) de esta organización.
            var unplacedRacks = await db.Racks.Where(r => !r.FloorId.HasValue && r.OrganizationId == entity.Id).ToListAsync(token).ConfigureAwait(false);
            db.Racks.RemoveRange(unplacedRacks);

            // Ejecuciones de descubrimiento (FK Restrict con la org) → propuestas en cascada.
            var scanRuns = await db.DiscoveryScanRuns.Where(r => r.OrganizationId == entity.Id).ToListAsync(token).ConfigureAwait(false);
            db.DiscoveryScanRuns.RemoveRange(scanRuns);

            // Perfiles SNMP (FK Restrict con la org).
            var snmpProfiles = await db.SnmpProfiles.Where(p => p.OrganizationId == entity.Id).ToListAsync(token).ConfigureAwait(false);
            db.SnmpProfiles.RemoveRange(snmpProfiles);

            // Proyectos (sin FK a org; nulo = org por defecto).
            var projects = await db.Projects.Where(
                p => p.OrganizationId == entity.Id || (entity.IsDefault && p.OrganizationId == null)).ToListAsync(token).ConfigureAwait(false);
            db.Projects.RemoveRange(projects); // → ProjectSites / ProjectRacks en cascada

            // Locales (FK Restrict con la org) → pisos → salas / mobiliario / cable runs / asignaciones de puerto en cascada.
            var sites = await db.Sites.Where(s => s.OrganizationId == entity.Id).ToListAsync(token).ConfigureAwait(false);
            db.Sites.RemoveRange(sites);

            // Si es la organización por defecto, promover otra.
            if (entity.IsDefault)
            {
                var promoted = await db.Organizations.Where(o => o.Id != entity.Id).OrderBy(o => o.Name).FirstOrDefaultAsync(token).ConfigureAwait(false);
                if (promoted is not null)
                {
                    promoted.IsDefault = true;
                    promoted.UpdatedAtUtc = DateTimeOffset.UtcNow;
                    await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                        $"Organización por defecto: {promoted.Name}", promoted.Name, ct: token).ConfigureAwait(false);
                }
            }

            // Si es la organización activa, actualizar AppSettings a la por defecto (u otra cualquiera).
            var settings = await db.AppSettings.FirstOrDefaultAsync(s => s.Id == AppSettingsEntity.SingletonId, token).ConfigureAwait(false);
            if (settings?.ActiveOrganizationId == entity.Id)
            {
                var newActiveId = await db.Organizations.Where(o => o.IsDefault && o.Id != entity.Id).Select(o => (Guid?)o.Id).FirstOrDefaultAsync(token).ConfigureAwait(false)
                    ?? await db.Organizations.Where(o => o.Id != entity.Id).Select(o => (Guid?)o.Id).FirstOrDefaultAsync(token).ConfigureAwait(false);
                settings.ActiveOrganizationId = newActiveId;
            }

            // Borrar la organización (NamingSchemeRules / Tags en cascada; UserInvitations → SetNull).
            db.Organizations.Remove(entity);
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Settings,
                $"Organización eliminada: {entity.Name}", entity.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            await tx.CommitAsync(token).ConfigureAwait(false);
            return CommandResult.Ok();
        }, ct)).ConfigureAwait(false);

        // Limpieza post-commit de ficheros de plano de planta.
        if (result.Succeeded && floorPlanPaths is { Count: > 0 })
        {
            foreach (var path in floorPlanPaths)
            {
                try { System.IO.File.Delete(path); } catch { /* mejor esfuerzo */ }
            }
        }

        return result;
    }

    // ───────────────────────────── Organización activa ─────────────────────────────

    /// <inheritdoc />
    public Task<OrganizationId> GetPersistedActiveOrganizationIdAsync(CancellationToken ct = default)
        => _factory.ReadAsync(async (db, token) =>
        {
            var active = await db.AppSettings.Where(s => s.Id == AppSettingsEntity.SingletonId)
                .Select(s => s.ActiveOrganizationId).FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (active is { } id && await db.Organizations.AnyAsync(o => o.Id == id, token).ConfigureAwait(false))
                return new OrganizationId(id);
            return new OrganizationId(await DefaultIdAsync(db, token).ConfigureAwait(false));
        }, ct);

    /// <inheritdoc />
    /// <remarks>Cambiar de organización activa no requiere permisos de gestión; sí deja entrada de Actividad.</remarks>
    public Task<CommandResult> SetPersistedActiveOrganizationAsync(OrganizationId id, CancellationToken ct = default)
        => CommandGuard.RunAsync(() => _factory.WriteAsync(async (db, token) =>
        {
            var org = await db.Organizations.Where(o => o.Id == id.Value).Select(o => new { o.Name }).FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (org is null) return CommandResult.NotFound("No existe la organización.", id.Value);
            var settings = await db.AppSettings.FirstOrDefaultAsync(s => s.Id == AppSettingsEntity.SingletonId, token).ConfigureAwait(false);
            if (settings is null)
            {
                settings = new AppSettingsEntity();
                db.AppSettings.Add(settings);
            }
            if (settings.ActiveOrganizationId == id.Value) return CommandResult.Ok();
            settings.ActiveOrganizationId = id.Value;
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                $"Organización activa: {org.Name}", org.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult.Ok();
        }, ct));

    // ───────────────────────────── Utilidades ─────────────────────────────

    /// <summary>Entidad → DTO.</summary>
    /// <param name="o">Entidad.</param>
    /// <param name="siteCount">Número de sitios.</param>
    /// <returns>DTO.</returns>
    internal static OrganizationDto ToDto(OrganizationEntity o, int siteCount = 0)
        => new(new OrganizationId(o.Id), o.Name, o.Slug, o.Description, o.IsDefault, o.CreatedAtUtc, o.UpdatedAtUtc, siteCount);

    /// <summary>Recorta y colapsa espacios internos del nombre.</summary>
    internal static string NormalizeName(string? name)
        => string.Join(' ', (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    /// <summary>Error de validación del nombre, o nulo si es válido.</summary>
    internal static string? ValidateName(string name)
    {
        if (name.Length == 0) return "El nombre de la organización es obligatorio.";
        if (name.Length > OrganizationDefaults.NameMaxLength)
            return $"El nombre no puede superar {OrganizationDefaults.NameMaxLength} caracteres.";
        return null;
    }

    private static string? ValidateDescription(string? description)
        => description is not null && description.Trim().Length > OrganizationDefaults.DescriptionMaxLength
            ? $"La descripción no puede superar {OrganizationDefaults.DescriptionMaxLength} caracteres."
            : null;

    private static bool SameName(string a, string b)
        => string.Equals(NormalizeName(a), b, StringComparison.CurrentCultureIgnoreCase);

    /// <summary>Slug libre a partir de <paramref name="baseSlug"/> (añade <c>-2</c>, <c>-3</c>… si está ocupado).</summary>
    internal static string UniqueSlug(string baseSlug, IEnumerable<string> taken)
    {
        var set = new HashSet<string>(taken, StringComparer.OrdinalIgnoreCase);
        if (!set.Contains(baseSlug)) return baseSlug;
        for (var i = 2; ; i++)
        {
            var suffix = "-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var head = baseSlug.Length + suffix.Length > OrganizationDefaults.SlugMaxLength
                ? baseSlug[..(OrganizationDefaults.SlugMaxLength - suffix.Length)].TrimEnd('-')
                : baseSlug;
            var candidate = head + suffix;
            if (!set.Contains(candidate)) return candidate;
        }
    }

    /// <summary>
    /// Convierte <paramref name="entity"/> en la organización por defecto. Dos <c>SaveChanges</c> (primero se desmarca la
    /// anterior) para no violar el índice único filtrado <c>IX_Organizations_Default</c>; el llamador abre la transacción.
    /// </summary>
    private static async Task MakeDefaultAsync(RackPulseDbContext db, OrganizationEntity entity, CancellationToken ct)
    {
        var current = await db.Organizations.Where(o => o.IsDefault && o.Id != entity.Id).ToListAsync(ct).ConfigureAwait(false);
        foreach (var o in current) o.IsDefault = false;
        if (current.Count > 0) await db.SaveChangesAsync(ct).ConfigureAwait(false);
        entity.IsDefault = true;
        entity.UpdatedAtUtc = DateTimeOffset.UtcNow;
        await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
            $"Organización por defecto: {entity.Name}", entity.Name, ct: ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private static async Task<Guid> DefaultIdAsync(RackPulseDbContext db, CancellationToken ct)
        => await db.Organizations.Where(o => o.IsDefault).Select(o => (Guid?)o.Id).FirstOrDefaultAsync(ct).ConfigureAwait(false)
            ?? OrganizationDefaults.DefaultOrganizationGuid;

    private static string Plural(int n, string one, string many) => n == 1 ? $"1 {one}" : $"{n} {many}";

    private static string JoinSpanish(IReadOnlyList<string> parts) => parts.Count switch
    {
        0 => string.Empty,
        1 => parts[0],
        _ => string.Join(", ", parts.Take(parts.Count - 1)) + " y " + parts[^1],
    };
}
