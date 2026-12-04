using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Tags;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary>
/// Carga en lote (una consulta por tipo de entidad, nunca una por fila) las etiquetas de la organización dada.
/// Las redes son globales: solo se ven las asignaciones de etiquetas que pertenecen a la organización activa.
/// </summary>
internal static class TagLoader
{
    private sealed record Row(Guid EntityId, Guid TagId, string Name, string ColorTokenKey, int SortOrder);

    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<TagRefDto>>> ForDevicesAsync(RackPulseDbContext db, Guid organizationId, CancellationToken ct)
    {
        var rows = await (from x in db.DeviceTags
                          join t in db.Tags on x.TagId equals t.Id
                          where t.OrganizationId == organizationId
                          select new Row(x.DeviceId, t.Id, t.Name, t.ColorTokenKey, t.SortOrder))
            .ToListAsync(ct).ConfigureAwait(false);
        return Group(rows);
    }

    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<TagRefDto>>> ForSitesAsync(RackPulseDbContext db, Guid organizationId, CancellationToken ct)
    {
        var rows = await (from x in db.SiteTags
                          join t in db.Tags on x.TagId equals t.Id
                          where t.OrganizationId == organizationId
                          select new Row(x.SiteId, t.Id, t.Name, t.ColorTokenKey, t.SortOrder))
            .ToListAsync(ct).ConfigureAwait(false);
        return Group(rows);
    }

    public static async Task<IReadOnlyDictionary<Guid, IReadOnlyList<TagRefDto>>> ForNetworksAsync(RackPulseDbContext db, Guid organizationId, CancellationToken ct)
    {
        var rows = await (from x in db.NetworkTags
                          join t in db.Tags on x.TagId equals t.Id
                          where t.OrganizationId == organizationId
                          select new Row(x.NetworkId, t.Id, t.Name, t.ColorTokenKey, t.SortOrder))
            .ToListAsync(ct).ConfigureAwait(false);
        return Group(rows);
    }

    private static IReadOnlyDictionary<Guid, IReadOnlyList<TagRefDto>> Group(List<Row> rows)
        => rows.GroupBy(r => r.EntityId).ToDictionary(
            g => g.Key,
            g => (IReadOnlyList<TagRefDto>)g.OrderBy(r => r.SortOrder).ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(r => new TagRefDto(new TagId(r.TagId), r.Name, r.ColorTokenKey)).ToArray());

    public static IReadOnlyList<TagRefDto>? Get(IReadOnlyDictionary<Guid, IReadOnlyList<TagRefDto>> map, Guid id)
        => map.TryGetValue(id, out var tags) ? tags : null;
}
