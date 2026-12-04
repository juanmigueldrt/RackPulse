using System.Text.RegularExpressions;
using RackPulse.Contracts;
using RackPulse.Contracts.Discovery;
using RackPulse.Core.Traceability;

namespace RackPulse.Core.Discovery;

/// <summary>
/// Motor de contraste puro (ORC-258): compara lo observado por SNMP/LLDP con lo documentado en el <see cref="GraphIndex"/>.
/// No escribe nada; devuelve discrepancias que la capa de datos convierte en propuestas revisables.
/// </summary>
public static partial class TopologyDiffEngine
{
    /// <summary>Máximo de MACs aprendidas para considerar un puerto «de acceso».</summary>
    public const int AccessPortMaxMacs = 2;

    [GeneratedRegex(@"\d+")]
    private static partial Regex Digits();

    /// <summary>Calcula las discrepancias.</summary>
    /// <param name="graph">Grafo documentado.</param>
    /// <param name="documented">Equipos, equipos finales y VLAN documentados.</param>
    /// <param name="observed">Observación SNMP.</param>
    /// <returns>Discrepancias deterministas y sin duplicar.</returns>
    public static IReadOnlyList<TopologyDiscrepancy> Diff(GraphIndex graph, DocumentedContext documented, ObservedTopology observed)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(documented);
        ArgumentNullException.ThrowIfNull(observed);
        var result = new Dictionary<string, TopologyDiscrepancy>(StringComparer.Ordinal);
        void Add(TopologyDiscrepancy d) => result.TryAdd(d.Fingerprint, d);

        var devices = documented.Devices.ToDictionary(d => d.Id);
        var queried = observed.Devices.Where(d => d.Queried).Select(d => d.DeviceId).ToHashSet();
        var observedDevices = observed.Devices.ToDictionary(d => d.DeviceId);

        PortMatch Resolve(DeviceId id, params string?[] names)
            => devices.TryGetValue(id, out var d) ? PortNameMatcher.Match(d.Ports, names) : new PortMatch(null, PortNameMatcher.Unidentified);

        DocumentedDevice? FindDevice(ObservedLink l)
        {
            foreach (var name in new[] { l.RemoteSysName, l.RemoteChassisId })
            {
                var n = ShortName(name);
                if (n.Length == 0) continue;
                var hits = documented.Devices.Where(d => ShortName(d.Name) == n && d.Id != l.DeviceId).ToList();
                if (hits.Count == 1) return hits[0];
            }
            return null;
        }

        // 1 y 2: vecinos LLDP.
        var linkTargets = new List<(ObservedLink Link, PortMatch Local, DocumentedDevice? Remote, PortMatch? RemotePort)>();
        foreach (var l in observed.Links.Where(l => queried.Contains(l.DeviceId)))
        {
            var local = Resolve(l.DeviceId, l.LocalIfName, l.LocalIfDescr);
            var remote = FindDevice(l);
            var remotePort = remote is null ? null : PortNameMatcher.Match(remote.Ports, l.RemotePortDesc, l.RemotePortId);
            linkTargets.Add((l, local, remote, remotePort));
            var localName = l.LocalIfName;
            var remoteName = l.RemoteSysName ?? l.RemoteChassisId ?? "?";

            if (remote is null)
            {
                Add(new TopologyDiscrepancy(DiscoveryProposalKind.UndocumentedNeighbor,
                    $"snmp|undoc|{l.DeviceId.Value:N}|{PortNameMatcher.Normalize(localName)}|{PortNameMatcher.Normalize(l.RemoteChassisId ?? l.RemoteSysName)}",
                    $"Vecino LLDP sin documentar «{remoteName}» en {localName}",
                    l.DeviceId, local.Port?.PortId, localName, null, null, l.RemotePortId ?? l.RemotePortDesc, remoteName));
                continue;
            }
            if (local.Port is null || remotePort?.Port is null) continue; // puerto no identificado: no se adivina

            var a = local.Port.PortId;
            var b = remotePort.Port.PortId;
            if (graph.AreConnected(TraceNodeKey.ForPort(a), TraceNodeKey.ForPort(b))) continue;
            var fp = $"snmp|link|{PairKey(a.Value, b.Value)}";
            var other = graph.GetIncidentEdges(TraceNodeKey.ForPort(a)).Count > 0 || graph.GetIncidentEdges(TraceNodeKey.ForPort(b)).Count > 0;
            Add(new TopologyDiscrepancy(other ? DiscoveryProposalKind.PortMismatch : DiscoveryProposalKind.NewLink, fp,
                other
                    ? $"{DeviceName(devices, l.DeviceId)} {localName} ↔ {remote.Name} {l.RemotePortId ?? l.RemotePortDesc}: el puerto ya tiene otra conexión documentada"
                    : $"Enlace observado {DeviceName(devices, l.DeviceId)} {localName} ↔ {remote.Name} {l.RemotePortId ?? l.RemotePortDesc} sin documentar",
                l.DeviceId, a, localName, remote.Id, b, l.RemotePortId ?? l.RemotePortDesc, remote.Name));
        }

        // 3: enlaces documentados entre equipos activos consultados que ninguno de los dos extremos ve.
        foreach (var dev in documented.Devices.Where(d => queried.Contains(d.Id) && d.Kind != DeviceKind.PatchPanel && observedDevices[d.Id].LldpNeighborCount > 0))
        {
            foreach (var port in dev.Ports.Where(p => p.IsFront))
            {
                var key = TraceNodeKey.ForPort(port.PortId);
                if (graph.GetIncidentEdges(key).Count == 0) continue;
                foreach (var peerKey in graph.GetConnectedComponent(key))
                {
                    if (peerKey == key || peerKey.Entity != TraceEntityKind.Port) continue;
                    if (!graph.TryGetPort(new PortId(peerKey.Id), out var peer)) continue;
                    if (peer.DeviceId == dev.Id || peer.IsPatchPanel || !queried.Contains(peer.DeviceId) || observedDevices[peer.DeviceId].LldpNeighborCount == 0) continue;
                    if (peer.DeviceId.Value.CompareTo(dev.Id.Value) < 0) continue; // cada par una sola vez
                    if (SeenBy(dev.Id, port.PortId, peer.DeviceId) || SeenBy(peer.DeviceId, peer.PortId, dev.Id)) continue;
                    Add(new TopologyDiscrepancy(DiscoveryProposalKind.DocumentedLinkNotObserved,
                        $"snmp|gone|{PairKey(port.PortId.Value, peer.PortId.Value)}",
                        $"Enlace documentado {dev.Name} #{port.Number} ↔ {peer.DeviceName} #{peer.PortNumber} no aparece en LLDP de ninguno de los dos equipos",
                        dev.Id, port.PortId, PortLabel(port), peer.DeviceId, peer.PortId, peer.Label ?? $"#{peer.PortNumber}", peer.DeviceName));
                }
            }
        }

        bool SeenBy(DeviceId from, PortId fromPort, DeviceId toDevice)
            => linkTargets.Any(t => t.Link.DeviceId == from && t.Remote?.Id == toDevice && t.Local.Port?.PortId == fromPort);

        // 4: VLAN de acceso.
        foreach (var v in observed.PortVlans.Where(v => queried.Contains(v.DeviceId)))
        {
            var m = Resolve(v.DeviceId, v.IfName, v.IfDescr);
            if (m.Port is not { } p) continue;
            var documentedTag = ExtractVlan(p.VlanLabel, documented.Vlans);
            if (documentedTag == v.Pvid) continue;
            Add(new TopologyDiscrepancy(DiscoveryProposalKind.VlanMismatch, $"snmp|vlan|{p.PortId.Value:N}",
                string.IsNullOrWhiteSpace(p.VlanLabel)
                    ? $"{DeviceName(devices, v.DeviceId)} {v.IfName}: VLAN sin documentar (observada {v.Pvid})"
                    : $"{DeviceName(devices, v.DeviceId)} {v.IfName}: VLAN documentada «{p.VlanLabel}», observada {v.Pvid}",
                v.DeviceId, p.PortId, v.IfName, ObservedVlan: v.Pvid, DocumentedVlan: string.IsNullOrWhiteSpace(p.VlanLabel) ? null : p.VlanLabel));
        }

        // 5: equipos finales localizados en puertos de acceso (≤ 2 MACs y sin vecino LLDP).
        var endpointsByMac = documented.Endpoints.Where(e => !string.IsNullOrEmpty(e.Mac)).GroupBy(e => e.Mac!, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var group in observed.Fdb.Where(f => queried.Contains(f.DeviceId)).GroupBy(f => (f.DeviceId, Key: PortNameMatcher.Normalize(f.IfName))))
        {
            var macs = group.Select(g => g.Mac).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (macs.Count > AccessPortMaxMacs) continue;
            var first = group.First();
            if (observed.Links.Any(l => l.DeviceId == group.Key.DeviceId && PortNameMatcher.Normalize(l.LocalIfName) == group.Key.Key)) continue;
            var m = Resolve(first.DeviceId, first.IfName, first.IfDescr);
            foreach (var mac in macs.Where(endpointsByMac.ContainsKey))
            {
                var ep = endpointsByMac[mac];
                Add(new TopologyDiscrepancy(DiscoveryProposalKind.EndpointLocated, $"snmp|ep|{ep.Id.Value:N}|{first.DeviceId.Value:N}|{group.Key.Key}",
                    $"{ep.Name} aprendido en {DeviceName(devices, first.DeviceId)} {first.IfName}",
                    first.DeviceId, m.Port?.PortId, first.IfName, EndpointId: ep.Id, Mac: mac));
            }
        }

        return result.Values.OrderBy(d => d.Kind).ThenBy(d => d.Fingerprint, StringComparer.Ordinal).ToList();
    }

    /// <summary>Número de VLAN de una etiqueta («VLAN 10», «10») o, si es un nombre, el de la red documentada con ese nombre.</summary>
    /// <param name="label">Etiqueta documentada.</param>
    /// <param name="vlans">VLAN documentadas.</param>
    /// <returns>Número, o nulo si no se puede deducir.</returns>
    public static int? ExtractVlan(string? label, IReadOnlyList<DocumentedVlan> vlans)
    {
        if (string.IsNullOrWhiteSpace(label)) return null;
        var byName = vlans.FirstOrDefault(v => string.Equals(v.Name.Trim(), label.Trim(), StringComparison.OrdinalIgnoreCase));
        if (byName is not null) return byName.Tag;
        var m = Digits().Match(label);
        return m.Success && int.TryParse(m.Value, out var n) ? n : null;
    }

    private static string ShortName(string? name)
    {
        var s = (name ?? string.Empty).Trim().ToLowerInvariant();
        var dot = s.IndexOf('.');
        return dot > 0 && !s.All(c => char.IsDigit(c) || c == '.' || c == ':') ? s[..dot] : s;
    }

    private static string PairKey(Guid a, Guid b) => a.CompareTo(b) <= 0 ? $"{a:N}-{b:N}" : $"{b:N}-{a:N}";

    private static string DeviceName(Dictionary<DeviceId, DocumentedDevice> devices, DeviceId id) => devices.TryGetValue(id, out var d) ? d.Name : "?";

    private static string PortLabel(DocumentedPort p) => string.IsNullOrWhiteSpace(p.Label) ? $"#{p.Number}" : p.Label!;
}
