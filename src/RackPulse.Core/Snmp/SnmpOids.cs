namespace RackPulse.Core.Snmp;

/// <summary>OIDs de las MIB estándar que usa la importación de topología (todas de solo lectura).</summary>
public static class SnmpOids
{
    /// <summary>sysDescr.0.</summary>
    public static readonly SnmpOid SysDescr = SnmpOid.Parse("1.3.6.1.2.1.1.1.0");

    /// <summary>sysObjectID.0.</summary>
    public static readonly SnmpOid SysObjectId = SnmpOid.Parse("1.3.6.1.2.1.1.2.0");

    /// <summary>sysName.0.</summary>
    public static readonly SnmpOid SysName = SnmpOid.Parse("1.3.6.1.2.1.1.5.0");

    /// <summary>ifDescr (columna por ifIndex).</summary>
    public static readonly SnmpOid IfDescr = SnmpOid.Parse("1.3.6.1.2.1.2.2.1.2");

    /// <summary>ifOperStatus.</summary>
    public static readonly SnmpOid IfOperStatus = SnmpOid.Parse("1.3.6.1.2.1.2.2.1.8");

    /// <summary>ifName.</summary>
    public static readonly SnmpOid IfName = SnmpOid.Parse("1.3.6.1.2.1.31.1.1.1.1");

    /// <summary>ifAlias.</summary>
    public static readonly SnmpOid IfAlias = SnmpOid.Parse("1.3.6.1.2.1.31.1.1.1.18");

    /// <summary>dot1dBasePortIfIndex (bridgePort → ifIndex).</summary>
    public static readonly SnmpOid Dot1dBasePortIfIndex = SnmpOid.Parse("1.3.6.1.2.1.17.1.4.1.2");

    /// <summary>lldpLocPortId (índice lldpLocPortNum).</summary>
    public static readonly SnmpOid LldpLocPortId = SnmpOid.Parse("1.0.8802.1.1.2.1.3.7.1.3");

    /// <summary>lldpLocPortDesc.</summary>
    public static readonly SnmpOid LldpLocPortDesc = SnmpOid.Parse("1.0.8802.1.1.2.1.3.7.1.4");

    /// <summary>lldpRemTable (entrada).</summary>
    public static readonly SnmpOid LldpRemTable = SnmpOid.Parse("1.0.8802.1.1.2.1.4.1.1");

    /// <summary>lldpRemChassisIdSubtype.</summary>
    public static readonly SnmpOid LldpRemChassisIdSubtype = LldpRemTable.Append(4);

    /// <summary>lldpRemChassisId.</summary>
    public static readonly SnmpOid LldpRemChassisId = LldpRemTable.Append(5);

    /// <summary>lldpRemPortIdSubtype.</summary>
    public static readonly SnmpOid LldpRemPortIdSubtype = LldpRemTable.Append(6);

    /// <summary>lldpRemPortId.</summary>
    public static readonly SnmpOid LldpRemPortId = LldpRemTable.Append(7);

    /// <summary>lldpRemPortDesc.</summary>
    public static readonly SnmpOid LldpRemPortDesc = LldpRemTable.Append(8);

    /// <summary>lldpRemSysName.</summary>
    public static readonly SnmpOid LldpRemSysName = LldpRemTable.Append(9);

    /// <summary>dot1qTpFdbPort (índice fdbId.mac[6]).</summary>
    public static readonly SnmpOid Dot1qTpFdbPort = SnmpOid.Parse("1.3.6.1.2.1.17.7.1.2.2.1.2");

    /// <summary>dot1qTpFdbStatus (4 = self/mgmt, se descarta).</summary>
    public static readonly SnmpOid Dot1qTpFdbStatus = SnmpOid.Parse("1.3.6.1.2.1.17.7.1.2.2.1.3");

    /// <summary>dot1dTpFdbPort (índice mac[6]); alternativa sin Q-BRIDGE.</summary>
    public static readonly SnmpOid Dot1dTpFdbPort = SnmpOid.Parse("1.3.6.1.2.1.17.4.3.1.2");

    /// <summary>dot1dTpFdbStatus (4 = self); alternativa sin Q-BRIDGE.</summary>
    public static readonly SnmpOid Dot1dTpFdbStatus = SnmpOid.Parse("1.3.6.1.2.1.17.4.3.1.3");

    /// <summary>dot1qPvid (índice bridgePort).</summary>
    public static readonly SnmpOid Dot1qPvid = SnmpOid.Parse("1.3.6.1.2.1.17.7.1.4.5.1.1");

    /// <summary>dot1qVlanCurrentEgressPorts.</summary>
    public static readonly SnmpOid Dot1qVlanCurrentEgressPorts = SnmpOid.Parse("1.3.6.1.2.1.17.7.1.4.2.1.4");

    /// <summary>dot1qVlanCurrentUntaggedPorts.</summary>
    public static readonly SnmpOid Dot1qVlanCurrentUntaggedPorts = SnmpOid.Parse("1.3.6.1.2.1.17.7.1.4.2.1.5");

    /// <summary>dot1qVlanStaticName.</summary>
    public static readonly SnmpOid Dot1qVlanStaticName = SnmpOid.Parse("1.3.6.1.2.1.17.7.1.4.3.1.1");

    /// <summary>Valor de <c>dot1qTpFdbStatus</c> que marca la MAC propia del conmutador (self).</summary>
    public const int FdbStatusSelf = 4;

    /// <summary>
    /// Interpreta un PortList (bitmap): el bit más significativo del primer octeto es el puerto 1.
    /// </summary>
    /// <param name="bitmap">Octetos del PortList.</param>
    /// <returns>Números de puerto (de puente) con el bit activo, en orden ascendente.</returns>
    public static IReadOnlyList<int> ParsePortList(ReadOnlySpan<byte> bitmap)
    {
        var ports = new List<int>();
        for (var i = 0; i < bitmap.Length; i++)
            for (var bit = 0; bit < 8; bit++)
                if ((bitmap[i] & (0x80 >> bit)) != 0) ports.Add(i * 8 + bit + 1);
        return ports;
    }
}
