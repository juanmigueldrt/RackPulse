using RackPulse.Contracts.Dtos;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Services;

/// <summary>Mapeo de los campos de inventario de un equipo (P1 · ORC-211).</summary>
internal static class DeviceInventory
{
    /// <summary>Entidad → DTO de inventario.</summary>
    /// <param name="d">Equipo.</param>
    /// <returns>El inventario.</returns>
    public static DeviceInventoryDto ToDto(DeviceEntity d)
        => new(d.Manufacturer ?? string.Empty, d.SerialNumber, d.PurchaseDate, d.CommissionDate);

    /// <summary>Copia el inventario a la entidad (recorta textos; vacío → nulo en el n.º de serie).</summary>
    /// <param name="d">Equipo.</param>
    /// <param name="inventory">Inventario.</param>
    public static void Apply(DeviceEntity d, DeviceInventoryDto inventory)
    {
        d.Manufacturer = inventory.Manufacturer?.Trim() ?? string.Empty;
        d.SerialNumber = string.IsNullOrWhiteSpace(inventory.SerialNumber) ? null : inventory.SerialNumber.Trim();
        d.PurchaseDate = inventory.PurchaseDate;
        d.CommissionDate = inventory.CommissionDate;
    }
}
