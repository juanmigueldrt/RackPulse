using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary>
/// Escribe entradas del registro de actividad. <see cref="Add"/> las añade al contexto del llamador para que se
/// guarden en el mismo <c>SaveChanges</c> que el cambio auditado (atómico); <see cref="LogAsync"/> abre su propio contexto.
/// </summary>
public sealed class ActivityRecorder
{
    /// <summary>Usuario que firma los cambios hechos desde la UI mientras no haya inicio de sesión (igual que la Fase 1).</summary>
    public const string ActingUserName = "Laura Gómez";

    private readonly IDbContextFactory<RackPulseDbContext> _factory;

    /// <summary>Crea el registrador.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    public ActivityRecorder(IDbContextFactory<RackPulseDbContext> factory)
        => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    /// <summary>Añade (sin guardar) una entrada firmada al contexto dado.</summary>
    /// <param name="db">Contexto de la unidad de trabajo.</param>
    /// <param name="severity">Gravedad.</param>
    /// <param name="category">Categoría.</param>
    /// <param name="message">Mensaje.</param>
    /// <param name="target">Recurso afectado, o nulo.</param>
    /// <param name="userName">Usuario, o nulo para <see cref="ActingUserName"/>.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La entrada añadida.</returns>
    public static async Task<ActivityEntryEntity> Add(
        RackPulseDbContext db,
        ActivitySeverity severity,
        ActivityCategory category,
        string message,
        string? target = null,
        string? userName = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var name = userName ?? ActingUserName;
        var userId = await db.Users.AsNoTracking()
            .Where(u => u.Name == name)
            .Select(u => (Guid?)u.Id)
            .FirstOrDefaultAsync(ct)
            .ConfigureAwait(false);
        var entry = new ActivityEntryEntity
        {
            Id = Guid.NewGuid(),
            At = DateTimeOffset.Now,
            Severity = severity,
            Category = category,
            UserId = userId,
            UserName = name,
            Message = message,
            Target = target,
        };
        db.ActivityEntries.Add(entry);
        return entry;
    }

    /// <summary>Guarda una entrada firmada en su propia unidad de trabajo.</summary>
    /// <param name="severity">Gravedad.</param>
    /// <param name="category">Categoría.</param>
    /// <param name="message">Mensaje.</param>
    /// <param name="target">Recurso afectado, o nulo.</param>
    /// <param name="userName">Usuario, o nulo para <see cref="ActingUserName"/>.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La entrada guardada.</returns>
    public Task<ActivityEntryDto> LogAsync(
        ActivitySeverity severity,
        ActivityCategory category,
        string message,
        string? target = null,
        string? userName = null,
        CancellationToken ct = default)
        => _factory.WriteAsync(async (db, token) =>
        {
            var entry = await Add(db, severity, category, message, target, userName, token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return ToDto(entry);
        }, ct);

    /// <summary>Convierte una entrada persistida al DTO de la UI.</summary>
    /// <param name="e">Entrada.</param>
    /// <returns>El DTO.</returns>
    public static ActivityEntryDto ToDto(ActivityEntryEntity e) => new(
        new ActivityEntryId(e.Id),
        e.At,
        e.Severity,
        e.Category,
        e.UserId is { } u ? new UserId(u) : null,
        e.UserName,
        e.Message,
        e.Target);
}
