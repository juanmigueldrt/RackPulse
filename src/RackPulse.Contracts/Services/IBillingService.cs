using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Pagos y suscripciones (maqueta, sin pasarela ni datos de tarjeta).</summary>
public interface IBillingService
{
    /// <summary>Obtiene los planes.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de planes.</returns>
    Task<IReadOnlyList<PlanDto>> GetPlansAsync(CancellationToken ct = default);

    /// <summary>Obtiene todas las suscripciones.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de suscripciones.</returns>
    Task<IReadOnlyList<SubscriptionDto>> GetSubscriptionsAsync(CancellationToken ct = default);

    /// <summary>Obtiene todos los clientes.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de clientes.</returns>
    Task<IReadOnlyList<CustomerDto>> GetCustomersAsync(CancellationToken ct = default);

    /// <summary>Obtiene la ficha de un cliente.</summary>
    /// <param name="customerId">Cliente.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El cliente, o nulo.</returns>
    Task<CustomerDto?> GetCustomerAsync(CustomerId customerId, CancellationToken ct = default);

    /// <summary>Obtiene las facturas de un cliente, de la más reciente a la más antigua.</summary>
    /// <param name="customerId">Cliente.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Lista de facturas.</returns>
    Task<IReadOnlyList<InvoiceDto>> GetInvoicesAsync(CustomerId customerId, CancellationToken ct = default);

    /// <summary>Actualiza los comentarios de trato especial y del local de un cliente.</summary>
    /// <param name="customerId">Cliente.</param>
    /// <param name="specialCareNotes">Comentarios de trato especial.</param>
    /// <param name="siteLocation">Comentarios sobre el local.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El cliente actualizado.</returns>
    Task<CustomerDto> UpdateCustomerNotesAsync(CustomerId customerId, string specialCareNotes, string siteLocation, CancellationToken ct = default);
}
