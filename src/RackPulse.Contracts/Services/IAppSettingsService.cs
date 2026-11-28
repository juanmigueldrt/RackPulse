using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Configuración de la aplicación (en memoria).</summary>
public interface IAppSettingsService
{
    /// <summary>Obtiene la configuración del mapa.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La configuración del mapa.</returns>
    Task<MapSettingsDto> GetMapSettingsAsync(CancellationToken ct = default);

    /// <summary>Guarda la configuración del mapa en memoria.</summary>
    /// <param name="settings">Configuración.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task SaveMapSettingsAsync(MapSettingsDto settings, CancellationToken ct = default);
}
