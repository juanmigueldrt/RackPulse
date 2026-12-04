namespace RackPulse.Core.Snmp;

/// <summary>Error de formato o de protocolo SNMP/BER (el mensaje nunca contiene la community).</summary>
public sealed class SnmpProtocolException : Exception
{
    /// <summary>Crea la excepción.</summary>
    /// <param name="message">Mensaje sin datos secretos.</param>
    public SnmpProtocolException(string message) : base(message) { }
}

/// <summary>Decodificador ASN.1 BER mínimo y estricto sobre un búfer en memoria.</summary>
public sealed class BerReader
{
    private readonly ReadOnlyMemory<byte> _data;
    private int _pos;

    /// <summary>Crea el lector.</summary>
    /// <param name="data">Datos.</param>
    public BerReader(ReadOnlyMemory<byte> data) => _data = data;

    /// <summary>Quedan bytes por leer.</summary>
    public bool HasData => _pos < _data.Length;

    /// <summary>Siguiente etiqueta sin consumirla.</summary>
    /// <returns>Etiqueta.</returns>
    public byte PeekTag()
        => HasData ? _data.Span[_pos] : throw new SnmpProtocolException("Fin de datos inesperado.");

    /// <summary>Lee el siguiente TLV y devuelve su etiqueta y contenido.</summary>
    /// <returns>Etiqueta y contenido.</returns>
    public (byte Tag, ReadOnlyMemory<byte> Content) ReadTlv()
    {
        var span = _data.Span;
        if (_pos + 2 > span.Length) throw new SnmpProtocolException("TLV truncado.");
        var tag = span[_pos++];
        if ((tag & 0x1F) == 0x1F) throw new SnmpProtocolException("Etiquetas de varios bytes no soportadas.");
        int len = span[_pos++];
        if ((len & 0x80) != 0)
        {
            var n = len & 0x7F;
            if (n == 0 || n > 3) throw new SnmpProtocolException("Longitud BER no soportada.");
            if (_pos + n > span.Length) throw new SnmpProtocolException("Longitud truncada.");
            len = 0;
            for (var i = 0; i < n; i++) len = (len << 8) | span[_pos++];
        }
        if (len < 0 || _pos + len > span.Length) throw new SnmpProtocolException("Contenido truncado.");
        var content = _data.Slice(_pos, len);
        _pos += len;
        return (tag, content);
    }

    /// <summary>Lee un tipo construido con la etiqueta esperada y devuelve un lector de su contenido.</summary>
    /// <param name="expectedTag">Etiqueta esperada.</param>
    /// <returns>Lector del contenido.</returns>
    public BerReader ReadConstructed(byte expectedTag = BerWriter.TagSequence)
    {
        var (tag, content) = ReadTlv();
        if (tag != expectedTag) throw new SnmpProtocolException($"Se esperaba la etiqueta 0x{expectedTag:X2} y llegó 0x{tag:X2}.");
        return new BerReader(content);
    }

    /// <summary>Lee un INTEGER con signo.</summary>
    /// <returns>Valor.</returns>
    public long ReadInteger()
    {
        var (tag, content) = ReadTlv();
        if (tag != BerWriter.TagInteger) throw new SnmpProtocolException("Se esperaba un INTEGER.");
        return DecodeInteger(content.Span);
    }

    /// <summary>Lee un OCTET STRING.</summary>
    /// <returns>Bytes.</returns>
    public byte[] ReadOctetString()
    {
        var (tag, content) = ReadTlv();
        if (tag != BerWriter.TagOctetString) throw new SnmpProtocolException("Se esperaba un OCTET STRING.");
        return content.ToArray();
    }

    /// <summary>Lee un OID.</summary>
    /// <returns>OID.</returns>
    public SnmpOid ReadOid()
    {
        var (tag, content) = ReadTlv();
        if (tag != BerWriter.TagObjectId) throw new SnmpProtocolException("Se esperaba un OBJECT IDENTIFIER.");
        return DecodeOid(content.Span);
    }

    /// <summary>Decodifica un INTEGER con signo (complemento a dos, hasta 8 bytes).</summary>
    /// <param name="c">Contenido.</param>
    /// <returns>Valor.</returns>
    public static long DecodeInteger(ReadOnlySpan<byte> c)
    {
        if (c.Length == 0 || c.Length > 8) throw new SnmpProtocolException("INTEGER con longitud no válida.");
        long v = (c[0] & 0x80) != 0 ? -1 : 0;
        foreach (var b in c) v = (v << 8) | b;
        return v;
    }

    /// <summary>Decodifica un entero sin signo (Counter32/Gauge32/TimeTicks…; admite 0 inicial).</summary>
    /// <param name="c">Contenido.</param>
    /// <returns>Valor.</returns>
    public static ulong DecodeUnsigned(ReadOnlySpan<byte> c)
    {
        if (c.Length == 0 || c.Length > 9 || (c.Length == 9 && c[0] != 0)) throw new SnmpProtocolException("Entero sin signo con longitud no válida.");
        ulong v = 0;
        foreach (var b in c) v = (v << 8) | b;
        return v;
    }

    /// <summary>Decodifica el contenido de un OID.</summary>
    /// <param name="c">Contenido.</param>
    /// <returns>OID.</returns>
    public static SnmpOid DecodeOid(ReadOnlySpan<byte> c)
    {
        if (c.Length == 0) throw new SnmpProtocolException("OID vacío.");
        var arcs = new List<uint>();
        ulong acc = 0;
        var first = true;
        foreach (var b in c)
        {
            acc = (acc << 7) | (uint)(b & 0x7F);
            if (acc > uint.MaxValue * 80UL) throw new SnmpProtocolException("Subidentificador demasiado grande.");
            if ((b & 0x80) != 0) continue;
            if (first)
            {
                var a = acc >= 80 ? 2UL : acc / 40;
                arcs.Add((uint)a);
                arcs.Add((uint)(acc - a * 40));
                first = false;
            }
            else
            {
                if (acc > uint.MaxValue) throw new SnmpProtocolException("Subidentificador demasiado grande.");
                arcs.Add((uint)acc);
            }
            acc = 0;
        }
        if (first || (c[^1] & 0x80) != 0) throw new SnmpProtocolException("OID truncado.");
        return new SnmpOid(arcs);
    }
}
