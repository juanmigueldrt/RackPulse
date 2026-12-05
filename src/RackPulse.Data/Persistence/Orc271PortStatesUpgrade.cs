using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Services;

namespace RackPulse.Data.Persistence;

/// <summary>
/// ORC-271 · recalculado único del estado documentado de los puertos. Se ejecuta en el arranque, una sola vez
/// (marca <see cref="MarkerId"/> en <c>SeedHistory</c>, sin cambios de esquema):
/// <list type="number">
/// <item>Los puertos <see cref="PortLinkState.Down"/> forzados a mano cuya cadena calculada daría Up conservan la intención
/// del técnico: su cable (latiguillo, o cableado estructurado si no hay) pasa a <see cref="ConnectionStatus.Faulty"/> y se
/// registra una línea en Actividad.</item>
/// <item>Se recalculan todos los puertos no deshabilitados con <see cref="PortStateSynchronizer"/>.</item>
/// </list>
/// Idempotente y segura con base vacía, recién sembrada o con datos.
/// </summary>
public static class Orc271PortStatesUpgrade
{
    /// <summary>Marca en <c>SeedHistory</c> que indica que el recalculado ya se aplicó.</summary>
    public const string MarkerId = "Orc271PortStatesRecomputed";

    /// <summary>Texto de Actividad por cada enlace forzado a caído migrado.</summary>
    public const string MigrationMessage = "Migración ORC-271: enlace forzado a caído ⇒ cable marcado como averiado";

    /// <summary>Aplica el recalculado si no se había aplicado.</summary>
    /// <param name="db">Contexto ya migrado.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si se ejecutó en esta llamada.</returns>
    public static async Task<bool> ApplyAsync(RackPulseDbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        if (await db.SeedHistory.AnyAsync(s => s.Id == MarkerId, ct).ConfigureAwait(false)) return false;

        await using var tx = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var ports = await db.Ports.AsNoTracking()
            .Where(p => p.State != PortLinkState.Disabled)
            .Select(p => new { p.Id, p.State }).ToListAsync(ct).ConfigureAwait(false);
        if (ports.Count > 0)
        {
            var (_, computed) = await PortStateSynchronizer.ComputeAsync(db, ports.Select(p => p.Id), [], ct).ConfigureAwait(false);
            var forcedDown = ports.Where(p => p.State == PortLinkState.Down && computed.TryGetValue(p.Id, out var c) && c == PortLinkState.Up)
                .Select(p => p.Id).ToList();
            await MarkForcedDownCablesAsync(db, forcedDown, ct).ConfigureAwait(false);
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            await PortStateSynchronizer.RecomputeAsync(db, ports.Select(p => p.Id), [], ct).ConfigureAwait(false);
        }

        db.SeedHistory.Add(new SeedHistoryEntity { Id = MarkerId, AppliedAt = DateTimeOffset.UtcNow });
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
        db.ChangeTracker.Clear();
        return true;
    }

    private static async Task MarkForcedDownCablesAsync(RackPulseDbContext db, List<Guid> forcedDown, CancellationToken ct)
    {
        if (forcedDown.Count == 0) return;
        var ids = forcedDown.Select(x => (Guid?)x).ToList();
        var cables = await db.Connections
            .Where(c => c.Status == ConnectionStatus.Active && (ids.Contains(c.FromPortId) || ids.Contains(c.ToPortId)))
            .ToListAsync(ct).ConfigureAwait(false);
        var names = await db.Ports.AsNoTracking().Where(p => forcedDown.Contains(p.Id))
            .Select(p => new { p.Id, p.Number, Device = p.Device!.Name }).ToDictionaryAsync(p => p.Id, ct).ConfigureAwait(false);
        foreach (var portId in forcedDown)
        {
            var cable = cables.FirstOrDefault(c => c.Kind == ConnectionKind.PatchCable && (c.FromPortId == portId || c.ToPortId == portId))
                ?? cables.FirstOrDefault(c => c.FromPortId == portId);
            if (cable is null) continue;
            cable.Status = ConnectionStatus.Faulty;
            var target = names.TryGetValue(portId, out var n) ? $"{n.Device} p{n.Number}" : null;
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Cable, MigrationMessage, target, "Sistema", ct).ConfigureAwait(false);
        }
    }
}
