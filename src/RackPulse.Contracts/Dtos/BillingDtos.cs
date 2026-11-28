namespace RackPulse.Contracts.Dtos;

/// <summary>Plan de suscripción.</summary>
/// <param name="Plan">Plan.</param>
/// <param name="Name">Nombre visible.</param>
/// <param name="MonthlyPrice">Precio mensual base en euros.</param>
/// <param name="SlaBadge">Texto del distintivo de SLA.</param>
/// <param name="Features">Prestaciones.</param>
public sealed record PlanDto(
    SubscriptionPlan Plan,
    string Name,
    decimal MonthlyPrice,
    string SlaBadge,
    IReadOnlyList<string> Features);

/// <summary>Suscripción de un cliente.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="CustomerId">Cliente.</param>
/// <param name="Plan">Plan.</param>
/// <param name="Status">Estado.</param>
/// <param name="Renews">Fecha de renovación.</param>
/// <param name="Support24x7Included">Indica si incluye asistencia 24x7.</param>
public sealed record SubscriptionDto(
    SubscriptionId Id,
    CustomerId CustomerId,
    SubscriptionPlan Plan,
    SubscriptionStatus Status,
    DateOnly Renews,
    bool Support24x7Included);

/// <summary>Ficha de cliente (datos ficticios).</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Name">Razón social.</param>
/// <param name="TaxIdMasked">NIF/CIF enmascarado.</param>
/// <param name="Email">Correo de contacto.</param>
/// <param name="Phone">Teléfono de contacto.</param>
/// <param name="SiteLocation">Comentarios sobre el local del cliente.</param>
/// <param name="SpecialCareNotes">Comentarios de trato especial.</param>
/// <param name="ContactName">Persona de contacto.</param>
/// <param name="Subscriptions">Suscripciones.</param>
public sealed record CustomerDto(
    CustomerId Id,
    string Name,
    string TaxIdMasked,
    string Email,
    string Phone,
    string SiteLocation,
    string SpecialCareNotes,
    string ContactName,
    IReadOnlyList<SubscriptionDto> Subscriptions);

/// <summary>Factura ficticia.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="CustomerId">Cliente.</param>
/// <param name="Number">Número de factura.</param>
/// <param name="IssuedOn">Fecha de emisión.</param>
/// <param name="Amount">Importe en euros.</param>
/// <param name="Status">Estado legible (Pagada, Pendiente, Vencida).</param>
public sealed record InvoiceDto(
    InvoiceId Id,
    CustomerId CustomerId,
    string Number,
    DateOnly IssuedOn,
    decimal Amount,
    string Status);
