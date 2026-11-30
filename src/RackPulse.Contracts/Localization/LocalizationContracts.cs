using System.Globalization;
using RackPulse.Contracts.Commands;

namespace RackPulse.Contracts.Localization;

// P3 · ORC-222 — Internacionalización (.resw + x:Uid) e idioma por perfil.
// Persistencia: Users.PreferredLanguage (TEXT(16) NULL, P3SchemaUpdate); nulo = SupportedLanguages.Default («es-ES»).
// La implementación de ILocalizationService vive en RackPulse.App (Strings/es-ES/Resources.resw y
// Strings/en-US/Resources.resw, ResourceLoader/ResourceManager de Windows App SDK; app unpackaged) y aplica el idioma en
// caliente. Data (PdfReportService, SqliteCsvExportService, IResourceExportService) recibe la cultura explícita
// (p. ej. PdfReportRequest/ResourceExportRequest.Culture) y resuelve textos con IReportTextProvider, sin depender de WinUI.

/// <summary>Idiomas soportados.</summary>
public static class SupportedLanguages
{
    /// <summary>Español (España).</summary>
    public const string Spanish = "es-ES";

    /// <summary>Inglés (EE. UU.).</summary>
    public const string English = "en-US";

    /// <summary>Idioma por defecto (y de respaldo).</summary>
    public const string Default = Spanish;

    /// <summary>Longitud máxima persistida.</summary>
    public const int MaxLength = 16;

    /// <summary>Todos, en orden de presentación.</summary>
    public static IReadOnlyList<string> All { get; } = new[] { Spanish, English };

    /// <summary>
    /// Normaliza un código a uno soportado: coincidencia exacta (sin mayúsculas), luego por idioma neutro («en», «en-GB» →
    /// «en-US»; «es», «es-MX» → «es-ES»); cualquier otro valor o nulo → <see cref="Default"/>.
    /// </summary>
    /// <param name="language">Código.</param>
    /// <returns>Código soportado.</returns>
    public static string Normalize(string? language)
    {
        if (string.IsNullOrWhiteSpace(language)) return Default;
        var code = language.Trim().Replace('_', '-');
        foreach (var l in All)
            if (string.Equals(l, code, StringComparison.OrdinalIgnoreCase)) return l;
        var neutral = code.Split('-')[0];
        foreach (var l in All)
            if (l.StartsWith(neutral + "-", StringComparison.OrdinalIgnoreCase)) return l;
        return Default;
    }

    /// <summary>Indica si el código es exactamente uno soportado.</summary>
    /// <param name="language">Código.</param>
    /// <returns>Verdadero si está soportado.</returns>
    public static bool IsSupported(string? language)
        => language is not null && All.Any(l => string.Equals(l, language.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>Cultura .NET de un código (normalizado).</summary>
    /// <param name="language">Código.</param>
    /// <returns>Cultura.</returns>
    public static CultureInfo CultureOf(string? language) => CultureInfo.GetCultureInfo(Normalize(language));

    /// <summary>Nombre nativo para el selector («Español», «English»).</summary>
    /// <param name="language">Código.</param>
    /// <returns>Nombre.</returns>
    public static string DisplayNameOf(string? language) => Normalize(language) == English ? "English" : "Español";
}

/// <summary>Datos de un cambio de idioma.</summary>
/// <param name="Previous">Idioma anterior.</param>
/// <param name="Current">Idioma nuevo.</param>
public sealed record LanguageChangedEventArgs(string Previous, string Current);

/// <summary>
/// Localización de la App (singleton). Las vistas usan <c>x:Uid</c>; el código usa <see cref="GetString(string)"/>.
/// <see cref="LanguageChanged"/> permite refrescar textos construidos en código y recargar páginas.
/// </summary>
public interface ILocalizationService
{
    /// <summary>Idioma actual (siempre uno de <see cref="SupportedLanguages.All"/>).</summary>
    string CurrentLanguage { get; }

    /// <summary>Cultura actual.</summary>
    CultureInfo CurrentCulture { get; }

    /// <summary>Idiomas soportados.</summary>
    IReadOnlyList<string> AvailableLanguages { get; }

    /// <summary>Se dispara tras cambiar el idioma (en el hilo de UI).</summary>
    event EventHandler<LanguageChangedEventArgs>? LanguageChanged;

    /// <summary>Texto de una clave en el idioma actual (clave en formato .resw: «Shell_Search.PlaceholderText» o «Racks_Title»); si falta → la clave.</summary>
    /// <param name="key">Clave.</param>
    /// <returns>Texto.</returns>
    string GetString(string key);

    /// <summary>Texto de una clave en una cultura explícita (PDF/CSV con el idioma del perfil activo).</summary>
    /// <param name="key">Clave.</param>
    /// <param name="language">Código de idioma.</param>
    /// <returns>Texto (respaldo: <see cref="SupportedLanguages.Default"/> y luego la clave).</returns>
    string GetString(string key, string language);

    /// <summary>Carga el idioma del perfil activo (o el por defecto) al arrancar o al cambiar de usuario.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Idioma aplicado.</returns>
    Task<string> InitializeAsync(CancellationToken ct = default);

    /// <summary>Cambia el idioma en caliente y, si se pide, lo persiste en el perfil (<see cref="IUserLanguagePreferenceService"/>).</summary>
    /// <param name="language">Código (se normaliza).</param>
    /// <param name="persistForCurrentUser">Guardar en <c>Users.PreferredLanguage</c> del usuario de la sesión.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> SetLanguageAsync(string language, bool persistForCurrentUser = true, CancellationToken ct = default);
}

/// <summary>Persistencia del idioma por perfil (Data; sin WinUI).</summary>
public interface IUserLanguagePreferenceService
{
    /// <summary>Idioma preferido de un usuario (normalizado; <see cref="SupportedLanguages.Default"/> si no tiene).</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Idioma.</returns>
    Task<string> GetPreferredLanguageAsync(UserId userId, CancellationToken ct = default);

    /// <summary>Guarda el idioma preferido (un usuario puede cambiar el suyo sin <see cref="Permission.ManageUsers"/>).</summary>
    /// <param name="userId">Usuario.</param>
    /// <param name="language">Código (se normaliza; nulo = volver al por defecto).</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> SetPreferredLanguageAsync(UserId userId, string? language, CancellationToken ct = default);
}

/// <summary>Textos de informes/exportaciones por cultura explícita, sin WinUI (Data: PDF/CSV).</summary>
public interface IReportTextProvider
{
    /// <summary>Texto de una clave en un idioma (respaldo: español, luego la clave).</summary>
    /// <param name="key">Clave («Pdf_Title_Site», «Csv_Header_Name»…).</param>
    /// <param name="language">Código de idioma.</param>
    /// <returns>Texto.</returns>
    string Get(string key, string? language);
}
