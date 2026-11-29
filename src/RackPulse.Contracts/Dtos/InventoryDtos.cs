namespace RackPulse.Contracts.Dtos;

/// <summary>Datos de inventario de un equipo montado (P1 · ORC-211).</summary>
/// <param name="Manufacturer">Fabricante («Ubiquiti», «Cisco»…); cadena vacía si se desconoce.</param>
/// <param name="SerialNumber">Número de serie, o nulo.</param>
/// <param name="PurchaseDate">Fecha de compra, o nulo.</param>
/// <param name="CommissionDate">Fecha de puesta en servicio, o nulo.</param>
public sealed record DeviceInventoryDto(
    string Manufacturer,
    string? SerialNumber = null,
    DateOnly? PurchaseDate = null,
    DateOnly? CommissionDate = null)
{
    /// <summary>Inventario vacío.</summary>
    public static DeviceInventoryDto Empty { get; } = new(string.Empty);
}
