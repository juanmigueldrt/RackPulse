using System.Globalization;
using RackPulse.Contracts.Geocoding;

namespace RackPulse.Mock;

/// <summary>
/// P2 · ORC-217 — Geocodificación simulada: catálogo fijo de direcciones españolas con coincidencia parcial por texto
/// (sin distinguir mayúsculas ni tildes). Determinista y sin red. La consulta «offline» simula la degradación sin red.
/// </summary>
public sealed class MockGeocodingService : IGeocodingService
{
    /// <summary>Longitud mínima de consulta.</summary>
    public const int MinQueryLength = 3;

    private static readonly GeocodingResultDto[] Catalog =
    {
        new("Puerta del Sol, Sol, Centro, Madrid, Comunidad de Madrid, 28013, España", 40.4168, -3.7038,
            new GeoBoundingBox(40.4158, 40.4178, -3.7048, -3.7028), "Puerta del Sol, 28013 Madrid, España"),
        new("Calle Mayor, 1, Sol, Centro, Madrid, Comunidad de Madrid, 28013, España", 40.4165, -3.7063,
            new GeoBoundingBox(40.4164, 40.4166, -3.7064, -3.7062), "Calle Mayor 1, 28013 Madrid, España"),
        new("Paseo de la Castellana, 259, Fuencarral-El Pardo, Madrid, Comunidad de Madrid, 28046, España", 40.4770, -3.6880,
            new GeoBoundingBox(40.4765, 40.4775, -3.6885, -3.6875), "Paseo de la Castellana 259, 28046 Madrid, España"),
        new("Plaça de Catalunya, Barcelona, Catalunya, 08002, España", 41.3870, 2.1701,
            new GeoBoundingBox(41.3860, 41.3880, 2.1690, 2.1712), "Plaça de Catalunya, 08002 Barcelona, España"),
        new("Avinguda Diagonal, 640, Les Corts, Barcelona, Catalunya, 08017, España", 41.3920, 2.1300,
            new GeoBoundingBox(41.3915, 41.3925, 2.1295, 2.1305), "Avinguda Diagonal 640, 08017 Barcelona, España"),
        new("Plaza del Ayuntamiento, Ciutat Vella, València, Comunitat Valenciana, 46002, España", 39.4699, -0.3763,
            new GeoBoundingBox(39.4690, 39.4708, -0.3772, -0.3754), "Plaza del Ayuntamiento, 46002 Valencia, España"),
        new("Plaza Nueva, Sevilla, Andalucía, 41001, España", 37.3891, -5.9955,
            new GeoBoundingBox(37.3885, 37.3897, -5.9961, -5.9949), "Plaza Nueva, 41001 Sevilla, España"),
        new("Gran Vía, Abando, Bilbao, Bizkaia, País Vasco, 48001, España", 43.2630, -2.9350,
            new GeoBoundingBox(43.2625, 43.2635, -2.9360, -2.9340), "Gran Vía, 48001 Bilbao, España"),
        new("Plaza del Pilar, Casco Histórico, Zaragoza, Aragón, 50003, España", 41.6561, -0.8773,
            new GeoBoundingBox(41.6555, 41.6567, -0.8780, -0.8766), "Plaza del Pilar, 50003 Zaragoza, España"),
    };

    /// <inheritdoc />
    public Task<GeocodingSearchResponse> SearchAddressAsync(string query, int limit = 5, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var clean = query?.Trim() ?? string.Empty;
        if (clean.Length < MinQueryLength)
        {
            return Task.FromResult(GeocodingSearchResponse.Empty);
        }

        var needle = Fold(clean);
        if (needle == "offline")
        {
            return Task.FromResult(GeocodingSearchResponse.Offline(
                "No se pudo consultar OpenStreetMap (modo simulado sin red). Puedes introducir la latitud y la longitud manualmente."));
        }

        var tokens = needle.Split(new[] { ' ', ',' }, StringSplitOptions.RemoveEmptyEntries);
        IReadOnlyList<GeocodingResultDto> results = Catalog
            .Where(r => tokens.All(t => Fold(r.DisplayName).Contains(t, StringComparison.Ordinal)))
            .Take(Math.Clamp(limit, 1, 10))
            .ToArray();

        return Task.FromResult(results.Count == 0
            ? new GeocodingSearchResponse(results, false, "No se encontraron direcciones para esa búsqueda.")
            : new GeocodingSearchResponse(results, false, null));
    }

    private static string Fold(string text)
    {
        var decomposed = text.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
        var chars = decomposed.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray();
        return new string(chars).Normalize(System.Text.NormalizationForm.FormC);
    }
}
