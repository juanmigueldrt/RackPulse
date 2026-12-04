using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.Export;
using RackPulse.Data.Entities;
using RackPulse.Data.Localization;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Export;

/// <summary>
/// <see cref="ICsvExportService"/> sobre SQLite (P2 · ORC-213). Arma las filas con las mismas consultas que alimentan
/// las vistas (<see cref="IResourceQueryService"/>, <see cref="INetworkService"/>, <see cref="IUserDirectoryService"/>,
/// <see cref="IActivityLogService"/>) y, para Racks, una lectura directa de la ubicación (local, planta, sala). El formato
/// (RFC 4180, BOM, anti-inyección de fórmulas, límite de filas) lo pone <see cref="CsvDocumentBuilder"/>.
/// </summary>
/// <remarks>
/// Requiere <see cref="Permission.View"/> (si hay <see cref="IPermissionService"/>); sin él lanza
/// <see cref="UnauthorizedAccessException"/>. Tras exportar deja una entrada informativa en Actividad, sin fallar si no se
/// puede escribir. Nunca exporta hashes de contraseña: los usuarios salen de <see cref="UserDto"/>, que no los lleva.
/// </remarks>
public sealed class SqliteCsvExportService : ICsvExportService
{
    private const int ActivityPageSize = 500;
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly IResourceQueryService _resources;
    private readonly INetworkService _networks;
    private readonly IUserDirectoryService _users;
    private readonly IActivityLogService _activity;
    private readonly IPermissionService? _permissions;
    private readonly ICurrentUserService? _currentUser;
    private readonly IActiveOrganizationContext? _activeOrg;
    private readonly IUserLanguagePreferenceService? _languages;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="resources">Filas de Recursos.</param>
    /// <param name="networks">Redes LAN/VLAN y WLAN.</param>
    /// <param name="users">Directorio de usuarios.</param>
    /// <param name="activity">Registro de actividad.</param>
    /// <param name="permissions">Permisos, o nulo (sin comprobación).</param>
    /// <param name="currentUser">Sesión actual (autor de la entrada de Actividad), o nulo.</param>
    /// <param name="activeOrg">Organización activa (P3 · ORC-229); nulo = organización por defecto.</param>
    /// <param name="languages">Idioma por perfil (P3 · ORC-222) cuando <see cref="CsvExportOptions.Culture"/> es nulo.</param>
    public SqliteCsvExportService(
        IDbContextFactory<RackPulseDbContext> factory,
        IResourceQueryService resources,
        INetworkService networks,
        IUserDirectoryService users,
        IActivityLogService activity,
        IPermissionService? permissions = null,
        ICurrentUserService? currentUser = null,
        IActiveOrganizationContext? activeOrg = null,
        IUserLanguagePreferenceService? languages = null)
    {
        _activeOrg = activeOrg;
        _languages = languages;
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _networks = networks ?? throw new ArgumentNullException(nameof(networks));
        _users = users ?? throw new ArgumentNullException(nameof(users));
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _permissions = permissions;
        _currentUser = currentUser;
    }

    /// <inheritdoc />
    public async Task<CsvExportResult> ExportAsync(CsvExportEntityKind kind, CsvExportOptions? options = null, CancellationToken ct = default)
    {
        var opts = options ?? CsvExportOptions.Default;
        if (_permissions is not null)
        {
            var allowed = await _permissions.EnsureAsync(Permission.View, null, ct).ConfigureAwait(false);
            if (allowed.Failed)
            {
                throw new UnauthorizedAccessException(allowed.ErrorMessage ?? "No tienes permiso para exportar este listado.");
            }
        }

        // Se pide una fila más del límite para que el generador detecte el truncado.
        var take = opts.MaxRows == int.MaxValue ? int.MaxValue : opts.MaxRows + 1;

        // P3 · ORC-222: cabeceras y etiquetas en el idioma pedido → el del perfil activo → «es-ES».
        var language = await ReportLanguage.ResolveAsync(opts.Culture, _currentUser, _languages, ct).ConfigureAwait(false);
        var (stem, rows) = kind switch
        {
            CsvExportEntityKind.Resources => ("recursos", await ResourceRowsAsync(language, ct).ConfigureAwait(false)),
            CsvExportEntityKind.Racks => ("racks", await RackRowsAsync(language, ct).ConfigureAwait(false)),
            CsvExportEntityKind.Vlans => ("vlan", await VlanRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Wlans => ("wlan", await WlanRowsAsync(language, ct).ConfigureAwait(false)),
            CsvExportEntityKind.Users => ("usuarios", await UserRowsAsync(language, ct).ConfigureAwait(false)),
            CsvExportEntityKind.ActivityLog => ("actividad", await ActivityRowsAsync(take, language, ct).ConfigureAwait(false)),
            CsvExportEntityKind.Endpoints => ("endpoints", await EndpointRowsAsync(language, opts.EntityIds, ct).ConfigureAwait(false)),
            CsvExportEntityKind.Outlets => ("rosetas", await OutletRowsAsync(opts.EntityIds, ct).ConfigureAwait(false)),
            CsvExportEntityKind.Projects => ("proyectos", await ProjectRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Templates => ("plantillas", await TemplateRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Organizations => ("organizaciones", await OrganizationRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Sites => ("locales", await SiteRowsAsync(ct).ConfigureAwait(false)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Listado CSV no soportado."),
        };
        var headers = CsvExportColumns.Headers(kind, language);

        var result = CsvDocumentBuilder.Build(stem, headers, rows, opts);
        await RecordAsync(kind, result, ct).ConfigureAwait(false);
        return result;
    }

    // ------------------------------------------------------------------ filas

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> ResourceRowsAsync(string language, CancellationToken ct)
    {
        var devices = await _resources.GetDeviceRowsAsync(ct).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(DateTime.Today);
        return devices.Select(d => (IReadOnlyList<string?>)new string?[]
        {
            d.Code,
            d.Name,
            CsvExportColumns.KindLabel(d.Kind, language),
            d.Manufacturer,
            d.Model,
            d.SerialNumber,
            d.SiteName,
            d.FloorName,
            d.RoomName,
            d.RackName,
            Int(d.PositionU),
            Int(d.HeightU),
            Int(d.UsedPorts),
            Int(d.PortCount),
            Date(d.PurchaseDate),
            Date(d.CommissionDate),
            CsvExportColumns.DeviceStatus(d.CommissionDate, today, language),
        }).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> RackRowsAsync(string language, CancellationToken ct)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        var data = await _factory.ReadAsync(async (db, token) =>
        {
            var sites = await db.Sites.ForOrganization(scope).Select(s => new { s.Id, s.Name }).ToDictionaryAsync(s => s.Id, s => s.Name, token).ConfigureAwait(false);
            var floors = await db.Floors.ForOrganization(scope).Select(f => new { f.Id, f.SiteId, f.Name }).ToListAsync(token).ConfigureAwait(false);
            var rooms = await db.Rooms.ForOrganization(scope).Select(r => new { r.Id, r.Name }).ToDictionaryAsync(r => r.Id, r => r.Name, token).ConfigureAwait(false);
            var racks = await db.Racks.ForOrganization(scope)
                .Select(r => new { r.Id, r.Name, r.Location, r.HeightU, r.FloorId, r.RoomId })
                .ToListAsync(token).ConfigureAwait(false);
            var devices = await db.Devices.ForOrganization(scope)
                .Select(d => new { d.RackId, d.HeightU })
                .ToListAsync(token).ConfigureAwait(false);

            var floorById = floors.ToDictionary(f => f.Id);
            var byRack = devices.ToLookup(d => d.RackId);
            return racks.Select(r =>
            {
                var floor = r.FloorId is { } fid && floorById.TryGetValue(fid, out var f) ? f : null;
                var mounted = byRack[r.Id].ToArray();
                var usedU = Math.Min(r.HeightU, mounted.Sum(d => Math.Max(0, d.HeightU)));
                return new RackRow(
                    floor is null ? null : sites.GetValueOrDefault(floor.SiteId),
                    floor?.Name,
                    r.RoomId is { } rid ? rooms.GetValueOrDefault(rid) : null,
                    r.Name,
                    r.Location,
                    r.HeightU,
                    usedU,
                    mounted.Length,
                    floor is not null);
            }).ToArray();
        }, ct).ConfigureAwait(false);

        return data
            .OrderBy(r => r.Site ?? "￿", StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Floor ?? string.Empty, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(r => r.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(r => (IReadOnlyList<string?>)new string?[]
            {
                r.Name,
                r.Site,
                r.Floor,
                r.Room,
                r.Location,
                Int(r.HeightU),
                Int(r.UsedU),
                Int(Math.Max(0, r.HeightU - r.UsedU)),
                Int(r.DeviceCount),
                CsvExportColumns.RackStatus(r.Placed, r.HeightU, r.UsedU, language),
            })
            .ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> EndpointRowsAsync(string language, IReadOnlySet<Guid>? entityIds, CancellationToken ct)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync(async (db, token) =>
        {
            var q = db.Endpoints.ForOrganization(db, scope).OrderBy(e => e.Name);
            var endpoints = entityIds is null
                ? await q.ToListAsync(token).ConfigureAwait(false)
                : await q.Where(e => entityIds.Contains(e.Id)).ToListAsync(token).ConfigureAwait(false);
            var ids = endpoints.Select(e => (Guid?)e.Id).ToList();
            var drops = await db.Connections.Where(c => c.Kind == ConnectionKind.UserDrop && ids.Contains(c.ToEndpointId))
                .Select(c => new { c.ToEndpointId, Outlet = c.FromOutlet!.Code }).ToListAsync(token).ConfigureAwait(false);
            var outletOf = drops.GroupBy(d => d.ToEndpointId).ToDictionary(g => g.Key!.Value, g => g.First().Outlet);
            return (IReadOnlyList<IReadOnlyList<string?>>)endpoints.Select(e => (IReadOnlyList<string?>)new string?[]
            {
                e.Name,
                CsvExportColumns.EndpointKindLabel(e.Kind, language),
                e.Ip,
                e.Mac,
                e.AssignedTo,
                e.PoeDrawWatts?.ToString(CultureInfo.InvariantCulture),
                e.Status,
                outletOf.GetValueOrDefault(e.Id),
            }).ToArray();
        }, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> OutletRowsAsync(IReadOnlySet<Guid>? entityIds, CancellationToken ct)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync(async (db, token) =>
        {
            var q = db.Outlets.ForOrganization(scope).OrderBy(o => o.Code);
            var outlets = await (entityIds is null ? q : q.Where(o => entityIds.Contains(o.Id)))
                .Select(o => new
                {
                    o.Code, o.Label, o.Location, o.Workstation,
                    Site = o.Floor != null ? o.Floor.Site!.Name : null,
                    Floor = o.Floor != null ? o.Floor.Name : null,
                    Room = o.Room != null ? o.Room.Name : null,
                }).ToListAsync(token).ConfigureAwait(false);
            return (IReadOnlyList<IReadOnlyList<string?>>)outlets.Select(o => (IReadOnlyList<string?>)new string?[]
            {
                o.Code, o.Label, o.Location, o.Workstation, o.Site, o.Floor, o.Room,
            }).ToArray();
        }, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> ProjectRowsAsync(CancellationToken ct)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync(async (db, token) =>
        {
            var projects = await db.Projects.ForOrganization(scope).OrderBy(p => p.Code)
                .Select(p => new { p.Code, p.Name, p.Customer, p.Status, p.Created, Sites = p.Sites.Count }).ToListAsync(token).ConfigureAwait(false);
            return (IReadOnlyList<IReadOnlyList<string?>>)projects.Select(p => (IReadOnlyList<string?>)new string?[]
            {
                p.Code, p.Name, p.Customer, p.Status, Date(p.Created), Int(p.Sites),
            }).ToArray();
        }, ct).ConfigureAwait(false);
    }

    // La librería de plantillas es común a todas las organizaciones (no lleva OrganizationId).
    private Task<IReadOnlyList<IReadOnlyList<string?>>> TemplateRowsAsync(CancellationToken ct)
        => _factory.ReadAsync(async (db, token) =>
        {
            var templates = await db.DeviceTemplates.OrderBy(t => t.Vendor).ThenBy(t => t.Model)
                .Select(t => new { t.Vendor, t.Model, t.Kind, t.HeightU, t.DepthMm, t.PowerWatts, Ports = t.Ports.Count }).ToListAsync(token).ConfigureAwait(false);
            return (IReadOnlyList<IReadOnlyList<string?>>)templates.Select(t => (IReadOnlyList<string?>)new string?[]
            {
                t.Vendor, t.Model, CsvExportColumns.KindLabel(t.Kind), Int(t.HeightU), Int(t.DepthMm), Int(t.PowerWatts), Int(t.Ports),
            }).ToArray();
        }, ct);

    private Task<IReadOnlyList<IReadOnlyList<string?>>> OrganizationRowsAsync(CancellationToken ct)
        => _factory.ReadAsync(async (db, token) =>
        {
            var orgs = await db.Organizations.OrderByDescending(o => o.IsDefault).ThenBy(o => o.Name)
                .Select(o => new { o.Name, o.Slug, o.Description, o.IsDefault, Sites = o.Sites.Count }).ToListAsync(token).ConfigureAwait(false);
            return (IReadOnlyList<IReadOnlyList<string?>>)orgs.Select(o => (IReadOnlyList<string?>)new string?[]
            {
                o.Name, o.Slug, o.Description, o.IsDefault ? "Sí" : "No", Int(o.Sites),
            }).ToArray();
        }, ct);

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> SiteRowsAsync(CancellationToken ct)
    {
        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        return await _factory.ReadAsync(async (db, token) =>
        {
            var sites = await db.Sites.ForOrganization(scope).OrderBy(s => s.Name)
                .Select(s => new { s.Name, s.Address, s.City, s.Status, Floors = s.Floors.Count }).ToListAsync(token).ConfigureAwait(false);
            return (IReadOnlyList<IReadOnlyList<string?>>)sites.Select(s => (IReadOnlyList<string?>)new string?[]
            {
                s.Name, s.Address, s.City, s.Status, Int(s.Floors),
            }).ToArray();
        }, ct).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> VlanRowsAsync(CancellationToken ct)
    {
        var networks = await _networks.GetNetworksAsync(ct).ConfigureAwait(false);
        return networks.Select(CsvExportColumns.VlanRow).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> WlanRowsAsync(string language, CancellationToken ct)
    {
        var wlans = await _networks.GetWlansAsync(ct).ConfigureAwait(false);
        return wlans.Select(w => CsvExportColumns.WlanRow(w, language)).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> UserRowsAsync(string language, CancellationToken ct)
    {
        var users = await _users.GetUsersAsync(ct).ConfigureAwait(false);
        return users.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).Select(u => CsvExportColumns.UserRow(u, language)).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> ActivityRowsAsync(int take, string language, CancellationToken ct)
    {
        var rows = new List<IReadOnlyList<string?>>();
        var filter = new ActivityFilterDto();
        for (var page = 1; rows.Count < take; page++)
        {
            var result = await _activity.QueryAsync(filter, page, ActivityPageSize, ct).ConfigureAwait(false);
            foreach (var entry in result.Items)
            {
                if (rows.Count >= take) break;
                rows.Add(CsvExportColumns.ActivityRow(entry, language));
            }

            if (result.Items.Count < ActivityPageSize || (long)page * ActivityPageSize >= result.Total) break;
        }

        return rows;
    }

    // ------------------------------------------------------------------ actividad

    private async Task RecordAsync(CsvExportEntityKind kind, CsvExportResult result, CancellationToken ct)
    {
        try
        {
            var userName = _currentUser?.CurrentUser?.Name;
            if (string.IsNullOrWhiteSpace(userName)) userName = "Sistema";
            var message = string.Format(
                Es,
                "Exportación CSV de {0}: {1:N0} fila(s){2}",
                CsvExportColumns.KindTitle(kind),
                result.RowCount,
                result.Truncated ? " (truncado al límite)" : string.Empty);
            await _activity.AppendAsync(ActivitySeverity.Info, CsvExportColumns.CategoryOf(kind), userName, message, result.SuggestedFileName, ct)
                .ConfigureAwait(false);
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

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string? Date(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private sealed record RackRow(string? Site, string? Floor, string? Room, string Name, string Location, int HeightU, int UsedU, int DeviceCount, bool Placed);
}

/// <summary>
/// Cabeceras y conversión a texto compartidas por las exportaciones CSV (ORC-213). P3 · ORC-222: textos en «es-ES» o
/// «en-US» con <see cref="ReportTextProvider"/> (por defecto español, igual que antes).
/// </summary>
internal static class CsvExportColumns
{
    private static readonly string[] ResourceKeys =
    {
        "Csv_Code", "Csv_Name", "Csv_Category", "Csv_Manufacturer", "Csv_Model", "Csv_Serial", "Csv_Site", "Csv_Floor", "Csv_Room", "Csv_Rack",
        "Csv_StartU", "Csv_HeightU", "Csv_PortsInUse", "Csv_TotalPorts", "Csv_PurchaseDate", "Csv_CommissionDate", "Csv_Status",
    };

    private static readonly string[] RackKeys =
    {
        "Csv_Name", "Csv_Site", "Csv_Floor", "Csv_Room", "Csv_Location", "Csv_TotalU", "Csv_UsedU", "Csv_FreeU", "Csv_MountedDevices", "Csv_Status",
    };

    private static readonly string[] VlanKeys =
    {
        "Csv_VlanId", "Csv_Name", "Csv_Type", "Csv_Subnet", "Csv_Gateway", "Csv_Description", "Csv_AssignedPorts",
    };

    private static readonly string[] WlanKeys =
    {
        "Csv_Ssid", "Csv_Band", "Csv_Security", "Csv_LinkedNetwork", "Csv_Visibility", "Csv_AccessPoints", "Csv_Status",
    };

    private static readonly string[] UserKeys =
    {
        "Csv_Name", "Csv_Email", "Csv_Role", "Csv_Scope", "Csv_ScopeResource", "Csv_Active", "Csv_LastSeenUtc", "Csv_LastSeenLocal",
    };

    private static readonly string[] ActivityKeys =
    {
        "Csv_DateUtc", "Csv_DateLocal", "Csv_User", "Csv_Severity", "Csv_Action", "Csv_Entity", "Csv_Detail",
    };

    /// <summary>Cabeceras de Recursos (español).</summary>
    public static IReadOnlyList<string> Resources => Headers(CsvExportEntityKind.Resources, null);

    /// <summary>Cabeceras de Racks (español).</summary>
    public static IReadOnlyList<string> Racks => Headers(CsvExportEntityKind.Racks, null);

    /// <summary>Cabeceras de VLAN (español).</summary>
    public static IReadOnlyList<string> Vlans => Headers(CsvExportEntityKind.Vlans, null);

    /// <summary>Cabeceras de WLAN (español).</summary>
    public static IReadOnlyList<string> Wlans => Headers(CsvExportEntityKind.Wlans, null);

    /// <summary>Cabeceras de Usuarios (sin contraseñas ni hashes, español).</summary>
    public static IReadOnlyList<string> Users => Headers(CsvExportEntityKind.Users, null);

    /// <summary>Cabeceras del registro de actividad (español).</summary>
    public static IReadOnlyList<string> Activity => Headers(CsvExportEntityKind.ActivityLog, null);

    /// <summary>Cabeceras localizadas de un listado.</summary>
    /// <param name="kind">Listado.</param>
    /// <param name="language">Idioma («es-ES»/«en-US»); nulo = español.</param>
    /// <returns>Cabeceras.</returns>
    public static IReadOnlyList<string> Headers(CsvExportEntityKind kind, string? language)
    {
        var keys = kind switch
        {
            CsvExportEntityKind.Resources => ResourceKeys,
            CsvExportEntityKind.Racks => RackKeys,
            CsvExportEntityKind.Vlans => VlanKeys,
            CsvExportEntityKind.Wlans => WlanKeys,
            CsvExportEntityKind.Users => UserKeys,
            CsvExportEntityKind.ActivityLog => ActivityKeys,
            _ when ExtraHeaders(kind, language) is { } extra => extra,
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Listado CSV no soportado."),
        };
        return keys.Select(k => T(k, language)).ToArray();
    }

    // ORC-255: listados añadidos (cabeceras es/en fijas, sin pasar por ReportTextProvider).
    private static string[]? ExtraHeaders(CsvExportEntityKind kind, string? language)
    {
        var en = language == SupportedLanguages.English;
        return kind switch
        {
            CsvExportEntityKind.Endpoints => en ? new[] { "Name", "Type", "IP", "MAC", "Assigned to", "PoE draw (W)", "Status", "Outlet" }
                : new[] { "Nombre", "Tipo", "IP", "MAC", "Asignado a", "Consumo PoE (W)", "Estado", "Roseta" },
            CsvExportEntityKind.Outlets => en ? new[] { "Code", "Label", "Location", "Workstation", "Site", "Floor", "Room" }
                : new[] { "Código", "Etiqueta", "Ubicación", "Puesto", "Local", "Planta", "Sala" },
            CsvExportEntityKind.Projects => en ? new[] { "Code", "Name", "Customer", "Status", "Created", "Sites" }
                : new[] { "Código", "Nombre", "Cliente", "Estado", "Creado", "Locales" },
            CsvExportEntityKind.Templates => en ? new[] { "Vendor", "Model", "Category", "Height (U)", "Depth (mm)", "Power (W)", "Ports" }
                : new[] { "Fabricante", "Modelo", "Categoría", "Altura (U)", "Fondo (mm)", "Potencia (W)", "Puertos" },
            CsvExportEntityKind.Organizations => en ? new[] { "Name", "Slug", "Description", "Default", "Sites" }
                : new[] { "Nombre", "Identificador", "Descripción", "Por defecto", "Locales" },
            CsvExportEntityKind.Sites => en ? new[] { "Name", "Address", "City", "Status", "Floors" }
                : new[] { "Nombre", "Dirección", "Ciudad", "Estado", "Plantas" },
            _ => null,
        };
    }

    private static string T(string key, string? language) => ReportTextProvider.Default.Get(key, language);

    public static IReadOnlyList<string?> VlanRow(NetworkDto n) => new string?[]
    {
        n.VlanTag?.ToString(CultureInfo.InvariantCulture),
        n.Name,
        n.Kind == NetworkKind.Vlan ? "VLAN" : "LAN",
        n.Cidr,
        n.Gateway,
        n.Description,
        n.AssignedPorts.ToString(CultureInfo.InvariantCulture),
    };

    public static IReadOnlyList<string?> WlanRow(WlanDto w, string? language) => new string?[]
    {
        w.Ssid,
        w.Band switch
        {
            WlanBand.Ghz24 => language == SupportedLanguages.English ? "2.4 GHz" : "2,4 GHz",
            WlanBand.Ghz5 => "5 GHz",
            WlanBand.Ghz6 => "6 GHz",
            WlanBand.Dual => T("Csv_Band_Dual", language),
            _ => w.Band.ToString(),
        },
        w.Security switch
        {
            WlanSecurity.Open => T("Csv_Security_Open", language),
            WlanSecurity.Wpa2Personal => "WPA2 Personal",
            WlanSecurity.Wpa3Personal => "WPA3 Personal",
            WlanSecurity.Wpa2Enterprise => "WPA2 Enterprise",
            _ => w.Security.ToString(),
        },
        w.NetworkName,
        w.Hidden ? T("Csv_Hidden", language) : T("Csv_Visible", language),
        w.AccessPointCount.ToString(CultureInfo.InvariantCulture),
        w.AccessPointCount > 0 ? T("Csv_Broadcasting", language) : T("Csv_NoAccessPoints", language),
    };

    public static IReadOnlyList<string?> UserRow(UserDto u, string? language) => new string?[]
    {
        u.Name,
        u.Email,
        u.Role switch
        {
            UserRole.Owner => T("Csv_Role_Owner", language),
            UserRole.Admin => T("Csv_Role_Admin", language),
            UserRole.Technician => T("Csv_Role_Technician", language),
            UserRole.Viewer => T("Csv_Role_Viewer", language),
            _ => u.Role.ToString(),
        },
        u.ScopeLevel switch
        {
            null => null,
            ScopeLevel.Global => T("Csv_Scope_Global", language),
            ScopeLevel.Organization => T("Csv_Scope_Organization", language),
            ScopeLevel.Site => T("Csv_Site", language),
            ScopeLevel.Floor => T("Csv_Floor", language),
            ScopeLevel.Room => T("Csv_Room", language),
            ScopeLevel.Rack => T("Csv_Rack", language),
            ScopeLevel.Device => T("Csv_Scope_Device", language),
            _ => u.ScopeLevel.ToString(),
        },
        u.Scope ?? (u.ScopeResourceId is { } id && id != Guid.Empty ? id.ToString() : null),
        u.Active ? T("Csv_Yes", language) : T("Csv_No", language),
        u.LastSeen?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        u.LastSeen?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
    };

    public static IReadOnlyList<string?> ActivityRow(ActivityEntryDto e, string? language) => new string?[]
    {
        e.At.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        e.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        e.UserName,
        e.Severity switch
        {
            ActivitySeverity.Info => T("Csv_Severity_Info", language),
            ActivitySeverity.Warning => T("Csv_Severity_Warning", language),
            ActivitySeverity.Error => T("Csv_Severity_Error", language),
            _ => e.Severity.ToString(),
        },
        CategoryLabel(e.Category, language),
        e.Target,
        e.Message,
    };

    /// <summary>Etiqueta CSV de un tipo de equipo final (ORC-236: catálogo único, claves «Csv_EndpointKind_*»).</summary>
    /// <param name="kind">Tipo.</param>
    /// <param name="language">Idioma (nulo = español).</param>
    /// <returns>Etiqueta.</returns>
    public static string EndpointKindLabel(EndpointKind kind, string? language = null)
        => T(RackPulse.Contracts.Catalogs.EndpointKindCatalog.Get(kind).CsvTextKey, language);

    /// <summary>Etiqueta CSV de la categoría de un local (ORC-236: «Csv_SiteCategory_*»; vacía si no tiene; desconocida tal cual).</summary>
    /// <param name="key">Clave de la categoría.</param>
    /// <param name="language">Idioma (nulo = español).</param>
    /// <returns>Etiqueta.</returns>
    public static string SiteCategoryLabel(string? key, string? language = null)
    {
        if (string.IsNullOrWhiteSpace(key)) return string.Empty;
        var info = RackPulse.Contracts.Catalogs.SiteCategoryCatalog.Get(key);
        return info is null ? key.Trim() : T(info.CsvTextKey, language);
    }

    public static string KindLabel(DeviceKind kind, string? language = null) => kind switch
    {
        DeviceKind.Switch => "Switch",
        DeviceKind.PatchPanel => T("Csv_Kind_PatchPanel", language),
        DeviceKind.Router => "Router",
        DeviceKind.Server => T("Csv_Kind_Server", language),
        DeviceKind.Ups => T("Csv_Kind_Ups", language),
        DeviceKind.Firewall => "Firewall",
        DeviceKind.Accessory => T("Csv_Kind_Accessory", language),
        _ => kind.ToString(),
    };

    public static string DeviceStatus(DateOnly? commission, DateOnly today, string? language = null) => commission switch
    {
        null => T("Csv_NoServiceDate", language),
        { } d when d > today => T("Csv_Planned", language),
        _ => T("Csv_InService", language),
    };

    public static string RackStatus(bool placed, int heightU, int usedU, string? language = null)
    {
        if (!placed) return T("Csv_NotPlaced", language);
        if (heightU > 0 && usedU >= heightU) return T("Csv_Full", language);
        return usedU == 0 ? T("Csv_Empty", language) : T("Csv_InUse", language);
    }

    public static string CategoryLabel(ActivityCategory category, string? language = null) => category switch
    {
        ActivityCategory.Rack => "Rack",
        ActivityCategory.Cable => T("Csv_Cat_Cable", language),
        ActivityCategory.Network => T("Csv_Cat_Network", language),
        ActivityCategory.User => T("Csv_User", language),
        ActivityCategory.Settings => T("Csv_Cat_Settings", language),
        ActivityCategory.Billing => T("Csv_Cat_Billing", language),
        _ => category.ToString(),
    };

    public static string KindTitle(CsvExportEntityKind kind) => kind switch
    {
        CsvExportEntityKind.Resources => "Recursos",
        CsvExportEntityKind.Racks => "Racks",
        CsvExportEntityKind.Vlans => "VLAN",
        CsvExportEntityKind.Wlans => "WLAN",
        CsvExportEntityKind.Users => "Usuarios",
        CsvExportEntityKind.ActivityLog => "Registro de actividad",
        CsvExportEntityKind.Endpoints => "Equipos finales",
        CsvExportEntityKind.Outlets => "Rosetas",
        CsvExportEntityKind.Projects => "Proyectos",
        CsvExportEntityKind.Templates => "Plantillas",
        CsvExportEntityKind.Organizations => "Organizaciones",
        CsvExportEntityKind.Sites => "Locales",
        _ => kind.ToString(),
    };

    public static ActivityCategory CategoryOf(CsvExportEntityKind kind) => kind switch
    {
        CsvExportEntityKind.Resources or CsvExportEntityKind.Racks => ActivityCategory.Rack,
        CsvExportEntityKind.Vlans or CsvExportEntityKind.Wlans => ActivityCategory.Network,
        CsvExportEntityKind.Users => ActivityCategory.User,
        CsvExportEntityKind.Endpoints or CsvExportEntityKind.Outlets or CsvExportEntityKind.Templates => ActivityCategory.Rack,
        _ => ActivityCategory.Settings,
    };
}
