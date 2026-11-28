using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Registro de actividad en memoria sobre <see cref="MockWorkspaceStore"/>.</summary>
public sealed class MockActivityLogService : IActivityLogService
{
    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockActivityLogService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task<PagedResult<ActivityEntryDto>> QueryAsync(ActivityFilterDto filter, int page = 1, int pageSize = 50, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 500);
        lock (_store.Gate)
        {
            IEnumerable<ActivityEntryDto> q = _store.Activity;
            if (filter.From is { } from) q = q.Where(e => e.At >= from);
            if (filter.To is { } to) q = q.Where(e => e.At <= to);
            if (filter.Severities is { Count: > 0 } sev) q = q.Where(e => sev.Contains(e.Severity));
            if (filter.Categories is { Count: > 0 } cat) q = q.Where(e => cat.Contains(e.Category));
            if (filter.UserId is { } user) q = q.Where(e => e.UserId == user);
            if (!string.IsNullOrWhiteSpace(filter.Text))
            {
                var text = filter.Text.Trim();
                q = q.Where(e => e.Message.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || e.UserName.Contains(text, StringComparison.OrdinalIgnoreCase)
                    || (e.Target?.Contains(text, StringComparison.OrdinalIgnoreCase) ?? false));
            }
            var all = q.OrderByDescending(e => e.At).ToArray();
            var items = all.Skip((page - 1) * pageSize).Take(pageSize).ToArray();
            return Task.FromResult(new PagedResult<ActivityEntryDto>(items, all.Length, page, pageSize));
        }
    }

    /// <inheritdoc />
    public Task<ActivityEntryDto> AppendAsync(ActivitySeverity severity, ActivityCategory category, string userName, string message, string? target = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(userName);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        lock (_store.Gate)
        {
            return Task.FromResult(_store.Log(severity, category, message, target, userName));
        }
    }
}
