using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Localization;
using RackPulse.Data.Persistence;
using RackPulse.Data.Services;

namespace RackPulse.Data.Localization;

/// <summary>
/// Idioma preferido por perfil en <c>Users.PreferredLanguage</c> (P3 · ORC-222). Implementación completa desde la Ola
/// P3-0; ORC-222 añade la entrada de Actividad al cambiar el idioma.
/// </summary>
public sealed class SqliteUserLanguagePreferenceService : IUserLanguagePreferenceService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    public SqliteUserLanguagePreferenceService(IDbContextFactory<RackPulseDbContext> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <inheritdoc />
    public Task<string> GetPreferredLanguageAsync(UserId userId, CancellationToken ct = default)
        => _factory.ReadAsync(async (db, token) =>
        {
            var lang = await db.Users.Where(u => u.Id == userId.Value).Select(u => u.PreferredLanguage)
                .FirstOrDefaultAsync(token).ConfigureAwait(false);
            return SupportedLanguages.Normalize(lang);
        }, ct);

    /// <inheritdoc />
    public Task<CommandResult> SetPreferredLanguageAsync(UserId userId, string? language, CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token) =>
        {
            var user = await db.Users.FirstOrDefaultAsync(u => u.Id == userId.Value, token).ConfigureAwait(false);
            if (user is null) return CommandResult.NotFound("No existe el usuario.", userId.Value);
            var value = string.IsNullOrWhiteSpace(language) ? null : SupportedLanguages.Normalize(language);
            if (user.PreferredLanguage == value) return CommandResult.Ok();
            user.PreferredLanguage = value;
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.User,
                $"Idioma del perfil cambiado a {SupportedLanguages.DisplayNameOf(value)} ({value ?? SupportedLanguages.Default})", user.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult.Ok();
        }, ct);
}
