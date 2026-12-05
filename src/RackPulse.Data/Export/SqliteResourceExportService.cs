using System.Globalization;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Resources;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.Export;
using RackPulse.Data.Commands;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Reports;
using RackPulse.Data.Services;

namespace RackPulse.Data.Export;

/// <summary>
/// Exportación filtrada de Recursos (P3 · ORC-227): exporta EXACTAMENTE la vista de la página Recursos — pestaña activa,
/// texto de búsqueda (mismo criterio que <c>ResourcesViewModel</c>), filtro jerárquico opcional (local / planta / sala) y
/// el orden de la tabla — a CSV (<see cref="CsvDocumentBuilder"/>: BOM UTF-8, RFC 4180, <c>;</c>, anti-inyección) o a
/// PDF tabular con QuestPDF (paleta <see cref="PdfReportTheme"/>).
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Organización: las filas salen de <see cref="IResourceQueryService"/> / <see cref="ISiteQueryService"/>, que ya
/// aplican <see cref="OrganizationScope"/> de la organización activa (ORC-229). Pedir otra organización distinta de la
/// activa devuelve un fallo legible (no se mezclan tenants).</item>
/// <item>Persona responsable (ORC-228): Locales, Plantas, Habitaciones y Dispositivos incluyen «Responsable» (efectivo) y,
/// en salas y equipos, el origen («Propio» / «Heredado de planta»).</item>
/// <item>Permiso <see cref="Permission.ImportExport"/> con <see cref="PermissionGate"/>; sin él, fallo legible.</item>
/// <item>Cultura (ORC-222): <see cref="ResourceExportRequest.Culture"/> → <see cref="CsvExportOptions.Culture"/> →
/// idioma del perfil activo (<see cref="IUserLanguagePreferenceService"/>) → <see cref="SupportedLanguages.Default"/> («es-ES»);
/// cabeceras y etiquetas en es-ES/en-US.</item>
/// <item>Actividad: cada exportación correcta deja una entrada informativa (best-effort: si no se puede escribir, la
/// exportación no falla).</item>
/// <item>PDF: se escribe primero en un temporal junto al destino y se mueve al final (no deja archivos a medias).</item>
/// </list>
/// </remarks>
public sealed class SqliteResourceExportService : IResourceExportService
{
    private readonly IResourceQueryService _resources;
    private readonly ISiteQueryService? _sites;
    private readonly IActivityLogService? _activity;
    private readonly ICurrentUserService? _session;
    private readonly IActiveOrganizationContext? _activeOrg;
    private readonly IDbContextFactory<RackPulseDbContext>? _factory;
    private readonly IUserLanguagePreferenceService? _languages;
    private readonly PermissionGate _gate;

    static SqliteResourceExportService()
    {
        QuestPDF.Settings.License = LicenseType.Community;

        // Los datos los escribe el usuario: un glifo sin fuente (emoji, símbolos raros) no debe abortar el PDF.
        QuestPDF.Settings.ThrowOnMissingTextGlyphs = false;
    }

    /// <summary>Crea el servicio.</summary>
    /// <param name="resources">Consultas de Recursos.</param>
    /// <param name="permissions">Permisos, o nulo.</param>
    /// <param name="session">Sesión, o nula.</param>
    /// <param name="sites">Consultas de locales (pestaña Locales), o nulo.</param>
    /// <param name="activity">Registro de actividad, o nulo (no se registra).</param>
    /// <param name="activeOrg">Organización activa (ORC-229), o nula (organización por defecto).</param>
    /// <param name="factory">Fábrica de contextos (filtro jerárquico de Dispositivos/Puertos/Conexiones), o nula.</param>
    /// <param name="languages">Idioma por perfil (ORC-222) cuando la petición no trae cultura, o nulo.</param>
    public SqliteResourceExportService(
        IResourceQueryService resources,
        IPermissionService? permissions = null,
        ICurrentUserService? session = null,
        ISiteQueryService? sites = null,
        IActivityLogService? activity = null,
        IActiveOrganizationContext? activeOrg = null,
        IDbContextFactory<RackPulseDbContext>? factory = null,
        IUserLanguagePreferenceService? languages = null)
    {
        _languages = languages;
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _sites = sites;
        _activity = activity;
        _session = session;
        _activeOrg = activeOrg;
        _factory = factory;
        _gate = new PermissionGate(permissions, session);
    }

    /// <inheritdoc />
    public async Task<ResourceExportResult> ExportAsync(ResourceExportRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Filter);
        var format = request.Format;
        var language = await RackPulse.Data.Localization.ReportLanguage.ResolveAsync(request.Culture ?? request.Csv?.Culture, _session, _languages, ct).ConfigureAwait(false);
        var texts = ResourceExportTexts.For(language);

        if (format == ResourceExportFormat.Pdf && string.IsNullOrWhiteSpace(request.OutputFilePath))
        {
            return ResourceExportResult.Fail(format, texts.MissingPdfPath);
        }

        var denied = await _gate.CheckAsync(Permission.ImportExport, texts.PermissionAction, ct).ConfigureAwait(false);
        if (denied is not null)
        {
            return ResourceExportResult.Fail(format, denied.ErrorMessage ?? texts.PermissionDenied);
        }

        try
        {
            var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
            if (request.Filter.OrganizationId is { } requestedOrg && requestedOrg.Value != Guid.Empty && requestedOrg.Value != scope.Id)
            {
                return ResourceExportResult.Fail(format, texts.OtherOrganization);
            }

            var table = await BuildTableAsync(request, texts, scope, ct).ConfigureAwait(false);
            var options = request.Csv ?? CsvExportOptions.Default;
            var timestamp = DateTimeOffset.Now;
            var stem = "recursos-" + texts.TabStem(request.Filter.Tab);

            ResourceExportResult result;
            if (format == ResourceExportFormat.Csv)
            {
                var csv = CsvDocumentBuilder.Build(stem, table.Headers, table.Rows, options, timestamp);
                result = new ResourceExportResult(true, format, csv.Content, null, csv.SuggestedFileName, csv.RowCount, csv.Truncated);
            }
            else
            {
                var maxRows = Math.Max(0, options.MaxRows);
                var truncated = table.Rows.Count > maxRows;
                var rows = truncated ? table.Rows.Take(maxRows).ToList() : table.Rows;
                var organizationName = _activeOrg?.Current?.Name;
                var model = new PdfModel(
                    texts,
                    request.Filter,
                    table.Headers,
                    table.Weights,
                    rows,
                    truncated,
                    organizationName,
                    UserName(),
                    timestamp);
                var bytes = ComposePdf(model).GeneratePdf();
                ct.ThrowIfCancellationRequested();
                var path = Path.GetFullPath(request.OutputFilePath!);
                WriteAtomically(path, bytes);
                var suggested = Path.ChangeExtension(CsvDocumentBuilder.SuggestFileName(stem, timestamp), ".pdf");
                result = new ResourceExportResult(true, format, null, path, suggested, rows.Count, truncated);
            }

            await RecordAsync(request.Filter, result, texts, ct).ConfigureAwait(false);
            return result;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            return ResourceExportResult.Fail(format, string.Format(texts.Culture, texts.WriteDenied, ex.Message));
        }
        catch (IOException ex)
        {
            return ResourceExportResult.Fail(format, string.Format(texts.Culture, texts.WriteFailed, ex.Message));
        }
        catch (Exception ex)
        {
            // Cualquier otro fallo (consulta, maquetación QuestPDF…) se devuelve legible: la UI nunca recibe excepciones.
            return ResourceExportResult.Fail(format, string.Format(texts.Culture, texts.GenericFailure, ex.Message));
        }
    }

    // ------------------------------------------------------------------ filas

    /// <summary>Tabla ya formateada: cabeceras, pesos relativos (PDF) y filas en el orden de la vista.</summary>
    private sealed record ExportTable(IReadOnlyList<string> Headers, IReadOnlyList<float> Weights, IReadOnlyList<IReadOnlyList<string?>> Rows);

    /// <summary>Fila tipada con su id (para <see cref="ResourceExportRequest.VisibleIds"/>) y su clave de búsqueda.</summary>
    private sealed record Candidate<T>(Guid Id, T Row, string Search);

    private Task<ExportTable> BuildTableAsync(ResourceExportRequest request, ResourceExportTexts t, OrganizationScope scope, CancellationToken ct)
        => request.Filter.Tab switch
        {
            ResourceTab.Sites => BuildSitesTableAsync(request, t, scope, ct),
            ResourceTab.Floors => BuildFloorsTableAsync(request, t, ct),
            ResourceTab.Rooms => BuildRoomsTableAsync(request, t, ct),
            ResourceTab.Devices => BuildDevicesTableAsync(request, t, scope, ct),
            ResourceTab.Ports => BuildPortsTableAsync(request, t, scope, ct),
            _ => BuildConnectionsTableAsync(request, t, scope, ct),
        };

    /// <summary>Locales (con su categoría en la búsqueda).</summary>
    private async Task<ExportTable> BuildSitesTableAsync(ResourceExportRequest request, ResourceExportTexts t, OrganizationScope scope, CancellationToken ct)
    {
        var filter = request.Filter;
        if (_sites is null) throw new InvalidOperationException(t.SitesUnavailable);
        var sites = (await _sites.GetSitesAsync(ct).ConfigureAwait(false))
            .Where(s => s.OrganizationId is null || scope.Owns(s.OrganizationId))
            .Where(s => filter.SiteId is not { } sid || s.Id == sid)
            .OrderBy(s => s.Name, StringComparer.Create(t.Culture, true))
            // ORC-236: la búsqueda también encuentra el local por su categoría (es/en, clave).
            .Select(s => new Candidate<SiteDto>(s.Id.Value, s, Join(s.Name, s.Address, s.City, s.Status,
                s.Category, t.SiteCategory(s.Category), ResourceExportTexts.Spanish.SiteCategory(s.Category))));
        var rows = Select(sites, request, t.Culture).Select(s => Row(
            s.Name, s.Address, s.City, Int(s.FloorCount), Int(s.RackCount), Int(s.OutletCount), s.Status, Responsible(s.ResponsiblePerson),
            t.SiteCategory(s.Category)));
        return new ExportTable(t.SiteHeaders, new float[] { 1.4f, 2f, 1f, 0.6f, 0.6f, 0.6f, 1f, 1.1f, 1f }, rows.ToList());
    }

    /// <summary>Plantas.</summary>
    private async Task<ExportTable> BuildFloorsTableAsync(ResourceExportRequest request, ResourceExportTexts t, CancellationToken ct)
    {
        var filter = request.Filter;
        var floors = (await _resources.GetFloorRowsAsync(ct).ConfigureAwait(false))
            .Where(f => filter.SiteId is not { } sid || f.SiteId == sid)
            .Where(f => filter.FloorId is not { } fid || f.Id == fid)
            .OrderBy(f => f.SiteName, StringComparer.Create(t.Culture, true)).ThenBy(f => f.Level)
            .Select(f => new Candidate<FloorRowDto>(f.Id.Value, f, Join(f.SiteName, f.Name, f.Level.ToString(CultureInfo.InvariantCulture))));
        var rows = Select(floors, request, t.Culture).Select(f => Row(
            f.SiteName, f.Name, Int(f.Level), Area(f.AreaM2, t), Int(f.RoomCount), Int(f.RackCount), Responsible(f.ResponsiblePerson)));
        return new ExportTable(t.FloorHeaders, new float[] { 1.3f, 1.5f, 0.5f, 0.8f, 0.8f, 0.5f, 1.1f }, rows.ToList());
    }

    /// <summary>Habitaciones (filtro por local vía planta).</summary>
    private async Task<ExportTable> BuildRoomsTableAsync(ResourceExportRequest request, ResourceExportTexts t, CancellationToken ct)
    {
        var filter = request.Filter;
        var siteOfFloor = filter.SiteId is null ? null : await SiteOfFloorAsync(ct).ConfigureAwait(false);
        var comparer = StringComparer.Create(t.Culture, true);
        var rooms = (await _resources.GetRoomRowsAsync(ct).ConfigureAwait(false))
            .Where(r => filter.SiteId is not { } sid || (siteOfFloor!.TryGetValue(r.FloorId.Value, out var s) && s == sid.Value))
            .Where(r => filter.FloorId is not { } fid || r.FloorId == fid)
            .Where(r => filter.RoomId is not { } rid || r.Id == rid)
            .OrderBy(r => r.SiteName, comparer).ThenBy(r => r.FloorName, comparer).ThenBy(r => r.Name, comparer)
            .Select(r => new Candidate<RoomRowDto>(r.Id.Value, r, Join(r.SiteName, r.FloorName, r.Name, r.Category)));
        var rows = Select(rooms, request, t.Culture).Select(r => Row(
            r.SiteName, r.FloorName, r.Name, r.Category, Int(r.OutletCount), Int(r.RackCount),
            Responsible(r.EffectiveResponsiblePerson ?? r.ResponsiblePerson),
            ResponsibleSource(r.ResponsiblePerson, r.EffectiveResponsiblePerson, t)));
        return new ExportTable(t.RoomHeaders, new float[] { 1.2f, 1.2f, 1.4f, 1f, 0.6f, 0.5f, 1.1f, 0.9f }, rows.ToList());
    }

    /// <summary>Equipos de rack (filtro por racks del alcance).</summary>
    private async Task<ExportTable> BuildDevicesTableAsync(ResourceExportRequest request, ResourceExportTexts t, OrganizationScope scope, CancellationToken ct)
    {
        var filter = request.Filter;
        var rackFilter = await RackFilterAsync(filter, scope, ct).ConfigureAwait(false);
        var devices = (await _resources.GetDeviceRowsAsync(ct).ConfigureAwait(false))
            .Where(d => rackFilter is null || rackFilter.Contains(d.RackId.Value))
            .Select(d => new Candidate<DeviceRowDto>(d.Id.Value, d, DeviceSearch(d, t)));
        var rows = Select(devices, request, t.Culture).Select(d => Row(
            d.Code, d.Name, t.Kind(d.Kind), d.Manufacturer, d.Model, d.SerialNumber, d.SiteName, d.FloorName, d.RoomName, d.RackName,
            Position(d), Int(d.HeightU), Int(d.UsedPorts), Int(d.PortCount), Date(d.PurchaseDate), Date(d.CommissionDate),
            Responsible(d.EffectiveResponsiblePerson ?? d.ResponsiblePerson),
            ResponsibleSource(d.ResponsiblePerson, d.EffectiveResponsiblePerson, t)));
        return new ExportTable(
            t.DeviceHeaders,
            new float[] { 0.7f, 1.3f, 0.8f, 0.9f, 1.1f, 1.1f, 1f, 1f, 1f, 0.9f, 0.7f, 0.5f, 0.6f, 0.6f, 0.9f, 0.9f, 1.1f, 0.9f },
            rows.ToList());
    }

    /// <summary>Puertos (filtro por racks del alcance vía equipo).</summary>
    private async Task<ExportTable> BuildPortsTableAsync(ResourceExportRequest request, ResourceExportTexts t, OrganizationScope scope, CancellationToken ct)
    {
        var filter = request.Filter;
        var rackFilter = await RackFilterAsync(filter, scope, ct).ConfigureAwait(false);
        var rackOfDevice = rackFilter is null ? null : await RackOfDeviceAsync(ct).ConfigureAwait(false);
        var ports = (await _resources.GetPortRowsAsync(ct).ConfigureAwait(false))
            .Where(p => rackFilter is null || (rackOfDevice!.TryGetValue(p.DeviceId.Value, out var rack) && rackFilter.Contains(rack)))
            .Select(p => new Candidate<PortRowDto>(p.Id.Value, p, PortSearch(p, t)));
        var rows = Select(ports, request, t.Culture).Select(p => Row(
            p.DeviceName, p.RackName, PortText(p.Number), t.Medium(p.Medium), t.PortState(p.State), p.SpeedLabel, p.VlanLabel,
            p.PoE ? "PoE" : null, p.ConnectedTo));
        return new ExportTable(t.PortHeaders, new float[] { 1.2f, 1f, 0.5f, 0.5f, 0.8f, 0.7f, 0.7f, 0.4f, 1.6f }, rows.ToList());
    }

    /// <summary>Conexiones (filtro por racks del alcance vía puerto de origen).</summary>
    private async Task<ExportTable> BuildConnectionsTableAsync(ResourceExportRequest request, ResourceExportTexts t, OrganizationScope scope, CancellationToken ct)
    {
        var filter = request.Filter;
        var rackFilter = await RackFilterAsync(filter, scope, ct).ConfigureAwait(false);
        IReadOnlyDictionary<Guid, Guid>? rackOfPort = null;
        if (rackFilter is not null)
        {
            var rackOfDevice = await RackOfDeviceAsync(ct).ConfigureAwait(false);
            var portRows = await _resources.GetPortRowsAsync(ct).ConfigureAwait(false);
            rackOfPort = portRows
                .Where(p => rackOfDevice.ContainsKey(p.DeviceId.Value))
                .GroupBy(p => p.Id.Value)
                .ToDictionary(g => g.Key, g => rackOfDevice[g.First().DeviceId.Value]);
        }

        var connections = (await _resources.GetConnectionRowsAsync(ct).ConfigureAwait(false))
            .Where(c => rackFilter is null || (rackOfPort!.TryGetValue(c.OriginPortId.Value, out var rack) && rackFilter.Contains(rack)))
            .Select(c => new Candidate<ConnectionRowDto>(c.OriginPortId.Value, c, Join(c.Origin, c.PatchPanel, c.Outlet, c.Destination, c.StatusLabel, c.Vlan, c.Speed)));
        var rows = Select(connections, request, t.Culture).Select(c => Row(
            c.Origin, ConnectionMedium(c, t), c.PatchPanel, c.Outlet, c.Destination, c.StatusLabel, c.Vlan, c.Speed));
        return new ExportTable(t.ConnectionHeaders, new float[] { 1.3f, 1.1f, 1f, 1f, 1.3f, 0.9f, 0.6f, 0.6f }, rows.ToList());
    }

    /// <summary>
    /// Aplica <see cref="ResourceExportRequest.VisibleIds"/> (orden de la tabla) o, si no vienen, la búsqueda de texto con
    /// el mismo criterio que <c>ResourcesViewModel</c> (subcadena sin distinguir mayúsculas sobre la clave de búsqueda).
    /// </summary>
    private static IEnumerable<T> Select<T>(IEnumerable<Candidate<T>> candidates, ResourceExportRequest request, CultureInfo culture)
    {
        if (request.VisibleIds is { } ids)
        {
            var byId = new Dictionary<Guid, T>();
            foreach (var c in candidates)
            {
                byId.TryAdd(c.Id, c.Row);
            }

            return ids.Distinct().Where(byId.ContainsKey).Select(id => byId[id]).ToList();
        }

        var query = request.Filter.SearchText?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            return candidates.Select(c => c.Row).ToList();
        }

        var compare = culture.CompareInfo;
        return candidates
            .Where(c => compare.IndexOf(c.Search, query, CompareOptions.IgnoreCase) >= 0)
            .Select(c => c.Row)
            .ToList();
    }

    /// <summary>Planta → local (para filtrar habitaciones por local).</summary>
    private async Task<IReadOnlyDictionary<Guid, Guid>> SiteOfFloorAsync(CancellationToken ct)
    {
        var floors = await _resources.GetFloorRowsAsync(ct).ConfigureAwait(false);
        return floors.GroupBy(f => f.Id.Value).ToDictionary(g => g.Key, g => g.First().SiteId.Value);
    }

    /// <summary>Equipo → rack (para filtrar puertos y conexiones por jerarquía).</summary>
    private async Task<IReadOnlyDictionary<Guid, Guid>> RackOfDeviceAsync(CancellationToken ct)
    {
        var devices = await _resources.GetDeviceRowsAsync(ct).ConfigureAwait(false);
        return devices.GroupBy(d => d.Id.Value).ToDictionary(g => g.Key, g => g.First().RackId.Value);
    }

    /// <summary>
    /// Racks que cumplen el filtro jerárquico (local / planta / sala) dentro de la organización activa, o nulo si no hay
    /// filtro jerárquico (o no hay base de datos para resolverlo).
    /// </summary>
    private async Task<HashSet<Guid>?> RackFilterAsync(ResourceFilterDto filter, OrganizationScope scope, CancellationToken ct)
    {
        if (filter.SiteId is null && filter.FloorId is null && filter.RoomId is null)
        {
            return null;
        }

        if (_factory is null)
        {
            return null;
        }

        var siteId = filter.SiteId?.Value;
        var floorId = filter.FloorId?.Value;
        var roomId = filter.RoomId?.Value;
        return await _factory.ReadAsync(async (db, token) =>
        {
            var floorsOfSite = siteId is { } sid
                ? await db.Floors.ForOrganization(scope).Where(f => f.SiteId == sid).Select(f => f.Id).ToListAsync(token).ConfigureAwait(false)
                : null;
            var racks = await db.Racks.ForOrganization(scope)
                .Select(r => new { r.Id, r.FloorId, r.RoomId })
                .ToListAsync(token).ConfigureAwait(false);
            return racks
                .Where(r => floorsOfSite is null || (r.FloorId is { } f && floorsOfSite.Contains(f)))
                .Where(r => floorId is null || r.FloorId == floorId)
                .Where(r => roomId is null || r.RoomId == roomId)
                .Select(r => r.Id)
                .ToHashSet();
        }, ct).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ formato

    private static IReadOnlyList<string?> Row(params string?[] cells) => cells;

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string? Date(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Area(double areaM2, ResourceExportTexts t) =>
        areaM2 > 0 ? areaM2.ToString("0.#", t.Culture) : null;

    private static string Position(DeviceRowDto d) => d.HeightU > 1
        ? string.Create(CultureInfo.InvariantCulture, $"U{d.PositionU}–U{d.PositionU + d.HeightU - 1}")
        : string.Create(CultureInfo.InvariantCulture, $"U{d.PositionU}");

    private static string PortText(int number) => string.Create(CultureInfo.InvariantCulture, $"p{number}");

    private static string? Responsible(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? ResponsibleSource(string? own, string? effective, ResourceExportTexts t)
    {
        if (!string.IsNullOrWhiteSpace(own)) return t.ResponsibleOwn;
        return string.IsNullOrWhiteSpace(effective) ? null : t.ResponsibleInherited;
    }

    private static string ConnectionMedium(ConnectionRowDto c, ResourceExportTexts t)
    {
        var path = (c.PatchPanel, c.Outlet) switch
        {
            (not null, not null) => t.PathPanelOutlet,
            (not null, null) => t.PathPanel,
            (null, not null) => t.PathOutlet,
            _ => t.PathDirect,
        };
        return string.IsNullOrWhiteSpace(c.Speed) ? path : $"{c.Speed} · {path}";
    }

    // Claves de búsqueda: mismas piezas que ResourcesViewModel.SearchText (las etiquetas en español de la UI y, si la
    // cultura de exportación es otra, también las suyas para no perder coincidencias).
    private static string DeviceSearch(DeviceRowDto d, ResourceExportTexts t) =>
        Join(d.Code, d.Name, ResourceExportTexts.Spanish.Kind(d.Kind), t.Kind(d.Kind), d.Manufacturer, d.Model, d.SerialNumber, d.SiteName,
            d.FloorName, d.RoomName, d.RackName, Date(d.PurchaseDate), Date(d.CommissionDate));

    private static string PortSearch(PortRowDto p, ResourceExportTexts t) =>
        Join(p.DeviceName, p.RackName, PortText(p.Number), ResourceExportTexts.Spanish.Medium(p.Medium), ResourceExportTexts.Spanish.PortState(p.State),
            t.PortState(p.State), p.SpeedLabel, p.VlanLabel, p.ConnectedTo, p.PoE ? "PoE" : null);

    private static string Join(params string?[] parts) =>
        string.Join('\u001F', parts.Where(p => !string.IsNullOrEmpty(p)));

    private string UserName()
    {
        var name = _session?.CurrentUser?.Name;
        return string.IsNullOrWhiteSpace(name) ? ActivityRecorder.SystemUserName : name;
    }

    // ------------------------------------------------------------------ PDF

    private sealed record PdfModel(
        ResourceExportTexts Texts,
        ResourceFilterDto Filter,
        IReadOnlyList<string> Headers,
        IReadOnlyList<float> Weights,
        IReadOnlyList<IReadOnlyList<string?>> Rows,
        bool Truncated,
        string? OrganizationName,
        string GeneratedBy,
        DateTimeOffset GeneratedAt);

    private static Document ComposePdf(PdfModel m)
    {
        var title = m.Texts.TabTitle(m.Filter.Tab);
        var wide = m.Headers.Count > 10;
        return Document.Create(doc => doc.Page(page =>
        {
            page.Size(PageSizes.A4.Landscape());
            page.MarginHorizontal(wide ? 20 : 28);
            page.MarginVertical(24);
            page.PageColor(PdfReportTheme.White);
            page.DefaultTextStyle(s => s.FontSize(8.5f).FontColor(PdfReportTheme.Ink));

            page.Header().Element(c => ComposeHeader(c, m, title));
            page.Content().Element(c => ComposeContent(c, m));
            page.Footer().Element(c => ComposeFooter(c, m));
        }));
    }

    /// <summary>Cabecera: marca, título del informe, organización, título de la pestaña y resumen del filtro.</summary>
    private static void ComposeHeader(IContainer container, PdfModel m, string title)
    {
        var t = m.Texts;
        container.PaddingBottom(10).Column(col =>
        {
            col.Item().Row(row =>
            {
                row.AutoItem().AlignMiddle().Width(16).Height(16).Background(PdfReportTheme.Accent).CornerRadius(4)
                    .AlignCenter().AlignMiddle().Text("RP").FontSize(7).Bold().FontColor(PdfReportTheme.White);
                row.ConstantItem(6);
                row.RelativeItem().AlignMiddle().Text(text =>
                {
                    text.Span("RackPulse").FontSize(9).Bold().FontColor(PdfReportTheme.Ink);
                    text.Span("  ·  " + t.ReportTitle + " · " + title).FontSize(8.5f).FontColor(PdfReportTheme.Muted);
                });
                if (!string.IsNullOrWhiteSpace(m.OrganizationName))
                {
                    row.AutoItem().AlignMiddle().Text(m.OrganizationName).FontSize(8).SemiBold().FontColor(PdfReportTheme.Accent).ClampLines(1);
                }
            });
            col.Item().PaddingTop(5).LineHorizontal(0.75f).LineColor(PdfReportTheme.Line);
            col.Item().PaddingTop(6).Text(title).FontSize(15).Bold().FontColor(PdfReportTheme.Ink);
            col.Item().PaddingTop(2).Text(FilterSummary(m)).FontSize(8).FontColor(PdfReportTheme.Muted);
        });
    }

    /// <summary>Contenido: aviso de truncado, aviso de tabla vacía o la tabla.</summary>
    private static void ComposeContent(IContainer container, PdfModel m)
    {
        var t = m.Texts;
        container.Column(col =>
        {
            if (m.Truncated)
            {
                col.Item().PaddingBottom(6).Element(c => PdfReportTheme.Badge(
                    c,
                    string.Format(t.Culture, t.TruncatedNotice, m.Rows.Count),
                    PdfReportTheme.Warn,
                    PdfReportTheme.WarnSoft));
            }

            if (m.Rows.Count == 0)
            {
                col.Item().PaddingTop(12).Text(t.EmptyNotice).FontSize(9).FontColor(PdfReportTheme.Muted);
                return;
            }

            col.Item().Table(table => ComposeTable(table, m));
        });
    }

    /// <summary>Tabla con columnas de ancho relativo, cabecera repetida y «—» en las celdas vacías.</summary>
    private static void ComposeTable(TableDescriptor table, PdfModel m)
    {
        table.ColumnsDefinition(cd =>
        {
            foreach (var w in m.Weights)
            {
                cd.RelativeColumn(w);
            }
        });

        table.Header(h =>
        {
            foreach (var header in m.Headers)
            {
                h.Cell().Element(PdfReportTheme.HeaderCell).Text(header);
            }
        });

        foreach (var row in m.Rows)
        {
            for (var i = 0; i < m.Headers.Count; i++)
            {
                var value = i < row.Count ? row[i] : null;
                table.Cell().Element(PdfReportTheme.BodyCell).Text(string.IsNullOrWhiteSpace(value) ? "—" : value);
            }
        }
    }

    /// <summary>Pie: fecha, autor y filas, y numeración de páginas.</summary>
    private static void ComposeFooter(IContainer container, PdfModel m)
    {
        var t = m.Texts;
        container.PaddingTop(6).Column(col =>
        {
            col.Item().LineHorizontal(0.5f).LineColor(PdfReportTheme.Line);
            col.Item().PaddingTop(4).Row(row =>
            {
                row.RelativeItem().Text(string.Format(
                        t.Culture,
                        t.GeneratedFooter,
                        m.GeneratedAt.ToString("g", t.Culture),
                        m.GeneratedBy,
                        m.Rows.Count))
                    .FontSize(7).FontColor(PdfReportTheme.Muted).ClampLines(1);
                row.AutoItem().Text(text =>
                {
                    text.DefaultTextStyle(s => s.FontSize(7.5f).FontColor(PdfReportTheme.Muted));
                    text.Span(t.PageWord + " ");
                    text.CurrentPageNumber().SemiBold().FontColor(PdfReportTheme.Ink);
                    text.Span(" " + t.OfWord + " ");
                    text.TotalPages().SemiBold().FontColor(PdfReportTheme.Ink);
                });
            });
        });
    }

    private static string FilterSummary(PdfModel m)
    {
        var t = m.Texts;
        var parts = new List<string> { string.Format(t.Culture, t.RowsSummary, m.Rows.Count) };
        if (!string.IsNullOrWhiteSpace(m.Filter.SearchText))
        {
            parts.Add(string.Format(t.Culture, t.SearchSummary, m.Filter.SearchText.Trim()));
        }

        if (m.Filter.SiteId is not null || m.Filter.FloorId is not null || m.Filter.RoomId is not null)
        {
            parts.Add(t.HierarchySummary);
        }

        return string.Join("  ·  ", parts);
    }

    /// <summary>Escritura segura: temporal en la misma carpeta y reemplazo al final.</summary>
    private static void WriteAtomically(string path, byte[] bytes)
    {
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        var temp = Path.Combine(string.IsNullOrEmpty(directory) ? "." : directory, "." + Path.GetFileName(path) + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp");
        try
        {
            File.WriteAllBytes(temp, bytes);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
            catch (IOException)
            {
                // El temporal huérfano no invalida la exportación.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    // ------------------------------------------------------------------ actividad

    private async Task RecordAsync(ResourceFilterDto filter, ResourceExportResult result, ResourceExportTexts t, CancellationToken ct)
    {
        if (_activity is null || !result.Success) return;
        try
        {
            // La Actividad se escribe siempre en español (como el resto de entradas del registro).
            var es = ResourceExportTexts.Spanish;
            var message = string.Format(
                es.Culture,
                "Exportación {0} de Recursos · {1}: {2:N0} fila(s){3}{4}",
                result.Format == ResourceExportFormat.Csv ? "CSV" : "PDF",
                es.TabTitle(filter.Tab),
                result.RowCount,
                string.IsNullOrWhiteSpace(filter.SearchText) ? string.Empty : $" · búsqueda «{filter.SearchText.Trim()}»",
                result.Truncated ? " (truncado al límite)" : string.Empty);
            var target = result.OutputFilePath is { } path ? Path.GetFileName(path) : result.SuggestedFileName;
            await _activity.AppendAsync(ActivitySeverity.Info, ActivityCategory.Rack, UserName(), message, target, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // Registrar la exportación es opcional: una base de solo lectura no debe impedir exportar.
        }
    }
}

/// <summary>Textos de la exportación de Recursos por idioma (es-ES / en-US; preparado para ORC-222).</summary>
internal sealed class ResourceExportTexts
{
    private ResourceExportTexts(bool english)
    {
        English = english;
        Culture = CultureInfo.GetCultureInfo(english ? SupportedLanguages.English : SupportedLanguages.Spanish);
    }

    /// <summary>Textos en español (por defecto).</summary>
    public static ResourceExportTexts Spanish { get; } = new(false);

    /// <summary>Textos en inglés.</summary>
    public static ResourceExportTexts EnglishTexts { get; } = new(true);

    /// <summary>Si es inglés.</summary>
    public bool English { get; }

    /// <summary>Cultura de formato.</summary>
    public CultureInfo Culture { get; }

    /// <summary>Textos para un código de idioma ya normalizado.</summary>
    public static ResourceExportTexts For(string language) =>
        string.Equals(language, SupportedLanguages.English, StringComparison.OrdinalIgnoreCase) ? EnglishTexts : Spanish;

    private string L(string es, string en) => English ? en : es;

    public string ReportTitle => L("Recursos", "Resources");

    public string PermissionAction => L("exportar los recursos", "export resources");

    public string PermissionDenied => L("No tienes permiso para exportar recursos.", "You are not allowed to export resources.");

    public string MissingPdfPath => L("Indica la ruta del archivo PDF de destino.", "Choose a destination path for the PDF file.");

    public string OtherOrganization => L(
        "Solo se puede exportar la organización activa. Cambia de organización y vuelve a intentarlo.",
        "Only the active organization can be exported. Switch organization and try again.");

    public string SitesUnavailable => L("La pestaña Locales no está disponible para exportar.", "The Sites tab is not available for export.");

    public string WriteDenied => L("Sin permiso para escribir el archivo: {0}", "Not allowed to write the file: {0}");

    public string WriteFailed => L("No se pudo escribir el archivo (¿está abierto en otro programa?): {0}", "The file could not be written (is it open in another program?): {0}");

    public string GenericFailure => L("Error al exportar los recursos: {0}", "Error exporting resources: {0}");

    public string TruncatedNotice => L("Exportación limitada a las primeras {0:N0} filas", "Export limited to the first {0:N0} rows");

    public string EmptyNotice => L("No hay filas que exportar con el filtro actual.", "There are no rows to export with the current filter.");

    public string GeneratedFooter => L("Generado el {0} por {1} · {2:N0} fila(s)", "Generated on {0} by {1} · {2:N0} row(s)");

    public string RowsSummary => L("{0:N0} fila(s)", "{0:N0} row(s)");

    public string SearchSummary => L("Búsqueda: «{0}»", "Search: \"{0}\"");

    public string HierarchySummary => L("Filtrado por ubicación", "Filtered by location");

    public string PageWord => L("Página", "Page");

    public string OfWord => L("de", "of");

    public string ResponsibleOwn => L("Propio", "Own");

    public string ResponsibleInherited => L("Heredado de planta", "Inherited from floor");

    public string PathPanelOutlet => L("Panel + roseta", "Panel + outlet");

    public string PathPanel => L("Panel", "Panel");

    public string PathOutlet => L("Roseta", "Outlet");

    public string PathDirect => L("Directo", "Direct");

    // ORC-236: «Categoría» se añade al final (no altera el índice de las columnas previas).
    public IReadOnlyList<string> SiteHeaders => English
        ? new[] { "Name", "Address", "City", "Floors", "Racks", "Outlets", "Status", "Responsible", "Category" }
        : new[] { "Nombre", "Dirección", "Ciudad", "Plantas", "Racks", "Rosetas", "Estado", "Responsable", "Categoría" };

    /// <summary>Etiqueta de la categoría de un local (ORC-236: «Csv_SiteCategory_*»; vacía si no tiene; valor tal cual si es desconocida).</summary>
    /// <param name="key">Clave de la categoría.</param>
    /// <returns>Etiqueta.</returns>
    public string SiteCategory(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        var info = RackPulse.Contracts.Catalogs.SiteCategoryCatalog.Get(key);
        return info is null
            ? key.Trim()
            : RackPulse.Data.Localization.ReportTextProvider.Default.Get(info.CsvTextKey, English ? SupportedLanguages.English : SupportedLanguages.Spanish);
    }

    public IReadOnlyList<string> FloorHeaders => English
        ? new[] { "Site", "Floor", "Level", "Area (m²)", "Rooms", "Racks", "Responsible" }
        : new[] { "Local", "Planta", "Nivel", "Superficie (m²)", "Habitaciones", "Racks", "Responsable" };

    public IReadOnlyList<string> RoomHeaders => English
        ? new[] { "Site", "Floor", "Room", "Category", "Outlets", "Racks", "Responsible", "Responsible source" }
        : new[] { "Local", "Planta", "Habitación", "Categoría", "Rosetas", "Racks", "Responsable", "Origen del responsable" };

    public IReadOnlyList<string> DeviceHeaders => English
        ? new[]
        {
            "ID", "Name", "Type", "Manufacturer", "Model", "Serial number", "Site", "Floor", "Room", "Rack", "U position", "Height (U)",
            "Ports in use", "Total ports", "Purchase date", "Commissioning date", "Responsible", "Responsible source",
        }
        : new[]
        {
            "ID", "Nombre", "Tipo", "Fabricante", "Modelo", "Nº de serie", "Local", "Planta", "Sala", "Rack", "Posición U", "Altura (U)",
            "Puertos en uso", "Puertos totales", "Fecha de compra", "Puesta en servicio", "Responsable", "Origen del responsable",
        };

    public IReadOnlyList<string> PortHeaders => English
        ? new[] { "Device", "Rack", "Port", "Medium", "Status", "Speed", "VLAN", "PoE", "Destination" }
        : new[] { "Equipo", "Rack", "Puerto", "Medio", "Estado", "Velocidad", "VLAN", "PoE", "Destino" };

    public IReadOnlyList<string> ConnectionHeaders => English
        ? new[] { "Origin", "Medium / Type", "Patch panel", "Outlet", "Destination", "Status", "VLAN", "Speed" }
        : new[] { "Origen", "Medio / Tipo", "Panel", "Roseta", "Destino", "Estado", "VLAN", "Velocidad" };

    public string TabTitle(ResourceTab tab) => tab switch
    {
        ResourceTab.Sites => L("Locales", "Sites"),
        ResourceTab.Floors => L("Pisos", "Floors"),
        ResourceTab.Rooms => L("Habitaciones", "Rooms"),
        ResourceTab.Devices => L("Dispositivos", "Devices"),
        ResourceTab.Ports => L("Puertos", "Ports"),
        _ => L("Conexiones", "Connections"),
    };

    /// <summary>Raíz del nombre de archivo (siempre en español, estable para scripts).</summary>
    public string TabStem(ResourceTab tab) => tab switch
    {
        ResourceTab.Sites => "locales",
        ResourceTab.Floors => "pisos",
        ResourceTab.Rooms => "habitaciones",
        ResourceTab.Devices => "dispositivos",
        ResourceTab.Ports => "puertos",
        _ => "conexiones",
    };

    public string Kind(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => "Switch",
        DeviceKind.PatchPanel => "Patch Panel",
        DeviceKind.Router => "Router",
        DeviceKind.Server => L("Servidor", "Server"),
        DeviceKind.Ups => L("SAI", "UPS"),
        DeviceKind.Firewall => "Firewall",
        DeviceKind.Accessory => L("Accesorio", "Accessory"),
        _ => kind.ToString(),
    };

    public string Medium(PortMedium medium) => medium switch
    {
        PortMedium.Rj45 => "RJ45",
        PortMedium.SfpPlus => "SFP+",
        _ => medium.ToString(),
    };

    public string PortState(PortLinkState state) => state switch
    {
        PortLinkState.Up => L("Conectado", "Connected"),
        PortLinkState.Down => L("Incompleto", "Incomplete"),
        PortLinkState.Planned => L("Planificado", "Planned"),
        PortLinkState.Faulty => L("Averiado", "Faulty"),
        PortLinkState.Free => L("Libre", "Free"),
        PortLinkState.Disabled => L("Deshabilitado", "Disabled"),
        _ => state.ToString(),
    };
}
