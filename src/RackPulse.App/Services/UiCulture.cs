using Microsoft.Extensions.DependencyInjection;
using RackPulse.Contracts.Localization;

namespace RackPulse.App.Services;

/// <summary>
/// P3 · ORC-222 — Idioma activo de la interfaz para pasarlo explícitamente a PDF/CSV
/// (<c>PdfReportRequest.Culture</c>, <c>CsvExportOptions.Culture</c>, <c>ResourceExportRequest.Culture</c>).
/// </summary>
public static class UiCulture
{
    /// <summary>Idioma actual de <see cref="ILocalizationService"/>, o nulo si no está registrado (Data usa el del perfil).</summary>
    public static string? CurrentLanguage
    {
        get
        {
            try
            {
                return App.Services?.GetService<ILocalizationService>()?.CurrentLanguage;
            }
            catch
            {
                return null;
            }
        }
    }
}

/// <summary>P3 · ORC-222 — Acceso corto a <see cref="ILocalizationService.GetString(string)"/> con texto de respaldo.</summary>
public static class UiText
{
    /// <summary>Texto localizado de una clave .resw, o <paramref name="fallback"/> si no hay servicio o no existe.</summary>
    /// <param name="key">Clave.</param>
    /// <param name="fallback">Texto de respaldo (español).</param>
    /// <returns>Texto.</returns>
    public static string Get(string key, string fallback)
    {
        try
        {
            var text = App.Services?.GetService<ILocalizationService>()?.GetString(key);
            return string.IsNullOrEmpty(text) || text == key ? fallback : text;
        }
        catch
        {
            return fallback;
        }
    }
}
