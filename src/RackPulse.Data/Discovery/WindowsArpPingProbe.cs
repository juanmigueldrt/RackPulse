using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using RackPulse.Core.Discovery;

namespace RackPulse.Data.Discovery;

/// <summary>
/// Sondeo real: ICMP con <see cref="Ping"/> (BCL) y ARP con <c>iphlpapi!SendARP</c>. ARP solo resuelve hosts de la misma
/// L2 (subred de una interfaz local): fuera de ella no se intenta, para no confundir la MAC del router con la del host.
/// Se intenta también ARP en hosts que bloquean ICMP.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsArpPingProbe : IArpPingProbe
{
    private static readonly object CacheLock = new();
    private static (DateTime At, List<(uint Net, uint Mask)> Nets) _local = (DateTime.MinValue, new());

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern int SendARP(uint destIp, uint srcIp, byte[] macAddr, ref uint physAddrLen);

    /// <inheritdoc />
    public async Task<HostProbeResult> ProbeAsync(IPAddress ip, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(ip);
        if (!OperatingSystem.IsWindows() || ip.AddressFamily != AddressFamily.InterNetwork)
            return new HostProbeResult(ip, false, null);

        bool pingOk = false;
        TimeSpan? rtt = null;
        try
        {
            using var ping = new Ping();
            var reply = await ping.SendPingAsync(ip, (int)timeout.TotalMilliseconds).WaitAsync(ct).ConfigureAwait(false);
            if (reply.Status == IPStatus.Success)
            {
                pingOk = true;
                rtt = TimeSpan.FromMilliseconds(reply.RoundtripTime);
            }
        }
        catch (PingException) { /* sin respuesta */ }
        catch (SocketException) { }

        string? mac = null;
        if (IsOnLink(ip))
            mac = await Task.Run(() => ResolveMac(ip), ct).ConfigureAwait(false);
        return new HostProbeResult(ip, pingOk || mac is not null, mac, rtt);
    }

    private static string? ResolveMac(IPAddress ip)
    {
        var bytes = ip.GetAddressBytes();
        var dest = BitConverter.ToUInt32(bytes, 0); // SendARP espera la IP en orden de red
        var buffer = new byte[8];
        uint len = (uint)buffer.Length;
        if (SendARP(dest, 0, buffer, ref len) != 0 || len < 6) return null;
        if (buffer.Take(6).All(b => b == 0)) return null;
        return string.Join(':', buffer.Take(6).Select(b => b.ToString("X2")));
    }

    private static bool IsOnLink(IPAddress ip)
    {
        List<(uint Net, uint Mask)> nets;
        lock (CacheLock)
        {
            if (DateTime.UtcNow - _local.At > TimeSpan.FromSeconds(30))
            {
                var list = new List<(uint, uint)>();
                foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
                    foreach (var ua in nic.GetIPProperties().UnicastAddresses.Where(u => u.Address.AddressFamily == AddressFamily.InterNetwork))
                    {
                        var m = ToUInt(ua.IPv4Mask);
                        list.Add((ToUInt(ua.Address) & m, m));
                    }
                _local = (DateTime.UtcNow, list);
            }
            nets = _local.Nets;
        }
        var v = ToUInt(ip);
        return nets.Any(n => n.Mask != 0 && (v & n.Mask) == n.Net);
    }

    private static uint ToUInt(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return ((uint)b[0] << 24) | ((uint)b[1] << 16) | ((uint)b[2] << 8) | b[3];
    }
}

/// <summary>Sonda para plataformas sin ICMP/ARP de Windows: nunca encuentra nada.</summary>
public sealed class NullArpPingProbe : IArpPingProbe
{
    /// <inheritdoc />
    public Task<HostProbeResult> ProbeAsync(IPAddress ip, TimeSpan timeout, CancellationToken ct)
        => Task.FromResult(new HostProbeResult(ip, false, null));
}
