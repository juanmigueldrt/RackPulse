using System.Globalization;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Core.Export;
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

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="resources">Filas de Recursos.</param>
    /// <param name="networks">Redes LAN/VLAN y WLAN.</param>
    /// <param name="users">Directorio de usuarios.</param>
    /// <param name="activity">Registro de actividad.</param>
    /// <param name="permissions">Permisos, o nulo (sin comprobación).</param>
    /// <param name="currentUser">Sesión actual (autor de la entrada de Actividad), o nulo.</param>
    /// <param name="activeOrg">Organización activa (P3 · ORC-229); nulo = organización por defecto.</param>
    public SqliteCsvExportService(
        IDbContextFactory<RackPulseDbContext> factory,
        IResourceQueryService resources,
        INetworkService networks,
        IUserDirectoryService users,
        IActivityLogService activity,
        IPermissionService? permissions = null,
        ICurrentUserService? currentUser = null,
        IActiveOrganizationContext? activeOrg = null)
    {
        _activeOrg = activeOrg;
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
        var (stem, headers, rows) = kind switch
        {
            CsvExportEntityKind.Resources => ("recursos", CsvExportColumns.Resources, await ResourceRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Racks => ("racks", CsvExportColumns.Racks, await RackRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Vlans => ("vlan", CsvExportColumns.Vlans, await VlanRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Wlans => ("wlan", CsvExportColumns.Wlans, await WlanRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Users => ("usuarios", CsvExportColumns.Users, await UserRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.ActivityLog => ("actividad", CsvExportColumns.Activity, await ActivityRowsAsync(take, ct).ConfigureAwait(false)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Listado CSV no soportado."),
        };

        var result = CsvDocumentBuilder.Build(stem, headers, rows, opts);
        await RecordAsync(kind, result, ct).ConfigureAwait(false);
        return result;
    }

    // ------------------------------------------------------------------ filas

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> ResourceRowsAsync(CancellationToken ct)
    {
        var devices = await _resources.GetDeviceRowsAsync(ct).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(DateTime.Today);
        return devices.Select(d => (IReadOnlyList<string?>)new string?[]
        {
            d.Code,
            d.Name,
            CsvExportColumns.KindLabel(d.Kind),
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
            CsvExportColumns.DeviceStatus(d.CommissionDate, today),
        }).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> RackRowsAsync(CancellationToken ct)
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
                CsvExportColumns.RackStatus(r.Placed, r.HeightU, r.UsedU),
            })
            .ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> VlanRowsAsync(CancellationToken ct)
    {
        var networks = await _networks.GetNetworksAsync(ct).ConfigureAwait(false);
        return networks.Select(CsvExportColumns.VlanRow).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> WlanRowsAsync(CancellationToken ct)
    {
        var wlans = await _networks.GetWlansAsync(ct).ConfigureAwait(false);
        return wlans.Select(CsvExportColumns.WlanRow).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> UserRowsAsync(CancellationToken ct)
    {
        var users = await _users.GetUsersAsync(ct).ConfigureAwait(false);
        return users.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).Select(CsvExportColumns.UserRow).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> ActivityRowsAsync(int take, CancellationToken ct)
    {
        var rows = new List<IReadOnlyList<string?>>();
        var filter = new ActivityFilterDto();
        for (var page = 1; rows.Count < take; page++)
        {
            var result = await _activity.QueryAsync(filter, page, ActivityPageSize, ct).ConfigureAwait(false);
            foreach (var entry in result.Items)
            {
                if (rows.Count >= take) break;
                rows.Add(CsvExportColumns.ActivityRow(entry));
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

/// <summary>Cabeceras y conversión a texto compartidas por las exportaciones CSV (ORC-213).</summary>
internal static class CsvExportColumns
{
    /// <summary>Cabeceras de Recursos.</summary>
    public static readonly IReadOnlyList<string> Resources = new[]
    {
        "Código", "Nombre", "Categoría", "Fabricante", "Modelo", "Nº de serie", "Local", "Planta", "Sala", "Rack",
        "U inicial", "Altura (U)", "Puertos en uso", "Puertos totales", "Fecha de compra", "Puesta en servicio", "Estado",
    };

    /// <summary>Cabeceras de Racks.</summary>
    public static readonly IReadOnlyList<string> Racks = new[]
    {
        "Nombre", "Local", "Planta", "Sala", "Ubicación", "U totales", "U ocupadas", "U libres", "Equipos montados", "Estado",
    };

    /// <summary>Cabeceras de VLAN.</summary>
    public static readonly IReadOnlyList<string> Vlans = new[]
    {
        "VLAN ID", "Nombre", "Tipo", "Subred (CIDR)", "Gateway", "Descripción", "Puertos asignados",
    };

    /// <summary>Cabeceras de WLAN.</summary>
    public static readonly IReadOnlyList<string> Wlans = new[]
    {
        "SSID", "Banda", "Seguridad", "Red vinculada", "Visibilidad", "Puntos de acceso", "Estado",
    };

    /// <summary>Cabeceras de Usuarios (sin contraseñas ni hashes).</summary>
    public static readonly IReadOnlyList<string> Users = new[]
    {
        "Nombre", "Correo", "Rol", "Ámbito", "Recurso de ámbito", "Activo", "Último acceso (UTC)", "Último acceso (local)",
    };

    /// <summary>Cabeceras del registro de actividad.</summary>
    public static readonly IReadOnlyList<string> Activity = new[]
    {
        "Fecha (UTC)", "Fecha (local)", "Usuario", "Gravedad", "Acción", "Entidad", "Detalle",
    };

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

    public static IReadOnlyList<string?> WlanRow(WlanDto w) => new string?[]
    {
        w.Ssid,
        w.Band switch
        {
            WlanBand.Ghz24 => "2,4 GHz",
            WlanBand.Ghz5 => "5 GHz",
            WlanBand.Ghz6 => "6 GHz",
            WlanBand.Dual => "Doble banda",
            _ => w.Band.ToString(),
        },
        w.Security switch
        {
            WlanSecurity.Open => "Abierta",
            WlanSecurity.Wpa2Personal => "WPA2 Personal",
            WlanSecurity.Wpa3Personal => "WPA3 Personal",
            WlanSecurity.Wpa2Enterprise => "WPA2 Enterprise",
            _ => w.Security.ToString(),
        },
        w.NetworkName,
        w.Hidden ? "Oculta" : "Visible",
        w.AccessPointCount.ToString(CultureInfo.InvariantCulture),
        w.AccessPointCount > 0 ? "Emitiendo" : "Sin puntos de acceso",
    };

    public static IReadOnlyList<string?> UserRow(UserDto u) => new string?[]
    {
        u.Name,
        u.Email,
        u.Role switch
        {
            UserRole.Owner => "Propietario",
            UserRole.Admin => "Administrador",
            UserRole.Technician => "Técnico",
            UserRole.Viewer => "Lector",
            _ => u.Role.ToString(),
        },
        u.ScopeLevel switch
        {
            null => null,
            ScopeLevel.Global => "Global",
            ScopeLevel.Organization => "Organización",
            ScopeLevel.Site => "Local",
            ScopeLevel.Floor => "Planta",
            ScopeLevel.Room => "Sala",
            ScopeLevel.Rack => "Rack",
            ScopeLevel.Device => "Equipo",
            _ => u.ScopeLevel.ToString(),
        },
        u.Scope ?? (u.ScopeResourceId is { } id && id != Guid.Empty ? id.ToString() : null),
        u.Active ? "Sí" : "No",
        u.LastSeen?.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        u.LastSeen?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
    };

    public static IReadOnlyList<string?> ActivityRow(ActivityEntryDto e) => new string?[]
    {
        e.At.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        e.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        e.UserName,
        e.Severity switch
        {
            ActivitySeverity.Info => "Información",
            ActivitySeverity.Warning => "Aviso",
            ActivitySeverity.Error => "Error",
            _ => e.Severity.ToString(),
        },
        CategoryLabel(e.Category),
        e.Target,
        e.Message,
    };

    public static string KindLabel(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => "Switch",
        DeviceKind.PatchPanel => "Panel de parcheo",
        DeviceKind.Router => "Router",
        DeviceKind.Server => "Servidor",
        DeviceKind.Ups => "SAI",
        DeviceKind.Firewall => "Firewall",
        DeviceKind.Accessory => "Accesorio",
        _ => kind.ToString(),
    };

    public static string DeviceStatus(DateOnly? commission, DateOnly today) => commission switch
    {
        null => "Sin fecha de servicio",
        { } d when d > today => "Planificado",
        _ => "En servicio",
    };

    public static string RackStatus(bool placed, int heightU, int usedU)
    {
        if (!placed) return "Sin colocar en plano";
        if (heightU > 0 && usedU >= heightU) return "Lleno";
        return usedU == 0 ? "Vacío" : "En uso";
    }

    public static string CategoryLabel(ActivityCategory category) => category switch
    {
        ActivityCategory.Rack => "Rack",
        ActivityCategory.Cable => "Cableado",
        ActivityCategory.Network => "Red",
        ActivityCategory.User => "Usuario",
        ActivityCategory.Settings => "Ajustes",
        ActivityCategory.Billing => "Facturación",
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
        _ => kind.ToString(),
    };

    public static ActivityCategory CategoryOf(CsvExportEntityKind kind) => kind switch
    {
        CsvExportEntityKind.Resources or CsvExportEntityKind.Racks => ActivityCategory.Rack,
        CsvExportEntityKind.Vlans or CsvExportEntityKind.Wlans => ActivityCategory.Network,
        CsvExportEntityKind.Users => ActivityCategory.User,
        _ => ActivityCategory.Settings,
    };
}
