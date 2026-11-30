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
/// Organizaciones sobre SQLite (P3 · ORC-229). Ola P3-0: lecturas y organización activa persistida completas; altas,
/// ediciones y borrado devuelven <see cref="CommandErrorCode.NotImplemented"/> hasta que el worker de ORC-229 (P3-A) los
/// implemente en ESTE archivo (PermissionGate con <see cref="Permission.ManageUsers"/> + ActivityRecorder).
/// </summary>
public sealed class SqliteOrganizationService : IOrganizationService
{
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

    /// <inheritdoc />
    public Task<CommandResult<OrganizationDto>> CreateOrganizationAsync(CreateOrganizationRequest request, CancellationToken ct = default)
        => Task.FromResult(CommandResult<OrganizationDto>.Fail(CommandErrorCode.NotImplemented, "Alta de organizaciones pendiente (ORC-229)."));

    /// <inheritdoc />
    public Task<CommandResult<OrganizationDto>> UpdateOrganizationAsync(OrganizationId id, UpdateOrganizationRequest request, CancellationToken ct = default)
        => Task.FromResult(CommandResult<OrganizationDto>.Fail(CommandErrorCode.NotImplemented, "Edición de organizaciones pendiente (ORC-229).", id.Value));

    /// <inheritdoc />
    public Task<CommandResult> DeleteOrganizationAsync(OrganizationId id, CancellationToken ct = default)
        => Task.FromResult(CommandResult.Fail(CommandErrorCode.NotImplemented, "Borrado de organizaciones pendiente (ORC-229).", id.Value));

    /// <inheritdoc />
    public Task<OrganizationId> GetPersistedActiveOrganizationIdAsync(CancellationToken ct = default)
        => _factory.ReadAsync(async (db, token) =>
        {
            var active = await db.AppSettings.Where(s => s.Id == AppSettingsEntity.SingletonId)
                .Select(s => s.ActiveOrganizationId).FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (active is { } id && await db.Organizations.AnyAsync(o => o.Id == id, token).ConfigureAwait(false))
                return new OrganizationId(id);
            var def = await db.Organizations.Where(o => o.IsDefault).Select(o => (Guid?)o.Id).FirstOrDefaultAsync(token).ConfigureAwait(false);
            return new OrganizationId(def ?? OrganizationDefaults.DefaultOrganizationGuid);
        }, ct);

    /// <inheritdoc />
    public Task<CommandResult> SetPersistedActiveOrganizationAsync(OrganizationId id, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token) =>
        {
            if (!await db.Organizations.AnyAsync(o => o.Id == id.Value, token).ConfigureAwait(false))
                return CommandResult.NotFound("No existe la organización.", id.Value);
            var settings = await db.AppSettings.FirstOrDefaultAsync(s => s.Id == AppSettingsEntity.SingletonId, token).ConfigureAwait(false);
            if (settings is null)
            {
                settings = new AppSettingsEntity();
                db.AppSettings.Add(settings);
            }
            if (settings.ActiveOrganizationId == id.Value) return CommandResult.Ok();
            settings.ActiveOrganizationId = id.Value;
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult.Ok();
        }, ct);

    /// <summary>Entidad → DTO.</summary>
    /// <param name="o">Entidad.</param>
    /// <param name="siteCount">Número de sitios.</param>
    /// <returns>DTO.</returns>
    internal static OrganizationDto ToDto(OrganizationEntity o, int siteCount = 0)
        => new(new OrganizationId(o.Id), o.Name, o.Slug, o.Description, o.IsDefault, o.CreatedAtUtc, o.UpdatedAtUtc, siteCount);

    // Reservado para la implementación de ORC-229 (evita el aviso de campo sin usar en la Ola P3-0).
    internal PermissionGate Gate => _gate;
}
