using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Organizations;

namespace RackPulse.Data.Organizations;

/// <summary>
/// Organización activa de la sesión (P3 · ORC-229), singleton sobre <see cref="IOrganizationService"/>. Implementación
/// completa desde la Ola P3-0: las consultas org-scoped pueden leer <see cref="CurrentId"/> sin esperar a ORC-229.
/// </summary>
public sealed class ActiveOrganizationContext : IActiveOrganizationContext
{
    private readonly IOrganizationService _organizations;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private OrganizationDto? _current;

    /// <summary>Crea el contexto.</summary>
    /// <param name="organizations">Servicio de organizaciones.</param>
    public ActiveOrganizationContext(IOrganizationService organizations)
        => _organizations = organizations ?? throw new ArgumentNullException(nameof(organizations));

    /// <inheritdoc />
    public OrganizationId CurrentId => _current?.Id ?? OrganizationDefaults.DefaultOrganizationId;

    /// <inheritdoc />
    public OrganizationDto? Current => _current;

    /// <inheritdoc />
    public event EventHandler<ActiveOrganizationChangedEventArgs>? Changed;

    /// <inheritdoc />
    public async Task<OrganizationDto> InitializeAsync(CancellationToken ct = default)
    {
        if (_current is { } ready) return ready;
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_current is { } again) return again;
            var id = await _organizations.GetPersistedActiveOrganizationIdAsync(ct).ConfigureAwait(false);
            var org = await _organizations.GetOrganizationAsync(id, ct).ConfigureAwait(false)
                ?? await _organizations.GetDefaultOrganizationAsync(ct).ConfigureAwait(false);
            _current = org;
        }
        finally
        {
            _lock.Release();
        }
        Changed?.Invoke(this, new ActiveOrganizationChangedEventArgs(null, _current));
        return _current;
    }

    /// <inheritdoc />
    public async Task<CommandResult<OrganizationDto>> SwitchAsync(OrganizationId id, CancellationToken ct = default)
    {
        OrganizationDto? previous;
        OrganizationDto next;
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var org = await _organizations.GetOrganizationAsync(id, ct).ConfigureAwait(false);
            if (org is null) return CommandResult<OrganizationDto>.NotFound("No existe la organización.", id.Value);
            if (_current?.Id == org.Id)
            {
                _current = org;
                return CommandResult.Ok(org);
            }
            var saved = await _organizations.SetPersistedActiveOrganizationAsync(id, ct).ConfigureAwait(false);
            if (saved.Failed) return CommandResult<OrganizationDto>.FromFailure(saved);
            previous = _current;
            _current = next = org;
        }
        finally
        {
            _lock.Release();
        }
        Changed?.Invoke(this, new ActiveOrganizationChangedEventArgs(previous, next));
        return CommandResult.Ok(next);
    }
}
