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
