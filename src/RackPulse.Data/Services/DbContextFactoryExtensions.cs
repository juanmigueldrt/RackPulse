using Microsoft.EntityFrameworkCore;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary>
/// Ejecución de unidades de trabajo sobre un <see cref="RackPulseDbContext"/> de vida corta.
/// </summary>
/// <remarks>
/// Microsoft.Data.Sqlite ejecuta sus métodos «async» de forma síncrona: sin <see cref="Task.Run(Func{Task})"/>
/// una consulta lanzada desde el hilo de UI lo bloquearía durante toda la lectura. Por eso toda unidad de trabajo
/// corre en el pool de hilos y la continuación del llamador (ViewModel) vuelve a su contexto como siempre.
/// Cada unidad abre y cierra su propio contexto: los servicios singleton nunca comparten un <see cref="DbContext"/>.
/// </remarks>
public static class DbContextFactoryExtensions
{
    /// <summary>Ejecuta una lectura sin seguimiento de cambios en un hilo de fondo.</summary>
    /// <typeparam name="T">Tipo del resultado.</typeparam>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="work">Consulta a ejecutar.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El resultado de la consulta.</returns>
    public static Task<T> ReadAsync<T>(
        this IDbContextFactory<RackPulseDbContext> factory,
        Func<RackPulseDbContext, CancellationToken, Task<T>> work,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(work);
        return Task.Run(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            db.ChangeTracker.QueryTrackingBehavior = QueryTrackingBehavior.NoTracking;
            db.ChangeTracker.AutoDetectChangesEnabled = false;
            return await work(db, ct).ConfigureAwait(false);
        }, ct);
    }

    /// <summary>Ejecuta una escritura (con seguimiento de cambios) en un hilo de fondo.</summary>
    /// <typeparam name="T">Tipo del resultado.</typeparam>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="work">Unidad de trabajo; es responsable de llamar a <c>SaveChangesAsync</c>.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El resultado de la unidad de trabajo.</returns>
    public static Task<T> WriteAsync<T>(
        this IDbContextFactory<RackPulseDbContext> factory,
        Func<RackPulseDbContext, CancellationToken, Task<T>> work,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(work);
        return Task.Run(async () =>
        {
            await using var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false);
            try
            {
                return await work(db, ct).ConfigureAwait(false);
            }
            finally
            {
                // OPT-B3 · ORC-240: cualquier escritura (también de servicios que no llaman a Bump por su cuenta,
                // p. ej. la biblioteca de equipos) invalida las cachés de lectura versionadas. Se sube también si
                // la unidad falla: una subida «de más» solo provoca una recarga, nunca una lectura obsoleta.
                WorkspaceDataVersion.Bump();
            }
        }, ct);
    }

    /// <summary>Ejecuta una escritura sin resultado en un hilo de fondo.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="work">Unidad de trabajo; es responsable de llamar a <c>SaveChangesAsync</c>.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    public static Task WriteAsync(
        this IDbContextFactory<RackPulseDbContext> factory,
        Func<RackPulseDbContext, CancellationToken, Task> work,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(work);
        return factory.WriteAsync<bool>(async (db, token) =>
        {
            await work(db, token).ConfigureAwait(false);
            return true;
        }, ct);
    }
}
