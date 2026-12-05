using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Search;
using RackPulse.Contracts.Tags;
using RackPulse.Core.Tags;
using RackPulse.Core.Traceability;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary>
/// <see cref="IGlobalSearchService"/> sobre SQLite + grafo de trazabilidad (ORC-201, búsqueda <c>Ctrl+K</c>).
/// </summary>
/// <remarks>
/// <para><b>Coincidencia.</b> Sin distinguir mayúsculas ni acentos; la consulta se parte en palabras y todas deben
/// aparecer en algún campo del elemento. Cada palabra puntúa por el mejor campo: exacta &gt; prefijo &gt; inicio de
/// palabra &gt; contenida, multiplicado por el peso del campo (código, IP y MAC pesan más que la ubicación). Una MAC
/// se compara también sin separadores (<c>aabbcc</c> encuentra <c>AA:BB:CC:…</c>) y <c>p.12</c>, <c>p12</c> o
/// <c>#12</c> buscan el puerto número 12.</para>
/// <para><b>Datos.</b> Racks, equipos, rosetas y equipos finales son tablas pequeñas: se leen proyectadas y se puntúan
/// en memoria. Los puertos (miles en RACK-PERF-42U) se prefiltran en SQL antes de puntuar.</para>
/// <para><b>Salto al rack.</b> Para rosetas y equipos finales se resuelve la cadena con
/// <see cref="ITraceabilityGraphService"/>, solo para los resultados que se devuelven: se prefiere el puerto del
/// equipo activo (switch/router) y, si falta latiguillo, el puerto frontal del patch panel.</para>
/// </remarks>
public sealed partial class SqliteGlobalSearchService : IGlobalSearchService
{
    private const int MaxPortCandidates = 400;

    // Pesos de campo.
    private const int KeyField = 4;
    private const int NameField = 3;
    private const int DetailField = 2;
    private const int ContextField = 1;

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly ITraceabilityGraphService _graph;
    private readonly IActiveOrganizationContext? _activeOrg;

    // OPT-B2 · B4: snapshot inmutable de catálogo por (organización, versión de datos, versión del grafo).
    // Campo de INSTANCIA (nunca estático): cada base de datos (y cada test) tiene su propio servicio y su propia caché.
    // Se publica por reemplazo atómico de referencia; dos cargas concurrentes solo duplican trabajo, nunca mezclan datos.
    private CatalogCacheEntry? _catalogCache;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="graph">Grafo de trazabilidad (resuelve rosetas y equipos finales hasta el rack).</param>
    /// <param name="activeOrg">Organización activa (P3 · ORC-229); nulo = organización por defecto.</param>
    public SqliteGlobalSearchService(IDbContextFactory<RackPulseDbContext> factory, ITraceabilityGraphService graph, IActiveOrganizationContext? activeOrg = null)
    {
        _activeOrg = activeOrg;
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _graph = graph ?? throw new ArgumentNullException(nameof(graph));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<GlobalSearchGroupDto>> SearchAsync(string query, int maxPerCategory = 6, CancellationToken ct = default)
    {
        var parsed = ParsedQuery.Parse(query);
        if (parsed is null || maxPerCategory <= 0)
        {
            return Array.Empty<GlobalSearchGroupDto>();
        }

        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        var snapshot = await LoadSnapshotAsync(parsed, scope, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();

        var groups = new List<GlobalSearchGroupDto>(8);
        AddGroup(groups, GlobalSearchCategory.Rack, Top(ScoreRacks(snapshot, parsed), maxPerCategory));
        AddGroup(groups, GlobalSearchCategory.Device, Top(ScoreDevices(snapshot, parsed), maxPerCategory));
        AddGroup(groups, GlobalSearchCategory.Port, Top(DedupePanelFaces(ScorePorts(snapshot, parsed)), maxPerCategory));
        AddGroup(groups, GlobalSearchCategory.Outlet, await ResolveOutletsAsync(Top(ScoreOutlets(snapshot, parsed), maxPerCategory), ct).ConfigureAwait(false));
        AddGroup(groups, GlobalSearchCategory.Endpoint, await ResolveEndpointsAsync(Top(ScoreEndpoints(snapshot, parsed), maxPerCategory), ct).ConfigureAwait(false));
        // ORC-236: locales y salas por nombre y por categoría (etiqueta es/en y palabras clave del catálogo).
        AddGroup(groups, GlobalSearchCategory.Site, Top(ScoreSites(snapshot, parsed), maxPerCategory));
        AddGroup(groups, GlobalSearchCategory.Room, Top(ScoreRooms(snapshot, parsed), maxPerCategory));
        // ORC-259: redes LAN/VLAN (globales) por nombre, VLAN ID, subred y etiqueta.
        AddGroup(groups, GlobalSearchCategory.Network, Top(ScoreNetworks(snapshot, parsed), maxPerCategory));
        return groups;
    }

    // ===================== Carga =====================

    /// <summary>
    /// OPT-B2 · B4: catálogo (racks, equipos, rosetas, equipos finales, locales, salas, rosetas de usuario y frontales de
    /// patch panel) desde la caché si coincide <c>(organización, WorkspaceDataVersion.Current, grafo.Version)</c>; los
    /// puertos se prefiltran SIEMPRE en SQL (1 consulta en caliente). En frío, catálogo y puertos comparten contexto.
    /// </summary>
    /// <remarks>
    /// Las versiones se capturan ANTES de leer: si una escritura confirma durante la carga (y sube la versión), la copia
    /// queda marcada con la versión anterior y la siguiente búsqueda vuelve a leer. La versión del grafo forma parte de
    /// la clave porque toda llamada a <c>ITraceabilityGraphService.Invalidate()</c> la incrementa (equivale a un
    /// <see cref="WorkspaceDataVersion.Bump"/>). El filtro <c>ForOrganization</c> se aplica en SQL tanto al cargar el
    /// catálogo como en el prefiltro de puertos: nunca se mezclan organizaciones.
    /// </remarks>
    private async Task<Snapshot> LoadSnapshotAsync(ParsedQuery parsed, OrganizationScope scope, CancellationToken ct)
    {
        var dataVersion = WorkspaceDataVersion.Current;
        var graphVersion = _graph.Version;
        var cached = Volatile.Read(ref _catalogCache);
        if (cached is not null && cached.Matches(scope, dataVersion, graphVersion))
        {
            var ports = await _factory.ReadAsync((db, token) => LoadPortCandidatesAsync(db, parsed, scope, token), ct).ConfigureAwait(false);
            return new Snapshot(cached.Catalog, ports);
        }

        var (catalog, coldPorts) = await _factory.ReadAsync(async (db, token) =>
        {
            var c = await LoadCatalogAsync(db, scope, token).ConfigureAwait(false);
            var p = await LoadPortCandidatesAsync(db, parsed, scope, token).ConfigureAwait(false);
            return (c, p);
        }, ct).ConfigureAwait(false);
        Volatile.Write(ref _catalogCache, new CatalogCacheEntry(scope.Id, scope.IncludesUnassigned, dataVersion, graphVersion, catalog));
        return new Snapshot(catalog, coldPorts);
    }

    private static async Task<Catalog> LoadCatalogAsync(RackPulseDbContext db, OrganizationScope scope, CancellationToken ct)
    {
        var racks = await db.Racks.ForOrganization(scope)
            .Select(r => new RackRow(r.Id, r.Name, r.Location, r.HeightU, r.Floor != null ? r.Floor.Name : null))
            .ToListAsync(ct).ConfigureAwait(false);

        var devices = await db.Devices.ForOrganization(scope)
            .Select(d => new DeviceRow(
                d.Id, d.RackId, d.Name, d.Kind, d.Model, d.PositionU, d.HeightU,
                d.Template != null ? d.Template.Vendor : null))
            .ToListAsync(ct).ConfigureAwait(false);

        var outlets = await db.Outlets.ForOrganization(scope)
            .Select(o => new OutletRow(o.Id, o.Code, o.Location, o.Label, o.Workstation, o.Room != null ? o.Room.Name : null))
            .ToListAsync(ct).ConfigureAwait(false);

        var endpoints = await db.Endpoints.ForOrganization(db, scope)
            .Select(e => new EndpointRow(e.Id, e.Name, e.Kind, e.Ip, e.Mac, e.AssignedTo, e.Status))
            .ToListAsync(ct).ConfigureAwait(false);

        // ORC-236: locales y salas (tablas pequeñas; la sala DEFAULT es lógica y no se ofrece).
        var sites = await db.Sites.ForOrganization(scope)
            .Select(x => new SiteRow(x.Id, x.Name, x.City, x.Address, x.Category))
            .ToListAsync(ct).ConfigureAwait(false);
        var rooms = await db.Rooms.ForOrganization(scope)
            .Where(r => !r.IsDefault)
            .Select(r => new RoomRow(r.Id, r.FloorId, r.Name, r.Category, r.Floor != null ? r.Floor.Name : null, r.Floor != null ? r.Floor.SiteId : (Guid?)null))
            .ToListAsync(ct).ConfigureAwait(false);

        // Roseta (código y puesto) de cada equipo final, para encontrar un PC por su puesto. Solo se usa al puntuar los
        // equipos finales ya filtrados por organización (búsqueda por Id).
        var drops = await db.Connections
            .Where(c => c.Kind == ConnectionKind.UserDrop && c.ToEndpointId != null && c.FromOutlet != null)
            .Select(c => new { EndpointId = c.ToEndpointId!.Value, c.FromOutlet!.Code, c.FromOutlet.Workstation })
            .ToListAsync(ct).ConfigureAwait(false);
        var dropByEndpoint = new Dictionary<Guid, (string Code, string? Workstation)>();
        foreach (var d in drops)
        {
            dropByEndpoint.TryAdd(d.EndpointId, (d.Code, d.Workstation));
        }

        // Frontales de patch panel de la organización: un puerto trasero candidato salta a su frontal (el que pinta
        // RackCanvas). Precargados en el catálogo para que el camino caliente no necesite una segunda consulta.
        var fronts = await db.Ports.AsNoTracking().ForOrganization(scope)
            .Where(p => p.Face == RackFace.Front && p.Device!.Kind == DeviceKind.PatchPanel)
            .Select(p => new { p.Id, p.DeviceId, p.Number })
            .ToListAsync(ct).ConfigureAwait(false);
        var panelFront = new Dictionary<(Guid DeviceId, int Number), Guid>();
        foreach (var f in fronts)
        {
            panelFront.TryAdd((f.DeviceId, f.Number), f.Id);
        }

        // ORC-259: redes (globales) y etiquetas en lote (una consulta por tipo; solo las etiquetas de la organización activa).
        var networks = await db.Networks.OrderBy(n => n.SortOrder)
            .Select(n => new NetworkRow(n.Id, n.Kind, n.Name, n.VlanTag, n.Cidr, n.Gateway, n.Description))
            .ToListAsync(ct).ConfigureAwait(false);
        var deviceTags = ToTagSets(await TagLoader.ForDevicesAsync(db, scope.Id, ct).ConfigureAwait(false));
        var siteTags = ToTagSets(await TagLoader.ForSitesAsync(db, scope.Id, ct).ConfigureAwait(false));
        var networkTags = ToTagSets(await TagLoader.ForNetworksAsync(db, scope.Id, ct).ConfigureAwait(false));

        return new Catalog(racks, devices, outlets, endpoints, dropByEndpoint, panelFront, sites, rooms, networks, deviceTags, siteTags, networkTags);
    }

    /// <summary>Prefiltro SQL de puertos: la palabra más larga (o el número de puerto) en cualquier campo.</summary>
    private static async Task<List<PortRow>> LoadPortCandidatesAsync(RackPulseDbContext db, ParsedQuery q, OrganizationScope scope, CancellationToken ct)
    {
        if (q.TagFilters.Count > 0)
        {
            return new List<PortRow>(); // los puertos no llevan etiquetas
        }

        var baseQuery = db.Ports.AsNoTracking().ForOrganization(scope);

        var textToken = q.Tokens
            .Where(t => t.PortNumber is null)
            .OrderByDescending(t => t.Text.Length)
            .Select(t => t.Text)
            .FirstOrDefault();

        if (textToken is not null)
        {
            // SQLite lower() solo pliega ASCII: suficiente para etiquetas de puertos, equipos y cables.
            var like = textToken;
            baseQuery = baseQuery.Where(p =>
                (p.Label != null && p.Label.ToLower().Contains(like))
                || (p.VlanLabel != null && p.VlanLabel.ToLower().Contains(like))
                || (p.SpeedLabel != null && p.SpeedLabel.ToLower().Contains(like))
                || p.Device!.Name.ToLower().Contains(like)
                || p.Device.Rack!.Name.ToLower().Contains(like)
                || db.Connections.Any(c => (c.FromPortId == p.Id || c.ToPortId == p.Id) && c.Label != null && c.Label.ToLower().Contains(like)));
        }
        else
        {
            var numbers = q.Tokens.Select(t => t.PortNumber!.Value).Distinct().ToArray();
            baseQuery = baseQuery.Where(p => numbers.Contains(p.Number));
        }

        var rows = await baseQuery
            .OrderBy(p => p.Device!.Rack!.Name).ThenByDescending(p => p.Device!.PositionU).ThenBy(p => p.Face).ThenBy(p => p.Number)
            .Take(MaxPortCandidates)
            .Select(p => new PortRow(
                p.Id, p.DeviceId, p.Device!.RackId, p.Device.Rack!.Name, p.Device.Name, p.Device.Kind, p.Device.PositionU,
                p.Face, p.Number, p.Label, p.VlanLabel, p.SpeedLabel, p.State,
                db.Connections
                    .Where(c => (c.FromPortId == p.Id || c.ToPortId == p.Id) && c.Label != null)
                    .Select(c => c.Label)
                    .FirstOrDefault()))
            .ToListAsync(ct).ConfigureAwait(false);
        return rows;
    }

    // ===================== Puntuación por categoría =====================

    private static IEnumerable<GlobalSearchResultDto> ScoreRacks(Snapshot s, ParsedQuery q)
    {
        if (q.TagFilters.Count > 0)
        {
            yield break; // sin etiquetas en esta categoría (ORC-259)
        }

        const GlobalSearchCategory cat = GlobalSearchCategory.Rack;
        var deviceCount = s.Devices.GroupBy(d => d.RackId).ToDictionary(g => g.Key, g => g.Count());
        foreach (var r in s.Racks)
        {
            var score = Score(q,
                new Field(r.Name, KeyField),
                new Field(r.Location, DetailField),
                new Field(r.FloorName, ContextField));
            if (score <= 0)
            {
                continue;
            }

            var subtitle = Join(r.Location, $"{r.HeightU}U · {deviceCount.GetValueOrDefault(r.Id)} equipos");
            yield return new GlobalSearchResultDto(cat, Label(cat), r.Id, r.Name, subtitle, $"{r.HeightU}U", r.Id, null, null, score);
        }
    }

    private static IEnumerable<GlobalSearchResultDto> ScoreDevices(Snapshot s, ParsedQuery q)
    {
        const GlobalSearchCategory cat = GlobalSearchCategory.Device;
        var rackNames = s.Racks.ToDictionary(r => r.Id, r => r.Name);
        foreach (var d in s.Devices)
        {
            if (!TagsOk(q, s.DeviceTags, d.Id))
            {
                continue;
            }

            var rackName = rackNames.GetValueOrDefault(d.RackId) ?? string.Empty;
            var kind = DeviceKindLabel(d.Kind);
            var score = Score(q,
                new Field(d.Name, KeyField),
                new Field(d.Model, NameField),
                new Field(d.Vendor, DetailField),
                new Field(kind, DetailField),
                new Field(rackName, ContextField));
            if (score <= 0)
            {
                continue;
            }

            var subtitle = Join(Join(Join(d.Vendor, d.Model), $"{kind} · {rackName} · U{d.PositionU}"), TagsLabel(s.DeviceTags, d.Id));
            yield return new GlobalSearchResultDto(cat, Label(cat), d.Id, d.Name, subtitle, rackName, d.RackId, d.Id, null, score);
        }
    }

    private static IEnumerable<GlobalSearchResultDto> ScorePorts(Snapshot s, ParsedQuery q)
    {
        if (q.TagFilters.Count > 0)
        {
            yield break; // sin etiquetas en esta categoría (ORC-259)
        }

        const GlobalSearchCategory cat = GlobalSearchCategory.Port;
        foreach (var p in s.Ports)
        {
            var number = p.Number.ToString(CultureInfo.InvariantCulture);
            var score = Score(q,
                new[]
                {
                    new Field(number, NameField),
                    new Field(p.Label, KeyField),
                    new Field(p.CableLabel, KeyField),
                    new Field(p.VlanLabel, DetailField),
                    new Field(p.SpeedLabel, ContextField),
                    new Field(p.DeviceName, NameField),
                    new Field(p.RackName, ContextField),
                },
                p.Number,
                null);
            if (score <= 0)
            {
                continue;
            }

            Guid? target = p.Face == RackFace.Front
                ? p.Id
                : p.DeviceKind == DeviceKind.PatchPanel && s.PanelFront.TryGetValue((p.DeviceId, p.Number), out var front) ? front : null;

            var title = string.IsNullOrWhiteSpace(p.Label)
                ? $"{p.DeviceName} · Puerto {number}"
                : $"{p.DeviceName} · {p.Label} ({number})";
            var face = p.Face == RackFace.Back ? "Trasera" : "Frontal";
            var subtitle = Join($"{p.RackName} · U{p.DevicePositionU} · {face} · {PortStateLabel(p.State)}", p.CableLabel is null ? null : $"Cable {p.CableLabel}");
            var badge = p.VlanLabel ?? p.SpeedLabel;
            yield return new GlobalSearchResultDto(cat, Label(cat), p.Id, title, subtitle, badge, p.RackId, p.DeviceId, target, score);
        }
    }

    private static IEnumerable<GlobalSearchResultDto> ScoreOutlets(Snapshot s, ParsedQuery q)
    {
        if (q.TagFilters.Count > 0)
        {
            yield break; // sin etiquetas en esta categoría (ORC-259)
        }

        const GlobalSearchCategory cat = GlobalSearchCategory.Outlet;
        foreach (var o in s.Outlets)
        {
            var score = Score(q,
                new Field(o.Code, KeyField),
                new Field(o.Workstation, NameField),
                new Field(o.Label, DetailField),
                new Field(o.Location, DetailField),
                new Field(o.RoomName, ContextField));
            if (score <= 0)
            {
                continue;
            }

            var subtitle = Join(o.Location, o.Workstation is null ? null : $"Puesto {o.Workstation}");
            yield return new GlobalSearchResultDto(cat, Label(cat), o.Id, o.Code, subtitle, o.Code, null, null, null, score);
        }
    }

    private static IEnumerable<GlobalSearchResultDto> ScoreEndpoints(Snapshot s, ParsedQuery q)
    {
        if (q.TagFilters.Count > 0)
        {
            yield break; // sin etiquetas en esta categoría (ORC-259)
        }

        const GlobalSearchCategory cat = GlobalSearchCategory.Endpoint;
        foreach (var e in s.Endpoints)
        {
            var hasDrop = s.DropByEndpoint.TryGetValue(e.Id, out var drop);
            var kind = EndpointKindLabel(e.Kind);
            var kindTerms = EndpointKindSearchTerms(e.Kind);
            var score = Score(q,
                new[]
                {
                    new Field(e.Name, KeyField),
                    new Field(e.Ip, KeyField),
                    new Field(e.Mac, KeyField),
                    new Field(e.AssignedTo, NameField),
                    new Field(drop.Code, DetailField),
                    new Field(drop.Workstation, DetailField),
                    new Field(kind, ContextField),
                    new Field(kindTerms, ContextField),
                    new Field(e.Status, ContextField),
                },
                null,
                e.Mac);
            if (score <= 0)
            {
                continue;
            }

            var subtitle = Join(Join(kind, e.AssignedTo), hasDrop ? $"Roseta {drop.Code}" : null);
            var badge = e.Ip ?? e.Mac;
            yield return new GlobalSearchResultDto(cat, Label(cat), e.Id, e.Name, subtitle, badge, null, null, null, score);
        }
    }

    // ORC-236: locales por nombre, ciudad, dirección y categoría (etiquetas es/en + palabras clave del catálogo).
    private static IEnumerable<GlobalSearchResultDto> ScoreSites(Snapshot s, ParsedQuery q)
    {
        const GlobalSearchCategory cat = GlobalSearchCategory.Site;
        foreach (var site in s.Sites)
        {
            if (!TagsOk(q, s.SiteTags, site.Id))
            {
                continue;
            }

            var category = SiteCategoryCatalog.Get(site.Category);
            var categoryLabel = category?.LabelEs ?? site.Category;
            var score = Score(q,
                new Field(site.Name, KeyField),
                new Field(site.City, DetailField),
                new Field(site.Address, ContextField),
                new Field(categoryLabel, DetailField),
                new Field(SiteCategorySearchTerms(site.Category), ContextField));
            if (score <= 0)
            {
                continue;
            }

            var subtitle = Join(Join(categoryLabel, site.City), TagsLabel(s.SiteTags, site.Id));
            yield return new GlobalSearchResultDto(cat, Label(cat), site.Id, site.Name, subtitle, categoryLabel, null, null, null, score, TargetSiteId: site.Id);
        }
    }

    // ORC-236: salas por nombre y categoría (canónica, etiquetas es/en y palabras clave); contexto: planta.
    private static IEnumerable<GlobalSearchResultDto> ScoreRooms(Snapshot s, ParsedQuery q)
    {
        if (q.TagFilters.Count > 0)
        {
            yield break; // sin etiquetas en esta categoría (ORC-259)
        }

        const GlobalSearchCategory cat = GlobalSearchCategory.Room;
        foreach (var room in s.Rooms)
        {
            var label = RoomCategoryCatalog.Label(room.Category, null);
            var score = Score(q,
                new Field(room.Name, KeyField),
                new Field(label, DetailField),
                new Field(RoomCategorySearchTerms(room.Category), ContextField),
                new Field(room.FloorName, ContextField));
            if (score <= 0)
            {
                continue;
            }

            var subtitle = Join(label, room.FloorName);
            yield return new GlobalSearchResultDto(cat, Label(cat), room.Id, room.Name, subtitle, string.IsNullOrWhiteSpace(label) ? null : label,
                null, null, null, score, TargetSiteId: room.SiteId, TargetFloorId: room.FloorId);
        }
    }

    // ORC-259: redes por nombre, VLAN ID, subred, puerta de enlace y descripción; y por etiqueta (#etiqueta).
    private static IEnumerable<GlobalSearchResultDto> ScoreNetworks(Snapshot s, ParsedQuery q)
    {
        const GlobalSearchCategory cat = GlobalSearchCategory.Network;
        foreach (var n in s.Networks)
        {
            if (!TagsOk(q, s.NetworkTags, n.Id))
            {
                continue;
            }

            var vlan = n.VlanTag is { } t ? $"VLAN {t.ToString(CultureInfo.InvariantCulture)}" : "LAN";
            var score = Score(q,
                new[]
                {
                    new Field(n.Name, KeyField),
                    new Field(vlan, NameField),
                    new Field(n.Cidr, DetailField),
                    new Field(n.Gateway, ContextField),
                    new Field(n.Description, ContextField),
                },
                n.VlanTag,
                null);
            if (score <= 0)
            {
                continue;
            }

            var subtitle = Join(Join(vlan, n.Cidr), TagsLabel(s.NetworkTags, n.Id));
            yield return new GlobalSearchResultDto(cat, Label(cat), n.Id, n.Name, subtitle, n.VlanTag is null ? null : vlan, null, null, null, score);
        }
    }

    private static IReadOnlyDictionary<Guid, TagSet> ToTagSets(IReadOnlyDictionary<Guid, IReadOnlyList<TagRefDto>> map) =>
        map.ToDictionary(
            kv => kv.Key,
            kv => new TagSet(kv.Value, kv.Value.Select(t => TagQuery.Fold(t.Name)).ToHashSet(StringComparer.Ordinal)));

    /// <summary>Sin filtro de etiquetas pasa todo; con filtro, la entidad debe tener TODAS (AND).</summary>
    private static bool TagsOk(ParsedQuery q, IReadOnlyDictionary<Guid, TagSet> map, Guid id) =>
        q.TagFilters.Count == 0 || (map.TryGetValue(id, out var set) && TagQuery.Matches(q.TagFilters, set.Folded));

    private static string? TagsLabel(IReadOnlyDictionary<Guid, TagSet> map, Guid id) =>
        map.TryGetValue(id, out var set) ? string.Join(' ', set.Refs.Select(t => "#" + t.Name)) : null;

    /// <summary>
    /// Frontal y trasero de un mismo puerto de patch panel apuntan al mismo puerto del lienzo: se deja uno solo
    /// (el de mayor puntuación; a igualdad, el frontal).
    /// </summary>
    private static IEnumerable<GlobalSearchResultDto> DedupePanelFaces(IEnumerable<GlobalSearchResultDto> items) =>
        items
            .GroupBy(i => i.TargetPortId ?? i.EntityId)
            .Select(g => g
                .OrderByDescending(i => i.MatchScore)
                .ThenByDescending(i => i.EntityId == i.TargetPortId)
                .First());

    // ===================== Resolución por grafo =====================

    private async Task<IReadOnlyList<GlobalSearchResultDto>> ResolveOutletsAsync(IReadOnlyList<GlobalSearchResultDto> items, CancellationToken ct)
    {
        if (items.Count == 0)
        {
            return items;
        }

        var resolved = new List<GlobalSearchResultDto>(items.Count);
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            var trace = await TryResolveAsync(() => _graph.ResolveFromOutletAsync(new OutletId(item.EntityId), ct)).ConfigureAwait(false);
            resolved.Add(WithTarget(item, trace));
        }

        return resolved;
    }

    private async Task<IReadOnlyList<GlobalSearchResultDto>> ResolveEndpointsAsync(IReadOnlyList<GlobalSearchResultDto> items, CancellationToken ct)
    {
        if (items.Count == 0)
        {
            return items;
        }

        var resolved = new List<GlobalSearchResultDto>(items.Count);
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            var trace = await TryResolveAsync(() => _graph.ResolveFromEndpointAsync(new EndpointId(item.EntityId), ct)).ConfigureAwait(false);
            resolved.Add(WithTarget(item, trace));
        }

        return resolved;
    }

    private static async Task<TraceResolutionResult?> TryResolveAsync(Func<ValueTask<TraceResolutionResult>> resolve)
    {
        try
        {
            return await resolve().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            // Un grafo inconsistente no debe dejar la búsqueda sin resultados: el elemento se muestra sin salto.
            System.Diagnostics.Debug.WriteLine($"SqliteGlobalSearchService: no se pudo resolver la traza: {ex.Message}");
            return null;
        }
    }

    /// <summary>Puerto de salto: equipo activo del rack; si falta latiguillo, el puerto frontal del patch panel.</summary>
    private static GlobalSearchResultDto WithTarget(GlobalSearchResultDto item, TraceResolutionResult? trace)
    {
        var port = trace is { IsFound: true } ? trace.SourceDevicePort ?? trace.PatchPanelPort : null;
        if (port is null)
        {
            return item with { Subtitle = Join(item.Subtitle, "Sin conexión a rack") };
        }

        var where = $"{port.RackName} · {port.DeviceName} p.{port.PortNumber.ToString(CultureInfo.InvariantCulture)}";
        return item with
        {
            Subtitle = Join(item.Subtitle, $"→ {where}"),
            TargetRackId = port.RackId.Value,
            TargetDeviceId = port.DeviceId.Value,
            TargetPortId = port.PortId.Value,
        };
    }

    // ===================== Puntuación =====================

    private static int Score(ParsedQuery q, params Field[] fields) => Score(q, fields, null, null);

    /// <summary>
    /// Suma, por palabra, la mejor coincidencia ponderada; 0 si alguna palabra no aparece. Bonus si la consulta
    /// completa coincide exactamente con un campo clave (código de roseta, IP, MAC, nombre).
    /// </summary>
    private static int Score(ParsedQuery q, Field[] fields, int? portNumber, string? mac)
    {
        if (q.Tokens.Count == 0)
        {
            return 1; // solo etiquetas (#x): el filtro ya decidió; todas las etiquetadas entran
        }

        var normalized = new string?[fields.Length];
        for (var i = 0; i < fields.Length; i++)
        {
            normalized[i] = fields[i].Value is { Length: > 0 } v ? Normalize(v) : null;
        }

        var macHex = mac is { Length: > 0 } ? HexOnly(mac) : null;
        var total = 0;
        foreach (var token in q.Tokens)
        {
            var best = 0;
            for (var i = 0; i < fields.Length; i++)
            {
                if (normalized[i] is { } value)
                {
                    best = Math.Max(best, Match(value, token.Text) * fields[i].Weight);
                }
            }

            if (portNumber is int n && token.PortNumber == n)
            {
                best = Math.Max(best, 100 * NameField);
            }

            if (macHex is not null && token.Hex is { Length: >= 4 } hex)
            {
                var m = Match(macHex, hex);
                best = Math.Max(best, m * KeyField);
            }

            if (best == 0)
            {
                return 0;
            }

            total += best;
        }

        // Coincidencia exacta de la consulta completa con un campo de peso alto: R-108, 10.0.20.15, una MAC…
        for (var i = 0; i < fields.Length; i++)
        {
            if (fields[i].Weight >= NameField && normalized[i] == q.Full)
            {
                total += 1000;
                break;
            }
        }

        if (macHex is not null && q.FullHex is { Length: 12 } fullHex && macHex == fullHex)
        {
            total += 1000;
        }

        return total;
    }

    /// <summary>100 exacta · 60 prefijo · 40 inicio de palabra · 20 contenida · 0 nada.</summary>
    private static int Match(string value, string token)
    {
        if (value.Length == token.Length)
        {
            return value == token ? 100 : 0;
        }

        var index = value.IndexOf(token, StringComparison.Ordinal);
        if (index < 0)
        {
            return 0;
        }

        if (index == 0)
        {
            return 60;
        }

        return char.IsLetterOrDigit(value[index - 1]) ? 20 : 40;
    }

    private static IReadOnlyList<GlobalSearchResultDto> Top(IEnumerable<GlobalSearchResultDto> items, int max) =>
        items
            .OrderByDescending(i => i.MatchScore)
            .ThenBy(i => i.Title.Length)
            .ThenBy(i => i.Title, StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .ToArray();

    private static void AddGroup(List<GlobalSearchGroupDto> groups, GlobalSearchCategory category, IReadOnlyList<GlobalSearchResultDto> items)
    {
        if (items.Count > 0)
        {
            groups.Add(new GlobalSearchGroupDto(category, Label(category), items));
        }
    }

    // ===================== Utilidades =====================

    private static string Label(GlobalSearchCategory category) => GlobalSearchCategoryLabels.For(category);

    private static string Join(string? a, string? b)
    {
        var hasA = !string.IsNullOrWhiteSpace(a);
        var hasB = !string.IsNullOrWhiteSpace(b);
        return hasA && hasB ? $"{a} · {b}" : hasA ? a! : hasB ? b! : string.Empty;
    }

    /// <summary>Minúsculas invariantes y sin diacríticos («Recepción» → «recepcion»).</summary>
    internal static string Normalize(string value)
    {
        var decomposed = value.Trim().ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
            {
                sb.Append(c);
            }
        }

        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private static string HexOnly(string value)
    {
        var sb = new StringBuilder(value.Length);
        foreach (var c in value)
        {
            if (char.IsAsciiHexDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }

    private static string DeviceKindLabel(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => "Switch",
        DeviceKind.PatchPanel => "Patch panel",
        DeviceKind.Router => "Router",
        DeviceKind.Server => "Servidor",
        DeviceKind.Ups => "SAI",
        DeviceKind.Firewall => "Firewall",
        DeviceKind.Accessory => "Accesorio",
        _ => kind.ToString(),
    };

    // ORC-236: etiqueta (español) desde el catálogo único.
    private static string EndpointKindLabel(EndpointKind kind) => EndpointKindCatalog.Label(kind, null);

    // ORC-236: términos extra de búsqueda (etiqueta inglesa, clave y palabras clave «tpv», «kds»…).
    private static string EndpointKindSearchTerms(EndpointKind kind)
    {
        var info = EndpointKindCatalog.Get(kind);
        return string.Join(' ', info.Keywords.Prepend(info.Kind.ToString()).Prepend(info.LabelEn));
    }

    private static string? SiteCategorySearchTerms(string? key)
    {
        var info = SiteCategoryCatalog.Get(key);
        return info is null ? key : string.Join(' ', info.Keywords.Prepend(info.Key).Prepend(info.LabelEn).Prepend(info.LabelEs));
    }

    private static string? RoomCategorySearchTerms(string? value)
    {
        var info = RoomCategoryCatalog.Get(value);
        return info is null ? value : string.Join(' ', info.Keywords.Prepend(info.Key).Prepend(info.LabelEn).Prepend(info.CanonicalValue));
    }

    private static string PortStateLabel(PortLinkState state) => state switch
    {
        PortLinkState.Up => "Conectado",
        PortLinkState.Down => "Incompleto",
        PortLinkState.Planned => "Planificado",
        PortLinkState.Faulty => "Averiado",
        PortLinkState.Disabled => "Deshabilitado",
        _ => "Libre",
    };

    [GeneratedRegex(@"^(?:p\.?|#|puerto)?(\d{1,4})$", RegexOptions.CultureInvariant)]
    private static partial Regex PortNumberRegex();

    [GeneratedRegex(@"^[0-9a-f]{2}([:\-.]?[0-9a-f]{2})+$", RegexOptions.CultureInvariant)]
    private static partial Regex MacLikeRegex();

    // ===================== Tipos internos =====================

    private readonly record struct Field(string? Value, int Weight);

    private sealed record Token(string Text, int? PortNumber, string? Hex);

    private sealed record ParsedQuery(string Full, string? FullHex, IReadOnlyList<Token> Tokens, IReadOnlyList<string> TagFilters)
    {
        public static ParsedQuery? Parse(string? query)
        {
            if (string.IsNullOrWhiteSpace(query))
            {
                return null;
            }

            // ORC-259: #etiqueta, tag:x y etiqueta:x son filtros AND; «#12» sigue siendo «puerto 12».
            var tagQuery = TagQuery.Parse(query, numericHashIsText: true);
            var full = Normalize(tagQuery.Text);
            var tokens = full
                .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Distinct(StringComparer.Ordinal)
                .Select(t =>
                {
                    var m = PortNumberRegex().Match(t);
                    int? number = m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;
                    var hex = MacLikeRegex().IsMatch(t) ? HexOnly(t) : null;
                    return new Token(t, number, hex);
                })
                .ToArray();

            if (tokens.Length == 0 && !tagQuery.HasTags)
            {
                return null;
            }

            var fullHex = MacLikeRegex().IsMatch(full) ? HexOnly(full) : null;
            return new ParsedQuery(full, fullHex, tokens, tagQuery.Tags);
        }
    }

    /// <summary>Catálogo inmutable (todo salvo los puertos), compartible entre búsquedas de la misma versión.</summary>
    private sealed record Catalog(
        IReadOnlyList<RackRow> Racks,
        IReadOnlyList<DeviceRow> Devices,
        IReadOnlyList<OutletRow> Outlets,
        IReadOnlyList<EndpointRow> Endpoints,
        IReadOnlyDictionary<Guid, (string Code, string? Workstation)> DropByEndpoint,
        IReadOnlyDictionary<(Guid DeviceId, int Number), Guid> PanelFront,
        IReadOnlyList<SiteRow> Sites,
        IReadOnlyList<RoomRow> Rooms,
        IReadOnlyList<NetworkRow> Networks,
        IReadOnlyDictionary<Guid, TagSet> DeviceTags,
        IReadOnlyDictionary<Guid, TagSet> SiteTags,
        IReadOnlyDictionary<Guid, TagSet> NetworkTags);

    /// <summary>Entrada de caché: clave estricta (organización + alcance + versiones) y catálogo.</summary>
    private sealed record CatalogCacheEntry(Guid OrganizationId, bool IncludesUnassigned, long DataVersion, long GraphVersion, Catalog Catalog)
    {
        public bool Matches(OrganizationScope scope, long dataVersion, long graphVersion) =>
            OrganizationId == scope.Id
            && IncludesUnassigned == scope.IncludesUnassigned
            && DataVersion == dataVersion
            && GraphVersion == graphVersion;
    }

    /// <summary>Datos de una búsqueda: catálogo (cacheable) + puertos candidatos (siempre de SQL).</summary>
    private sealed record Snapshot(Catalog Catalog, IReadOnlyList<PortRow> Ports)
    {
        public IReadOnlyList<RackRow> Racks => Catalog.Racks;

        public IReadOnlyList<DeviceRow> Devices => Catalog.Devices;

        public IReadOnlyList<OutletRow> Outlets => Catalog.Outlets;

        public IReadOnlyList<EndpointRow> Endpoints => Catalog.Endpoints;

        public IReadOnlyDictionary<Guid, (string Code, string? Workstation)> DropByEndpoint => Catalog.DropByEndpoint;

        public IReadOnlyDictionary<(Guid DeviceId, int Number), Guid> PanelFront => Catalog.PanelFront;

        public IReadOnlyList<SiteRow> Sites => Catalog.Sites;

        public IReadOnlyList<RoomRow> Rooms => Catalog.Rooms;

        public IReadOnlyList<NetworkRow> Networks => Catalog.Networks;

        public IReadOnlyDictionary<Guid, TagSet> DeviceTags => Catalog.DeviceTags;

        public IReadOnlyDictionary<Guid, TagSet> SiteTags => Catalog.SiteTags;

        public IReadOnlyDictionary<Guid, TagSet> NetworkTags => Catalog.NetworkTags;
    }

    private sealed record RackRow(Guid Id, string Name, string Location, int HeightU, string? FloorName);

    private sealed record DeviceRow(Guid Id, Guid RackId, string Name, DeviceKind Kind, string Model, int PositionU, int HeightU, string? Vendor);

    private sealed record PortRow(
        Guid Id, Guid DeviceId, Guid RackId, string RackName, string DeviceName, DeviceKind DeviceKind, int DevicePositionU,
        RackFace Face, int Number, string? Label, string? VlanLabel, string? SpeedLabel, PortLinkState State, string? CableLabel);

    private sealed record OutletRow(Guid Id, string Code, string Location, string? Label, string? Workstation, string? RoomName);

    private sealed record EndpointRow(Guid Id, string Name, EndpointKind Kind, string? Ip, string? Mac, string? AssignedTo, string? Status);

    private sealed record SiteRow(Guid Id, string Name, string City, string Address, string? Category);

    private sealed record NetworkRow(Guid Id, NetworkKind Kind, string Name, int? VlanTag, string Cidr, string? Gateway, string? Description);

    /// <summary>Etiquetas de una entidad: referencias para mostrar y nombres normalizados para filtrar.</summary>
    private sealed record TagSet(IReadOnlyList<TagRefDto> Refs, HashSet<string> Folded);

    private sealed record RoomRow(Guid Id, Guid FloorId, string Name, string Category, string? FloorName, Guid? SiteId);
}
