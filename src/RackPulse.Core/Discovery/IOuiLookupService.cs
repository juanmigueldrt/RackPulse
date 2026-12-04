namespace RackPulse.Core.Discovery;

/// <summary>Fabricante deducido de una MAC.</summary>
/// <param name="Vendor">Fabricante, o nulo si se desconoce.</param>
/// <param name="IsLocallyAdministered">Bit local (<c>0x02</c>) activo: MAC aleatoria o privada, sin fabricante fiable.</param>
public sealed record OuiInfo(string? Vendor, bool IsLocallyAdministered);

/// <summary>Búsqueda local de fabricante por prefijo OUI.</summary>
public interface IOuiLookupService
{
    /// <summary>Busca el fabricante de una MAC (acepta <c>:</c>, <c>-</c>, <c>.</c> o sin separadores).</summary>
    /// <param name="mac">MAC.</param>
    /// <returns>Información; fabricante nulo si se desconoce o la MAC es inválida.</returns>
    OuiInfo Lookup(string? mac);
}
