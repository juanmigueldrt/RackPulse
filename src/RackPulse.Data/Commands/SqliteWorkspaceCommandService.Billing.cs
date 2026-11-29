using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Data.Entities;
using RackPulse.Data.Services;

namespace RackPulse.Data.Commands;

/// <summary>Clientes, suscripciones y pagos de la asistencia 24x7.</summary>
public sealed partial class SqliteWorkspaceCommandService
{
    // =================================================================================================
    // Clientes
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<CustomerDto>> CreateCustomerAsync(CustomerDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveCustomerAsync(null, draft, ct);
    }

    /// <inheritdoc />
    public Task<CommandResult<CustomerDto>> UpdateCustomerAsync(CustomerId customerId, CustomerDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveCustomerAsync(customerId, draft, ct);
    }

    private Task<CommandResult<CustomerDto>> SaveCustomerAsync(CustomerId? customerId, CustomerDraft draft, CancellationToken ct)
        => CommandGuard.RunAsync(async () =>
        {
            if (await BillingGuardAsync<CustomerDto>(ct).ConfigureAwait(false) is { } denied)
                return denied;
            var name = CommandGuard.Clean(draft.Name);
            if (name is null) return CommandGuard.Required<CustomerDto>("El nombre del cliente");
            var email = CommandGuard.Clean(draft.Email);
            if (email is not null && !email.Contains('@', StringComparison.Ordinal)) return CommandGuard.Invalid<CustomerDto>("El correo del cliente no es válido.");

            var id = await _factory.WriteAsync(async (db, token) =>
            {
                CustomerEntity? customer = null;
                if (customerId is { } cid)
                {
                    customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == cid.Value, token).ConfigureAwait(false);
                    if (customer is null) return (Guid?)null;
                }
                var isNew = customer is null;
                if (customer is null)
                {
                    var order = await db.Customers.Select(c => (int?)c.SortOrder).MaxAsync(token).ConfigureAwait(false) ?? -1;
                    customer = new CustomerEntity { Id = Guid.NewGuid(), SortOrder = order + 1 };
                    db.Customers.Add(customer);
                }
                customer.Name = name;
                customer.TaxIdMasked = draft.TaxIdMasked?.Trim() ?? string.Empty;
                customer.Email = email ?? string.Empty;
                customer.Phone = draft.Phone?.Trim() ?? string.Empty;
                customer.SiteLocation = draft.SiteLocation?.Trim() ?? string.Empty;
                customer.SpecialCareNotes = draft.SpecialCareNotes?.Trim() ?? string.Empty;
                customer.ContactName = draft.ContactName?.Trim() ?? string.Empty;
                await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Billing, isNew ? "Cliente creado" : "Cliente editado", name, ct: token).ConfigureAwait(false);
                await db.SaveChangesAsync(token).ConfigureAwait(false);
                return (Guid?)customer.Id;
            }, ct).ConfigureAwait(false);
            if (id is null) return CommandResult<CustomerDto>.NotFound("El cliente no existe.", customerId?.Value);
            var dto = await _billing.GetCustomerAsync(new CustomerId(id.Value), ct).ConfigureAwait(false);
            return dto is null ? CommandResult<CustomerDto>.NotFound("El cliente no existe.", id) : CommandResult<CustomerDto>.Ok(dto);
        });

    /// <inheritdoc />
    public Task<CommandResult<CustomerDto>> UpdateCustomerNotesAsync(CustomerId customerId, string specialCareNotes, string siteLocation, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () => await BillingGuardAsync<CustomerDto>(ct).ConfigureAwait(false)
            ?? await CommandGuard.DelegateAsync(() => _billing.UpdateCustomerNotesAsync(customerId, specialCareNotes ?? string.Empty, siteLocation ?? string.Empty, ct)).ConfigureAwait(false));

    /// <inheritdoc />
    public Task<CommandResult> DeleteCustomerAsync(CustomerId customerId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () => await BillingGuardAsync(ct).ConfigureAwait(false) ?? await _factory.WriteAsync(async (db, token) =>
        {
            var customer = await db.Customers.FirstOrDefaultAsync(c => c.Id == customerId.Value, token).ConfigureAwait(false);
            if (customer is null) return CommandResult.NotFound("El cliente no existe.", customerId.Value);
            var active = await db.Subscriptions.CountAsync(s => s.CustomerId == customer.Id && (s.Status == SubscriptionStatus.Active || s.Status == SubscriptionStatus.PastDue), token).ConfigureAwait(false);
            db.Customers.Remove(customer); // suscripciones y facturas en cascada
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Billing,
                active == 0 ? "Cliente eliminado" : $"Cliente eliminado con {active} suscripción(es) vigente(s)", customer.Name, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult.Ok();
        }, ct));

    // =================================================================================================
    // Suscripciones
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<SubscriptionDto>> CreateSubscriptionAsync(SubscriptionDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveSubscriptionAsync(null, draft, ct);
    }

    /// <inheritdoc />
    public Task<CommandResult<SubscriptionDto>> UpdateSubscriptionAsync(SubscriptionId subscriptionId, SubscriptionDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        return SaveSubscriptionAsync(subscriptionId, draft, ct);
    }

    private Task<CommandResult<SubscriptionDto>> SaveSubscriptionAsync(SubscriptionId? subscriptionId, SubscriptionDraft draft, CancellationToken ct)
        => CommandGuard.RunAsync(async () => await BillingGuardAsync<SubscriptionDto>(ct).ConfigureAwait(false) ?? await _factory.WriteAsync(async (db, token) =>
        {
            var customerName = await db.Customers.Where(c => c.Id == draft.CustomerId.Value).Select(c => c.Name).FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (customerName is null) return CommandResult<SubscriptionDto>.NotFound("El cliente no existe.", draft.CustomerId.Value);
            var plan = await db.Plans.AsNoTracking().FirstOrDefaultAsync(p => p.Plan == draft.Plan, token).ConfigureAwait(false);
            if (plan is null) return CommandResult<SubscriptionDto>.NotFound($"El plan {draft.Plan} no está dado de alta.");

            SubscriptionEntity? sub = null;
            if (subscriptionId is { } sid)
            {
                sub = await db.Subscriptions.FirstOrDefaultAsync(s => s.Id == sid.Value, token).ConfigureAwait(false);
                if (sub is null) return CommandResult<SubscriptionDto>.NotFound("La suscripción no existe.", sid.Value);
            }
            var isNew = sub is null;
            var before = sub is null ? null : $"{sub.Plan}/{sub.Status}";
            if (sub is null)
            {
                sub = new SubscriptionEntity { Id = Guid.NewGuid() };
                db.Subscriptions.Add(sub);
            }
            sub.CustomerId = draft.CustomerId.Value;
            sub.Plan = draft.Plan;
            sub.Status = draft.Status;
            sub.Renews = draft.Renews;
            sub.Support24x7Included = draft.Support24x7Included || draft.Plan == SubscriptionPlan.Support24x7;
            await ActivityRecorder.Add(db,
                draft.Status is SubscriptionStatus.Cancelled or SubscriptionStatus.PastDue ? ActivitySeverity.Warning : ActivitySeverity.Info,
                ActivityCategory.Billing,
                isNew ? $"Suscripción {plan.Name} creada ({draft.Status}) · renueva {draft.Renews:dd/MM/yyyy}"
                      : $"Suscripción editada: {before} → {draft.Plan}/{draft.Status} · renueva {draft.Renews:dd/MM/yyyy}",
                customerName, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult<SubscriptionDto>.Ok(new SubscriptionDto(new SubscriptionId(sub.Id), new CustomerId(sub.CustomerId), sub.Plan, sub.Status, sub.Renews, sub.Support24x7Included));
        }, ct));

    /// <inheritdoc />
    public Task<CommandResult> DeleteSubscriptionAsync(SubscriptionId subscriptionId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () => await BillingGuardAsync(ct).ConfigureAwait(false) ?? await _factory.WriteAsync(async (db, token) =>
        {
            var sub = await db.Subscriptions.FirstOrDefaultAsync(s => s.Id == subscriptionId.Value, token).ConfigureAwait(false);
            if (sub is null) return CommandResult.NotFound("La suscripción no existe.", subscriptionId.Value);
            var customerName = await db.Customers.Where(c => c.Id == sub.CustomerId).Select(c => c.Name).FirstAsync(token).ConfigureAwait(false);
            db.Subscriptions.Remove(sub);
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Billing, $"Suscripción {sub.Plan} eliminada", customerName, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult.Ok();
        }, ct));

    // =================================================================================================
    // Facturas / pagos
    // =================================================================================================

    /// <inheritdoc />
    public Task<CommandResult<InvoiceDto>> CreateInvoiceAsync(InvoiceDraft draft, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(draft);
        if (draft.Amount < 0) return Task.FromResult(CommandGuard.Invalid<InvoiceDto>("El importe no puede ser negativo."));
        if (string.IsNullOrWhiteSpace(draft.Status)) return Task.FromResult(CommandGuard.Required<InvoiceDto>("El estado de la factura"));
        return CommandGuard.RunAsync(async () => await BillingGuardAsync<InvoiceDto>(ct).ConfigureAwait(false) ?? await _factory.WriteAsync(async (db, token) =>
        {
            var customerName = await db.Customers.Where(c => c.Id == draft.CustomerId.Value).Select(c => c.Name).FirstOrDefaultAsync(token).ConfigureAwait(false);
            if (customerName is null) return CommandResult<InvoiceDto>.NotFound("El cliente no existe.", draft.CustomerId.Value);

            var number = CommandGuard.Clean(draft.Number);
            if (number is null)
            {
                var prefix = $"F-{draft.IssuedOn.Year}-";
                var existing = await db.Invoices.Where(i => i.Number.StartsWith(prefix)).Select(i => i.Number).ToListAsync(token).ConfigureAwait(false);
                var next = existing.Select(n => int.TryParse(n.AsSpan(prefix.Length), out var k) ? k : 0).DefaultIfEmpty(0).Max() + 1;
                number = $"{prefix}{next:0000}";
            }
            else if (await db.Invoices.AnyAsync(i => i.Number == number, token).ConfigureAwait(false))
            {
                return CommandGuard.Conflict<InvoiceDto>($"Ya existe la factura {number}.");
            }

            var invoice = new InvoiceEntity
            {
                Id = Guid.NewGuid(),
                CustomerId = draft.CustomerId.Value,
                Number = number,
                IssuedOn = draft.IssuedOn,
                Amount = draft.Amount,
                Status = draft.Status.Trim(),
            };
            db.Invoices.Add(invoice);
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Billing,
                $"Factura {number} registrada · {draft.Amount:0.00} € · {invoice.Status}", customerName, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult<InvoiceDto>.Ok(ToDto(invoice));
        }, ct));
    }

    /// <inheritdoc />
    public Task<CommandResult<InvoiceDto>> UpdateInvoiceStatusAsync(InvoiceId invoiceId, string status, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(status)) return Task.FromResult(CommandGuard.Required<InvoiceDto>("El estado de la factura"));
        return CommandGuard.RunAsync(async () => await BillingGuardAsync<InvoiceDto>(ct).ConfigureAwait(false) ?? await _factory.WriteAsync(async (db, token) =>
        {
            var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Id == invoiceId.Value, token).ConfigureAwait(false);
            if (invoice is null) return CommandResult<InvoiceDto>.NotFound("La factura no existe.", invoiceId.Value);
            var customerName = await db.Customers.Where(c => c.Id == invoice.CustomerId).Select(c => c.Name).FirstAsync(token).ConfigureAwait(false);
            var before = invoice.Status;
            invoice.Status = status.Trim();
            await ActivityRecorder.Add(db, ActivitySeverity.Info, ActivityCategory.Billing,
                $"Factura {invoice.Number}: {before} → {invoice.Status}", customerName, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult<InvoiceDto>.Ok(ToDto(invoice));
        }, ct));
    }

    /// <inheritdoc />
    public Task<CommandResult> DeleteInvoiceAsync(InvoiceId invoiceId, CancellationToken ct = default)
        => CommandGuard.RunAsync(async () => await BillingGuardAsync(ct).ConfigureAwait(false) ?? await _factory.WriteAsync(async (db, token) =>
        {
            var invoice = await db.Invoices.FirstOrDefaultAsync(i => i.Id == invoiceId.Value, token).ConfigureAwait(false);
            if (invoice is null) return CommandResult.NotFound("La factura no existe.", invoiceId.Value);
            var customerName = await db.Customers.Where(c => c.Id == invoice.CustomerId).Select(c => c.Name).FirstAsync(token).ConfigureAwait(false);
            db.Invoices.Remove(invoice);
            await ActivityRecorder.Add(db, ActivitySeverity.Warning, ActivityCategory.Billing, $"Factura {invoice.Number} eliminada", customerName, ct: token).ConfigureAwait(false);
            await db.SaveChangesAsync(token).ConfigureAwait(false);
            return CommandResult.Ok();
        }, ct));

    /// <summary>Clientes, suscripciones y facturas: <see cref="Permission.ManageBilling"/> sobre la organización.</summary>
    private Task<CommandResult?> BillingGuardAsync(CancellationToken ct)
        => _gate.CheckAsync(Permission.ManageBilling, "gestionar clientes y pagos", ct, ResourceScopeTarget.Organization);

    private Task<CommandResult<T>?> BillingGuardAsync<T>(CancellationToken ct)
        => _gate.CheckAsync<T>(Permission.ManageBilling, "gestionar clientes y pagos", ct, ResourceScopeTarget.Organization);

    private static InvoiceDto ToDto(InvoiceEntity i)
        => new(new InvoiceId(i.Id), new CustomerId(i.CustomerId), i.Number, i.IssuedOn, i.Amount, i.Status);
}
