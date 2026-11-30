using System.Text;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Naming;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Core.Naming;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Naming;

/// <summary>
/// Esquema de nombres sobre SQLite (P3 · ORC-224).
/// <list type="bullet">
/// <item>Lectura resuelta por categoría: regla de la organización (activa o indicada) → regla global semilla →
/// <see cref="NamingSchemeDefaults"/>.</item>
/// <item>Guardar / restablecer: <see cref="PermissionGate"/> (<see cref="Permission.EditRacks"/>), validación
/// (<see cref="DeviceNameFormatter.Validate"/> + longitudes/caracteres seguros y tokens conocidos) y
/// <see cref="ActivityRecorder"/> en la misma unidad de trabajo.</item>
/// <item>Generación: primer nombre libre con <see cref="DeviceNameFormatter.NextAvailable"/> frente a los nombres ya
/// usados en el ámbito de unicidad real (equipos: su rack; equipos finales, racks y rosetas: global, igual que las
/// comprobaciones de alta de <c>SqliteInfrastructureCommandService</c>).</item>
/// </list>
/// </summary>
public sealed class SqliteNamingSchemeService : INamingSchemeService
{
    /// <summary>Destino que se anota en la Actividad.</summary>
    public const string ActivityTarget = "Esquema de nombres";

    /// <summary>Longitud máxima del nombre visible de una regla.</summary>
    public const int MaxDisplayNameLength = 64;

    /// <summary>Longitud máxima de la clave de categoría (columna <c>Category</c>).</summary>
    public const int MaxCategoryLength = 64;

    /// <summary>Longitud máxima de un código de contexto ({room}, {floor}, {site}).</summary>
    public const int MaxContextCodeLength = 12;

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly IActiveOrganizationContext? _activeOrganization;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="activeOrganization">Organización activa, o nula (= reglas globales).</param>
    /// <param name="permissions">Permisos, o nulo (= sin restricciones).</param>
    /// <param name="session">Sesión, o nula.</param>
    public SqliteNamingSchemeService(
        IDbContextFactory<RackPulseDbContext> factory,
        IActiveOrganizationContext? activeOrganization = null,
        IPermissionService? permissions = null,
        ICurrentUserService? session = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _activeOrganization = activeOrganization;
        _gate = new PermissionGate(permissions, session);
    }

    // ───────────────────────────── Lectura ─────────────────────────────

    /// <inheritdoc />
    public Task<NamingSchemeConfigDto> GetConfigAsync(OrganizationId? organizationId = null, CancellationToken ct = default)
    {
        var org = organizationId ?? ActiveOrganizationOrNull();
        return _factory.ReadAsync((db, token) => LoadConfigAsync(db, org, token), ct);
    }

    // ───────────────────────────── Escritura ─────────────────────────────

    /// <inheritdoc />
    public Task<CommandResult<NamingSchemeRuleDto>> SaveRuleAsync(NamingSchemeRuleDto rule, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(rule);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<NamingSchemeRuleDto>(Permission.EditRacks, "cambiar el esquema de nombres", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;

            var normalized = Normalize(rule);
            if (ValidateRule(normalized) is { } error) return CommandGuard.Invalid<NamingSchemeRuleDto>(error);

            return await _factory.WriteAsync(async (db, token) =>
            {
                if (normalized.OrganizationId is { } org && !await db.Organizations.AnyAsync(o => o.Id == org.Value, token).ConfigureAwait(false))
                    return CommandResult<NamingSchemeRuleDto>.NotFound("La organización indicada no existe.", org.Value);

                var (entity, changed) = await UpsertAsync(db, normalized, token).ConfigureAwait(false);
                if (changed)
                {
                    var sample = DeviceNameFormatter.Format(normalized, SampleContext, Math.Max(0, normalized.StartIndex));
                    await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                        $"Regla de nombres «{normalized.DisplayName}» guardada ({ScopeText(normalized.OrganizationId)}; ej. {sample})",
                        ActivityTarget, ct: token).ConfigureAwait(false);
                    await db.SaveChangesAsync(token).ConfigureAwait(false);
                }
                return CommandResult<NamingSchemeRuleDto>.Ok(ToDto(entity));
            }, ct).ConfigureAwait(false);
        });
    }

    /// <summary>
    /// Guarda en bloque (una transacción y una entrada de Actividad) todas las reglas de una configuración. Si alguna regla
    /// no es válida no se guarda ninguna. Las reglas se guardan en el ámbito de <see cref="NamingSchemeConfigDto.OrganizationId"/>
    /// (nulo = globales), sea cual sea el <see cref="NamingSchemeRuleDto.OrganizationId"/> con el que se leyeron.
    /// </summary>
    /// <param name="config">Configuración editada.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La configuración resuelta tras guardar.</returns>
    public Task<CommandResult<NamingSchemeConfigDto>> SaveConfigAsync(NamingSchemeConfigDto config, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        return CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync<NamingSchemeConfigDto>(Permission.EditRacks, "cambiar el esquema de nombres", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;

            var rules = config.Rules.Select(r => Normalize(r with { OrganizationId = config.OrganizationId })).ToList();
            foreach (var rule in rules)
            {
                if (ValidateRule(rule) is { } error)
                    return CommandGuard.Invalid<NamingSchemeConfigDto>($"{rule.DisplayName}: {error}");
            }
            var duplicated = rules.GroupBy(r => r.Category, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
            if (duplicated is not null)
                return CommandGuard.Invalid<NamingSchemeConfigDto>($"La categoría «{duplicated.Key}» aparece repetida.");

            return await _factory.WriteAsync(async (db, token) =>
            {
                if (config.OrganizationId is { } org && !await db.Organizations.AnyAsync(o => o.Id == org.Value, token).ConfigureAwait(false))
                    return CommandResult<NamingSchemeConfigDto>.NotFound("La organización indicada no existe.", org.Value);

                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var changes = 0;
                foreach (var rule in rules)
                {
                    var (_, changed) = await UpsertAsync(db, rule, token).ConfigureAwait(false);
                    if (changed) changes++;
                }
                if (changes > 0)
                {
                    await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Settings,
                        $"Esquema de nombres guardado: {changes} regla(s) ({ScopeText(config.OrganizationId)})",
                        ActivityTarget, ct: token).ConfigureAwait(false);
                    await db.SaveChangesAsync(token).ConfigureAwait(false);
                }
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<NamingSchemeConfigDto>.Ok(await LoadConfigAsync(db, config.OrganizationId, token).ConfigureAwait(false));
            }, ct).ConfigureAwait(false);
        });
    }

    /// <inheritdoc />
    public Task<CommandResult> ResetToDefaultsAsync(OrganizationId? organizationId = null, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            if (await _gate.CheckAsync(Permission.EditRacks, "restablecer el esquema de nombres", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } denied)
                return denied;

            return await _factory.WriteAsync(async (db, token) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                int removed;
                if (organizationId is { } org)
                {
                    // Organización: se borran sus reglas propias; vuelve a heredar las globales.
                    removed = await db.NamingSchemeRules.Where(r => r.OrganizationId == org.Value).ExecuteDeleteAsync(token).ConfigureAwait(false);
                }
                else
                {
                    // Global: las 14 reglas semilla vuelven a sus valores por defecto (y se quitan las categorías extra).
                    removed = await db.NamingSchemeRules.Where(r => r.OrganizationId == null).ExecuteDeleteAsync(token).ConfigureAwait(false);
                    var now = DateTimeOffset.UtcNow;
                    foreach (var rule in NamingSchemeDefaults.Rules)
                    {
                        db.NamingSchemeRules.Add(new NamingSchemeRuleEntity
                        {
                            Id = Guid.NewGuid(),
                            OrganizationId = null,
                            Category = rule.Category,
                            DisplayName = rule.DisplayName,
                            Prefix = rule.Prefix,
                            Separator = rule.Separator,
                            ZeroPadding = rule.ZeroPadding,
                            StartIndex = rule.StartIndex,
                            Pattern = rule.Pattern,
                            SortOrder = rule.SortOrder,
                            UpdatedAtUtc = now,
                        });
                    }
                }

                await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Settings,
                    organizationId is null
                        ? "Esquema de nombres global restablecido a los valores por defecto"
                        : $"Esquema de nombres de la organización restablecido ({removed} regla(s) propia(s) eliminada(s); hereda las globales)",
                    ActivityTarget, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult.Ok();
            }, ct).ConfigureAwait(false);
        });

    // ───────────────────────────── Generación ─────────────────────────────

    /// <inheritdoc />
    public Task<CommandResult<string>> GenerateNameAsync(GenerateDeviceNameRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Category))
            return Task.FromResult(CommandResult<string>.Fail(CommandErrorCode.InvalidInput, "Indica la categoría del nombre."));
        var org = request.OrganizationId ?? ActiveOrganizationOrNull();
        return CommandGuard.RunAsync(() => _factory.ReadAsync(async (db, token) =>
        {
            var config = await LoadConfigAsync(db, org, token).ConfigureAwait(false);
            var rule = config.RuleFor(request.Category);
            var (context, failure) = await BuildContextAsync(db, request, token).ConfigureAwait(false);
            if (failure is not null) return failure;

            var used = await UsedNamesAsync(db, request, token).ConfigureAwait(false);
            return CommandResult.Ok(DeviceNameFormatter.NextAvailable(rule, context, used));
        }, ct));
    }

    /// <summary>Contexto de sustitución ({rack}, {room}, {floor}, {site}) a partir de los Ids de la petición.</summary>
    private static async Task<(NamingContext Context, CommandResult<string>? Failure)> BuildContextAsync(
        RackPulseDbContext db, GenerateDeviceNameRequest request, CancellationToken ct)
    {
        string? rackCode = null, roomCode = null, floorCode = null, siteCode = null;
        Guid? floorGuid = request.FloorId?.Value;

        if (request.RackId is { } rackId)
        {
            var rack = await db.Racks.AsNoTracking().Where(r => r.Id == rackId.Value)
                .Select(r => new { r.Name, r.FloorId }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (rack is null) return (NamingContext.Empty, CommandResult<string>.NotFound("No existe el rack.", rackId.Value));
            rackCode = DeviceNameFormatter.RackCode(rack.Name);
            floorGuid ??= rack.FloorId;
        }
        else if (IsDevice(request.Category))
        {
            return (NamingContext.Empty, CommandResult<string>.Fail(CommandErrorCode.InvalidInput, "Indica el rack del equipo."));
        }

        if (request.RoomId is { } roomId)
        {
            var room = await db.Rooms.AsNoTracking().Where(r => r.Id == roomId.Value)
                .Select(r => new { r.Name, r.FloorId }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (room is not null)
            {
                roomCode = ContextCode(room.Name);
                floorGuid ??= room.FloorId;
            }
        }

        if (floorGuid is { } fid)
        {
            var floor = await db.Floors.AsNoTracking().Where(f => f.Id == fid)
                .Select(f => new { f.Name, SiteName = f.Site!.Name }).FirstOrDefaultAsync(ct).ConfigureAwait(false);
            if (floor is not null)
            {
                floorCode = ContextCode(floor.Name);
                siteCode = ContextCode(floor.SiteName);
            }
        }

        return (new NamingContext(rackCode, roomCode, floorCode, siteCode), null);
    }

    /// <summary>
    /// Nombres ya usados en el ámbito de unicidad real de la categoría: equipos de rack → su rack
    /// (<c>CreateDeviceAsync</c>/validación de colocación); equipos finales, racks y rosetas → toda la base
    /// (las altas rechazan duplicados globales).
    /// </summary>
    private static async Task<HashSet<string>> UsedNamesAsync(RackPulseDbContext db, GenerateDeviceNameRequest request, CancellationToken ct)
    {
        List<string> names;
        if (IsDevice(request.Category))
        {
            var rackGuid = request.RackId!.Value.Value;
            names = await db.Devices.AsNoTracking().Where(d => d.RackId == rackGuid).Select(d => d.Name).ToListAsync(ct).ConfigureAwait(false);
        }
        else if (request.Category.StartsWith(NamingCategory.EndpointPrefix, StringComparison.OrdinalIgnoreCase))
        {
            names = await db.Endpoints.AsNoTracking().Select(e => e.Name).ToListAsync(ct).ConfigureAwait(false);
        }
        else if (Same(request.Category, NamingCategory.Rack))
        {
            names = await db.Racks.AsNoTracking().Select(r => r.Name).ToListAsync(ct).ConfigureAwait(false);
        }
        else if (Same(request.Category, NamingCategory.Outlet))
        {
            names = await db.Outlets.AsNoTracking().Select(o => o.Code).ToListAsync(ct).ConfigureAwait(false);
        }
        else
        {
            names = new List<string>();
        }
        return new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
    }

    // ───────────────────────────── Configuración ─────────────────────────────

    /// <summary>Resuelve la configuración: regla de la organización → regla global → defecto, por categoría.</summary>
    /// <param name="db">Contexto.</param>
    /// <param name="organizationId">Organización, o nula.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Configuración.</returns>
    internal static async Task<NamingSchemeConfigDto> LoadConfigAsync(RackPulseDbContext db, OrganizationId? organizationId, CancellationToken ct)
    {
        var orgGuid = organizationId?.Value;
        var stored = await db.NamingSchemeRules.AsNoTracking()
            .Where(r => r.OrganizationId == null || (orgGuid != null && r.OrganizationId == orgGuid))
            .ToListAsync(ct).ConfigureAwait(false);

        var categories = NamingSchemeDefaults.Rules.Select(r => r.Category)
            .Concat(stored.Select(r => r.Category))
            .Distinct(StringComparer.OrdinalIgnoreCase);

        var rules = new List<NamingSchemeRuleDto>();
        foreach (var category in categories)
        {
            var own = orgGuid is null ? null : stored.FirstOrDefault(r => r.OrganizationId == orgGuid && Same(r.Category, category));
            var global = stored.FirstOrDefault(r => r.OrganizationId == null && Same(r.Category, category));
            rules.Add((own ?? global) is { } e ? ToDto(e) : NamingSchemeDefaults.RuleFor(category));
        }
        return new NamingSchemeConfigDto(organizationId, rules.OrderBy(r => r.SortOrder).ThenBy(r => r.Category, StringComparer.Ordinal).ToList());
    }

    /// <summary>Entidad → DTO.</summary>
    /// <param name="e">Entidad.</param>
    /// <returns>DTO.</returns>
    internal static NamingSchemeRuleDto ToDto(NamingSchemeRuleEntity e) => new(
        new NamingSchemeRuleId(e.Id),
        e.OrganizationId is { } org ? new OrganizationId(org) : null,
        e.Category,
        e.DisplayName,
        e.Prefix,
        e.Separator,
        e.ZeroPadding,
        e.StartIndex,
        e.Pattern,
        e.SortOrder);

    // ───────────────────────────── Validación ─────────────────────────────

    /// <summary>
    /// Valida una regla ya normalizada: <see cref="DeviceNameFormatter.Validate"/> más categoría y nombre visible
    /// acotados, prefijo/separador sin espacios ni caracteres de control, y patrón con tokens conocidos.
    /// </summary>
    /// <param name="rule">Regla.</param>
    /// <returns>Mensaje de error, o nulo si es válida.</returns>
    public static string? ValidateRule(NamingSchemeRuleDto rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        if (DeviceNameFormatter.Validate(rule) is { } error) return error;
        if (rule.Category.Length > MaxCategoryLength) return $"La categoría no puede superar {MaxCategoryLength} caracteres.";
        if (string.IsNullOrWhiteSpace(rule.DisplayName)) return "El nombre visible es obligatorio.";
        if (rule.DisplayName.Length > MaxDisplayNameLength) return $"El nombre visible no puede superar {MaxDisplayNameLength} caracteres.";
        if (!IsSafeNamePart(rule.Prefix, allowEmpty: true)) return "El prefijo solo admite letras, números y . _ - / # (sin espacios).";
        if (!IsSafeNamePart(rule.Separator, allowEmpty: true)) return "El separador solo admite . _ - / # o letras y números (sin espacios).";
        if (rule.Pattern is { } pattern)
        {
            if (pattern.Any(char.IsControl)) return "El patrón no admite caracteres de control.";
            if (UnknownToken(pattern) is { } token) return $"El patrón contiene un token desconocido: {token}. Admitidos: {string.Join(" ", DeviceNameFormatter.Tokens)}.";
        }
        var sample = DeviceNameFormatter.Format(rule, SampleContext, Math.Max(0, rule.StartIndex));
        if (sample.Length == 0) return "La regla genera nombres vacíos.";
        if (sample.Length > 64) return "La regla genera nombres demasiado largos (máximo 64 caracteres).";
        return null;
    }

    /// <summary>Recorta espacios, deja el separador intacto salvo espacios y convierte un patrón vacío en nulo.</summary>
    /// <param name="rule">Regla.</param>
    /// <returns>Regla normalizada.</returns>
    public static NamingSchemeRuleDto Normalize(NamingSchemeRuleDto rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var category = (rule.Category ?? string.Empty).Trim();
        var display = string.IsNullOrWhiteSpace(rule.DisplayName) ? NamingSchemeDefaults.RuleFor(category).DisplayName : rule.DisplayName.Trim();
        return rule with
        {
            Category = category,
            DisplayName = display,
            Prefix = (rule.Prefix ?? string.Empty).Trim(),
            Separator = (rule.Separator ?? string.Empty).Trim(),
            Pattern = string.IsNullOrWhiteSpace(rule.Pattern) ? null : rule.Pattern.Trim(),
        };
    }

    /// <summary>Código compacto de contexto para {room}/{floor}/{site}: letras y números en mayúsculas, sin espacios.</summary>
    /// <param name="name">Nombre.</param>
    /// <returns>Código (máx. <see cref="MaxContextCodeLength"/>), o nulo si queda vacío.</returns>
    public static string? ContextCode(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var normalized = name.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            if (char.IsLetterOrDigit(c) && c < 128) sb.Append(char.ToUpperInvariant(c));
            else if (c == '-' || c == '_') sb.Append(c);
        }
        var code = sb.ToString().Trim('-', '_');
        if (code.Length == 0) return null;
        return code.Length > MaxContextCodeLength ? code[..MaxContextCodeLength] : code;
    }

    /// <summary>Contexto de ejemplo para vistas previas y validación («SW-CPD-01»).</summary>
    public static NamingContext SampleContext { get; } = new("CPD", "SALA1", "P1", "SEDE");

    private static bool IsSafeNamePart(string? value, bool allowEmpty)
    {
        if (string.IsNullOrEmpty(value)) return allowEmpty;
        return value.All(c => (char.IsLetterOrDigit(c) && !char.IsControl(c)) || c is '-' or '_' or '.' or '/' or '#');
    }

    private static string? UnknownToken(string pattern)
    {
        var i = 0;
        while ((i = pattern.IndexOf('{', i)) >= 0)
        {
            var end = pattern.IndexOf('}', i);
            if (end < 0) return pattern[i..];
            var token = pattern.Substring(i, end - i + 1);
            if (!DeviceNameFormatter.Tokens.Contains(token, StringComparer.Ordinal)) return token;
            i = end + 1;
        }
        return null;
    }

    /// <summary>Alta o edición (sin guardar) de la regla de (organización, categoría); el llamador hace <c>SaveChangesAsync</c>.</summary>
    private static async Task<(NamingSchemeRuleEntity Entity, bool Changed)> UpsertAsync(RackPulseDbContext db, NamingSchemeRuleDto rule, CancellationToken ct)
    {
        var orgGuid = rule.OrganizationId?.Value;
        var category = rule.Category;
        var entity = await db.NamingSchemeRules
            .FirstOrDefaultAsync(r => r.OrganizationId == orgGuid && r.Category.ToLower() == category.ToLower(), ct).ConfigureAwait(false);
        if (entity is null)
        {
            // Regla propia de la organización nueva: hereda el orden de la global/defecto.
            entity = new NamingSchemeRuleEntity
            {
                Id = Guid.NewGuid(),
                OrganizationId = orgGuid,
                Category = NamingSchemeDefaults.Rules.FirstOrDefault(r => Same(r.Category, category))?.Category ?? category,
                SortOrder = rule.SortOrder,
            };
            db.NamingSchemeRules.Add(entity);
        }
        else if (entity.DisplayName == rule.DisplayName && entity.Prefix == rule.Prefix && entity.Separator == rule.Separator
                 && entity.ZeroPadding == rule.ZeroPadding && entity.StartIndex == rule.StartIndex && entity.Pattern == rule.Pattern)
        {
            return (entity, false);
        }

        entity.DisplayName = rule.DisplayName;
        entity.Prefix = rule.Prefix;
        entity.Separator = rule.Separator;
        entity.ZeroPadding = rule.ZeroPadding;
        entity.StartIndex = rule.StartIndex;
        entity.Pattern = rule.Pattern;
        entity.UpdatedAtUtc = DateTimeOffset.UtcNow;
        return (entity, true);
    }

    private OrganizationId? ActiveOrganizationOrNull()
    {
        try
        {
            return _activeOrganization?.CurrentId;
        }
        catch (Exception)
        {
            // Contexto de organización no disponible: reglas globales.
            return null;
        }
    }

    private static string ScopeText(OrganizationId? organizationId) => organizationId is null ? "global" : "organización";

    private static bool IsDevice(string category) => category.StartsWith(NamingCategory.DevicePrefix, StringComparison.OrdinalIgnoreCase);

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    /// <summary>Puerta de permisos (tests).</summary>
    internal PermissionGate Gate => _gate;
}

/// <summary>
/// Nombres automáticos para los servicios de comandos (P3 · ORC-224). Sustituye a los prefijos fijos
/// (<c>SqliteRackLayoutEditService.CodePrefix</c>): usa <see cref="INamingSchemeService.GenerateNameAsync"/> y, si no hay
/// servicio o el nombre propuesto choca con el conjunto local, <see cref="DeviceNameFormatter.NextAvailable"/> con la regla
/// configurada o, en último término, con <see cref="NamingSchemeDefaults"/> (mismo resultado histórico «SW-CPD-01»).
/// </summary>
internal static class AutoDeviceNaming
{
    /// <summary>Siguiente nombre libre de un equipo de rack.</summary>
    /// <param name="naming">Servicio de nombres, o nulo.</param>
    /// <param name="rackId">Rack.</param>
    /// <param name="rackName">Nombre del rack.</param>
    /// <param name="kind">Tipo de equipo.</param>
    /// <param name="existing">Nombres ya usados en el rack.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Nombre libre.</returns>
    public static async Task<string> NextDeviceNameAsync(
        INamingSchemeService? naming, Guid rackId, string rackName, DeviceKind kind, IEnumerable<string> existing, CancellationToken ct)
    {
        var category = NamingCategory.ForDevice(kind);
        var used = new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);
        var context = new NamingContext(Rack: DeviceNameFormatter.RackCode(rackName));
        if (naming is not null)
        {
            try
            {
                var generated = await naming.GenerateNameAsync(new GenerateDeviceNameRequest(category, RackId: new RackId(rackId)), ct).ConfigureAwait(false);
                if (generated.Succeeded && !string.IsNullOrWhiteSpace(generated.Value) && !used.Contains(generated.Value))
                    return generated.Value;

                var config = await naming.GetConfigAsync(null, ct).ConfigureAwait(false);
                return DeviceNameFormatter.NextAvailable(config.RuleFor(category), context, used);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                System.Diagnostics.Debug.WriteLine($"AutoDeviceNaming: esquema no disponible, se usan los prefijos por defecto: {ex.Message}");
            }
        }
        return DeviceNameFormatter.NextAvailable(NamingSchemeDefaults.RuleFor(category), context, used);
    }
}
