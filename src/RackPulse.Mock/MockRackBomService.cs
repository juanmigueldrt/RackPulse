using System.Globalization;
using System.Text;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Reports;

namespace RackPulse.Mock;

/// <summary>
/// BOM por rack en memoria (P2 · ORC-214) sobre <see cref="MockWorkspaceStore"/>. Mismos criterios que la versión
/// SQLite, deducidos del modelo del mock: puerto usado = estado distinto de libre; latiguillos = pares únicos de puertos
/// unidos en las trazas (<see cref="PortTraceDto.PatchPanelPortId"/> / <see cref="PortTraceDto.PatchedDevicePortId"/>);
/// cableado estructurado = tendidos del plano que salen de puertos del rack. El CSV usa el mismo
/// <see cref="RackBomCsvLayout"/> (el mock no referencia RackPulse.Core, así que lleva su propio escritor RFC 4180).
/// </summary>
public sealed class MockRackBomService : IRackBomService
{
    private const string LocationSeparator = " › ";

    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockRackBomService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task<RackBomDto?> BuildRackBomAsync(RackId rackId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        lock (_store.Gate)
        {
            return Task.FromResult(Build(rackId));
        }
    }

    /// <inheritdoc />
    public async Task<CsvExportResult?> ExportRackBomCsvAsync(RackId rackId, CancellationToken ct = default)
    {
        var bom = await BuildRackBomAsync(rackId, ct).ConfigureAwait(false);
        return bom is null ? null : ToCsv(bom);
    }

    private RackBomDto? Build(RackId rackId)
    {
        var rack = _store.Racks.FirstOrDefault(r => r.Id == rackId);
        if (rack is null) return null;

        // Un mismo equipo aparece en ambas caras con el mismo Id y puertos distintos por cara.
        var devices = new Dictionary<DeviceId, RackDeviceDto>();
        var ports = new Dictionary<PortId, PortDto>();
        foreach (var d in rack.Front.Concat(rack.Back))
        {
            devices.TryAdd(d.Id, d);
            foreach (var p in d.Ports) ports.TryAdd(p.Id, p);
        }

        var groups = devices.Values
            .GroupBy(d => (Manufacturer: (d.Inventory?.Manufacturer ?? string.Empty).Trim(), Model: (d.Model ?? string.Empty).Trim(), d.Kind, HeightU: Math.Max(0, d.HeightU)))
            .Select(g =>
            {
                var names = g.OrderByDescending(d => d.PositionU).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).Select(d => d.Name).ToArray();
                return new RackBomDeviceGroupDto(g.Key.Manufacturer, g.Key.Model, g.Key.Kind, names.Length, g.Key.HeightU, names.Length * g.Key.HeightU, null, names);
            })
            .OrderBy(g => g.Kind)
            .ThenBy(g => g.Manufacturer, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(g => g.Model, StringComparer.CurrentCultureIgnoreCase)
            .ThenByDescending(g => g.UnitsPerDevice)
            .ToArray();

        // Latiguillos: pares no ordenados de puertos unidos en las trazas.
        var patchPairs = new HashSet<(PortId A, PortId B)>();
        foreach (var portId in ports.Keys)
        {
            if (!_store.Traces.TryGetValue(portId, out var trace)) continue;
            foreach (var other in new[] { trace.PatchPanelPortId, trace.PatchedDevicePortId })
            {
                if (other is not { } o || o == portId) continue;
                patchPairs.Add(portId.Value.CompareTo(o.Value) < 0 ? (portId, o) : (o, portId));
            }
        }

        var runs = _store.CableRuns.Values.SelectMany(l => l)
            .Where(r => r.FromPort is { } fp && ports.ContainsKey(fp))
            .ToList();

        var patchesByMedium = new Dictionary<PortMedium, int>();
        foreach (var (a, b) in patchPairs)
        {
            var media = new HashSet<PortMedium>();
            if (ports.TryGetValue(a, out var pa)) media.Add(pa.Medium);
            if (ports.TryGetValue(b, out var pb)) media.Add(pb.Medium);
            foreach (var m in media) patchesByMedium[m] = patchesByMedium.GetValueOrDefault(m) + 1;
        }

        var structuredByMedium = runs
            .GroupBy(r => ports[r.FromPort!.Value].Medium)
            .ToDictionary(g => g.Key, g => g.Count());

        var byMedium = ports.Values
            .GroupBy(p => p.Medium)
            .OrderBy(g => g.Key)
            .Select(g => new RackBomMediumBreakdownDto(
                g.Key,
                g.Count(),
                g.Count(p => p.State != PortLinkState.Free),
                patchesByMedium.GetValueOrDefault(g.Key),
                structuredByMedium.GetValueOrDefault(g.Key)))
            .ToArray();

        var categories = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (patchPairs.Count > 0) categories[RackBomCsvLayout.NoCategory] = patchPairs.Count;
        foreach (var run in runs)
        {
            var key = string.IsNullOrWhiteSpace(run.Category) ? RackBomCsvLayout.NoCategory : run.Category.Trim();
            categories[key] = categories.GetValueOrDefault(key) + 1;
        }

        var sortedCategories = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in categories
                     .OrderBy(kv => string.Equals(kv.Key, RackBomCsvLayout.NoCategory, StringComparison.OrdinalIgnoreCase))
                     .ThenByDescending(kv => kv.Value)
                     .ThenBy(kv => kv.Key, StringComparer.CurrentCultureIgnoreCase))
        {
            sortedCategories[key] = value;
        }

        var summary = new RackBomConnectionSummaryDto(
            patchPairs.Count,
            runs.Count,
            ports.Values.Count(p => p.State != PortLinkState.Free),
            ports.Count,
            byMedium,
            sortedCategories);

        return new RackBomDto(
            rack.Id,
            rack.Name,
            ResolveLocation(rack),
            rack.HeightU,
            devices.Values.Sum(d => Math.Max(0, d.HeightU)),
            groups,
            summary,
            DateTimeOffset.Now);
    }

    private string ResolveLocation(MockWorkspaceStore.RackState rack)
    {
        var free = string.IsNullOrWhiteSpace(rack.Location) ? "Sin ubicar en plano" : rack.Location.Trim();
        if (_store.FloorOfRack(rack.Id) is not { } floorId) return free;
        var floor = _store.Floors.FirstOrDefault(f => f.Id == floorId);
        if (floor is null) return free;

        var parts = new List<string>(3);
        var site = _store.Sites.FirstOrDefault(s => s.Id == floor.SiteId);
        if (!string.IsNullOrWhiteSpace(site?.Name)) parts.Add(site.Name.Trim());
        if (!string.IsNullOrWhiteSpace(floor.Name)) parts.Add(floor.Name.Trim());
        var placement = _store.RackPlacements.GetValueOrDefault(floorId)?.FirstOrDefault(p => p.RackId == rack.Id);
        var room = placement?.RoomId is { } roomId ? _store.Rooms.FirstOrDefault(r => r.Id == roomId) : null;
        if (!string.IsNullOrWhiteSpace(room?.Name)) parts.Add(room.Name.Trim());
        return parts.Count == 0 ? free : string.Join(LocationSeparator, parts);
    }

    /// <summary>CSV RFC 4180 (<c>;</c>, CRLF, BOM UTF-8, anti-inyección de fórmulas) equivalente al de SQLite.</summary>
    private static CsvExportResult ToCsv(RackBomDto bom)
    {
        var opts = CsvExportOptions.Default;
        var sb = new StringBuilder();
        AppendRow(sb, RackBomCsvLayout.Headers, RackBomCsvLayout.Headers.Count, opts.Delimiter);
        var count = 0;
        var truncated = false;
        foreach (var row in RackBomCsvLayout.BuildRows(bom))
        {
            if (count >= opts.MaxRows)
            {
                truncated = true;
                break;
            }
            AppendRow(sb, row, RackBomCsvLayout.Headers.Count, opts.Delimiter);
            count++;
        }

        var body = new UTF8Encoding(false).GetBytes(sb.ToString());
        var preamble = opts.IncludeUtf8Bom ? Encoding.UTF8.GetPreamble() : Array.Empty<byte>();
        var content = new byte[preamble.Length + body.Length];
        preamble.CopyTo(content, 0);
        body.CopyTo(content, preamble.Length);
        return new CsvExportResult(content, RackBomCsvLayout.SuggestFileName(bom.RackName, bom.GeneratedAt), count, truncated);
    }

    private static void AppendRow(StringBuilder sb, IReadOnlyList<string?> cells, int width, char delimiter)
    {
        for (var i = 0; i < width; i++)
        {
            if (i > 0) sb.Append(delimiter);
            sb.Append(Escape(i < cells.Count ? cells[i] : null, delimiter));
        }
        sb.Append("\r\n");
    }

    private static string Escape(string? value, char delimiter)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        var first = value[0];
        var guard = first is '=' or '@' or '\t' or '\r'
            || (first is '+' or '-' && !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _));
        var text = guard ? "'" + value : value;
        var quote = text.IndexOfAny(new[] { delimiter, '"', '\r', '\n' }) >= 0 || text[0] == ' ' || text[^1] == ' ';
        return quote ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }
}
