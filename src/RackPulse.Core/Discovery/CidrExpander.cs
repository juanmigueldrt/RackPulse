using System.Net;
using System.Net.Sockets;

namespace RackPulse.Core.Discovery;

/// <summary>Expansión de subredes IPv4 en CIDR a la lista de hosts sondeables.</summary>
public static class CidrExpander
{
    /// <summary>Expande un CIDR IPv4 sin red ni broadcast (salvo /31 y /32). Nunca recorta en silencio.</summary>
    /// <param name="cidr">CIDR, p. ej. <c>192.168.10.0/24</c>.</param>
    /// <param name="maxHosts">Máximo de hosts permitido.</param>
    /// <param name="hosts">Hosts, o vacío si falla.</param>
    /// <param name="error">Motivo si falla.</param>
    /// <returns>Verdadero si se expandió.</returns>
    public static bool TryExpand(string? cidr, int maxHosts, out IReadOnlyList<IPAddress> hosts, out string? error)
    {
        hosts = Array.Empty<IPAddress>();
        if (!TryParse(cidr, out var baseIp, out var prefix, out error)) return false;

        var size = 1L << (32 - prefix);
        var network = baseIp & Mask(prefix);
        long first = network, last = network + size - 1;
        if (prefix < 31) { first++; last--; }
        var count = last - first + 1;
        if (count > maxHosts)
        {
            error = $"La subred {cidr!.Trim()} tiene {count} hosts: supera el máximo de {maxHosts} por barrido.";
            return false;
        }

        var list = new List<IPAddress>((int)count);
        for (var v = first; v <= last; v++) list.Add(ToAddress((uint)v));
        hosts = list;
        return true;
    }

    /// <summary>Indica si una IP IPv4 pertenece al CIDR.</summary>
    /// <param name="cidr">CIDR.</param>
    /// <param name="ip">IP.</param>
    /// <returns>Verdadero si pertenece; falso si alguno no es IPv4 válido.</returns>
    public static bool Contains(string? cidr, string? ip)
    {
        if (!TryParse(cidr, out var baseIp, out var prefix, out _)) return false;
        if (!IPAddress.TryParse(ip?.Trim(), out var addr) || addr.AddressFamily != AddressFamily.InterNetwork) return false;
        var mask = Mask(prefix);
        return (ToUInt(addr) & mask) == (baseIp & mask);
    }

    private static bool TryParse(string? cidr, out uint baseIp, out int prefix, out string? error)
    {
        baseIp = 0; prefix = 0; error = null;
        var parts = (cidr ?? string.Empty).Trim().Split('/');
        if (parts.Length != 2
            || !IPAddress.TryParse(parts[0], out var addr) || addr.AddressFamily != AddressFamily.InterNetwork
            || !int.TryParse(parts[1], out prefix) || prefix is < 0 or > 32)
        {
            error = $"«{cidr}» no es una subred IPv4 válida (use CIDR, p. ej. 192.168.10.0/24).";
            return false;
        }
        baseIp = ToUInt(addr);
        return true;
    }

    private static uint Mask(int prefix) => prefix == 0 ? 0u : uint.MaxValue << (32 - prefix);

    private static uint ToUInt(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }

    private static IPAddress ToAddress(uint v) => new(new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v });
}
