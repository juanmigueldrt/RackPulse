using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary><see cref="IActivityLogService"/> sobre SQLite (registro de auditoría persistente).</summary>
public sealed class SqliteActivityLogService : IActivityLogService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly ActivityRecorder _recorder;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="recorder">Registrador de actividad.</param>
    public SqliteActivityLogService(IDbContextFactory<RackPulseDbContext> factory, ActivityRecorder recorder)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _recorder = recorder ?? throw new ArgumentNullException(nameof(recorder));
    }

    /// <inheritdoc />
    public Task<PagedResult<ActivityEntryDto>> QueryAsync(ActivityFilterDto filter, int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        return _factory.ReadAsync(async (db, token) =>
        {
            // Fechas y usuario se filtran en SQL (At se guarda como INTEGER ordenable). Gravedad, categoría y texto
            // (insensible a mayúsculas y acentos españoles, que LIKE de SQLite no cubre) se filtran en memoria.
            var q = db.ActivityEntries.AsQueryable();
            if (filter.From is { } from) q = q.Where(e => e.At >= from);
            if (filter.To is { } to) q = q.Where(e => e.At <= to);
            if (filter.UserId is { } user) q = q.Where(e => e.UserId == user.Value);
            var rows = await q.OrderByDescending(e => e.At).ToListAsync(token).ConfigureAwait(false);

            IEnumerable<Entities.ActivityEntryEntity> filtered = rows;
            if (filter.Severities is { Count: > 0 } sev) filtered = filtered.Where(e => sev.Contains(e.Severity));
            if (filter.Categories is { Count: > 0 } cat) filtered = filtered.Where(e => cat.Contains(e.Category));
            if (!string.IsNullOrWhiteSpace(filter.Text))
            {
                var text = filter.Text.Trim();
                filtered = filtered.Where(e => e.Message.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || e.UserName.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || (e.Target?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false));
            }

            var all = filtered.ToArray();
            var items = all.Skip((page - 1) * pageSize).Take(pageSize).Select(ActivityRecorder.ToDto).ToArray();
            return new PagedResult<ActivityEntryDto>(items, all.Length, page, pageSize);
        }, ct);
    }

    /// <inheritdoc />
    public Task<ActivityEntryDto> AppendAsync(ActivitySeverity severity, ActivityCategory category, string userName, string message, string? target = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return _recorder.LogAsync(severity, category, message, target, userName, ct);
    }
}
