using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using RackPulse.Contracts.Geocoding;

namespace RackPulse.Data.Geocoding;

/// <summary>
/// P2 · ORC-217 — Geocodificación de direcciones con Nominatim (OpenStreetMap) respetando su política de uso:
/// <list type="bullet">
/// <item>User-Agent identificativo de la aplicación (sin datos personales del usuario), <c>Accept</c> JSON y <c>Accept-Language</c>.</item>
/// <item>Como máximo una petición real cada <see cref="DefaultMinInterval"/> (serializadas con <see cref="SemaphoreSlim"/>).</item>
/// <item>Caché en memoria normalizada por consulta + límite (TTL <see cref="CacheTtl"/>, tope <see cref="MaxCacheEntries"/>).</item>
/// <item>Degradación offline: errores de red, timeout (<see cref="DefaultTimeout"/>), HTTP 429/403/5xx o JSON ilegible devuelven
/// <see cref="GeocodingSearchResponse.Offline"/> (con resultados caducados de caché si los hay). Nunca lanza por red;
/// solo propaga <see cref="OperationCanceledException"/> cuando cancela el propio llamador.</item>
/// </list>
/// Para tests: <c>new NominatimGeocodingService(new HttpClient(mockHandler), minInterval: TimeSpan.Zero)</c>.
/// </summary>
public sealed class NominatimGeocodingService : IGeocodingService, IDisposable
{
    /// <summary>Endpoint de búsqueda de OSM Nominatim.</summary>
    public const string SearchEndpoint = "https://nominatim.openstreetmap.org/search";

    /// <summary>User-Agent identificativo exigido por la política de Nominatim.</summary>
    public const string UserAgent = "RackPulse/1.0 (Desktop Network Documentation; +https://github.com/juanmigueldrt/RackPulse)";

    /// <summary>Longitud mínima de consulta (más corta devuelve <see cref="GeocodingSearchResponse.Empty"/> sin red).</summary>
    public const int MinQueryLength = 3;

    /// <summary>Tope de entradas en caché.</summary>
    public const int MaxCacheEntries = 200;

    /// <summary>Intervalo mínimo entre peticiones reales (política Nominatim: máx. 1 req/s, con margen).</summary>
    public static readonly TimeSpan DefaultMinInterval = TimeSpan.FromSeconds(1.1);

    /// <summary>Timeout por petición.</summary>
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(8);

    /// <summary>Vida de una entrada de caché.</summary>
    public static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(15);

    private const string OfflineSuffix = " Puedes introducir la latitud y la longitud manualmente.";

    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly TimeSpan _minInterval;
    private readonly TimeSpan _timeout;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _cacheLock = new();
    private readonly Dictionary<string, CacheEntry> _cache = new(StringComparer.Ordinal);
    private DateTimeOffset _lastRequest = DateTimeOffset.MinValue;

    /// <summary>Crea el servicio con un <see cref="HttpClient"/> propio (uso en producción / DI).</summary>
    public NominatimGeocodingService()
        : this(new HttpClient(), ownsClient: true, null, null, null)
    {
    }

    /// <summary>Crea el servicio sobre un <see cref="HttpClient"/> externo (tests con <see cref="HttpMessageHandler"/> simulado).</summary>
    /// <param name="httpClient">Cliente HTTP (no se modifica su configuración; las cabeceras van por petición).</param>
    /// <param name="minInterval">Intervalo mínimo entre peticiones reales; nulo = <see cref="DefaultMinInterval"/>; <see cref="TimeSpan.Zero"/> en tests.</param>
    /// <param name="timeout">Timeout por petición; nulo = <see cref="DefaultTimeout"/>.</param>
    /// <param name="timeProvider">Reloj (caché y rate limit); nulo = <see cref="TimeProvider.System"/>.</param>
    public NominatimGeocodingService(HttpClient httpClient, TimeSpan? minInterval = null, TimeSpan? timeout = null, TimeProvider? timeProvider = null)
        : this(httpClient ?? throw new ArgumentNullException(nameof(httpClient)), ownsClient: false, minInterval, timeout, timeProvider)
    {
    }

    private NominatimGeocodingService(HttpClient httpClient, bool ownsClient, TimeSpan? minInterval, TimeSpan? timeout, TimeProvider? timeProvider)
    {
        _http = httpClient;
        _ownsClient = ownsClient;
        _minInterval = minInterval is { } mi && mi > TimeSpan.Zero ? mi : (minInterval is null ? DefaultMinInterval : TimeSpan.Zero);
        _timeout = timeout is { } t && t > TimeSpan.Zero ? t : DefaultTimeout;
        _clock = timeProvider ?? TimeProvider.System;
    }

    /// <summary>Número de peticiones HTTP reales enviadas (diagnóstico / tests).</summary>
    public int RequestCount => Volatile.Read(ref _requestCount);

    private int _requestCount;

    /// <inheritdoc />
    public async Task<GeocodingSearchResponse> SearchAddressAsync(string query, int limit = 5, CancellationToken ct = default)
    {
        var normalized = NormalizeQuery(query);
        if (normalized.Length < MinQueryLength)
        {
            return GeocodingSearchResponse.Empty;
        }

        var clampedLimit = Math.Clamp(limit, 1, 10);
        var key = string.Concat(normalized.ToLowerInvariant(), "|", clampedLimit.ToString(CultureInfo.InvariantCulture));

        if (TryGetCached(key, allowExpired: false, out var cached))
        {
            return new GeocodingSearchResponse(cached, false, null);
        }

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Otra llamada pudo rellenar la caché mientras esperábamos el turno.
            if (TryGetCached(key, allowExpired: false, out cached))
            {
                return new GeocodingSearchResponse(cached, false, null);
            }

            await WaitForRateLimitAsync(ct).ConfigureAwait(false);
            var response = await FetchAsync(normalized, clampedLimit, ct).ConfigureAwait(false);
            if (response.IsOfflineFallback)
            {
                return TryGetCached(key, allowExpired: true, out var stale)
                    ? GeocodingSearchResponse.Offline(response.Notice + " Se muestran resultados guardados anteriormente.", stale)
                    : response;
            }

            AddToCache(key, response.Results);
            return response;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Recorta y colapsa espacios de la consulta.</summary>
    /// <param name="query">Consulta.</param>
    /// <returns>Consulta normalizada (nunca nula).</returns>
    public static string NormalizeQuery(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(query.Length);
        var lastWasSpace = false;
        foreach (var c in query.Trim())
        {
            if (char.IsWhiteSpace(c))
            {
                if (!lastWasSpace)
                {
                    sb.Append(' ');
                }

                lastWasSpace = true;
            }
            else
            {
                sb.Append(c);
                lastWasSpace = false;
            }
        }

        return sb.ToString();
    }

    /// <summary>Construye la URL de búsqueda.</summary>
    /// <param name="query">Consulta normalizada.</param>
    /// <param name="limit">Límite ya acotado (1–10).</param>
    /// <returns>URI absoluta.</returns>
    public static Uri BuildSearchUri(string query, int limit) =>
        new(string.Create(
            CultureInfo.InvariantCulture,
            $"{SearchEndpoint}?q={Uri.EscapeDataString(query)}&format=jsonv2&addressdetails=1&limit={Math.Clamp(limit, 1, 10)}"));

    /// <summary>Parsea la respuesta JSON de Nominatim ignorando entradas corruptas (nunca lanza).</summary>
    /// <param name="json">Cuerpo JSON (array jsonv2).</param>
    /// <param name="limit">Máximo de resultados a devolver.</param>
    /// <returns>Resultados válidos, o nulo si el documento no es un array JSON legible.</returns>
    public static IReadOnlyList<GeocodingResultDto>? ParseResults(string? json, int limit = 10)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var results = new List<GeocodingResultDto>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (results.Count >= limit)
                {
                    break;
                }

                var parsed = TryParseItem(item);
                if (parsed is not null)
                {
                    results.Add(parsed);
                }
            }

            return results;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Compone un resumen corto («Calle Mayor 1, 28013 Madrid, España») desde el objeto <c>address</c>.</summary>
    /// <param name="address">Objeto <c>address</c> de Nominatim.</param>
    /// <returns>Resumen, o nulo si no hay datos útiles.</returns>
    public static string? BuildAddressSummary(JsonElement address)
    {
        if (address.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var road = GetString(address, "road") ?? GetString(address, "pedestrian") ?? GetString(address, "street");
        var number = GetString(address, "house_number");
        var postcode = GetString(address, "postcode");
        var city = GetString(address, "city") ?? GetString(address, "town") ?? GetString(address, "village")
            ?? GetString(address, "municipality") ?? GetString(address, "hamlet");
        var country = GetString(address, "country");

        var parts = new List<string>(3);
        if (road is not null)
        {
            parts.Add(number is null ? road : $"{road} {number}");
        }

        var locality = string.Join(' ', new[] { postcode, city }.Where(s => s is not null));
        if (locality.Length > 0)
        {
            parts.Add(locality);
        }

        if (country is not null)
        {
            parts.Add(country);
        }

        return parts.Count == 0 ? null : string.Join(", ", parts);
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _gate.Dispose();
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }

    private async Task<GeocodingSearchResponse> FetchAsync(string query, int limit, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(_timeout);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BuildSearchUri(query, limit));
            request.Headers.UserAgent.ParseAdd(UserAgent);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            request.Headers.AcceptLanguage.ParseAdd("es");
            request.Headers.AcceptLanguage.ParseAdd("en;q=0.8");

            Interlocked.Increment(ref _requestCount);
            _lastRequest = _clock.GetUtcNow();
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseContentRead, timeoutCts.Token).ConfigureAwait(false);
            _lastRequest = _clock.GetUtcNow();

            if (!response.IsSuccessStatusCode)
            {
                return GeocodingSearchResponse.Offline(DescribeStatus(response.StatusCode) + OfflineSuffix);
            }

            var body = await response.Content.ReadAsStringAsync(timeoutCts.Token).ConfigureAwait(false);
            var results = ParseResults(body, limit);
            if (results is null)
            {
                return GeocodingSearchResponse.Offline("OpenStreetMap devolvió una respuesta no válida." + OfflineSuffix);
            }

            return results.Count == 0
                ? new GeocodingSearchResponse(results, false, "No se encontraron direcciones para esa búsqueda.")
                : new GeocodingSearchResponse(results, false, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return GeocodingSearchResponse.Offline("OpenStreetMap no respondió a tiempo." + OfflineSuffix);
        }
        catch (HttpRequestException)
        {
            return GeocodingSearchResponse.Offline("No se pudo consultar OpenStreetMap (sin conexión o servicio no disponible)." + OfflineSuffix);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or NotSupportedException or System.Security.Authentication.AuthenticationException)
        {
            return GeocodingSearchResponse.Offline("No se pudo consultar OpenStreetMap." + OfflineSuffix);
        }
    }

    private static string DescribeStatus(HttpStatusCode status) => status switch
    {
        HttpStatusCode.TooManyRequests => "OpenStreetMap ha limitado temporalmente las búsquedas (demasiadas peticiones). Espera unos segundos.",
        HttpStatusCode.Forbidden => "OpenStreetMap ha rechazado la búsqueda (acceso denegado).",
        >= HttpStatusCode.InternalServerError => "El servicio de OpenStreetMap no está disponible en este momento.",
        _ => string.Create(CultureInfo.InvariantCulture, $"No se pudo consultar OpenStreetMap (HTTP {(int)status})."),
    };

    private async Task WaitForRateLimitAsync(CancellationToken ct)
    {
        if (_minInterval <= TimeSpan.Zero || _lastRequest == DateTimeOffset.MinValue)
        {
            return;
        }

        var wait = _lastRequest + _minInterval - _clock.GetUtcNow();
        if (wait > TimeSpan.Zero)
        {
            await Task.Delay(wait, _clock, ct).ConfigureAwait(false);
        }
    }

    private bool TryGetCached(string key, bool allowExpired, out IReadOnlyList<GeocodingResultDto> results)
    {
        lock (_cacheLock)
        {
            if (_cache.TryGetValue(key, out var entry) && (allowExpired || entry.ExpiresAt > _clock.GetUtcNow()))
            {
                results = entry.Results;
                return true;
            }
        }

        results = Array.Empty<GeocodingResultDto>();
        return false;
    }

    private void AddToCache(string key, IReadOnlyList<GeocodingResultDto> results)
    {
        var now = _clock.GetUtcNow();
        lock (_cacheLock)
        {
            _cache[key] = new CacheEntry(results, now + CacheTtl, now);
            if (_cache.Count <= MaxCacheEntries)
            {
                return;
            }

            foreach (var expired in _cache.Where(kv => kv.Value.ExpiresAt <= now).Select(kv => kv.Key).ToList())
            {
                _cache.Remove(expired);
            }

            while (_cache.Count > MaxCacheEntries)
            {
                var oldest = _cache.MinBy(kv => kv.Value.StoredAt).Key;
                _cache.Remove(oldest);
            }
        }
    }

    private static GeocodingResultDto? TryParseItem(JsonElement item)
    {
        try
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var displayName = GetString(item, "display_name");
            if (displayName is null
                || !TryGetDouble(item, "lat", out var lat) || lat is < -90 or > 90
                || !TryGetDouble(item, "lon", out var lon) || lon is < -180 or > 180)
            {
                return null;
            }

            GeoBoundingBox? box = null;
            if (item.TryGetProperty("boundingbox", out var bb) && bb.ValueKind == JsonValueKind.Array && bb.GetArrayLength() == 4)
            {
                var values = new double[4];
                var ok = true;
                for (var i = 0; i < 4 && ok; i++)
                {
                    ok = TryReadDouble(bb[i], out values[i]);
                }

                if (ok)
                {
                    // Nominatim: [south, north, west, east].
                    box = new GeoBoundingBox(values[0], values[1], values[2], values[3]);
                }
            }

            var summary = item.TryGetProperty("address", out var address) ? BuildAddressSummary(address) : null;
            return new GeocodingResultDto(displayName, lat, lon, box, summary);
        }
        catch (Exception ex) when (ex is InvalidOperationException or FormatException or KeyNotFoundException or IndexOutOfRangeException)
        {
            return null;
        }
    }

    private static string? GetString(JsonElement obj, string name)
    {
        if (!obj.TryGetProperty(name, out var value))
        {
            return null;
        }

        var text = value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            _ => null,
        };
        return string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    }

    private static bool TryGetDouble(JsonElement obj, string name, out double value)
    {
        value = double.NaN;
        return obj.TryGetProperty(name, out var element) && TryReadDouble(element, out value);
    }

    private static bool TryReadDouble(JsonElement element, out double value)
    {
        value = double.NaN;
        var ok = element.ValueKind switch
        {
            JsonValueKind.Number => element.TryGetDouble(out value),
            JsonValueKind.String => double.TryParse(element.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value),
            _ => false,
        };
        return ok && double.IsFinite(value);
    }

    private sealed record CacheEntry(IReadOnlyList<GeocodingResultDto> Results, DateTimeOffset ExpiresAt, DateTimeOffset StoredAt);
}
