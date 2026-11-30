using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Maps;

/// <summary>
/// Validación pura y segura de las URLs de mapa (UX · ORC-235). La usan las tres capas que aceptan una plantilla de teselas:
/// la vista de Ajustes (mensajes localizados por <see cref="MapTemplateValidation.ErrorKey"/>), el servicio SQLite de
/// configuración (lanza <see cref="ArgumentException"/>) y el servicio de comandos (devuelve <c>Invalid</c>). El host
/// JavaScript del mapa (<c>maplibre-host.js</c>, <c>safeTileUrl</c>) aplica las mismas reglas como última barrera.
/// </summary>
public static class MapTileTemplateValidator
{
    /// <summary>Plantilla raster de OpenStreetMap (mapa por defecto y único visible en la vista de mapas).</summary>
    public const string OsmTileTemplate = "https://tile.openstreetmap.org/{z}/{x}/{y}.png";

    /// <summary>Atribución obligatoria de OpenStreetMap.</summary>
    public const string OsmAttribution = "© OpenStreetMap contributors";

    /// <summary>Longitud mínima de una plantilla/URL.</summary>
    public const int MinLength = 12;

    /// <summary>Longitud máxima de una plantilla/URL.</summary>
    public const int MaxLength = 512;

    /// <summary>Longitud máxima de la atribución.</summary>
    public const int MaxAttributionLength = 256;

    /// <summary>Clave de recurso: vacía.</summary>
    public const string ErrorEmpty = "MapTemplate_ErrorEmpty";

    /// <summary>Clave de recurso: longitud fuera de rango.</summary>
    public const string ErrorLength = "MapTemplate_ErrorLength";

    /// <summary>Clave de recurso: espacios, caracteres de control o caracteres no permitidos.</summary>
    public const string ErrorCharacters = "MapTemplate_ErrorCharacters";

    /// <summary>Clave de recurso: esquema distinto de http/https.</summary>
    public const string ErrorScheme = "MapTemplate_ErrorScheme";

    /// <summary>Clave de recurso: marcadores {z}/{x}/{y} ausentes, repetidos o desconocidos.</summary>
    public const string ErrorPlaceholders = "MapTemplate_ErrorPlaceholders";

    /// <summary>Clave de recurso: URL mal formada, sin host o con credenciales.</summary>
    public const string ErrorUrl = "MapTemplate_ErrorUrl";

    /// <summary>Clave de recurso: proveedor Mapbox (no soportado).</summary>
    public const string ErrorMapbox = "MapTemplate_ErrorMapbox";

    /// <summary>Clave de recurso: atribución no válida.</summary>
    public const string ErrorAttribution = "MapTemplate_ErrorAttribution";

    private static readonly string[] Placeholders = { "{z}", "{x}", "{y}" };
    private static readonly char[] ForbiddenChars = { '<', '>', '"', '\'', '`', '\\' };

    /// <summary>Resultado de una validación.</summary>
    /// <param name="IsValid">Verdadero si el valor es aceptable.</param>
    /// <param name="ErrorKey">Clave de recurso del error (vacía si es válido).</param>
    /// <param name="Normalized">Valor recortado listo para guardar (vacío si no es válido).</param>
    public readonly record struct MapTemplateValidation(bool IsValid, string ErrorKey, string Normalized)
    {
        /// <summary>Resultado válido.</summary>
        public static MapTemplateValidation Ok(string normalized) => new(true, string.Empty, normalized);

        /// <summary>Resultado no válido.</summary>
        public static MapTemplateValidation Fail(string errorKey) => new(false, errorKey, string.Empty);
    }

    /// <summary>Valida una plantilla de teselas raster XYZ (<c>{z}</c>, <c>{x}</c> e <c>{y}</c> exactamente una vez).</summary>
    /// <param name="template">Plantilla.</param>
    /// <returns>Resultado.</returns>
    public static MapTemplateValidation ValidateTileTemplate(string? template)
    {
        if (CheckCommon(template, out var value) is { } failure) return failure;

        foreach (var placeholder in Placeholders)
        {
            if (CountOccurrences(value, placeholder) != 1) return MapTemplateValidation.Fail(ErrorPlaceholders);
        }
        var stripped = value.Replace("{z}", "0", StringComparison.Ordinal)
            .Replace("{x}", "0", StringComparison.Ordinal)
            .Replace("{y}", "0", StringComparison.Ordinal);
        if (stripped.Contains('{') || stripped.Contains('}')) return MapTemplateValidation.Fail(ErrorPlaceholders);

        return IsSafeAbsoluteUrl(stripped) ? MapTemplateValidation.Ok(value) : MapTemplateValidation.Fail(ErrorUrl);
    }

    /// <summary>Valida la URL de un estilo MapLibre (mismas reglas de URL segura, sin marcadores <c>{}</c>).</summary>
    /// <param name="url">URL.</param>
    /// <returns>Resultado.</returns>
    public static MapTemplateValidation ValidateStyleUrl(string? url)
    {
        if (CheckCommon(url, out var value) is { } failure) return failure;
        if (value.Contains('{') || value.Contains('}')) return MapTemplateValidation.Fail(ErrorPlaceholders);
        return IsSafeAbsoluteUrl(value) ? MapTemplateValidation.Ok(value) : MapTemplateValidation.Fail(ErrorUrl);
    }

    /// <summary>Valida una atribución (texto plano de 1 a 256 caracteres, sin <c>&lt;</c> ni <c>&gt;</c> ni controles).</summary>
    /// <param name="attribution">Atribución.</param>
    /// <returns>Resultado.</returns>
    public static MapTemplateValidation ValidateAttribution(string? attribution)
    {
        var value = attribution?.Trim() ?? string.Empty;
        if (value.Length is < 1 or > MaxAttributionLength) return MapTemplateValidation.Fail(ErrorAttribution);
        foreach (var c in value)
        {
            if (c is '<' or '>' || char.IsControl(c)) return MapTemplateValidation.Fail(ErrorAttribution);
        }
        return MapTemplateValidation.Ok(value);
    }

    /// <summary>
    /// Atribución efectiva y segura: la indicada si es válida; si viene vacía, la de OpenStreetMap. Una atribución no
    /// vacía pero no válida (HTML) no se corrige aquí: el llamador debe rechazarla con <see cref="ValidateAttribution"/>.
    /// </summary>
    /// <param name="attribution">Atribución opcional.</param>
    /// <returns>Atribución lista para guardar.</returns>
    public static string ResolveAttribution(string? attribution)
        => string.IsNullOrWhiteSpace(attribution) ? OsmAttribution : attribution.Trim();

    /// <summary>Indica si la plantilla es la de OpenStreetMap por defecto (comparación normalizada).</summary>
    /// <param name="template">Plantilla.</param>
    /// <returns>Verdadero si es la plantilla OSM.</returns>
    public static bool IsDefaultOsmTemplate(string? template)
    {
        if (string.IsNullOrWhiteSpace(template)) return false;
        var value = template.Trim().TrimEnd('/');
        if (value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) value = "https://" + value[7..];
        return string.Equals(value, OsmTileTemplate, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Valida y normaliza una configuración completa antes de persistirla: plantilla de teselas obligatoria y segura,
    /// URL de estilo segura (solo exigida con <see cref="MapProvider.MapLibreVector"/>; vacía se admite en raster) y
    /// atribución en texto plano (vacía = atribución OSM). No valida centro ni zoom.
    /// </summary>
    /// <param name="settings">Configuración.</param>
    /// <param name="errorKey">Clave del primer error, o vacía.</param>
    /// <returns>Configuración normalizada, o nula si no es válida.</returns>
    public static MapSettingsDto? Normalize(MapSettingsDto settings, out string errorKey)
    {
        ArgumentNullException.ThrowIfNull(settings);
        errorKey = string.Empty;
        var tile = ValidateTileTemplate(settings.TileUrlTemplate);
        if (!tile.IsValid)
        {
            errorKey = tile.ErrorKey;
            return null;
        }
        var style = settings.StyleUrl?.Trim() ?? string.Empty;
        if (style.Length > 0 || settings.Provider == MapProvider.MapLibreVector)
        {
            var styleCheck = ValidateStyleUrl(style);
            if (!styleCheck.IsValid)
            {
                errorKey = styleCheck.ErrorKey;
                return null;
            }
            style = styleCheck.Normalized;
        }
        var attribution = ResolveAttribution(settings.Attribution);
        var attributionCheck = ValidateAttribution(attribution);
        if (!attributionCheck.IsValid)
        {
            errorKey = attributionCheck.ErrorKey;
            return null;
        }
        return settings with { StyleUrl = style, TileUrlTemplate = tile.Normalized, Attribution = attributionCheck.Normalized };
    }

    /// <summary>Mensaje en español (para excepciones y registros) de una clave de error.</summary>
    /// <param name="errorKey">Clave.</param>
    /// <returns>Mensaje.</returns>
    public static string DescribeError(string errorKey) => errorKey switch
    {
        ErrorEmpty => "La URL del mapa es obligatoria.",
        ErrorLength => $"La URL del mapa debe tener entre {MinLength} y {MaxLength} caracteres.",
        ErrorCharacters => "La URL del mapa contiene espacios o caracteres no permitidos.",
        ErrorScheme => "La URL del mapa debe empezar por https:// o http://.",
        ErrorPlaceholders => "La plantilla debe contener {z}, {x} e {y} exactamente una vez y ningún otro marcador entre llaves.",
        ErrorUrl => "La URL del mapa no es válida (host ausente o credenciales incrustadas).",
        ErrorMapbox => "Mapbox no está soportado: usa OpenStreetMap u otro servidor de teselas libre.",
        ErrorAttribution => $"La atribución debe ser texto plano de 1 a {MaxAttributionLength} caracteres, sin < ni >.",
        _ => "La configuración del mapa no es válida.",
    };

    private static MapTemplateValidation? CheckCommon(string? input, out string value)
    {
        value = input?.Trim() ?? string.Empty;
        if (value.Length == 0) return MapTemplateValidation.Fail(ErrorEmpty);
        if (value.Length is < MinLength or > MaxLength) return MapTemplateValidation.Fail(ErrorLength);
        foreach (var c in value)
        {
            if (char.IsWhiteSpace(c) || char.IsControl(c) || Array.IndexOf(ForbiddenChars, c) >= 0)
                return MapTemplateValidation.Fail(ErrorCharacters);
        }
        if (!value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            && !value.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return MapTemplateValidation.Fail(ErrorScheme);
        }
        if (value.Contains("mapbox", StringComparison.OrdinalIgnoreCase)) return MapTemplateValidation.Fail(ErrorMapbox);
        return null;
    }

    private static bool IsSafeAbsoluteUrl(string candidate)
        => Uri.TryCreate(candidate, UriKind.Absolute, out var uri)
           && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp)
           && !string.IsNullOrEmpty(uri.Host)
           && string.IsNullOrEmpty(uri.UserInfo);

    private static int CountOccurrences(string value, string token)
    {
        var count = 0;
        var index = 0;
        while ((index = value.IndexOf(token, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += token.Length;
        }
        return count;
    }
}
