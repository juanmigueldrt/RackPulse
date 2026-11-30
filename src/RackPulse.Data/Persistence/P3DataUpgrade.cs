using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts.Naming;
using RackPulse.Contracts.Organizations;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Persistence;

/// <summary>Recuento de ajustes aplicados por <see cref="P3DataUpgrade"/>.</summary>
/// <param name="OrganizationsCreated">Organizaciones por defecto creadas (0 o 1).</param>
/// <param name="DefaultFlagRepaired">Se corrigió qué organización es la por defecto.</param>
/// <param name="SitesBackfilled">Sitios reasignados a la organización por defecto.</param>
/// <param name="ProjectsBackfilled">Proyectos reasignados.</param>
/// <param name="RacksBackfilled">Racks sin colocar reasignados.</param>
/// <param name="NamingRulesSeeded">Reglas de nombres globales creadas.</param>
/// <param name="NamingRulesDeduplicated">Reglas globales duplicadas eliminadas.</param>
public sealed record P3DataUpgradeReport(
    int OrganizationsCreated,
    bool DefaultFlagRepaired,
    int SitesBackfilled,
    int ProjectsBackfilled,
    int RacksBackfilled,
    int NamingRulesSeeded,
    int NamingRulesDeduplicated)
{
    /// <summary>Total de filas tocadas.</summary>
    public int Total => OrganizationsCreated + (DefaultFlagRepaired ? 1 : 0) + SitesBackfilled + ProjectsBackfilled + RacksBackfilled
        + NamingRulesSeeded + NamingRulesDeduplicated;
}

/// <summary>
/// Ajustes de datos idempotentes que acompañan a <c>P3SchemaUpdate</c> (P3 · ORC-222 a ORC-229). Se ejecuta en cada
/// arranque tras <see cref="P1DataUpgrade"/>; en una base ya ajustada no cambia nada.
/// <list type="number">
/// <item>Organización por defecto «Acme Industrial S.L.» presente y marcada como única por defecto.</item>
/// <item>Backfill: sitios con organización inexistente, proyectos sin organización (o inexistente) y racks sin colocar
/// sin organización (o inexistente) → organización por defecto.</item>
/// <item>Reglas de nombres globales por defecto (<see cref="NamingSchemeDefaults"/>) para cada categoría que falte, y
/// deduplicado de globales repetidas (SQLite permite varias con <c>OrganizationId</c> NULL).</item>
/// </list>
/// </summary>
public static class P3DataUpgrade
{
    /// <summary>Aplica los ajustes.</summary>
    /// <param name="db">Contexto ya migrado.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Recuento.</returns>
    public static async Task<P3DataUpgradeReport> ApplyAsync(RackPulseDbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var now = DateTimeOffset.UtcNow;
        var defaultId = OrganizationDefaults.DefaultOrganizationGuid;

        // 1) Organización por defecto.
        var created = 0;
        var orgs = await db.Organizations.ToListAsync(ct).ConfigureAwait(false);
        var seed = orgs.FirstOrDefault(o => o.Id == defaultId);
        if (seed is null)
        {
            // Si otra fila ya usa el nombre/slug semilla (importación manual), se respeta y se le añade sufijo a la semilla.
            var nameTaken = orgs.Any(o => string.Equals(o.Name, OrganizationDefaults.DefaultName, StringComparison.OrdinalIgnoreCase));
            var slugTaken = orgs.Any(o => string.Equals(o.Slug, OrganizationDefaults.DefaultSlug, StringComparison.OrdinalIgnoreCase));
            seed = new OrganizationEntity
            {
                Id = defaultId,
                Name = nameTaken ? OrganizationDefaults.DefaultName + " (por defecto)" : OrganizationDefaults.DefaultName,
                Slug = slugTaken ? OrganizationDefaults.DefaultSlug + "-default" : OrganizationDefaults.DefaultSlug,
                IsDefault = !orgs.Any(o => o.IsDefault),
                CreatedAtUtc = now,
                UpdatedAtUtc = now,
            };
            db.Organizations.Add(seed);
            orgs.Add(seed);
            created = 1;
        }

        var repaired = false;
        var defaults = orgs.Where(o => o.IsDefault).ToList();
        if (defaults.Count == 0)
        {
            seed.IsDefault = true;
            seed.UpdatedAtUtc = now;
            repaired = true;
        }
        else if (defaults.Count > 1)
        {
            // No debería pasar (índice único filtrado), pero si llega por SQL manual se queda la semilla o la más antigua.
            var keep = defaults.FirstOrDefault(o => o.Id == defaultId) ?? defaults.OrderBy(o => o.CreatedAtUtc).First();
            foreach (var o in defaults.Where(o => o != keep)) o.IsDefault = false;
            repaired = true;
        }
        if (created + (repaired ? 1 : 0) > 0) await db.SaveChangesAsync(ct).ConfigureAwait(false);

        var effectiveDefault = orgs.First(o => o.IsDefault).Id;

        // 2) Backfill.
        var sites = await db.Sites.Where(s => !db.Organizations.Any(o => o.Id == s.OrganizationId)).ToListAsync(ct).ConfigureAwait(false);
        foreach (var s in sites) s.OrganizationId = effectiveDefault;

        var projects = await db.Projects.Where(p => p.OrganizationId == null || !db.Organizations.Any(o => o.Id == p.OrganizationId))
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var p in projects) p.OrganizationId = effectiveDefault;

        var racks = await db.Racks
            .Where(r => (r.FloorId == null && r.OrganizationId == null)
                        || (r.OrganizationId != null && !db.Organizations.Any(o => o.Id == r.OrganizationId)))
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var r in racks) r.OrganizationId = r.FloorId == null ? effectiveDefault : null;

        // 3) Reglas de nombres globales.
        var globals = await db.NamingSchemeRules.Where(r => r.OrganizationId == null).ToListAsync(ct).ConfigureAwait(false);
        var dedup = 0;
        foreach (var group in globals.GroupBy(r => r.Category, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            foreach (var extra in group.OrderByDescending(r => r.UpdatedAtUtc).Skip(1))
            {
                db.NamingSchemeRules.Remove(extra);
                dedup++;
            }
        }
        var present = globals.Select(r => r.Category).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var seeded = 0;
        foreach (var rule in NamingSchemeDefaults.Rules.Where(r => !present.Contains(r.Category)))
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
            seeded++;
        }

        if (sites.Count + projects.Count + racks.Count + seeded + dedup > 0) await db.SaveChangesAsync(ct).ConfigureAwait(false);
        db.ChangeTracker.Clear();
        return new P3DataUpgradeReport(created, repaired, sites.Count, projects.Count, racks.Count, seeded, dedup);
    }
}
