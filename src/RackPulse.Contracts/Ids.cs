namespace RackPulse.Contracts;

/// <summary>Identificador de un rack.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct RackId(Guid Value);

/// <summary>Identificador de un equipo montado en un rack.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct DeviceId(Guid Value);

/// <summary>Identificador de un puerto de un equipo.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct PortId(Guid Value);

/// <summary>Identificador de una roseta (toma de pared).</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct OutletId(Guid Value);

/// <summary>Identificador de un equipo final (PC, punto de acceso, cámara, etc.).</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct EndpointId(Guid Value);

/// <summary>Identificador de un local (sede física).</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct SiteId(Guid Value);

/// <summary>Identificador de una planta de un local.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct FloorId(Guid Value);

/// <summary>Identificador de una habitación de una planta.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct RoomId(Guid Value);

/// <summary>Identificador de un tendido de cable UTP en el plano.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct CableRunId(Guid Value);

/// <summary>Identificador de una red LAN o VLAN.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct NetworkId(Guid Value);

/// <summary>Identificador de una red inalámbrica (SSID).</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct WlanId(Guid Value);

/// <summary>Identificador de una plantilla de la librería de dispositivos.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct DeviceTemplateId(Guid Value);

/// <summary>Identificador de un proyecto.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct ProjectId(Guid Value);

/// <summary>Identificador de un usuario.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct UserId(Guid Value);

/// <summary>Identificador de un rol de usuario.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct RoleId(Guid Value);

/// <summary>Identificador de una entrada del registro de actividad.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct ActivityEntryId(Guid Value);

/// <summary>Identificador de un cliente de facturación.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct CustomerId(Guid Value);

/// <summary>Identificador de una suscripción.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct SubscriptionId(Guid Value);

/// <summary>Identificador de una factura.</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct InvoiceId(Guid Value);

/// <summary>Identificador de una organización (tenant) (P3 · ORC-229).</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct OrganizationId(Guid Value);

/// <summary>Identificador de una invitación de usuario (P3 · ORC-225).</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct UserInvitationId(Guid Value);

/// <summary>Identificador de una regla del esquema de nombres (P3 · ORC-224).</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct NamingSchemeRuleId(Guid Value);

/// <summary>Identificador de una etiqueta (ORC-259).</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct TagId(Guid Value);

/// <summary>Identificador de un elemento de mobiliario o arquitectónico colocado en el plano de una planta (ORC-268).</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct FurnitureId(Guid Value);

/// <summary>Identificador de una pared del plano de una planta (editor de planos v2).</summary>
/// <param name="Value">Valor GUID del identificador.</param>
public readonly record struct FloorPlanWallId(Guid Value);
