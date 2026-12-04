using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Data.Commands;
using RackPulse.Contracts.Discovery;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Snmp;

/// <summary>
/// Persistencia de perfiles SNMP. La community solo existe en claro dentro de <see cref="SaveAsync"/> (entrada) y de
/// <see cref="ReadCommunity"/> (uso inmediato por el cliente); en la base va cifrada y los DTO nunca la llevan.
/// </summary>
internal sealed class SnmpProfileStore
{
    private readonly ISecretProtector _protector;

    public SnmpProfileStore(ISecretProtector protector) => _protector = protector ?? throw new ArgumentNullException(nameof(protector));

    public static SnmpProfileDto ToDto(SnmpProfileEntity p, int deviceCount)
        => new(new SnmpProfileId(p.Id), p.Name, p.Version == 1 ? SnmpProfileVersion.V1 : SnmpProfileVersion.V2c, p.Port, p.TimeoutMs, p.Retries,
            !string.IsNullOrEmpty(p.CommunityProtected), deviceCount);

    public async Task<IReadOnlyList<SnmpProfileDto>> ListAsync(RackPulseDbContext db, Guid organizationId, CancellationToken ct)
    {
        var rows = await db.SnmpProfiles.Where(p => p.OrganizationId == organizationId).ToListAsync(ct).ConfigureAwait(false);
        var counts = await db.Devices.Where(d => d.SnmpProfileId != null).GroupBy(d => d.SnmpProfileId!.Value)
            .Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N, ct).ConfigureAwait(false);
        return rows.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).Select(p => ToDto(p, counts.GetValueOrDefault(p.Id))).ToArray();
    }

    /// <summary>Valida y guarda; devuelve el fallo o el perfil guardado.</summary>
    public async Task<CommandResult<SnmpProfileDto>> SaveAsync(RackPulseDbContext db, Guid organizationId, SnmpProfileDraft draft, CancellationToken ct)
    {
        var name = CommandGuard.Clean(draft.Name);
        if (name is null) return CommandGuard.Required<SnmpProfileDto>("El nombre");
        if (name.Length > 100) return CommandGuard.Invalid<SnmpProfileDto>("El nombre no puede superar 100 caracteres.");
        if (draft.Port is < 1 or > 65535) return CommandGuard.Invalid<SnmpProfileDto>("El puerto debe estar entre 1 y 65535.");
        if (draft.TimeoutMs is < 200 or > 30_000) return CommandGuard.Invalid<SnmpProfileDto>("La espera debe estar entre 200 y 30000 ms.");
        if (draft.Retries is < 0 or > 5) return CommandGuard.Invalid<SnmpProfileDto>("Los reintentos deben estar entre 0 y 5.");
        if (draft.Version is not (SnmpProfileVersion.V1 or SnmpProfileVersion.V2c)) return CommandGuard.Invalid<SnmpProfileDto>("Solo SNMP v1 y v2c están soportados.");
        var community = draft.Community;
        if (community is { Length: > 255 }) return CommandGuard.Invalid<SnmpProfileDto>("La community no puede superar 255 caracteres.");

        var lowered = name.ToLowerInvariant();
        var dup = await db.SnmpProfiles.Where(p => p.OrganizationId == organizationId && p.Name.ToLower() == lowered).Select(p => p.Id).ToListAsync(ct).ConfigureAwait(false);
        if (dup.Any(id => draft.Id is null || id != draft.Id.Value.Value))
            return CommandGuard.Conflict<SnmpProfileDto>("Ya existe un perfil SNMP con ese nombre.");

        SnmpProfileEntity entity;
        var created = draft.Id is null;
        if (created)
        {
            if (string.IsNullOrEmpty(community)) return CommandGuard.Required<SnmpProfileDto>("La community");
            entity = new SnmpProfileEntity { Id = Guid.NewGuid(), OrganizationId = organizationId };
            db.SnmpProfiles.Add(entity);
        }
        else
        {
            var found = await db.SnmpProfiles.FirstOrDefaultAsync(p => p.Id == draft.Id!.Value.Value && p.OrganizationId == organizationId, ct).ConfigureAwait(false);
            if (found is null) return CommandResult<SnmpProfileDto>.NotFound("El perfil SNMP no existe.", draft.Id!.Value.Value);
            entity = found;
        }
        entity.Name = name;
        entity.Version = (int)draft.Version;
        entity.Port = draft.Port;
        entity.TimeoutMs = draft.TimeoutMs;
        entity.Retries = draft.Retries;
        if (!string.IsNullOrEmpty(community)) entity.CommunityProtected = _protector.Protect(community);

        await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Network,
            created ? $"Perfil SNMP creado: {name} (v{entity.Version})" : $"Perfil SNMP editado: {name}", name, ct: ct).ConfigureAwait(false);
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        var devices = await db.Devices.CountAsync(d => d.SnmpProfileId == entity.Id, ct).ConfigureAwait(false);
        return CommandResult<SnmpProfileDto>.Ok(ToDto(entity, devices));
    }

    /// <summary>Community en claro para uso inmediato; el llamador no debe registrarla ni guardarla.</summary>
    public string ReadCommunity(SnmpProfileEntity profile) => _protector.Unprotect(profile.CommunityProtected);
}
