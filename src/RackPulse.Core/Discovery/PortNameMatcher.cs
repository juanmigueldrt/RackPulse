using System.Text.RegularExpressions;
using RackPulse.Contracts;

namespace RackPulse.Core.Discovery;

/// <summary>Puerto documentado visible para el mapeo SNMP.</summary>
/// <param name="PortId">Puerto.</param>
/// <param name="DeviceId">Equipo.</param>
/// <param name="Number">Número impreso.</param>
/// <param name="Label">Etiqueta, o nulo.</param>
/// <param name="IsFront">Cara frontal.</param>
/// <param name="VlanLabel">VLAN documentada, o nulo.</param>
public sealed record DocumentedPort(PortId PortId, DeviceId DeviceId, int Number, string? Label, bool IsFront, string? VlanLabel);

/// <summary>Resultado de casar un nombre de interfaz con un puerto documentado.</summary>
/// <param name="Port">Puerto, o nulo si no se identifica.</param>
/// <param name="Reason">Motivo cuando <see cref="Port"/> es nulo («puerto no identificado»).</param>
public sealed record PortMatch(DocumentedPort? Port, string? Reason)
{
    /// <summary>Se identificó el puerto.</summary>
    public bool IsResolved => Port is not null;
}

/// <summary>
/// Casa nombres de interfaz SNMP (<c>ifName</c>/<c>ifDescr</c>) con puertos documentados: primero por etiqueta normalizada,
/// después por el número final del nombre contra el número del puerto frontal. Nunca adivina: si hay ambigüedad o ningún
/// candidato, devuelve «puerto no identificado».
/// </summary>
public static partial class PortNameMatcher
{
    /// <summary>Texto del motivo cuando no se puede identificar el puerto.</summary>
    public const string Unidentified = "puerto no identificado";

    [GeneratedRegex(@"(\d+)\s*$")]
    private static partial Regex TrailingNumber();

    /// <summary>Normaliza: minúsculas y sin espacios ni separadores.</summary>
    /// <param name="name">Nombre.</param>
    /// <returns>Texto comparable.</returns>
    public static string Normalize(string? name)
        => new((name ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    /// <summary>Número final del nombre («Gi1/0/12» → 12), o nulo.</summary>
    /// <param name="name">Nombre.</param>
    /// <returns>Número o nulo.</returns>
    public static int? TrailingNumberOf(string? name)
        => name is not null && TrailingNumber().Match(name) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) ? n : null;

    /// <summary>Resuelve un puerto del equipo a partir de los nombres observados.</summary>
    /// <param name="devicePorts">Puertos documentados del equipo.</param>
    /// <param name="names">Nombres observados (ifName, ifDescr, ifAlias…), en orden de preferencia.</param>
    /// <returns>Coincidencia o «no identificado».</returns>
    public static PortMatch Match(IReadOnlyList<DocumentedPort> devicePorts, params string?[] names)
    {
        ArgumentNullException.ThrowIfNull(devicePorts);
        var candidates = names.Select(Normalize).Where(n => n.Length > 0).Distinct().ToList();
        if (candidates.Count == 0) return new PortMatch(null, Unidentified);

        var byLabel = devicePorts.Where(p => !string.IsNullOrWhiteSpace(p.Label) && candidates.Contains(Normalize(p.Label))).ToList();
        if (byLabel.Count == 1) return new PortMatch(byLabel[0], null);
        if (byLabel.Count > 1)
        {
            var front = byLabel.Where(p => p.IsFront).ToList();
            return front.Count == 1 ? new PortMatch(front[0], null) : new PortMatch(null, Unidentified);
        }

        foreach (var raw in names)
        {
            if (TrailingNumberOf(raw) is not { } number) continue;
            var byNumber = devicePorts.Where(p => p.IsFront && p.Number == number).ToList();
            if (byNumber.Count == 1) return new PortMatch(byNumber[0], null);
        }
        return new PortMatch(null, Unidentified);
    }
}
