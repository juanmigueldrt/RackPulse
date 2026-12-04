namespace RackPulse.Core.Snmp;

/// <summary>Codificador ASN.1 BER mínimo y determinista (solo lo necesario para SNMP v1/v2c).</summary>
public sealed class BerWriter
{
    /// <summary>Etiqueta INTEGER.</summary>
    public const byte TagInteger = 0x02;

    /// <summary>Etiqueta OCTET STRING.</summary>
    public const byte TagOctetString = 0x04;

    /// <summary>Etiqueta NULL.</summary>
    public const byte TagNull = 0x05;

    /// <summary>Etiqueta OBJECT IDENTIFIER.</summary>
    public const byte TagObjectId = 0x06;

    /// <summary>Etiqueta SEQUENCE.</summary>
    public const byte TagSequence = 0x30;

    private readonly List<byte> _buf = new();
    private readonly Stack<(byte Tag, int Start)> _open = new();

    /// <summary>Escribe un INTEGER con signo en complemento a dos mínimo.</summary>
    /// <param name="value">Valor.</param>
    /// <param name="tag">Etiqueta (INTEGER, Counter32, Gauge32, TimeTicks…).</param>
    public void WriteInteger(long value, byte tag = TagInteger)
    {
        var bytes = new List<byte>();
        var v = value;
        do
        {
            bytes.Insert(0, (byte)(v & 0xFF));
            v >>= 8;
        }
        while (!((v == 0 && (bytes[0] & 0x80) == 0) || (v == -1 && (bytes[0] & 0x80) != 0)));
        WriteTlv(tag, bytes.ToArray());
    }

    /// <summary>Escribe un entero sin signo (Counter32/Gauge32/TimeTicks) con byte 0 inicial si hace falta.</summary>
    /// <param name="value">Valor.</param>
    /// <param name="tag">Etiqueta.</param>
    public void WriteUnsigned(ulong value, byte tag)
    {
        var bytes = new List<byte>();
        var v = value;
        do { bytes.Insert(0, (byte)(v & 0xFF)); v >>= 8; } while (v != 0);
        if ((bytes[0] & 0x80) != 0) bytes.Insert(0, 0);
        WriteTlv(tag, bytes.ToArray());
    }

    /// <summary>Escribe un OCTET STRING.</summary>
    /// <param name="value">Bytes.</param>
    public void WriteOctetString(ReadOnlySpan<byte> value) => WriteTlv(TagOctetString, value);

    /// <summary>Escribe NULL.</summary>
    public void WriteNull() => WriteTlv(TagNull, ReadOnlySpan<byte>.Empty);

    /// <summary>Escribe un OID (primer byte = 40·a + b, resto en base 128).</summary>
    /// <param name="oid">OID.</param>
    public void WriteOid(SnmpOid oid)
    {
        ArgumentNullException.ThrowIfNull(oid);
        var content = new List<byte>();
        AppendBase128(content, (ulong)oid.Arcs[0] * 40 + oid.Arcs[1]);
        for (var i = 2; i < oid.Arcs.Count; i++) AppendBase128(content, oid.Arcs[i]);
        WriteTlv(TagObjectId, content.ToArray());
    }

    /// <summary>Escribe un TLV con contenido ya codificado.</summary>
    /// <param name="tag">Etiqueta.</param>
    /// <param name="content">Contenido.</param>
    public void WriteTlv(byte tag, ReadOnlySpan<byte> content)
    {
        _buf.Add(tag);
        WriteLength(_buf, content.Length);
        _buf.AddRange(content.ToArray());
    }

    /// <summary>Abre un tipo construido (SEQUENCE, PDU…); cierre con <see cref="End"/>.</summary>
    /// <param name="tag">Etiqueta.</param>
    public void Begin(byte tag = TagSequence)
    {
        _open.Push((tag, _buf.Count));
    }

    /// <summary>Cierra el último tipo construido y antepone su cabecera con la longitud correcta.</summary>
    public void End()
    {
        var (tag, start) = _open.Pop();
        var content = _buf.GetRange(start, _buf.Count - start);
        _buf.RemoveRange(start, _buf.Count - start);
        _buf.Add(tag);
        WriteLength(_buf, content.Count);
        _buf.AddRange(content);
    }

    /// <summary>Bytes escritos (todos los tipos construidos deben estar cerrados).</summary>
    /// <returns>Matriz de bytes.</returns>
    public byte[] ToArray()
        => _open.Count == 0 ? _buf.ToArray() : throw new InvalidOperationException("Hay tipos construidos sin cerrar.");

    private static void WriteLength(List<byte> dst, int length)
    {
        if (length < 0x80) dst.Add((byte)length);
        else if (length <= 0xFF) { dst.Add(0x81); dst.Add((byte)length); }
        else if (length <= 0xFFFF) { dst.Add(0x82); dst.Add((byte)(length >> 8)); dst.Add((byte)length); }
        else { dst.Add(0x83); dst.Add((byte)(length >> 16)); dst.Add((byte)(length >> 8)); dst.Add((byte)length); }
    }

    private static void AppendBase128(List<byte> dst, ulong value)
    {
        var stack = new Stack<byte>();
        stack.Push((byte)(value & 0x7F));
        value >>= 7;
        while (value != 0) { stack.Push((byte)((value & 0x7F) | 0x80)); value >>= 7; }
        dst.AddRange(stack);
    }
}
