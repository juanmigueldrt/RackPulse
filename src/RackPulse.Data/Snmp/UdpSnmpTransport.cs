using System.Net;
using System.Net.Sockets;
using RackPulse.Core.Snmp;

namespace RackPulse.Data.Snmp;

/// <summary>Transporte SNMP real sobre UDP (un socket por petición, conectado al destino para ignorar otros emisores).</summary>
public sealed class UdpSnmpTransport : ISnmpTransport
{
    /// <inheritdoc />
    public async Task<ReadOnlyMemory<byte>> SendAsync(IPEndPoint endpoint, ReadOnlyMemory<byte> request, TimeSpan timeout, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        using var udp = new UdpClient(endpoint.AddressFamily);
        udp.Client.Connect(endpoint);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try
        {
            await udp.Client.SendAsync(request, SocketFlags.None, cts.Token).ConfigureAwait(false);
            var buffer = new byte[65_507];
            var n = await udp.Client.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, cts.Token).ConfigureAwait(false);
            return buffer.AsMemory(0, n).ToArray();
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException("Sin respuesta SNMP.");
        }
        catch (SocketException ex) when (ex.SocketErrorCode is SocketError.ConnectionReset or SocketError.TimedOut or SocketError.HostUnreachable or SocketError.NetworkUnreachable)
        {
            throw new TimeoutException("Sin respuesta SNMP.");
        }
    }
}
