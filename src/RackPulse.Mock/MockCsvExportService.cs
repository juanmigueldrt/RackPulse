using System.Globalization;
using System.Text;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>
/// <see cref="ICsvExportService"/> en memoria (P2 · ORC-213): mismas columnas que <c>SqliteCsvExportService</c>, armadas
/// con los servicios simulados. <c>RackPulse.Mock</c> solo referencia Contracts, así que el formato (RFC 4180, BOM UTF-8,
/// anti-inyección de fórmulas, límite de filas y nombre de archivo) se replica aquí con las mismas reglas que
/// <c>RackPulse.Core.Export.CsvDocumentBuilder</c>.
/// </summary>
public sealed class MockCsvExportService : ICsvExportService
{
    private const int ActivityPageSize = 500;
    private static readonly CultureInfo Es = CultureInfo.GetCultureInfo("es-ES");

    private readonly IResourceQueryService _resources;
    private readonly IRackQueryService _racks;
    private readonly INetworkService _networks;
    private readonly IUserDirectoryService _users;
    private readonly IActivityLogService _activity;

    /// <summary>Crea el servicio.</summary>
    /// <param name="resources">Filas de Recursos.</param>
    /// <param name="racks">Racks.</param>
    /// <param name="networks">Redes.</param>
    /// <param name="users">Usuarios.</param>
    /// <param name="activity">Registro de actividad.</param>
    public MockCsvExportService(
        IResourceQueryService resources,
        IRackQueryService racks,
        INetworkService networks,
        IUserDirectoryService users,
        IActivityLogService activity)
    {
        _resources = resources ?? throw new ArgumentNullException(nameof(resources));
        _racks = racks ?? throw new ArgumentNullException(nameof(racks));
        _networks = networks ?? throw new ArgumentNullException(nameof(networks));
        _users = users ?? throw new ArgumentNullException(nameof(users));
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
    }

    /// <inheritdoc />
    public async Task<CsvExportResult> ExportAsync(CsvExportEntityKind kind, CsvExportOptions? options = null, CancellationToken ct = default)
    {
        var opts = options ?? CsvExportOptions.Default;
        if (opts.MaxRows < 0) throw new ArgumentOutOfRangeException(nameof(options), "MaxRows no puede ser negativo.");
        if (opts.Delimiter is '"' or '\r' or '\n') throw new ArgumentException("Separador CSV no válido.", nameof(options));

        var take = opts.MaxRows == int.MaxValue ? int.MaxValue : opts.MaxRows + 1;
        var (stem, headers, rows) = kind switch
        {
            CsvExportEntityKind.Resources => ("recursos", Headers.Resources, await ResourceRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Racks => ("racks", Headers.Racks, await RackRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Vlans => ("vlan", Headers.Vlans, await VlanRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Wlans => ("wlan", Headers.Wlans, await WlanRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.Users => ("usuarios", Headers.Users, await UserRowsAsync(ct).ConfigureAwait(false)),
            CsvExportEntityKind.ActivityLog => ("actividad", Headers.Activity, await ActivityRowsAsync(take, ct).ConfigureAwait(false)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Listado CSV no soportado."),
        };

        return Build(stem, headers, rows, opts, DateTimeOffset.Now);
    }

    // ------------------------------------------------------------------ filas

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> ResourceRowsAsync(CancellationToken ct)
    {
        var devices = await _resources.GetDeviceRowsAsync(ct).ConfigureAwait(false);
        var today = DateOnly.FromDateTime(DateTime.Today);
        return devices.Select(d => (IReadOnlyList<string?>)new string?[]
        {
            d.Code, d.Name, KindLabel(d.Kind), d.Manufacturer, d.Model, d.SerialNumber, d.SiteName, d.FloorName, d.RoomName, d.RackName,
            Int(d.PositionU), Int(d.HeightU), Int(d.UsedPorts), Int(d.PortCount), Date(d.PurchaseDate), Date(d.CommissionDate),
            d.CommissionDate switch
            {
                null => "Sin fecha de servicio",
                { } c when c > today => "Planificado",
                _ => "En servicio",
            },
        }).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> RackRowsAsync(CancellationToken ct)
    {
        var racks = await _racks.GetRacksAsync(ct).ConfigureAwait(false);
        var devices = await _resources.GetDeviceRowsAsync(ct).ConfigureAwait(false);
        var byRack = devices.ToLookup(d => d.RackId);
        return racks.Select(r =>
        {
            var mounted = byRack[r.Id].ToArray();
            var first = mounted.FirstOrDefault();
            var usedU = Math.Min(r.HeightU, mounted.Sum(d => Math.Max(0, d.HeightU)));
            var status = r.HeightU > 0 && usedU >= r.HeightU ? "Lleno" : usedU == 0 ? "Vacío" : "En uso";
            return (IReadOnlyList<string?>)new string?[]
            {
                r.Name, first?.SiteName, first?.FloorName, first?.RoomName, r.Location, Int(r.HeightU), Int(usedU),
                Int(Math.Max(0, r.HeightU - usedU)), Int(Math.Max(r.DeviceCount, mounted.Length)), status,
            };
        }).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> VlanRowsAsync(CancellationToken ct)
    {
        var networks = await _networks.GetNetworksAsync(ct).ConfigureAwait(false);
        return networks.Select(n => (IReadOnlyList<string?>)new string?[]
        {
            n.VlanTag?.ToString(CultureInfo.InvariantCulture), n.Name, n.Kind == NetworkKind.Vlan ? "VLAN" : "LAN", n.Cidr, n.Gateway,
            n.Description, Int(n.AssignedPorts),
        }).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> WlanRowsAsync(CancellationToken ct)
    {
        var wlans = await _networks.GetWlansAsync(ct).ConfigureAwait(false);
        return wlans.Select(w => (IReadOnlyList<string?>)new string?[]
        {
            w.Ssid,
            w.Band switch { WlanBand.Ghz24 => "2,4 GHz", WlanBand.Ghz5 => "5 GHz", WlanBand.Ghz6 => "6 GHz", WlanBand.Dual => "Doble banda", _ => w.Band.ToString() },
            w.Security switch
            {
                WlanSecurity.Open => "Abierta",
                WlanSecurity.Wpa2Personal => "WPA2 Personal",
                WlanSecurity.Wpa3Personal => "WPA3 Personal",
                WlanSecurity.Wpa2Enterprise => "WPA2 Enterprise",
                _ => w.Security.ToString(),
            },
            w.NetworkName, w.Hidden ? "Oculta" : "Visible", Int(w.AccessPointCount), w.AccessPointCount > 0 ? "Emitiendo" : "Sin puntos de acceso",
        }).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> UserRowsAsync(CancellationToken ct)
    {
        var users = await _users.GetUsersAsync(ct).ConfigureAwait(false);
        return users.OrderBy(u => u.Name, StringComparer.CurrentCultureIgnoreCase).Select(u => (IReadOnlyList<string?>)new string?[]
        {
            u.Name,
            u.Email,
            u.Role switch { UserRole.Owner => "Propietario", UserRole.Admin => "Administrador", UserRole.Technician => "Técnico", UserRole.Viewer => "Lector", _ => u.Role.ToString() },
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
        }).ToArray();
    }

    private async Task<IReadOnlyList<IReadOnlyList<string?>>> ActivityRowsAsync(int take, CancellationToken ct)
    {
        var rows = new List<IReadOnlyList<string?>>();
        var filter = new ActivityFilterDto();
        for (var page = 1; rows.Count < take; page++)
        {
            var result = await _activity.QueryAsync(filter, page, ActivityPageSize, ct).ConfigureAwait(false);
            foreach (var e in result.Items)
            {
                if (rows.Count >= take) break;
                rows.Add(new string?[]
                {
                    e.At.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    e.At.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
                    e.UserName,
                    e.Severity switch { ActivitySeverity.Info => "Información", ActivitySeverity.Warning => "Aviso", ActivitySeverity.Error => "Error", _ => e.Severity.ToString() },
                    e.Category switch
                    {
                        ActivityCategory.Rack => "Rack",
                        ActivityCategory.Cable => "Cableado",
                        ActivityCategory.Network => "Red",
                        ActivityCategory.User => "Usuario",
                        ActivityCategory.Settings => "Ajustes",
                        ActivityCategory.Billing => "Facturación",
                        _ => e.Category.ToString(),
                    },
                    e.Target,
                    e.Message,
                });
            }

            if (result.Items.Count < ActivityPageSize || (long)page * ActivityPageSize >= result.Total) break;
        }

        return rows;
    }

    private static string KindLabel(DeviceKind kind) => kind switch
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

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static string? Date(DateOnly? value) => value?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ formato (réplica de CsvDocumentBuilder)

    private static CsvExportResult Build(string stem, IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows, CsvExportOptions opts, DateTimeOffset timestamp)
    {
        var sb = new StringBuilder();
        AppendRow(sb, headers, headers.Count, opts.Delimiter);
        var count = 0;
        var truncated = false;
        foreach (var row in rows)
        {
            if (count >= opts.MaxRows)
            {
                truncated = true;
                break;
            }

            AppendRow(sb, row, headers.Count, opts.Delimiter);
            count++;
        }

        var body = new UTF8Encoding(false).GetBytes(sb.ToString());
        var content = opts.IncludeUtf8Bom ? Encoding.UTF8.GetPreamble().Concat(body).ToArray() : body;
        var fileName = string.Create(CultureInfo.InvariantCulture, $"rackpulse-{stem}-{timestamp:yyyyMMdd-HHmm}.csv");
        return new CsvExportResult(content, fileName, count, truncated);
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
        var text = NeedsFormulaGuard(value) ? "'" + value : value;
        var mustQuote = text.IndexOfAny(new[] { delimiter, '"', '\r', '\n' }) >= 0 || text[0] == ' ' || text[^1] == ' ';
        return mustQuote ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }

    private static bool NeedsFormulaGuard(string value)
    {
        var first = value[0];
        if (first is '=' or '@' or '\t' or '\r') return true;
        if (first is '+' or '-')
        {
            return !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)
                && !double.TryParse(value, NumberStyles.Float, Es, out _);
        }

        return false;
    }

    private static class Headers
    {
        public static readonly IReadOnlyList<string> Resources = new[]
        {
            "Código", "Nombre", "Categoría", "Fabricante", "Modelo", "Nº de serie", "Local", "Planta", "Sala", "Rack",
            "U inicial", "Altura (U)", "Puertos en uso", "Puertos totales", "Fecha de compra", "Puesta en servicio", "Estado",
        };

        public static readonly IReadOnlyList<string> Racks = new[]
        {
            "Nombre", "Local", "Planta", "Sala", "Ubicación", "U totales", "U ocupadas", "U libres", "Equipos montados", "Estado",
        };

        public static readonly IReadOnlyList<string> Vlans = new[]
        {
            "VLAN ID", "Nombre", "Tipo", "Subred (CIDR)", "Gateway", "Descripción", "Puertos asignados",
        };

        public static readonly IReadOnlyList<string> Wlans = new[]
        {
            "SSID", "Banda", "Seguridad", "Red vinculada", "Visibilidad", "Puntos de acceso", "Estado",
        };

        public static readonly IReadOnlyList<string> Users = new[]
        {
            "Nombre", "Correo", "Rol", "Ámbito", "Recurso de ámbito", "Activo", "Último acceso (UTC)", "Último acceso (local)",
        };

        public static readonly IReadOnlyList<string> Activity = new[]
        {
            "Fecha (UTC)", "Fecha (local)", "Usuario", "Gravedad", "Acción", "Entidad", "Detalle",
        };
    }
}
