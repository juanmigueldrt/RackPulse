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
/// Organizaciones sobre SQLite (P3 · ORC-229): lecturas, organización activa persistida y CRUD completo.
/// <list type="bullet">
/// <item>Altas, ediciones y borrados exigen <see cref="Permission.ManageUsers"/> sobre
/// <see cref="ResourceScopeTarget.Organization"/> (<see cref="PermissionGate"/>) antes de abrir la unidad de trabajo.</item>
/// <item>Nombre obligatorio y único (sin distinguir mayúsculas), slug normalizado con
/// <see cref="OrganizationDefaults.Slugify"/> y único; el slug autogenerado se desambigua con <c>-2</c>, <c>-3</c>…</item>
/// <item>La organización por defecto, la activa y cualquier organización con sitios, proyectos o racks sin colocar no se
/// pueden borrar (<see cref="CommandResult"/> fallido con mensaje en español, nunca excepciones de negocio).</item>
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
    public async Task<CommandResult> DeleteOrganizationAsync(OrganizationId id, CancellationToken ct = default)
    {
        if (await _gate.CheckAsync(Permission.ManageUsers, ManageAction, ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
            return denied;

        return await CommandGuard.RunAsync(() => _factory.WriteAsync(async (db, token) =>
        {
            var entity = await db.Organizations.FirstOrDefaultAsync(o => o.Id == id.Value, token).ConfigureAwait(false);
            if (entity is null) return CommandResult.NotFound("No existe la organización.", id.Value);
            if (entity.IsDefault || entity.Id == OrganizationDefaults.DefaultOrganizationGuid)
                return CommandResult.Fail(CommandErrorCode.InvalidInput,
                    $"«{entity.Name}» es la organización por defecto y no se puede eliminar.", id.Value);

            var active = await db.AppSettings.Where(s => s.Id == AppSettingsEntity.SingletonId)
                .Select(s => s.ActiveOrganizationId).FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (active == entity.Id)
                return CommandResult.Fail(CommandErrorCode.InUse,
                    $"«{entity.Name}» es la organización activa. Activa otra organización antes de eliminarla.", id.Value);

            var sites = await db.Sites.CountAsync(s => s.OrganizationId == entity.Id, token).ConfigureAwait(false);
            var projects = await db.Projects.CountAsync(p => p.OrganizationId == entity.Id, token).ConfigureAwait(false);
            var racks = await db.Racks.CountAsync(r => r.FloorId == null && r.OrganizationId == entity.Id, token).ConfigureAwait(false);
            if (sites + projects + racks > 0)
            {
                var parts = new List<string>();
                if (sites > 0) parts.Add(Plural(sites, "local", "locales"));
                if (racks > 0) parts.Add(Plural(racks, "rack sin colocar", "racks sin colocar"));
                if (projects > 0) parts.Add(Plural(projects, "proyecto", "proyectos"));
                return CommandResult.Fail(CommandErrorCode.InUse,
                    $"No se puede eliminar «{entity.Name}»: todavía tiene {JoinSpanish(parts)}. Muévelos a otra organización antes de eliminarla.",
                    id.Value);
            }

            db.Organizations.Remove(entity);
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Settings,
                $"Organización eliminada: {entity.Name}", entity.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult.Ok();
        }, ct)).ConfigureAwait(false);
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
