using System.Globalization;

namespace RackPulse.Core.Snmp;

/// <summary>Identificador de objeto (OID) inmutable con orden lexicográfico por subidentificador.</summary>
public sealed class SnmpOid : IComparable<SnmpOid>, IEquatable<SnmpOid>
{
    private readonly uint[] _arcs;

    /// <summary>Crea un OID a partir de sus subidentificadores (mínimo dos).</summary>
    /// <param name="arcs">Subidentificadores.</param>
    public SnmpOid(IEnumerable<uint> arcs)
    {
        ArgumentNullException.ThrowIfNull(arcs);
        _arcs = arcs.ToArray();
        if (_arcs.Length < 2) throw new ArgumentException("Un OID necesita al menos dos subidentificadores.", nameof(arcs));
    }

    /// <summary>Subidentificadores.</summary>
    public IReadOnlyList<uint> Arcs => _arcs;

    /// <summary>Número de subidentificadores.</summary>
    public int Length => _arcs.Length;

    /// <summary>Interpreta «1.3.6.1…» (admite punto inicial).</summary>
    /// <param name="text">Texto.</param>
    /// <returns>El OID.</returns>
    public static SnmpOid Parse(string text)
        => TryParse(text, out var oid) ? oid : throw new FormatException("OID no válido.");

    /// <summary>Intenta interpretar un OID en notación punteada.</summary>
    /// <param name="text">Texto.</param>
    /// <param name="oid">Resultado.</param>
    /// <returns>Verdadero si es válido.</returns>
    public static bool TryParse(string? text, out SnmpOid oid)
    {
        oid = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var parts = text.Trim().TrimStart('.').Split('.');
        var arcs = new uint[parts.Length];
        for (var i = 0; i < parts.Length; i++)
            if (!uint.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out arcs[i])) return false;
        if (arcs.Length < 2 || arcs[0] > 2 || (arcs[0] < 2 && arcs[1] > 39)) return false;
        oid = new SnmpOid(arcs);
        return true;
    }

    /// <summary>Indica si este OID cuelga de <paramref name="prefix"/> (o es igual).</summary>
    /// <param name="prefix">Prefijo.</param>
    /// <returns>Verdadero si lo empieza.</returns>
    public bool StartsWith(SnmpOid prefix)
    {
        ArgumentNullException.ThrowIfNull(prefix);
        if (prefix._arcs.Length > _arcs.Length) return false;
        for (var i = 0; i < prefix._arcs.Length; i++)
            if (_arcs[i] != prefix._arcs[i]) return false;
        return true;
    }

    /// <summary>Subidentificadores posteriores al prefijo (el índice de una fila).</summary>
    /// <param name="prefix">Prefijo que debe cumplir <see cref="StartsWith"/>.</param>
    /// <returns>Índice de fila.</returns>
    public uint[] IndexAfter(SnmpOid prefix)
        => StartsWith(prefix) ? _arcs[prefix._arcs.Length..] : throw new ArgumentException("El OID no cuelga del prefijo.", nameof(prefix));

    /// <summary>OID con subidentificadores añadidos.</summary>
    /// <param name="more">Subidentificadores.</param>
    /// <returns>Nuevo OID.</returns>
    public SnmpOid Append(params uint[] more) => new(_arcs.Concat(more));

    /// <inheritdoc />
    public int CompareTo(SnmpOid? other)
    {
        if (other is null) return 1;
        var n = Math.Min(_arcs.Length, other._arcs.Length);
        for (var i = 0; i < n; i++)
        {
            var c = _arcs[i].CompareTo(other._arcs[i]);
            if (c != 0) return c;
        }
        return _arcs.Length.CompareTo(other._arcs.Length);
    }

    /// <inheritdoc />
    public bool Equals(SnmpOid? other) => other is not null && CompareTo(other) == 0;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is SnmpOid o && Equals(o);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var h = new HashCode();
        foreach (var a in _arcs) h.Add(a);
        return h.ToHashCode();
    }

    /// <inheritdoc />
    public override string ToString() => string.Join('.', _arcs.Select(a => a.ToString(CultureInfo.InvariantCulture)));
}
