using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Data.Commands;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Services;

/// <summary><see cref="IBillingService"/> sobre SQLite: planes, clientes, suscripciones 24x7 y facturas (sin pasarela ni tarjetas).</summary>
public sealed class SqliteBillingService : IBillingService
{
    private readonly IDbContextFactory<RackPulseDbContext> _factory;
    private readonly PermissionGate _gate;

    /// <summary>Crea el servicio.</summary>
    /// <param name="factory">Fábrica de contextos.</param>
    /// <param name="permissions">Permisos en cascada (P1 · ORC-210); nulo = sin restricciones.</param>
    /// <param name="session">Sesión actual.</param>
    public SqliteBillingService(IDbContextFactory<RackPulseDbContext> factory, IPermissionService? permissions = null, ICurrentUserService? session = null)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
        _gate = new PermissionGate(permissions, session);
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PlanDto>> GetPlansAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<PlanDto>>(async (db, token) =>
        {
            var plans = await db.Plans.OrderBy(p => p.SortOrder).ToListAsync(token).ConfigureAwait(false);
            return plans.Select(p => new PlanDto(p.Plan, p.Name, p.MonthlyPrice, p.SlaBadge, p.Features.ToArray())).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<SubscriptionDto>> GetSubscriptionsAsync(CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<SubscriptionDto>>(async (db, token) =>
        {
            var customers = await LoadCustomersAsync(db, null, token).ConfigureAwait(false);
            return customers.SelectMany(c => c.Subscriptions).ToArray();
        }, ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<CustomerDto>> GetCustomersAsync(CancellationToken ct = default)
        => _factory.ReadAsync((db, token) => LoadCustomersAsync(db, null, token), ct);

    /// <inheritdoc />
    public Task<CustomerDto?> GetCustomerAsync(CustomerId customerId, CancellationToken ct = default)
        => _factory.ReadAsync(async (db, token) =>
            (await LoadCustomersAsync(db, customerId.Value, token).ConfigureAwait(false)).FirstOrDefault(), ct);

    /// <inheritdoc />
    public Task<IReadOnlyList<InvoiceDto>> GetInvoicesAsync(CustomerId customerId, CancellationToken ct = default)
        => _factory.ReadAsync<IReadOnlyList<InvoiceDto>>(async (db, token) =>
        {
            var invoices = await db.Invoices.Where(i => i.CustomerId == customerId.Value).ToListAsync(token).ConfigureAwait(false);
            return invoices.OrderByDescending(i => i.IssuedOn).ThenByDescending(i => i.Number, StringComparer.Ordinal)
                .Select(i => new InvoiceDto(new InvoiceId(i.Id), new CustomerId(i.CustomerId), i.Number, i.IssuedOn, i.Amount, i.Status))
                .ToArray();
        }, ct);

    /// <inheritdoc />
    public async Task<CustomerDto> UpdateCustomerNotesAsync(CustomerId customerId, string specialCareNotes, string siteLocation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(specialCareNotes);
        ArgumentNullException.ThrowIfNull(siteLocation);
        await _gate.ThrowIfDeniedAsync(Permission.ManageBilling, "gestionar clientes y pagos", ct, ResourceScopeTarget.Organization).ConfigureAwait(false);
        await _factory.WriteAsync(async (db, token) =>
        {
            var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId.Value, token).ConfigureAwait(false)
                ?? throw new KeyNotFoundException("No existe el cliente.");
            customer.SpecialCareNotes = specialCareNotes;
            customer.SiteLocation = siteLocation;
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Billing,
                "Comentarios de trato especial y del local actualizados", customer.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        return await GetCustomerAsync(customerId, ct).ConfigureAwait(false) ?? throw new KeyNotFoundException("No existe el cliente.");
    }

    private static async Task<IReadOnlyList<CustomerDto>> LoadCustomersAsync(RackPulseDbContext db, Guid? only, CancellationToken ct)
    {
        var customersQuery = db.Customers.AsQueryable();
        var subscriptionsQuery = db.Subscriptions.AsQueryable();
        if (only is { } id)
        {
            customersQuery = customersQuery.Where(c => c.Id == id);
            subscriptionsQuery = subscriptionsQuery.Where(s => s.CustomerId == id);
        }
        var customers = await customersQuery.OrderBy(c => c.SortOrder).ToListAsync(ct).ConfigureAwait(false);
        var subscriptions = (await subscriptionsQuery.ToListAsync(ct).ConfigureAwait(false)).ToLookup(s => s.CustomerId);
        return customers.Select(c => new CustomerDto(
            new CustomerId(c.Id), c.Name, c.TaxIdMasked, c.Email, c.Phone, c.SiteLocation, c.SpecialCareNotes, c.ContactName,
            subscriptions[c.Id].OrderBy(s => s.Renews).ThenBy(s => s.Plan).Select(ToDto).ToArray())).ToArray();
    }

    private static SubscriptionDto ToDto(SubscriptionEntity s)
        => new(new SubscriptionId(s.Id), new CustomerId(s.CustomerId), s.Plan, s.Status, s.Renews, s.Support24x7Included);
}
