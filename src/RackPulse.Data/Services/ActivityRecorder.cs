using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary>
/// Escribe entradas del registro de actividad. <see cref="Add"/> las añade al contexto del llamador para que se
/// guarden en el mismo <c>SaveChanges</c> que el cambio auditado (atómico); <see cref="LogAsync"/> abre su propio contexto.
/// P1 · ORC-210: cada entrada la firma el usuario con la sesión abierta (<see cref="ICurrentUserService.CurrentUser"/>),
/// o <see cref="SystemUserName"/> si no hay sesión.
/// </summary>
public sealed class ActivityRecorder
{
    /// <summary>
    /// Administrador de la demo con el que se abre la sesión por defecto al arrancar
    /// (<see cref="ICurrentUserService.EnsureDefaultSessionAsync"/>). Ya no firma la Actividad por sí mismo.
    /// </summary>
    public const string ActingUserName = "Laura Gómez";

    /// <summary>Firma de las entradas registradas sin sesión abierta.</summary>
    public const string SystemUserName = "Sistema";

    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly ICurrentUserService? _session;

    /// <summary>Crea el registrador.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="session">Sesión actual (opcional: sin ella se resuelve desde el contenedor del contexto).</param>
    public ActivityRecorder(IDbContextFactory<RackPulseDbContext> factory, ICurrentUserService? session = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _session = session;
    }

    /// <summary>
    /// Nombre del usuario con la sesión abierta para el contenedor que creó <paramref name="db"/>, o
    /// <see cref="SystemUserName"/>. La fábrica de contextos registra el proveedor de la app como
    /// <c>ApplicationServiceProvider</c>, así cada contenedor (cada test) firma con su propia sesión sin estado estático.
    /// </summary>
    /// <param name="db">Contexto.</param>
    /// <returns>Nombre visible del firmante.</returns>
    public static string CurrentUserName(RackPulseDbContext db)
    {
        ArgumentNullException.ThrowIfNull(db);
        return SessionOf(db)?.CurrentUser?.Name ?? SystemUserName;
    }

    private static ICurrentUserService? SessionOf(RackPulseDbContext db)
    {
        try
        {
            var provider = db.GetService<IDbContextOptions>().FindExtension<CoreOptionsExtension>()?.ApplicationServiceProvider;
            return provider?.GetService(typeof(ICurrentUserService)) as ICurrentUserService;
        }
        catch (InvalidOperationException)
        {
            // Incluye ObjectDisposedException (deriva de InvalidOperationException).
            return null;
        }
    }

    /// <summary>Añade (sin guardar) una entrada firmada al contexto dado.</summary>
    /// <param name="db">Contexto de la unidad de trabajo.</param>
    /// <param name="severity">Gravedad.</param>
    /// <param name="category">Categoría.</param>
    /// <param name="message">Mensaje.</param>
    /// <param name="target">Recurso afectado, o nulo.</param>
    /// <param name="userName">Usuario, o nulo para el de la sesión actual (<see cref="SystemUserName"/> si no hay).</param>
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
        var name = userName ?? CurrentUserName(db);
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
    /// <param name="userName">Usuario, o nulo para el de la sesión actual (<see cref="SystemUserName"/> si no hay).</param>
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
            var entry = await Add(db, severity, category, message, target, userName ?? _session?.CurrentUser?.Name, token).ConfigureAwait(false);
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
