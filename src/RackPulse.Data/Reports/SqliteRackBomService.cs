using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Security;
using RackPulse.Core.Export;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Reports;

/// <summary>
/// Lista de materiales (BOM) por rack sobre SQLite (P2 · ORC-214). Solo lectura: rack + local/planta/sala, equipos con
/// sus puertos de ambas caras y las conexiones físicas que tocan esos puertos, en cuatro consultas planas sin N+1.
/// </summary>
/// <remarks>
/// Criterios de recuento:
/// <list type="bullet">
/// <item>Puerto usado: aparece como extremo (<c>FromPortId</c>/<c>ToPortId</c>) de alguna conexión.</item>
/// <item>Latiguillo: conexión <see cref="ConnectionKind.PatchCable"/> con al menos un extremo en el rack (se cuenta una vez).</item>
/// <item>Cableado estructurado: conexión <see cref="ConnectionKind.StructuredCabling"/> cuyo puerto de origen está en el rack.</item>
/// </list>
/// Las conexiones <see cref="ConnectionKind.UserDrop"/> (roseta → equipo final) no tocan puertos de rack y no entran en la BOM.
/// </remarks>
public sealed class SqliteRackBomService : IRackBomService
{
    private const string LocationSeparator = " › ";

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly IPermissionService? _permissions;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos SQLite.</param>
    /// <param name="permissions">Permisos (opcional: sin él no se filtra por ámbito).</param>
    public SqliteRackBomService(IDbContextFactory<RackPulseDbContext> factory, IPermissionService? permissions = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _permissions = permissions;
    }

    /// <inheritdoc />
    public async Task<RackBomDto?> BuildRackBomAsync(RackId rackId, CancellationToken ct = default)
    {
        if (rackId.Value == Guid.Empty) return null;
        if (_permissions is not null
            && !await _permissions.CanAsync(Permission.View, ResourceScopeTarget.Of(rackId), ct).ConfigureAwait(false))
        {
            return null;
        }

        var now = DateTimeOffset.Now;
        return await _factory.ReadAsync((db, token) => LoadAsync(db, rackId.Value, now, token), ct).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CsvExportResult?> ExportRackBomCsvAsync(RackId rackId, CancellationToken ct = default)
    {
        var bom = await BuildRackBomAsync(rackId, ct).ConfigureAwait(false);
        return bom is null ? null : ToCsv(bom);
    }

    /// <summary>Serializa una BOM con <see cref="CsvDocumentBuilder"/> (UTF-8 con BOM, <c>;</c>) y nombre <c>BOM_{rack}_{fecha}.csv</c>.</summary>
    /// <param name="bom">BOM.</param>
    /// <returns>El CSV.</returns>
    internal static CsvExportResult ToCsv(RackBomDto bom)
    {
        var csv = CsvDocumentBuilder.Build(
            "bom-" + bom.RackName,
            RackBomCsvLayout.Headers,
            RackBomCsvLayout.BuildRows(bom),
            CsvExportOptions.Default,
            bom.GeneratedAt);
        return csv with { SuggestedFileName = RackBomCsvLayout.SuggestFileName(bom.RackName, bom.GeneratedAt) };
    }

    private static async Task<RackBomDto?> LoadAsync(RackPulseDbContext db, Guid rackId, DateTimeOffset now, CancellationToken ct)
    {
        var rack = await db.Racks.FirstOrDefaultAsync(r => r.Id == rackId, ct).ConfigureAwait(false);
        if (rack is null) return null;

        var location = await ResolveLocationAsync(db, rack, ct).ConfigureAwait(false);

        var devices = await db.Devices
            .Where(d => d.RackId == rackId)
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var ports = await db.Ports
            .Where(p => p.Device!.RackId == rackId)
            .Select(p => new { p.Id, p.Medium })
            .ToListAsync(ct)
            .ConfigureAwait(false);
        var portIds = ports.Select(p => p.Id).ToList();
        var connections = portIds.Count == 0
            ? new List<ConnectionRow>()
            : await db.Connections
                .Where(c => (c.FromPortId != null && portIds.Contains(c.FromPortId.Value))
                    || (c.ToPortId != null && portIds.Contains(c.ToPortId.Value)))
                .Select(c => new ConnectionRow(c.Id, c.Kind, c.FromPortId, c.ToPortId, c.Category))
                .ToListAsync(ct)
                .ConfigureAwait(false);

        var groups = BuildGroups(devices);
        var summary = BuildConnectionSummary(ports.ToDictionary(p => p.Id, p => p.Medium), connections);
        return new RackBomDto(
            new RackId(rack.Id),
            rack.Name,
            location,
            rack.HeightU,
            devices.Sum(d => Math.Max(0, d.HeightU)),
            groups,
            summary,
            now);
    }

    private static async Task<string> ResolveLocationAsync(RackPulseDbContext db, RackEntity rack, CancellationToken ct)
    {
        var free = string.IsNullOrWhiteSpace(rack.Location) ? "Sin ubicar en plano" : rack.Location.Trim();
        if (rack.FloorId is not { } floorId) return free;

        var floor = await db.Floors.FirstOrDefaultAsync(f => f.Id == floorId, ct).ConfigureAwait(false);
        if (floor is null) return free;
        var site = await db.Sites.FirstOrDefaultAsync(s => s.Id == floor.SiteId, ct).ConfigureAwait(false);
        RoomEntity? room = null;
        if (rack.RoomId is { } roomId)
        {
            room = await db.Rooms.FirstOrDefaultAsync(r => r.Id == roomId, ct).ConfigureAwait(false);
        }

        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(site?.Name)) parts.Add(site.Name.Trim());
        if (!string.IsNullOrWhiteSpace(floor.Name)) parts.Add(floor.Name.Trim());
        if (!string.IsNullOrWhiteSpace(room?.Name)) parts.Add(room.Name.Trim());
        return parts.Count == 0 ? free : string.Join(LocationSeparator, parts);
    }

    private static IReadOnlyList<RackBomDeviceGroupDto> BuildGroups(IEnumerable<DeviceEntity> devices)
        => devices
            .GroupBy(d => new GroupKey(
                (d.Manufacturer ?? string.Empty).Trim(),
                (d.Model ?? string.Empty).Trim(),
                d.Kind,
                Math.Max(0, d.HeightU)))
            .Select(g =>
            {
                var ordered = g.OrderByDescending(d => d.PositionU).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
                var templates = ordered.Select(d => d.TemplateId).Distinct().ToList();
                var template = templates.Count == 1 && templates[0] is { } t ? new DeviceTemplateId(t) : (DeviceTemplateId?)null;
                return new RackBomDeviceGroupDto(
                    g.Key.Manufacturer,
                    g.Key.Model,
                    g.Key.Kind,
                    ordered.Count,
                    g.Key.HeightU,
                    ordered.Count * g.Key.HeightU,
                    template,
                    ordered.Select(d => d.Name).ToArray());
            })
            .OrderBy(g => g.Kind)
            .ThenBy(g => g.Manufacturer, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(g => g.Model, StringComparer.CurrentCultureIgnoreCase)
            .ThenByDescending(g => g.UnitsPerDevice)
            .ToArray();

    private static RackBomConnectionSummaryDto BuildConnectionSummary(
        IReadOnlyDictionary<Guid, PortMedium> mediumByPort,
        IReadOnlyCollection<ConnectionRow> connections)
    {
        var usedPorts = new HashSet<Guid>();
        var patchCount = 0;
        var structuredCount = 0;
        var patchesByMedium = new Dictionary<PortMedium, int>();
        var structuredByMedium = new Dictionary<PortMedium, int>();
        var byCategory = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var c in connections)
        {
            var fromInRack = c.FromPortId is { } f && mediumByPort.ContainsKey(f);
            var toInRack = c.ToPortId is { } t && mediumByPort.ContainsKey(t);
            if (fromInRack) usedPorts.Add(c.FromPortId!.Value);
            if (toInRack) usedPorts.Add(c.ToPortId!.Value);

            switch (c.Kind)
            {
                case ConnectionKind.PatchCable when fromInRack || toInRack:
                {
                    patchCount++;
                    var media = new HashSet<PortMedium>();
                    if (fromInRack) media.Add(mediumByPort[c.FromPortId!.Value]);
                    if (toInRack) media.Add(mediumByPort[c.ToPortId!.Value]);
                    foreach (var m in media) patchesByMedium[m] = patchesByMedium.GetValueOrDefault(m) + 1;
                    AddCategory(byCategory, c.Category);
                    break;
                }

                case ConnectionKind.StructuredCabling when fromInRack:
                {
                    structuredCount++;
                    var m = mediumByPort[c.FromPortId!.Value];
                    structuredByMedium[m] = structuredByMedium.GetValueOrDefault(m) + 1;
                    AddCategory(byCategory, c.Category);
                    break;
                }
            }
        }

        var byMedium = mediumByPort
            .GroupBy(p => p.Value)
            .OrderBy(g => g.Key)
            .Select(g => new RackBomMediumBreakdownDto(
                g.Key,
                g.Count(),
                g.Count(p => usedPorts.Contains(p.Key)),
                patchesByMedium.GetValueOrDefault(g.Key),
                structuredByMedium.GetValueOrDefault(g.Key)))
            .ToArray();

        return new RackBomConnectionSummaryDto(
            patchCount,
            structuredCount,
            usedPorts.Count,
            mediumByPort.Count,
            byMedium,
            SortCategories(byCategory));
    }

    private static void AddCategory(Dictionary<string, int> byCategory, string? category)
    {
        var key = string.IsNullOrWhiteSpace(category) ? RackBomCsvLayout.NoCategory : category.Trim();
        byCategory[key] = byCategory.GetValueOrDefault(key) + 1;
    }

    /// <summary>Categorías de mayor a menor recuento («Sin categoría» al final); diccionario con orden de inserción estable.</summary>
    internal static IReadOnlyDictionary<string, int> SortCategories(IReadOnlyDictionary<string, int> byCategory)
    {
        var sorted = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in byCategory
                     .OrderBy(kv => string.Equals(kv.Key, RackBomCsvLayout.NoCategory, StringComparison.OrdinalIgnoreCase))
                     .ThenByDescending(kv => kv.Value)
                     .ThenBy(kv => kv.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            sorted[key] = value;
        }
        return sorted;
    }

    private readonly record struct GroupKey(string Manufacturer, string Model, DeviceKind Kind, int HeightU);

    private sealed record ConnectionRow(Guid Id, ConnectionKind Kind, Guid? FromPortId, Guid? ToPortId, string? Category);
}
