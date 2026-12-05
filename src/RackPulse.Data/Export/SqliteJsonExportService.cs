using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Organizations;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Export;

/// <summary>
/// <see cref="IJsonExportService"/> sobre SQLite (ORC-255). La exportación exige <see cref="Permission.View"/>; la
/// importación de plantillas <see cref="Permission.ImportExport"/> + <see cref="Permission.EditRacks"/> y anota Actividad.
/// </summary>
public sealed class SqliteJsonExportService : IJsonExportService
{
    private const string TemplatesFormat = "rackpulse.templates";
    private const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly INetworkService _networks;
    private readonly IActiveOrganizationContext? _activeOrg;
    private readonly IPermissionService? _permissions;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="networks">Redes LAN/VLAN y WLAN.</param>
    /// <param name="permissions">Permisos, o nulo.</param>
    /// <param name="session">Sesión, o nula.</param>
    /// <param name="activeOrg">Organización activa, o nula (por defecto).</param>
    public SqliteJsonExportService(
        IDbContextFactory<RackPulseDbContext> factory,
        INetworkService networks,
        IPermissionService? permissions = null,
        ICurrentUserService? session = null,
        IActiveOrganizationContext? activeOrg = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _networks = networks ?? throw new ArgumentNullException(nameof(networks));
        _permissions = permissions;
        _activeOrg = activeOrg;
        _gate = new PermissionGate(permissions, session);
    }

    /// <inheritdoc />
    public Task<JsonExportFile> ExportListAsync(JsonExportKind kind, CancellationToken ct = default) => BuildAsync(kind, null, ct)!;

    /// <inheritdoc />
    public Task<JsonExportFile?> ExportEntityAsync(JsonExportKind kind, Guid id, CancellationToken ct = default) => BuildAsync(kind, id, ct);

    private async Task<JsonExportFile?> BuildAsync(JsonExportKind kind, Guid? id, CancellationToken ct)
    {
        if (_permissions is not null)
        {
            var allowed = await _permissions.EnsureAsync(Permission.View, null, ct).ConfigureAwait(false);
            if (allowed.Failed) throw new UnauthorizedAccessException(allowed.ErrorMessage ?? "No tienes permiso para exportar.");
        }

        var scope = await OrganizationScope.ResolveAsync(_activeOrg, ct).ConfigureAwait(false);
        var items = await LoadAsync(kind, id, scope, ct).ConfigureAwait(false);
        if (id is not null && items.Count == 0) return null;

        object payload = kind == JsonExportKind.Templates
            ? new { format = TemplatesFormat, version = FormatVersion, templates = items }
            : new { format = "rackpulse." + kind.ToString().ToLowerInvariant(), version = FormatVersion, items };
        var stem = kind.ToString().ToLowerInvariant() + (id is null ? string.Empty : "-" + id.Value.ToString("N")[..8]);
        return new JsonExportFile(
            new UTF8Encoding(false).GetBytes(JsonSerializer.Serialize(payload, Json)),
            $"rackpulse-{stem}-{DateTime.Now:yyyyMMdd-HHmm}.json",
            items.Count);
    }

    private async Task<List<object>> LoadAsync(JsonExportKind kind, Guid? id, OrganizationScope scope, CancellationToken ct)
    {
        switch (kind)
        {
            case JsonExportKind.Networks:
            {
                var list = await _networks.GetNetworksAsync(ct).ConfigureAwait(false);
                return list.Where(n => id is null || n.Id.Value == id).Select(n => (object)new
                {
                    id = n.Id.Value, kind = n.Kind.ToString(), n.Name, n.VlanTag, n.Cidr, n.Gateway, n.Description, n.AssignedPorts,
                }).ToList();
            }
            case JsonExportKind.Wlans:
            {
                var list = await _networks.GetWlansAsync(ct).ConfigureAwait(false);
                return list.Where(w => id is null || w.Id.Value == id).Select(w => (object)new
                {
                    id = w.Id.Value, w.Ssid, band = w.Band.ToString(), security = w.Security.ToString(), w.NetworkName, w.Hidden, w.AccessPointCount,
                }).ToList();
            }
        }

        return await _factory.ReadAsync(async (db, token) => kind switch
        {
            JsonExportKind.Templates => await TemplatesAsync(db, id, token).ConfigureAwait(false),
            JsonExportKind.Racks => await RacksAsync(db, id, scope, token).ConfigureAwait(false),
            JsonExportKind.Sites => await SitesAsync(db, id, scope, token).ConfigureAwait(false),
            JsonExportKind.Floors => await FloorsAsync(db, id, scope, token).ConfigureAwait(false),
            JsonExportKind.Outlets => await OutletsAsync(db, id, scope, token).ConfigureAwait(false),
            JsonExportKind.Endpoints => await EndpointsAsync(db, id, scope, token).ConfigureAwait(false),
            JsonExportKind.Organizations => await OrganizationsAsync(db, id, token).ConfigureAwait(false),
            JsonExportKind.Users => await UsersAsync(db, id, token).ConfigureAwait(false),
            JsonExportKind.Projects => await ProjectsAsync(db, id, scope, token).ConfigureAwait(false),
            JsonExportKind.ActivityLog => await ActivityAsync(db, id, token).ConfigureAwait(false),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Entidad JSON no soportada."),
        }, ct).ConfigureAwait(false);
    }

    private static async Task<List<object>> UsersAsync(RackPulseDbContext db, Guid? id, CancellationToken ct)
    {
        var rows = await db.Users.Where(u => id == null || u.Id == id).OrderBy(u => u.Name)
            .Select(u => new { id = u.Id, u.Name, u.Email, role = u.Role.ToString(), u.Active, u.Scope, u.LastSeen })
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.Cast<object>().ToList();
    }

    private static async Task<List<object>> ProjectsAsync(RackPulseDbContext db, Guid? id, OrganizationScope scope, CancellationToken ct)
    {
        var rows = await db.Projects.ForOrganization(scope).Where(p => id == null || p.Id == id).OrderBy(p => p.Code)
            .Select(p => new { id = p.Id, p.Code, p.Name, p.Customer, p.Status, p.Summary, created = p.Created.ToString("yyyy-MM-dd") })
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.Cast<object>().ToList();
    }

    private static async Task<List<object>> ActivityAsync(RackPulseDbContext db, Guid? id, CancellationToken ct)
    {
        var rows = await db.ActivityEntries.Where(a => id == null || a.Id == id).OrderByDescending(a => a.At).Take(5000)
            .Select(a => new { id = a.Id, a.At, severity = a.Severity.ToString(), category = a.Category.ToString(), a.UserName, a.Message, a.Target })
            .ToListAsync(ct).ConfigureAwait(false);
        return rows.Cast<object>().ToList();
    }

    private static async Task<List<object>> TemplatesAsync(RackPulseDbContext db, Guid? id, CancellationToken ct)
    {
        var rows = await db.DeviceTemplates.Where(t => id == null || t.Id == id).OrderBy(t => t.Vendor).ThenBy(t => t.Model)
            .Select(t => new
            {
                t.Vendor, t.Model, kind = t.Kind.ToString(), t.HeightU, t.DepthMm, t.PowerWatts, t.Notes,
                Ports = t.Ports.OrderBy(p => p.SortOrder).Select(p => new
                {
                    p.Number, medium = p.Medium.ToString(), face = p.Face.ToString(), p.Row, p.Column, p.PoE, p.Label,
                }).ToList(),
            }).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(t => (object)new { t.Vendor, t.Model, t.kind, t.HeightU, t.DepthMm, t.PowerWatts, t.Notes, ports = t.Ports }).ToList();
    }

    private static async Task<List<object>> RacksAsync(RackPulseDbContext db, Guid? id, OrganizationScope scope, CancellationToken ct)
    {
        var rows = await db.Racks.ForOrganization(scope).Where(r => id == null || r.Id == id).OrderBy(r => r.Name)
            .Select(r => new
            {
                r.Id, r.Name, r.Location, r.HeightU, r.FloorId, r.RoomId,
                Devices = r.Devices.OrderBy(d => d.PositionU).Select(d => new
                {
                    d.Id, d.Name, kind = d.Kind.ToString(), d.Manufacturer, d.Model, d.SerialNumber, d.PositionU, d.HeightU, ports = d.Ports.Count,
                }).ToList(),
            }).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(r => (object)new { id = r.Id, r.Name, r.Location, r.HeightU, floorId = r.FloorId, roomId = r.RoomId, devices = r.Devices }).ToList();
    }

    private static async Task<List<object>> SitesAsync(RackPulseDbContext db, Guid? id, OrganizationScope scope, CancellationToken ct)
    {
        var rows = await db.Sites.ForOrganization(scope).Where(s => id == null || s.Id == id).OrderBy(s => s.Name)
            .Select(s => new
            {
                s.Id, s.Name, s.Address, s.City, s.Status, s.Latitude, s.Longitude, s.HasLocation, s.Notes,
                Floors = s.Floors.OrderBy(f => f.Level).Select(f => new { f.Id, f.Name, f.Level }).ToList(),
            }).ToListAsync(ct).ConfigureAwait(false);
        return rows.Select(s => (object)new { id = s.Id, s.Name, s.Address, s.City, s.Status, s.Latitude, s.Longitude, s.HasLocation, s.Notes, floors = s.Floors }).ToList();
    }

    private static async Task<List<object>> FloorsAsync(RackPulseDbContext db, Guid? id, OrganizationScope scope, CancellationToken ct)
    {
        var floors = await db.Floors.ForOrganization(scope).Where(f => id == null || f.Id == id).OrderBy(f => f.Name)
            .Select(f => new { f.Id, f.SiteId, SiteName = f.Site!.Name, f.Name, f.Level, f.PlanWidthPx, f.PlanHeightPx, f.PxPerMeter }).ToListAsync(ct).ConfigureAwait(false);
        var ids = floors.Select(f => f.Id).ToList();
        var rooms = await db.Rooms.Where(r => ids.Contains(r.FloorId)).Select(r => new { r.Id, r.FloorId, r.Name, r.Category, r.IsDefault }).ToListAsync(ct).ConfigureAwait(false);
        var floorRefs = ids.Select(f => (Guid?)f).ToList();
        var racks = await db.Racks.Where(r => floorRefs.Contains(r.FloorId)).Select(r => new { r.Id, r.FloorId, r.RoomId, r.Name, r.PlanX, r.PlanY }).ToListAsync(ct).ConfigureAwait(false);
        var outlets = await db.Outlets.Where(o => floorRefs.Contains(o.FloorId)).Select(o => new { o.Id, o.FloorId, o.RoomId, o.Code, o.PlanX, o.PlanY }).ToListAsync(ct).ConfigureAwait(false);
        var furniture = await db.Furniture.Where(x => ids.Contains(x.FloorId)).OrderBy(x => x.ZOrder).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.FloorId, x.RoomId, kind = x.Kind.ToString(), x.Label, x.X, x.Y, x.WidthPx, x.DepthPx, x.RotationDeg, x.FlipX, x.FlipY, x.ZOrder, x.IsLocked })
            .ToListAsync(ct).ConfigureAwait(false);
        var walls = await db.FloorPlanWalls.Where(x => ids.Contains(x.FloorId)).OrderBy(x => x.SortOrder).ThenBy(x => x.Id)
            .Select(x => new { x.Id, x.FloorId, x.X1, x.Y1, x.X2, x.Y2, x.SweepDeg, x.ThicknessCm, x.HeightM, kind = x.Kind.ToString(), x.SortOrder, x.Label })
            .ToListAsync(ct).ConfigureAwait(false);
        return floors.Select(f => (object)new
        {
            id = f.Id, siteId = f.SiteId, f.SiteName, f.Name, f.Level, f.PlanWidthPx, f.PlanHeightPx, f.PxPerMeter,
            rooms = rooms.Where(r => r.FloorId == f.Id),
            racks = racks.Where(r => r.FloorId == f.Id),
            outlets = outlets.Where(o => o.FloorId == f.Id),
            furniture = furniture.Where(x => x.FloorId == f.Id),
            walls = walls.Where(x => x.FloorId == f.Id),
        }).ToList();
    }

    private static async Task<List<object>> OutletsAsync(RackPulseDbContext db, Guid? id, OrganizationScope scope, CancellationToken ct)
    {
        var rows = await db.Outlets.ForOrganization(scope).Where(o => id == null || o.Id == id).OrderBy(o => o.Code)
            .Select(o => new { o.Id, o.Code, o.Label, o.Location, o.Workstation, o.FloorId, o.RoomId, o.PlanX, o.PlanY }).ToListAsync(ct).ConfigureAwait(false);
        return rows.Cast<object>().ToList();
    }

    private static async Task<List<object>> EndpointsAsync(RackPulseDbContext db, Guid? id, OrganizationScope scope, CancellationToken ct)
    {
        var rows = await db.Endpoints.ForOrganization(db, scope).Where(e => id == null || e.Id == id).OrderBy(e => e.Name)
            .Select(e => new { e.Id, e.Name, kind = e.Kind.ToString(), e.Ip, e.Mac, e.AssignedTo, e.PoeDrawWatts, e.Status }).ToListAsync(ct).ConfigureAwait(false);
        return rows.Cast<object>().ToList();
    }

    private static async Task<List<object>> OrganizationsAsync(RackPulseDbContext db, Guid? id, CancellationToken ct)
    {
        var rows = await db.Organizations.Where(o => id == null || o.Id == id).OrderByDescending(o => o.IsDefault).ThenBy(o => o.Name)
            .Select(o => new { o.Id, o.Name, o.Slug, o.Description, o.IsDefault, Sites = o.Sites.Count }).ToListAsync(ct).ConfigureAwait(false);
        return rows.Cast<object>().ToList();
    }

    // ------------------------------------------------------------------ importación de plantillas

    private sealed record TemplateIn(string? Vendor, string? Model, string? Kind, int HeightU, int DepthMm, int PowerWatts, string? Notes, List<PortIn>? Ports);

    private sealed record PortIn(int Number, string? Medium, string? Face, int Row, int Column, bool PoE, string? Label);

    private sealed record TemplatesDoc(string? Format, int Version, List<TemplateIn>? Templates);

    /// <inheritdoc />
    public Task<CommandResult<int>> ImportTemplatesAsync(byte[] json, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () =>
        {
            ArgumentNullException.ThrowIfNull(json);
            if (await _gate.CheckAsync<int>(Permission.ImportExport, "importar plantillas", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } d1) return d1;
            if (await _gate.CheckAsync<int>(Permission.EditRacks, "editar la librería de equipos", ct, ResourceScopeTarget.Organization).ConfigureAwait(false) is { } d2) return d2;

            TemplatesDoc? doc;
            try
            {
                doc = JsonSerializer.Deserialize<TemplatesDoc>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch (JsonException ex)
            {
                return CommandGuard.Invalid<int>("El archivo no es un JSON válido: " + ex.Message);
            }

            if (doc is null || doc.Format != TemplatesFormat || doc.Templates is null)
                return CommandGuard.Invalid<int>("El archivo no es una exportación de plantillas de RackPulse.");
            if (doc.Version != FormatVersion) return CommandGuard.Invalid<int>($"Versión de formato no soportada: {doc.Version}.");
            if (doc.Templates.Count == 0) return CommandGuard.Invalid<int>("El archivo no contiene plantillas.");

            var parsed = new List<(string Vendor, string Model, DeviceKind Kind, TemplateIn Src, List<(PortIn P, PortMedium M, RackFace F)> Ports)>();
            foreach (var t in doc.Templates)
            {
                var vendor = CommandGuard.Clean(t.Vendor);
                var model = CommandGuard.Clean(t.Model);
                if (vendor is null || model is null) return CommandGuard.Invalid<int>("Cada plantilla necesita fabricante y modelo.");
                var label = $"{vendor} {model}";
                if (!Enum.TryParse<DeviceKind>(t.Kind, true, out var kind)) return CommandGuard.Invalid<int>($"{label}: categoría «{t.Kind}» no válida.");
                if (t.HeightU is < 1 or > 10) return CommandGuard.Invalid<int>($"{label}: la altura debe estar entre 1U y 10U.");
                if (t.DepthMm < 0 || t.PowerWatts < 0) return CommandGuard.Invalid<int>($"{label}: fondo y potencia no pueden ser negativos.");
                var ports = new List<(PortIn, PortMedium, RackFace)>();
                foreach (var p in t.Ports ?? new List<PortIn>())
                {
                    if (!Enum.TryParse<PortMedium>(p.Medium, true, out var medium) || !Enum.TryParse<RackFace>(p.Face, true, out var face))
                        return CommandGuard.Invalid<int>($"{label}: puerto {p.Number} con medio o cara no válidos.");
                    ports.Add((p, medium, face));
                }
                if (ports.GroupBy(p => (p.Item3, p.Item1.Number)).Any(g => g.Count() > 1))
                    return CommandGuard.Invalid<int>($"{label}: hay números de puerto repetidos en la misma cara.");
                if (parsed.Any(x => x.Vendor == vendor && x.Model == model))
                    return CommandGuard.Invalid<int>($"{label}: aparece repetida en el archivo.");
                parsed.Add((vendor, model, kind, t, ports));
            }

            var result = await _factory.WriteAsync(async (db, token) =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
                var order = await db.DeviceTemplates.Select(t => (int?)t.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                var created = 0;
                var updated = 0;
                foreach (var (vendor, model, kind, src, ports) in parsed)
                {
                    var entity = await db.DeviceTemplates.FirstOrDefaultAsync(t => t.Vendor == vendor && t.Model == model, token).ConfigureAwait(false);
                    if (entity is null)
                    {
                        entity = new DeviceTemplateEntity { Id = Guid.NewGuid(), SortOrder = ++order };
                        db.DeviceTemplates.Add(entity);
                        created++;
                    }
                    else
                    {
                        await db.TemplatePorts.Where(p => p.TemplateId == entity.Id).ExecuteDeleteAsync(token).ConfigureAwait(false);
                        updated++;
                    }
                    entity.Vendor = vendor;
                    entity.Model = model;
                    entity.Kind = kind;
                    entity.HeightU = src.HeightU;
                    entity.DepthMm = src.DepthMm;
                    entity.PowerWatts = src.PowerWatts;
                    entity.Notes = src.Notes;
                    var sort = 0;
                    db.TemplatePorts.AddRange(ports.Select(x => new TemplatePortEntity
                    {
                        TemplateId = entity.Id, Face = x.F, Number = x.P.Number, Medium = x.M, Row = x.P.Row, Column = x.P.Column,
                        PoE = x.P.PoE, Label = x.P.Label, SortOrder = sort++,
                    }));
                }
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                    $"Plantillas importadas desde JSON: {created} nueva(s), {updated} actualizada(s)", "Librería de equipos", ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                await tx.CommitAsync(token).ConfigureAwait(false);
                return CommandResult<int>.Ok(parsed.Count);
            }, ct).ConfigureAwait(false);
            return result;
        });
}
