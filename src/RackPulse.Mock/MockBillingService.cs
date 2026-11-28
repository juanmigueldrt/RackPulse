using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Pagos y suscripciones en memoria (maqueta: sin pasarela ni datos de tarjeta).</summary>
public sealed class MockBillingService : IBillingService
{
    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockBillingService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task<IReadOnlyList<PlanDto>> GetPlansAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult<IReadOnlyList<PlanDto>>(_store.Plans.ToArray());
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<SubscriptionDto>> GetSubscriptionsAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult<IReadOnlyList<SubscriptionDto>>(_store.Customers.SelectMany(c => c.Subscriptions).ToArray());
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<CustomerDto>> GetCustomersAsync(CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult<IReadOnlyList<CustomerDto>>(_store.Customers.ToArray());
        }
    }

    /// <inheritdoc />
    public Task<CustomerDto?> GetCustomerAsync(CustomerId customerId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            return Task.FromResult(_store.Customers.FirstOrDefault(c => c.Id == customerId));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<InvoiceDto>> GetInvoicesAsync(CustomerId customerId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            IReadOnlyList<InvoiceDto> result = _store.Invoices.Where(i => i.CustomerId == customerId).OrderByDescending(i => i.IssuedOn).ToArray();
            return Task.FromResult(result);
        }
    }

    /// <inheritdoc />
    public Task<CustomerDto> UpdateCustomerNotesAsync(CustomerId customerId, string specialCareNotes, string siteLocation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(specialCareNotes);
        ArgumentNullException.ThrowIfNull(siteLocation);
        lock (_store.Gate)
        {
            var index = _store.Customers.FindIndex(c => c.Id == customerId);
            if (index < 0) throw new KeyNotFoundException("No existe el cliente.");
            var updated = _store.Customers[index] with { SpecialCareNotes = specialCareNotes, SiteLocation = siteLocation };
            _store.Customers[index] = updated;
            _store.Log(ActivitySeverity.Info, ActivityCategory.Billing, "Comentarios de trato especial y del local actualizados", updated.Name);
            return Task.FromResult(updated);
        }
    }
}
