using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Librería de plantillas de dispositivos.</summary>
public interface IDeviceLibraryService
{
    /// <summary>Obtiene todas las plantillas.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de plantillas.</returns>
    Task<IReadOnlyList<DeviceTemplateDto>> GetTemplatesAsync(CancellationToken ct = default);

    /// <summary>Obtiene una plantilla.</summary>
    /// <param name="templateId">Plantilla.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La plantilla, o nulo.</returns>
    Task<DeviceTemplateDto?> GetTemplateAsync(DeviceTemplateId templateId, CancellationToken ct = default);

    /// <summary>Crea o actualiza una plantilla. Si el identificador está vacío se crea.</summary>
    /// <param name="template">Plantilla.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La plantilla guardada.</returns>
    Task<DeviceTemplateDto> SaveTemplateAsync(DeviceTemplateDto template, CancellationToken ct = default);

    /// <summary>Elimina una plantilla.</summary>
    /// <param name="templateId">Plantilla.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task DeleteTemplateAsync(DeviceTemplateId templateId, CancellationToken ct = default);
}
