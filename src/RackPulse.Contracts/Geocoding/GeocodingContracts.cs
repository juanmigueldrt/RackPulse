namespace RackPulse.Contracts.Geocoding;

// P2 · ORC-217 — Geocodificación de direcciones (Nominatim / OpenStreetMap). La implementación HTTP (P2-B) debe respetar
// la política de uso de Nominatim: User-Agent genérico de la app (sin datos personales), máx. 1 petición/s, caché local
// y degradación offline (IsOfflineFallback = true, Results vacío o de caché, Notice legible). Nunca lanza por red.

/// <summary>Caja envolvente WGS84 de un resultado.</summary>
/// <param name="South">Latitud sur.</param>
/// <param name="North">Latitud norte.</param>
/// <param name="West">Longitud oeste.</param>
/// <param name="East">Longitud este.</param>
public sealed record GeoBoundingBox(double South, double North, double West, double East);

/// <summary>Resultado de geocodificación.</summary>
/// <param name="DisplayName">Nombre completo devuelto por el proveedor.</param>
/// <param name="Latitude">Latitud WGS84.</param>
/// <param name="Longitude">Longitud WGS84.</param>
/// <param name="BoundingBox">Caja envolvente, o nulo.</param>
/// <param name="AddressSummary">Resumen corto («Calle Mayor 1, Madrid»), o nulo.</param>
public sealed record GeocodingResultDto(
    string DisplayName,
    double Latitude,
    double Longitude,
    GeoBoundingBox? BoundingBox,
    string? AddressSummary);

/// <summary>Respuesta de una búsqueda de dirección.</summary>
/// <param name="Results">Resultados (vacío si no hay coincidencias o sin red).</param>
/// <param name="IsOfflineFallback">El proveedor no estaba disponible; los resultados (si hay) vienen de caché.</param>
/// <param name="Notice">Aviso legible para la UI, o nulo.</param>
public sealed record GeocodingSearchResponse(IReadOnlyList<GeocodingResultDto> Results, bool IsOfflineFallback, string? Notice)
{
    /// <summary>Respuesta vacía sin aviso.</summary>
    public static GeocodingSearchResponse Empty { get; } = new(Array.Empty<GeocodingResultDto>(), false, null);

    /// <summary>Respuesta de degradación sin red.</summary>
    /// <param name="notice">Aviso legible.</param>
    /// <param name="cached">Resultados en caché, o nulo.</param>
    /// <returns>Respuesta offline.</returns>
    public static GeocodingSearchResponse Offline(string notice, IReadOnlyList<GeocodingResultDto>? cached = null)
        => new(cached ?? Array.Empty<GeocodingResultDto>(), true, notice);
}

/// <summary>Búsqueda de direcciones para dar de alta / editar locales (ORC-217).</summary>
public interface IGeocodingService
{
    /// <summary>Busca una dirección.</summary>
    /// <param name="query">Texto libre (se recorta; vacío o de menos de 3 caracteres devuelve <see cref="GeocodingSearchResponse.Empty"/>).</param>
    /// <param name="limit">Máximo de resultados (1–10).</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Respuesta (nunca lanza por errores de red).</returns>
    Task<GeocodingSearchResponse> SearchAddressAsync(string query, int limit = 5, CancellationToken ct = default);
}
