using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Security;

namespace RackPulse.Data.Localization;

/// <summary>
/// P3 · ORC-222 — Resuelve el idioma de un informe/exportación: el explícito de la petición; si no viene, el
/// <c>PreferredLanguage</c> del usuario de la sesión (leído de la base para no depender de una sesión desactualizada);
/// y, en último término, <see cref="SupportedLanguages.Default"/> («es-ES»). Nunca lanza salvo cancelación.
/// </summary>
public static class ReportLanguage
{
    /// <summary>Resuelve el idioma.</summary>
    /// <param name="explicitLanguage">Idioma pedido, o nulo.</param>
    /// <param name="session">Sesión actual, o nula.</param>
    /// <param name="preferences">Preferencias de idioma por perfil, o nulas.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Código soportado.</returns>
    public static async Task<string> ResolveAsync(
        string? explicitLanguage,
        ICurrentUserService? session,
        IUserLanguagePreferenceService? preferences,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(explicitLanguage)) return SupportedLanguages.Normalize(explicitLanguage);

        var user = session?.CurrentUser;
        if (user is null) return SupportedLanguages.Default;

        if (preferences is not null)
        {
            try
            {
                return await preferences.GetPreferredLanguageAsync(user.Id, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Sin base disponible: se usa el idioma de la sesión o el por defecto.
            }
        }

        return SupportedLanguages.Normalize(user.PreferredLanguage);
    }
}
