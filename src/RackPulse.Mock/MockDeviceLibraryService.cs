using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Librería de plantillas de dispositivos en memoria. Cada cambio queda en Actividad.</summary>
public sealed class MockDeviceLibraryService : IDeviceLibraryService
{
    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockDeviceLibraryService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task<IReadOnlyList<DeviceTemplateDto>> GetTemplatesAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult<IReadOnlyList<DeviceTemplateDto>>(_store.Templates.ToArray());
        }
    }

    /// <inheritdoc />
    public Task<DeviceTemplateDto?> GetTemplateAsync(DeviceTemplateId templateId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult(_store.Templates.FirstOrDefault(t => t.Id == templateId));
        }
    }

    /// <inheritdoc />
    public Task<DeviceTemplateDto> SaveTemplateAsync(DeviceTemplateDto template, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (template.HeightU is < 1 or > 10) throw new ArgumentOutOfRangeException(nameof(template), "La altura debe estar entre 1U y 10U.");
        if (template.Ports.GroupBy(p => (p.Face, p.Number)).Any(g => g.Count() > 1))
        {
            throw new ArgumentException("Hay números de puerto repetidos en la misma cara.", nameof(template));
        }
        lock (_store.Gate)
        {
            var saved = template.Id.Value == Guid.Empty ? template with { Id = new DeviceTemplateId(Guid.NewGuid()) } : template;
            var index = _store.Templates.FindIndex(t => t.Id == saved.Id);
            if (index >= 0) _store.Templates[index] = saved;
            else _store.Templates.Add(saved);
            _store.Log(ActivitySeverity.Info, ActivityCategory.Rack,
                $"{(index >= 0 ? "Plantilla editada" : "Plantilla creada")} · {saved.HeightU}U · {saved.Ports.Count} puertos", $"{saved.Vendor} {saved.Model}");
            return Task.FromResult(saved);
        }
    }

    /// <inheritdoc />
    /// <remarks>El almacén en memoria no guarda la plantilla de origen de cada equipo: nunca hay impacto.</remarks>
    public Task<TemplateImpactSummaryDto?> GetTemplateImpactAsync(DeviceTemplateId templateId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var template = _store.Templates.FirstOrDefault(t => t.Id == templateId);
            return Task.FromResult<TemplateImpactSummaryDto?>(template is null
                ? null
                : new TemplateImpactSummaryDto(templateId, $"{template.Vendor} {template.Model}".Trim(), 0, 0, Array.Empty<TemplateImpactDeviceDto>()));
        }
    }

    /// <inheritdoc />
    public Task DeleteTemplateAsync(DeviceTemplateId templateId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var template = _store.Templates.FirstOrDefault(t => t.Id == templateId);
            if (template is not null)
            {
                _store.Templates.Remove(template);
                _store.Log(ActivitySeverity.Warning, ActivityCategory.Rack, "Plantilla eliminada de la librería", $"{template.Vendor} {template.Model}");
            }
        }
        return Task.CompletedTask;
    }
}
