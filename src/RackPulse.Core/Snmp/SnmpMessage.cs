using System.Text;

namespace RackPulse.Core.Snmp;

/// <summary>Versión del protocolo (valor del campo <c>version</c> del mensaje).</summary>
public enum SnmpVersion
{
    /// <summary>SNMPv1.</summary>
    V1 = 0,

    /// <summary>SNMPv2c.</summary>
    V2c = 1,
}

/// <summary>Tipo de PDU (etiqueta BER de contexto).</summary>
public enum SnmpPduType : byte
{
    /// <summary>GetRequest.</summary>
    Get = 0xA0,

    /// <summary>GetNextRequest.</summary>
    GetNext = 0xA1,

    /// <summary>Response.</summary>
    Response = 0xA2,

    /// <summary>GetBulkRequest (solo v2c).</summary>
    GetBulk = 0xA5,
}

/// <summary>Tipo de un valor SNMP.</summary>
public enum SnmpValueKind
{
    /// <summary>INTEGER.</summary>
    Integer,

    /// <summary>OCTET STRING.</summary>
    OctetString,

    /// <summary>NULL.</summary>
    Null,

    /// <summary>OBJECT IDENTIFIER.</summary>
    ObjectId,

    /// <summary>IpAddress (4 bytes).</summary>
    IpAddress,

    /// <summary>Counter32.</summary>
    Counter32,

    /// <summary>Gauge32.</summary>
    Gauge32,

    /// <summary>TimeTicks.</summary>
    TimeTicks,

    /// <summary>noSuchObject (excepción v2c).</summary>
    NoSuchObject,

    /// <summary>noSuchInstance (excepción v2c).</summary>
    NoSuchInstance,

    /// <summary>endOfMibView (excepción v2c).</summary>
    EndOfMibView,

    /// <summary>Tipo no interpretado (se conserva el contenido crudo).</summary>
    Unknown,
}

/// <summary>Valor SNMP decodificado.</summary>
/// <param name="Kind">Tipo.</param>
/// <param name="Number">Valor numérico (INTEGER con signo; contadores sin signo).</param>
/// <param name="Bytes">Contenido de OCTET STRING, IpAddress o tipo desconocido.</param>
/// <param name="Oid">Valor de un OBJECT IDENTIFIER.</param>
public sealed record SnmpValue(SnmpValueKind Kind, long Number = 0, byte[]? Bytes = null, SnmpOid? Oid = null)
{
    /// <summary>Es una excepción de variable (noSuchObject/noSuchInstance/endOfMibView).</summary>
    public bool IsException => Kind is SnmpValueKind.NoSuchObject or SnmpValueKind.NoSuchInstance or SnmpValueKind.EndOfMibView;

    /// <summary>OCTET STRING como texto UTF-8 (sustituye los caracteres de control); vacío si no es cadena.</summary>
    /// <returns>Texto.</returns>
    public string AsText()
    {
        if (Kind == SnmpValueKind.OctetString && Bytes is { } b)
        {
            var s = Encoding.UTF8.GetString(b);
            return string.Create(s.Length, s, (span, src) =>
            {
                for (var i = 0; i < src.Length; i++) span[i] = char.IsControl(src[i]) ? ' ' : src[i];
            }).Trim();
        }
        return Kind is SnmpValueKind.Integer or SnmpValueKind.Counter32 or SnmpValueKind.Gauge32 or SnmpValueKind.TimeTicks
            ? Number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            : Kind == SnmpValueKind.ObjectId ? Oid!.ToString() : string.Empty;
    }

    /// <summary>OCTET STRING de 6 bytes como MAC «AA:BB:CC:DD:EE:FF», o nulo.</summary>
    /// <returns>MAC o nulo.</returns>
    public string? AsMac()
        => Kind == SnmpValueKind.OctetString && Bytes is { Length: 6 } b ? string.Join(':', b.Select(x => x.ToString("X2"))) : null;
}

/// <summary>Variable (OID + valor) de una PDU.</summary>
/// <param name="Oid">OID.</param>
/// <param name="Value">Valor.</param>
public sealed record SnmpVarbind(SnmpOid Oid, SnmpValue Value);

/// <summary>
/// Mensaje SNMP v1/v2c. Contiene la community: <see cref="ToString"/> la oculta y nunca se copia a mensajes de error.
/// </summary>
public sealed class SnmpMessage
{
    /// <summary>Versión.</summary>
    public SnmpVersion Version { get; init; }

    /// <summary>Community (bytes).</summary>
    public byte[] Community { get; init; } = Array.Empty<byte>();

    /// <summary>Tipo de PDU.</summary>
    public SnmpPduType PduType { get; init; }

    /// <summary>Identificador de la petición.</summary>
    public int RequestId { get; init; }

    /// <summary>error-status (o non-repeaters en GetBulk).</summary>
    public int ErrorStatus { get; init; }

    /// <summary>error-index (o max-repetitions en GetBulk).</summary>
    public int ErrorIndex { get; init; }

    /// <summary>Variables.</summary>
    public IReadOnlyList<SnmpVarbind> Varbinds { get; init; } = Array.Empty<SnmpVarbind>();

    /// <summary>Etiqueta BER de IpAddress.</summary>
    public const byte TagIpAddress = 0x40;

    /// <summary>Etiqueta BER de Counter32.</summary>
    public const byte TagCounter32 = 0x41;

    /// <summary>Etiqueta BER de Gauge32.</summary>
    public const byte TagGauge32 = 0x42;

    /// <summary>Etiqueta BER de TimeTicks.</summary>
    public const byte TagTimeTicks = 0x43;

    /// <summary>Codifica el mensaje.</summary>
    /// <returns>Bytes del datagrama.</returns>
    public byte[] Encode()
    {
        if (PduType == SnmpPduType.GetBulk && Version != SnmpVersion.V2c) throw new InvalidOperationException("GETBULK solo existe en SNMPv2c.");
        var w = new BerWriter();
        w.Begin();
        w.WriteInteger((int)Version);
        w.WriteOctetString(Community);
        w.Begin((byte)PduType);
        w.WriteInteger(RequestId);
        w.WriteInteger(ErrorStatus);
        w.WriteInteger(ErrorIndex);
        w.Begin();
        foreach (var vb in Varbinds)
        {
            w.Begin();
            w.WriteOid(vb.Oid);
            WriteValue(w, vb.Value);
            w.End();
        }
        w.End();
        w.End();
        w.End();
        return w.ToArray();
    }

    /// <summary>Decodifica un datagrama SNMP v1/v2c.</summary>
    /// <param name="data">Bytes.</param>
    /// <returns>Mensaje.</returns>
    /// <exception cref="SnmpProtocolException">El formato no es válido.</exception>
    public static SnmpMessage Decode(ReadOnlyMemory<byte> data)
    {
        var top = new BerReader(data).ReadConstructed();
        var ver = top.ReadInteger();
        if (ver is not (0 or 1)) throw new SnmpProtocolException("Versión SNMP no soportada.");
        var community = top.ReadOctetString();
        var (tag, content) = top.ReadTlv();
        if (tag is not ((byte)SnmpPduType.Get or (byte)SnmpPduType.GetNext or (byte)SnmpPduType.Response or (byte)SnmpPduType.GetBulk))
            throw new SnmpProtocolException("Tipo de PDU no soportado.");
        var pdu = new BerReader(content);
        var id = pdu.ReadInteger();
        var es = pdu.ReadInteger();
        var ei = pdu.ReadInteger();
        var list = pdu.ReadConstructed();
        var vbs = new List<SnmpVarbind>();
        while (list.HasData)
        {
            var vb = list.ReadConstructed();
            var oid = vb.ReadOid();
            vbs.Add(new SnmpVarbind(oid, ReadValue(vb)));
        }
        return new SnmpMessage
        {
            Version = (SnmpVersion)ver,
            Community = community,
            PduType = (SnmpPduType)tag,
            RequestId = checked((int)id),
            ErrorStatus = checked((int)es),
            ErrorIndex = checked((int)ei),
            Varbinds = vbs,
        };
    }

    /// <summary>Petición GET/GETNEXT con valores NULL.</summary>
    /// <param name="version">Versión.</param>
    /// <param name="community">Community.</param>
    /// <param name="type">Get o GetNext.</param>
    /// <param name="requestId">Identificador.</param>
    /// <param name="oids">OIDs.</param>
    /// <returns>Mensaje.</returns>
    public static SnmpMessage Request(SnmpVersion version, byte[] community, SnmpPduType type, int requestId, IEnumerable<SnmpOid> oids)
        => new()
        {
            Version = version, Community = community, PduType = type, RequestId = requestId,
            Varbinds = oids.Select(o => new SnmpVarbind(o, new SnmpValue(SnmpValueKind.Null))).ToArray(),
        };

    /// <summary>Petición GETBULK (v2c).</summary>
    /// <param name="community">Community.</param>
    /// <param name="requestId">Identificador.</param>
    /// <param name="nonRepeaters">Variables que no se repiten.</param>
    /// <param name="maxRepetitions">Repeticiones máximas.</param>
    /// <param name="oids">OIDs.</param>
    /// <returns>Mensaje.</returns>
    public static SnmpMessage BulkRequest(byte[] community, int requestId, int nonRepeaters, int maxRepetitions, IEnumerable<SnmpOid> oids)
        => new()
        {
            Version = SnmpVersion.V2c, Community = community, PduType = SnmpPduType.GetBulk, RequestId = requestId,
            ErrorStatus = nonRepeaters, ErrorIndex = maxRepetitions,
            Varbinds = oids.Select(o => new SnmpVarbind(o, new SnmpValue(SnmpValueKind.Null))).ToArray(),
        };

    /// <inheritdoc />
    public override string ToString() => $"SNMP {Version} {PduType} id={RequestId} community=[REDACTED] vars={Varbinds.Count}";

    private static void WriteValue(BerWriter w, SnmpValue v)
    {
        switch (v.Kind)
        {
            case SnmpValueKind.Integer: w.WriteInteger(v.Number); break;
            case SnmpValueKind.OctetString: w.WriteOctetString(v.Bytes ?? Array.Empty<byte>()); break;
            case SnmpValueKind.Null: w.WriteNull(); break;
            case SnmpValueKind.ObjectId: w.WriteOid(v.Oid!); break;
            case SnmpValueKind.IpAddress: w.WriteTlv(TagIpAddress, v.Bytes ?? new byte[4]); break;
            case SnmpValueKind.Counter32: w.WriteUnsigned((ulong)v.Number, TagCounter32); break;
            case SnmpValueKind.Gauge32: w.WriteUnsigned((ulong)v.Number, TagGauge32); break;
            case SnmpValueKind.TimeTicks: w.WriteUnsigned((ulong)v.Number, TagTimeTicks); break;
            case SnmpValueKind.NoSuchObject: w.WriteTlv(0x80, ReadOnlySpan<byte>.Empty); break;
            case SnmpValueKind.NoSuchInstance: w.WriteTlv(0x81, ReadOnlySpan<byte>.Empty); break;
            case SnmpValueKind.EndOfMibView: w.WriteTlv(0x82, ReadOnlySpan<byte>.Empty); break;
            default: throw new InvalidOperationException("Tipo de valor no codificable.");
        }
    }

    private static SnmpValue ReadValue(BerReader r)
    {
        var (tag, c) = r.ReadTlv();
        return tag switch
        {
            BerWriter.TagInteger => new SnmpValue(SnmpValueKind.Integer, BerReader.DecodeInteger(c.Span)),
            BerWriter.TagOctetString => new SnmpValue(SnmpValueKind.OctetString, Bytes: c.ToArray()),
            BerWriter.TagNull => new SnmpValue(SnmpValueKind.Null),
            BerWriter.TagObjectId => new SnmpValue(SnmpValueKind.ObjectId, Oid: BerReader.DecodeOid(c.Span)),
            TagIpAddress => new SnmpValue(SnmpValueKind.IpAddress, Bytes: c.ToArray()),
            TagCounter32 => new SnmpValue(SnmpValueKind.Counter32, checked((long)BerReader.DecodeUnsigned(c.Span))),
            TagGauge32 => new SnmpValue(SnmpValueKind.Gauge32, checked((long)BerReader.DecodeUnsigned(c.Span))),
            TagTimeTicks => new SnmpValue(SnmpValueKind.TimeTicks, checked((long)BerReader.DecodeUnsigned(c.Span))),
            0x80 => new SnmpValue(SnmpValueKind.NoSuchObject),
            0x81 => new SnmpValue(SnmpValueKind.NoSuchInstance),
            0x82 => new SnmpValue(SnmpValueKind.EndOfMibView),
            _ => new SnmpValue(SnmpValueKind.Unknown, Bytes: c.ToArray()),
        };
    }
}
