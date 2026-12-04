using System.Net;
using System.Text;

namespace RackPulse.Core.Snmp;

/// <summary>Fallo de una consulta SNMP (sin datos secretos en el mensaje).</summary>
public sealed class SnmpRequestException : Exception
{
    /// <summary>Crea la excepción.</summary>
    /// <param name="message">Mensaje sin community.</param>
    /// <param name="inner">Causa, o nulo.</param>
    public SnmpRequestException(string message, Exception? inner = null) : base(message, inner) { }
}

/// <summary>
/// Sesión SNMP de solo lectura contra un dispositivo: codifica, envía con reintentos y valida la respuesta
/// (versión, community, tipo y <c>request-id</c>). La community no sale de este objeto (<see cref="ToString"/> la oculta).
/// </summary>
public sealed class SnmpClient
{
    private readonly ISnmpTransport _transport;
    private readonly IPEndPoint _endpoint;
    private readonly SnmpVersion _version;
    private readonly byte[] _community;
    private readonly TimeSpan _timeout;
    private readonly int _retries;
    private int _nextId;

    /// <summary>Crea la sesión.</summary>
    /// <param name="transport">Transporte.</param>
    /// <param name="endpoint">Destino.</param>
    /// <param name="version">Versión (v1 o v2c).</param>
    /// <param name="community">Community.</param>
    /// <param name="timeout">Espera por intento.</param>
    /// <param name="retries">Reintentos tras el primer intento.</param>
    /// <param name="initialRequestId">Primer <c>request-id</c> (determinista en las pruebas).</param>
    public SnmpClient(ISnmpTransport transport, IPEndPoint endpoint, SnmpVersion version, string community, TimeSpan timeout, int retries, int initialRequestId = 1)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _endpoint = endpoint ?? throw new ArgumentNullException(nameof(endpoint));
        _version = version;
        _community = Encoding.UTF8.GetBytes(community ?? string.Empty);
        _timeout = timeout;
        _retries = Math.Max(0, retries);
        _nextId = initialRequestId;
    }

    /// <summary>Versión de la sesión.</summary>
    public SnmpVersion Version => _version;

    /// <summary>GET de uno o varios OIDs.</summary>
    /// <param name="oids">OIDs.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Variables de la respuesta.</returns>
    public Task<IReadOnlyList<SnmpVarbind>> GetAsync(IReadOnlyList<SnmpOid> oids, CancellationToken ct)
        => ExchangeAsync(id => SnmpMessage.Request(_version, _community, SnmpPduType.Get, id, oids), ct);

    /// <summary>GETNEXT de un OID.</summary>
    /// <param name="oid">OID.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Variables de la respuesta (puede venir vacía en v1 al terminar la MIB).</returns>
    public Task<IReadOnlyList<SnmpVarbind>> GetNextAsync(SnmpOid oid, CancellationToken ct)
        => ExchangeAsync(id => SnmpMessage.Request(_version, _community, SnmpPduType.GetNext, id, new[] { oid }), ct);

    /// <summary>GETBULK de un OID (solo v2c).</summary>
    /// <param name="oid">OID.</param>
    /// <param name="maxRepetitions">Filas por respuesta.</param>
    /// <param name="ct">Cancelación.</param>
    /// <returns>Variables de la respuesta.</returns>
    public Task<IReadOnlyList<SnmpVarbind>> GetBulkAsync(SnmpOid oid, int maxRepetitions, CancellationToken ct)
        => _version == SnmpVersion.V2c
            ? ExchangeAsync(id => SnmpMessage.BulkRequest(_community, id, 0, maxRepetitions, new[] { oid }), ct)
            : throw new InvalidOperationException("GETBULK solo existe en SNMPv2c.");

    private async Task<IReadOnlyList<SnmpVarbind>> ExchangeAsync(Func<int, SnmpMessage> build, CancellationToken ct)
    {
        Exception? last = null;
        for (var attempt = 0; attempt <= _retries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            var id = Interlocked.Increment(ref _nextId) - 1;
            var request = build(id);
            try
            {
                var raw = await _transport.SendAsync(_endpoint, request.Encode(), _timeout, ct).ConfigureAwait(false);
                var response = SnmpMessage.Decode(raw);
                if (response.PduType != SnmpPduType.Response) throw new SnmpProtocolException("La respuesta no es una PDU Response.");
                if (response.Version != _version) throw new SnmpProtocolException("La versión de la respuesta no coincide.");
                if (response.RequestId != id) throw new SnmpProtocolException("El request-id de la respuesta no coincide.");
                if (!response.Community.AsSpan().SequenceEqual(_community)) throw new SnmpProtocolException("La community de la respuesta no coincide.");
                if (response.ErrorStatus == 2 && _version == SnmpVersion.V1) return Array.Empty<SnmpVarbind>(); // noSuchName: fin de MIB en v1
                if (response.ErrorStatus != 0) throw new SnmpRequestException($"El dispositivo respondió con error SNMP {response.ErrorStatus}.");
                return response.Varbinds;
            }
            catch (TimeoutException ex) { last = ex; }
            catch (SnmpProtocolException ex) { last = ex; }
        }
        throw new SnmpRequestException(last is TimeoutException ? "El dispositivo no respondió a tiempo." : "Respuesta SNMP no válida.", last);
    }

    /// <inheritdoc />
    public override string ToString() => $"SnmpClient {_endpoint} {_version} community=[REDACTED]";
}
