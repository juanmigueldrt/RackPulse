using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary><see cref="IDeviceLibraryService"/> sobre SQLite: plantillas Front/Back de la librería de dispositivos.</summary>
public sealed class SqliteDeviceLibraryService : IDeviceLibraryService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="permissions">Permisos en cascada (P1 · ORC-210); nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual.</param>
    public SqliteDeviceLibraryService(IDbContextFactory<RackPulseDbContext> factory, IPermissionService? permissions = null, ICurrentUserService? session = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _gate = new PermissionGate(permissions, session);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<DeviceTemplateDto>> GetTemplatesAsync(CancellationToken ct = default)
        => _factory.ReadAsync((db, token) => LoadAsync(db, null, token), ct);

    /// <inheritdoc />
    public Task<DeviceTemplateDto?> GetTemplateAsync(DeviceTemplateId templateId, CancellationToken ct = default)
        => _factory.ReadAsync(async (db, token) => (await LoadAsync(db, templateId.Value, token).ConfigureAwait(false)).FirstOrDefault(), ct);

    /// <inheritdoc />
    public Task<DeviceTemplateDto> SaveTemplateAsync(DeviceTemplateDto template, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (template.HeightU is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(template), "La altura debe estar entre 1U y 10U.");
        if (template.Ports.GroupBy(p => (p.Face, p.Number)).Any(g => g.Count() > 1))
        {
            throw new ArgumentException("Hay números de puerto repetidos en la misma cara.", nameof(template));
        }
        return _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditRacks, "editar la librería de equipos", token, ResourceScopeTarget.Organization).ConfigureAwait(false);
            var saved = template.Id.Value == Guid.Empty ? template with { Id = new DeviceTemplateId(Guid.NewGuid()) } : template;
            if (await db.DeviceTemplates.AnyAsync(t => t.Id != saved.Id.Value && t.Vendor == saved.Vendor && t.Model == saved.Model, token).ConfigureAwait(false))
            {
                throw new InvalidOperationException($"Ya existe la plantilla {saved.Vendor} {saved.Model}.");
            }

            await using var tx = await db.Database.BeginTransactionAsync(token).ConfigureAwait(false);
            var entity = await db.DeviceTemplates.FirstOrDefaultAsync(t => t.Id == saved.Id.Value, token).ConfigureAwait(false);
            var isNew = entity is null;
            if (entity is null)
            {
                var order = await db.DeviceTemplates.Select(t => (int?)t.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                entity = new DeviceTemplateEntity { Id = saved.Id.Value, SortOrder = order + 1 };
                db.DeviceTemplates.Add(entity);
            }
            else
            {
                await db.TemplatePorts.Where(p => p.TemplateId == entity.Id).ExecuteDeleteAsync(token).ConfigureAwait(false);
            }
            entity.Vendor = saved.Vendor;
            entity.Model = saved.Model;
            entity.Kind = saved.Kind;
            entity.HeightU = saved.HeightU;
            entity.DepthMm = saved.DepthMm;
            entity.PowerWatts = saved.PowerWatts;
            entity.Notes = saved.Notes;
            var order2 = 0;
            db.TemplatePorts.AddRange(saved.Ports.Select(p => new TemplatePortEntity
            {
                TemplateId = entity.Id,
                Face = p.Face,
                Number = p.Number,
                Medium = p.Medium,
                Row = p.Row,
                Column = p.Column,
                PoE = p.PoE,
                Label = p.Label,
                SortOrder = order2++,
            }));
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Rack,
                $"{(isNew ? "Plantilla creada" : "Plantilla editada")} · {saved.HeightU}U · {saved.Ports.Count} puertos", $"{saved.Vendor} {saved.Model}", ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            await tx.CommitAsync(token).ConfigureAwait(false);
            return saved;
        }, ct);
    }

    /// <inheritdoc />
    public Task DeleteTemplateAsync(DeviceTemplateId templateId, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token) =>
        {
            await _gate.ThrowIfDeniedAsync(Permission.EditRacks, "editar la librería de equipos", token, ResourceScopeTarget.Organization).ConfigureAwait(false);
            var template = await db.DeviceTemplates.FirstOrDefaultAsync(t => t.Id == templateId.Value, token).ConfigureAwait(false);
            if (template is null) return;
            db.DeviceTemplates.Remove(template); // puertos de plantilla en cascada; equipos montados conservan TemplateId = null
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Rack, "Plantilla eliminada de la librería",
                $"{template.Vendor} {template.Model}", ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct);

    /// <inheritdoc />
    public Task<TemplateImpactSummaryDto?> GetTemplateImpactAsync(DeviceTemplateId templateId, CancellationToken ct = default)
        => _factory.ReadAsync(async (db, token) =>
        {
            var template = await db.DeviceTemplates.AsNoTracking()
                .Where(t => t.Id == templateId.Value)
                .Select(t => new { t.Vendor, t.Model })
                .FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (template is null) return null;

            var devices = await db.Devices.AsNoTracking()
                .Where(d => d.TemplateId == templateId.Value)
                .Select(d => new { d.Id, d.Name, d.RackId, RackName = d.Rack!.Name, d.PositionU })
                .ToListAsync(token).ConfigureAwait(false);
            var deviceIds = devices.Select(d => d.Id).ToList();
            var connections = deviceIds.Count == 0
                ? new List<(Guid Id, Guid? FromDevice, Guid? ToDevice)>()
                : (await db.Connections.AsNoTracking()
                    .Where(c => (c.FromPort != null && deviceIds.Contains(c.FromPort.DeviceId)) || (c.ToPort != null && deviceIds.Contains(c.ToPort.DeviceId)))
                    .Select(c => new { c.Id, FromDevice = c.FromPort != null ? (Guid?)c.FromPort.DeviceId : null, ToDevice = c.ToPort != null ? (Guid?)c.ToPort.DeviceId : null })
                    .ToListAsync(token).ConfigureAwait(false))
                    .Select(c => (c.Id, c.FromDevice, c.ToDevice)).ToList();

            var perDevice = new Dictionary<Guid, int>();
            foreach (var (_, from, to) in connections)
            {
                if (from is { } f && deviceIds.Contains(f)) perDevice[f] = perDevice.GetValueOrDefault(f) + 1;
                if (to is { } t && t != from && deviceIds.Contains(t)) perDevice[t] = perDevice.GetValueOrDefault(t) + 1;
            }

            var rows = devices
                .OrderBy(d => d.RackName, StringComparer.CurrentCultureIgnoreCase).ThenBy(d => d.PositionU)
                .Select(d => new TemplateImpactDeviceDto(new DeviceId(d.Id), d.Name, new RackId(d.RackId), d.RackName, d.PositionU, perDevice.GetValueOrDefault(d.Id)))
                .ToArray();
            return (TemplateImpactSummaryDto?)new TemplateImpactSummaryDto(
                templateId, $"{template.Vendor} {template.Model}".Trim(), rows.Length, connections.Select(c => c.Id).Distinct().Count(), rows);
        }, ct);

    private static async Task<IReadOnlyList<DeviceTemplateDto>> LoadAsync(RackPulseDbContext db, Guid? only, CancellationToken ct)
    {
        var templatesQuery = db.DeviceTemplates.AsQueryable();
        var portsQuery = db.TemplatePorts.AsQueryable();
        if (only is { } id)
        {
            templatesQuery = templatesQuery.Where(t => t.Id == id);
            portsQuery = portsQuery.Where(p => p.TemplateId == id);
        }
        var templates = await templatesQuery.OrderBy(t => t.SortOrder).ToListAsync(ct).ConfigureAwait(false);
        var ports = (await portsQuery.ToListAsync(ct).ConfigureAwait(false)).ToLookup(p => p.TemplateId);
        return templates.Select(t => new DeviceTemplateDto(
            new DeviceTemplateId(t.Id), t.Vendor, t.Model, t.Kind, t.HeightU, t.DepthMm, t.PowerWatts, t.Notes,
            ports[t.Id].OrderBy(p => p.SortOrder)
                .Select(p => new TemplatePortDto(p.Number, p.Medium, p.Face, p.Row, p.Column, p.PoE, p.Label))
                .ToArray())).ToArray();
    }
}
