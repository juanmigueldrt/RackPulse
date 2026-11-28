using RackPulse.Contracts;

namespace RackPulse.Data.Entities;

/// <summary>Plan de suscripción (clave = enum del plan).</summary>
public class PlanEntity
{
    /// <summary>Plan.</summary>
    public SubscriptionPlan Plan { get; set; }

    /// <summary>Nombre visible.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Precio mensual base (EUR).</summary>
    public decimal MonthlyPrice { get; set; }

    /// <summary>Distintivo de SLA.</summary>
    public string SlaBadge { get; set; } = string.Empty;

    /// <summary>Prestaciones (columna JSON).</summary>
    public List<string> Features { get; set; } = new();

    /// <summary>Orden de presentación.</summary>
    public int SortOrder { get; set; }
}

/// <summary>Cliente de facturación.</summary>
public class CustomerEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="CustomerId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Razón social.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>NIF/CIF enmascarado.</summary>
    public string TaxIdMasked { get; set; } = string.Empty;

    /// <summary>Correo.</summary>
    public string Email { get; set; } = string.Empty;

    /// <summary>Teléfono.</summary>
    public string Phone { get; set; } = string.Empty;

    /// <summary>Comentarios sobre el local.</summary>
    public string SiteLocation { get; set; } = string.Empty;

    /// <summary>Comentarios de trato especial (24x7).</summary>
    public string SpecialCareNotes { get; set; } = string.Empty;

    /// <summary>Persona de contacto.</summary>
    public string ContactName { get; set; } = string.Empty;

    /// <summary>Orden de presentación.</summary>
    public int SortOrder { get; set; }

    /// <summary>Suscripciones.</summary>
    public List<SubscriptionEntity> Subscriptions { get; set; } = new();

    /// <summary>Facturas.</summary>
    public List<InvoiceEntity> Invoices { get; set; } = new();
}

/// <summary>Suscripción de un cliente.</summary>
public class SubscriptionEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="SubscriptionId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Cliente.</summary>
    public Guid CustomerId { get; set; }

    /// <summary>Plan.</summary>
    public SubscriptionPlan Plan { get; set; }

    /// <summary>Estado.</summary>
    public SubscriptionStatus Status { get; set; }

    /// <summary>Renovación.</summary>
    public DateOnly Renews { get; set; }

    /// <summary>Incluye asistencia 24x7.</summary>
    public bool Support24x7Included { get; set; }

    /// <summary>Cliente.</summary>
    public CustomerEntity? Customer { get; set; }

    /// <summary>Datos del plan.</summary>
    public PlanEntity? PlanInfo { get; set; }
}

/// <summary>Factura.</summary>
public class InvoiceEntity
{
    /// <summary>Identificador (mismo GUID que <see cref="InvoiceId"/>).</summary>
    public Guid Id { get; set; }

    /// <summary>Cliente.</summary>
    public Guid CustomerId { get; set; }

    /// <summary>Número (único).</summary>
    public string Number { get; set; } = string.Empty;

    /// <summary>Emisión.</summary>
    public DateOnly IssuedOn { get; set; }

    /// <summary>Importe (EUR).</summary>
    public decimal Amount { get; set; }

    /// <summary>Estado legible (Pagada, Pendiente, Vencida).</summary>
    public string Status { get; set; } = string.Empty;

    /// <summary>Cliente.</summary>
    public CustomerEntity? Customer { get; set; }
}
