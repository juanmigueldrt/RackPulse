using System.Text.Json;
using RackPulse.Contracts;
using RackPulse.Contracts.Discovery;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Validation;

namespace RackPulse.Core.Discovery;

/// <summary>Endpoint documentado conocido para el contraste.</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Name">Nombre.</param>
/// <param name="Ip">IP documentada.</param>
/// <param name="Mac">MAC documentada.</param>
public sealed record KnownEndpoint(Guid Id, string Name, string? Ip, string? Mac);

/// <summary>Propuesta calculada (sin identidad ni persistencia).</summary>
/// <param name="Kind">Tipo.</param>
/// <param name="Fingerprint">Clave de deduplicación.</param>
/// <param name="Ip">IP observada.</param>
/// <param name="Mac">MAC observada normalizada.</param>
/// <param name="Vendor">Fabricante.</param>
/// <param name="TargetEndpointId">Endpoint afectado, o nulo.</param>
/// <param name="PayloadJson">Datos extra (versionados en el propio JSON).</param>
/// <param name="Detail">Motivo.</param>
public sealed record PlannedProposal(
    DiscoveryProposalKind Kind,
    string Fingerprint,
    string Ip,
    string? Mac,
    string? Vendor,
    Guid? TargetEndpointId,
    string PayloadJson,
    string? Detail);

/// <summary>Datos que viajan en <see cref="PlannedProposal.PayloadJson"/>.</summary>
/// <param name="V">Versión del formato.</param>
/// <param name="SuggestedName">Nombre sugerido.</param>
/// <param name="CurrentIp">IP documentada al planificar.</param>
/// <param name="CurrentMac">MAC documentada al planificar.</param>
/// <param name="LocallyAdministered">MAC aleatoria o privada.</param>
public sealed record DiscoveryPayload(int V, string? SuggestedName, string? CurrentIp, string? CurrentMac, bool LocallyAdministered);

/// <summary>
/// Contraste puro entre lo observado y lo documentado (ORC-257). Reglas: hosts que no responden no generan propuesta;
/// IP+MAC iguales a un endpoint → nada; MAC conocida con IP distinta/vacía o IP conocida sin MAC → actualización;
/// IP o MAC en choque con otro registro → conflicto (solo revisión); desconocido → alta.
/// </summary>
public static class DiscoveryProposalPlanner
{
    /// <summary>Versión del formato de <see cref="DiscoveryPayload"/>.</summary>
    public const int PayloadVersion = 1;

    /// <summary>Calcula las propuestas de un barrido.</summary>
    /// <param name="results">Resultados de sondeo.</param>
    /// <param name="networkId">Red explorada, o nulo.</param>
    /// <param name="known">Endpoints documentados de la organización.</param>
    /// <param name="validator">Validador con la topología completa (para IP/MAC duplicadas).</param>
    /// <param name="oui">Búsqueda de fabricante.</param>
    /// <returns>Propuestas, sin duplicar fingerprint.</returns>
    public static IReadOnlyList<PlannedProposal> Plan(
        IEnumerable<HostProbeResult> results,
        Guid? networkId,
        IReadOnlyList<KnownEndpoint> known,
        TopologyValidator validator,
        IOuiLookupService oui)
    {
        ArgumentNullException.ThrowIfNull(results);
        ArgumentNullException.ThrowIfNull(known);
        ArgumentNullException.ThrowIfNull(validator);
        ArgumentNullException.ThrowIfNull(oui);

        var net = networkId?.ToString("N") ?? "-";
        var knownNorm = known.Select(k => (K: k, Ip: TopologyValidator.NormalizeIp(k.Ip), Mac: TopologyValidator.NormalizeMac(k.Mac))).ToList();
        var output = new Dictionary<string, PlannedProposal>(StringComparer.Ordinal);

        foreach (var r in results.Where(r => r.Responded).OrderBy(r => r.Ip.GetAddressBytes(), ByteComparer.Instance))
        {
            var ip = TopologyValidator.NormalizeIp(r.Ip.ToString())!;
            var mac = ValidMac(r.Mac);
            var info = oui.Lookup(mac);
            var vendor = info.Vendor;
            var key = mac ?? "ip:" + ip;
            PlannedProposal? p = null;

            if (mac is not null)
            {
                var byMac = knownNorm.FirstOrDefault(x => x.Mac == mac);
                var byIp = knownNorm.FirstOrDefault(x => x.Ip == ip);
                if (byMac.K is not null)
                {
                    if (byMac.Ip == ip) continue; // regla 2: ya documentado igual
                    p = byIp.K is not null && byIp.K.Id != byMac.K.Id
                        ? Conflict(net, key, ip, mac, vendor, byMac.K, byMac, info, $"La IP {ip} está documentada en '{byIp.K.Name}'.")
                        : Update(net, key, ip, mac, vendor, byMac.K, byMac, info, validator);
                }
                else if (byIp.K is not null)
                {
                    p = byIp.Mac is null
                        ? Update(net, key, ip, mac, vendor, byIp.K, byIp, info, validator)
                        : Conflict(net, key, ip, mac, vendor, byIp.K, byIp, info, $"La IP {ip} está documentada en '{byIp.K.Name}' con otra MAC ({byIp.Mac}).");
                }
                else
                {
                    p = New(net, key, ip, mac, vendor, info, validator);
                }
            }
            else
            {
                if (knownNorm.Any(x => x.Ip == ip)) continue; // documentado, sin MAC observada: nada que proponer
                p = New(net, key, ip, null, vendor, info, validator);
            }

            output.TryAdd(p.Fingerprint, p);
        }
        return output.Values.ToList();
    }

    /// <summary>Nombre sugerido para un alta: <c>{fabricante|Host}-{último octeto}</c>.</summary>
    /// <param name="vendor">Fabricante o nulo.</param>
    /// <param name="ip">IP.</param>
    /// <returns>Nombre.</returns>
    public static string SuggestName(string? vendor, string ip)
    {
        var last = ip.Contains('.') ? ip[(ip.LastIndexOf('.') + 1)..] : ip;
        var v = string.IsNullOrWhiteSpace(vendor) ? "Host" : vendor.Trim().Split(' ', '/', ',')[0];
        return $"{v}-{last}";
    }

    private static string? ValidMac(string? raw)
    {
        var mac = TopologyValidator.NormalizeMac(raw);
        return mac is { Length: 17 } && mac != "00:00:00:00:00:00" ? mac : null;
    }

    private static string Payload(string? name, string? curIp, string? curMac, OuiInfo info)
        => JsonSerializer.Serialize(new DiscoveryPayload(PayloadVersion, name, curIp, curMac, info.IsLocallyAdministered));

    private static PlannedProposal New(string net, string key, string ip, string? mac, string? vendor, OuiInfo info, TopologyValidator validator)
    {
        var name = SuggestName(vendor, ip);
        var errors = validator.ValidateEndpoint(new EndpointValidationRequest(null, name, ip, mac)).Errors
            .Where(e => e.Code is TopologyRuleCode.DuplicateIpAddress or TopologyRuleCode.DuplicateMacAddress).ToList();
        if (errors.Count > 0)
            return new PlannedProposal(DiscoveryProposalKind.AddressConflict, $"arp|{net}|{key}|{ip}|{(int)DiscoveryProposalKind.AddressConflict}",
                ip, mac, vendor, null, Payload(name, null, null, info), Trunc(errors[0].Message));
        return new PlannedProposal(DiscoveryProposalKind.NewEndpoint, $"arp|{net}|{key}|{(int)DiscoveryProposalKind.NewEndpoint}",
            ip, mac, vendor, null, Payload(name, null, null, info), null);
    }

    private static PlannedProposal Update(string net, string key, string ip, string mac, string? vendor, KnownEndpoint target,
        (KnownEndpoint K, string? Ip, string? Mac) norm, OuiInfo info, TopologyValidator validator)
    {
        var errors = validator.ValidateEndpoint(new EndpointValidationRequest(new EndpointId(target.Id), target.Name, ip, mac)).Errors
            .Where(e => e.Code is TopologyRuleCode.DuplicateIpAddress or TopologyRuleCode.DuplicateMacAddress).ToList();
        if (errors.Count > 0) return Conflict(net, key, ip, mac, vendor, target, norm, info, errors[0].Message);
        return new PlannedProposal(DiscoveryProposalKind.EndpointAddressUpdate, $"arp|{net}|{key}|{ip}|{(int)DiscoveryProposalKind.EndpointAddressUpdate}",
            ip, mac, vendor, target.Id, Payload(null, norm.Ip, norm.Mac, info), null);
    }

    private static PlannedProposal Conflict(string net, string key, string ip, string? mac, string? vendor, KnownEndpoint target,
        (KnownEndpoint K, string? Ip, string? Mac) norm, OuiInfo info, string detail)
        => new(DiscoveryProposalKind.AddressConflict, $"arp|{net}|{key}|{ip}|{(int)DiscoveryProposalKind.AddressConflict}",
            ip, mac, vendor, target.Id, Payload(null, norm.Ip, norm.Mac, info), Trunc(detail));

    private static string Trunc(string s) => s.Length <= 512 ? s : s[..512];

    private sealed class ByteComparer : IComparer<byte[]>
    {
        public static readonly ByteComparer Instance = new();
        public int Compare(byte[]? x, byte[]? y) => x.AsSpan().SequenceCompareTo(y);
    }
}
