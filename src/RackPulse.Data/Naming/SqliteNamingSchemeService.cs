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
/// Esquema de nombres sobre SQLite (P3 · ORC-224). Ola P3-0: lectura resuelta (organización → global → defecto) y
/// generación de nombres completas; <see cref="SaveRuleAsync"/> y <see cref="ResetToDefaultsAsync"/> devuelven
/// <see cref="CommandErrorCode.NotImplemented"/> hasta que el worker de ORC-224 (P3-B) los implemente en ESTE archivo
/// (PermissionGate <see cref="Permission.EditRacks"/>, <see cref="DeviceNameFormatter.Validate"/>, ActivityRecorder).
/// </summary>
public sealed class SqliteNamingSchemeService : INamingSchemeService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly IActiveOrganizationContext? _activeOrganization;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="activeOrganization">Organización activa, o nula (= global).</param>
    /// <param name="permissions">Permisos, o nulo.</param>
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

    /// <inheritdoc />
    public Task<NamingSchemeConfigDto> GetConfigAsync(OrganizationId? organizationId = null, CancellationToken ct = default)
    {
        var org = organizationId ?? _activeOrganization?.CurrentId;
        return _factory.ReadAsync((db, token) => LoadConfigAsync(db, org, token), ct);
    }

    /// <inheritdoc />
    public Task<CommandResult<NamingSchemeRuleDto>> SaveRuleAsync(NamingSchemeRuleDto rule, CancellationToken ct = default)
        => Task.FromResult(CommandResult<NamingSchemeRuleDto>.Fail(CommandErrorCode.NotImplemented, "Guardar reglas de nombres: pendiente (ORC-224)."));

    /// <inheritdoc />
    public Task<CommandResult> ResetToDefaultsAsync(OrganizationId? organizationId = null, CancellationToken ct = default)
        => Task.FromResult(CommandResult.Fail(CommandErrorCode.NotImplemented, "Restablecer reglas de nombres: pendiente (ORC-224)."));

    /// <inheritdoc />
    public Task<CommandResult<string>> GenerateNameAsync(GenerateDeviceNameRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var org = request.OrganizationId ?? _activeOrganization?.CurrentId;
        return _factory.ReadAsync(async (db, token) =>
        {
            var config = await LoadConfigAsync(db, org, token).ConfigureAwait(false);
            var rule = config.RuleFor(request.Category);
            var context = NamingContext.Empty;
            IEnumerable<string> used;

            if (request.Category.StartsWith(NamingCategory.DevicePrefix, StringComparison.OrdinalIgnoreCase))
            {
                if (request.RackId is not { } rackId) return CommandResult<string>.Fail(CommandErrorCode.InvalidInput, "Indica el rack del equipo.");
                var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == rackId.Value, token).ConfigureAwait(false);
                if (rack is null) return CommandResult<string>.NotFound("No existe el rack.", rackId.Value);
                context = new NamingContext(Rack: DeviceNameFormatter.RackCode(rack.Name));
                used = await db.Devices.Where(d => d.RackId == rack.Id).Select(d => d.Name).ToListAsync(token).ConfigureAwait(false);
            }
            else if (request.Category.StartsWith(NamingCategory.EndpointPrefix, StringComparison.OrdinalIgnoreCase))
            {
                used = await db.Endpoints.Select(e => e.Name).ToListAsync(token).ConfigureAwait(false);
            }
            else if (string.Equals(request.Category, NamingCategory.Rack, StringComparison.OrdinalIgnoreCase))
            {
                used = await db.Racks.Select(r => r.Name).ToListAsync(token).ConfigureAwait(false);
            }
            else if (string.Equals(request.Category, NamingCategory.Outlet, StringComparison.OrdinalIgnoreCase))
            {
                used = await db.Outlets.Select(o => o.Code).ToListAsync(token).ConfigureAwait(false);
            }
            else
            {
                used = Array.Empty<string>();
            }

            return CommandResult.Ok(DeviceNameFormatter.NextAvailable(rule, context, used));
        }, ct);
    }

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

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    // Reservado para la implementación de ORC-224.
    internal PermissionGate Gate => _gate;
}
