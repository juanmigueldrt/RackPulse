using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Commands;

/// <summary>
/// Recalcula <see cref="PortEntity.State"/> de los puertos afectados por un cambio de cableado, con las mismas reglas que la
/// semilla de la Fase 1 (<c>Phase1DemoDataset.ResolvePortStates</c>):
/// <list type="bullet">
/// <item>Equipo activo sin latiguillo → <see cref="PortLinkState.Free"/>; uplink a otro equipo → Up; parcheado a un panel →
/// Up si la cadena panel → roseta → equipo final está completa, si no Down.</item>
/// <item>Panel, cara frontal: sin latiguillo → Down si su gemelo trasero tiene roseta, Free si no; con latiguillo → Up si la
/// roseta tiene equipo final, si no Down.</item>
/// <item>Panel, cara trasera (regleta): Up si tiene roseta, Free si no.</item>
/// <item>Un cable <see cref="ConnectionStatus.Planned"/> o <see cref="ConnectionStatus.Faulty"/> nunca deja el puerto en Up (queda Down).</item>
/// <item>Los puertos <see cref="PortLinkState.Disabled"/> no se tocan.</item>
/// </list>
/// Solo se recorre la cadena física de los puertos y rosetas semilla (gemelo del panel, otro extremo del latiguillo,
/// roseta del cableado estructurado), así que no pisa estados editados a mano en el resto del rack.
/// </summary>
internal static class PortStateSynchronizer
{
    private const int MaxRounds = 8;

    /// <summary>Recalcula y marca como modificados (sin guardar) los puertos cuyo estado cambia.</summary>
    /// <param name="db">Contexto de la unidad de trabajo (ve los cambios ya guardados de la transacción).</param>
    /// <param name="seedPorts">Puertos tocados por el cambio.</param>
    /// <param name="seedOutlets">Rosetas tocadas por el cambio.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Número de puertos cuyo estado cambió.</returns>
    public static async Task<int> RecomputeAsync(RackPulseDbContext db, IEnumerable<Guid> seedPorts, IEnumerable<Guid> seedOutlets, CancellationToken ct)
    {
        var ports = new HashSet<Guid>(seedPorts.Where(p => p != Guid.Empty));
        var outlets = new HashSet<Guid>(seedOutlets.Where(o => o != Guid.Empty));
        if (ports.Count == 0 && outlets.Count == 0) return 0;

        var info = new Dictionary<Guid, PortRow>();
        var missing = new HashSet<Guid>();

        // 1) Cierre de la cadena física.
        for (var round = 0; round < MaxRounds; round++)
        {
            var before = ports.Count + outlets.Count;

            if (outlets.Count > 0)
            {
                var o = outlets.Select(x => (Guid?)x).ToList();
                var backPorts = await db.Connections.AsNoTracking()
                    .Where(c => c.Kind == ConnectionKind.StructuredCabling && o.Contains(c.ToOutletId) && c.FromPortId != null)
                    .Select(c => c.FromPortId!.Value)
                    .ToListAsync(ct).ConfigureAwait(false);
                ports.UnionWith(backPorts);
            }

            await LoadInfoAsync(db, ports, info, missing, ct).ConfigureAwait(false);
            ports.ExceptWith(missing);

            // Gemelos de panel (misma numeración, otra cara).
            var panelPorts = ports.Where(p => info.TryGetValue(p, out var r) && r.IsPanel).Select(p => info[p]).ToList();
            if (panelPorts.Count > 0)
            {
                var devices = panelPorts.Select(r => r.DeviceId).Distinct().ToList();
                var numbers = panelPorts.Select(r => r.Number).Distinct().ToList();
                var wanted = panelPorts.Select(r => (r.DeviceId, r.Number)).ToHashSet();
                var twins = await db.Ports.AsNoTracking()
                    .Where(p => devices.Contains(p.DeviceId) && numbers.Contains(p.Number))
                    .Select(p => new PortRow(p.Id, p.DeviceId, p.Face, p.Number, true))
                    .ToListAsync(ct).ConfigureAwait(false);
                foreach (var t in twins.Where(t => wanted.Contains((t.DeviceId, t.Number))))
                {
                    info[t.Id] = t;
                    ports.Add(t.Id);
                }
            }

            // Otro extremo de los latiguillos y rosetas de la regleta.
            var pl = ports.Select(x => (Guid?)x).ToList();
            var touching = await db.Connections.AsNoTracking()
                .Where(c => pl.Contains(c.FromPortId) || pl.Contains(c.ToPortId))
                .Select(c => new { c.Kind, c.FromPortId, c.ToPortId, c.ToOutletId })
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var c in touching)
            {
                if (c.Kind == ConnectionKind.PatchCable)
                {
                    if (c.FromPortId is { } f) ports.Add(f);
                    if (c.ToPortId is { } t) ports.Add(t);
                }
                else if (c.Kind == ConnectionKind.StructuredCabling && c.ToOutletId is { } o)
                {
                    outlets.Add(o);
                }
            }

            await LoadInfoAsync(db, ports, info, missing, ct).ConfigureAwait(false);
            ports.ExceptWith(missing);
            if (ports.Count + outlets.Count == before) break;
        }

        if (ports.Count == 0) return 0;

        // 2) Estado del cableado alrededor del cierre.
        var portList = ports.Select(x => (Guid?)x).ToList();
        var links = await db.Connections.AsNoTracking()
            .Where(c => portList.Contains(c.FromPortId) || portList.Contains(c.ToPortId))
            .Select(c => new { c.Kind, c.FromPortId, c.ToPortId, c.ToOutletId, c.Status })
            .ToListAsync(ct).ConfigureAwait(false);
        var patch = new Dictionary<Guid, (Guid Partner, ConnectionStatus Status)>();
        var structured = new Dictionary<Guid, (Guid Outlet, ConnectionStatus Status)>();
        foreach (var c in links)
        {
            if (c.Kind == ConnectionKind.PatchCable && c.FromPortId is { } f && c.ToPortId is { } t)
            {
                patch[f] = (t, c.Status);
                patch[t] = (f, c.Status);
            }
            else if (c.Kind == ConnectionKind.StructuredCabling && c.FromPortId is { } p && c.ToOutletId is { } o)
            {
                structured[p] = (o, c.Status);
                outlets.Add(o);
            }
        }
        var outletList = outlets.Select(x => (Guid?)x).ToList();
        var drops = (await db.Connections.AsNoTracking()
                .Where(c => c.Kind == ConnectionKind.UserDrop && outletList.Contains(c.FromOutletId) && c.ToEndpointId != null)
                .Select(c => new { Outlet = c.FromOutletId!.Value, c.Status })
                .ToListAsync(ct).ConfigureAwait(false))
            .ToDictionary(d => d.Outlet, d => d.Status);

        PortRow? Twin(PortRow p, RackFace face)
            => info.Values.FirstOrDefault(r => r.DeviceId == p.DeviceId && r.Number == p.Number && r.Face == face);

        (Guid Outlet, ConnectionStatus Status)? OutletOfPanel(PortRow panelPort)
        {
            var back = panelPort.Face == RackFace.Back ? panelPort : Twin(panelPort, RackFace.Back);
            if (back is not null && structured.TryGetValue(back.Id, out var s)) return s;
            return structured.TryGetValue(panelPort.Id, out var own) ? own : null;
        }

        bool ChainComplete((Guid Outlet, ConnectionStatus Status)? outlet)
            => outlet is { } o && o.Status == ConnectionStatus.Active && drops.TryGetValue(o.Outlet, out var d) && d == ConnectionStatus.Active;

        static PortLinkState Cap(ConnectionStatus status) => status == ConnectionStatus.Active ? PortLinkState.Up : PortLinkState.Down;

        PortLinkState Compute(PortRow p)
        {
            if (p.IsPanel)
            {
                var hasFront = p.Face == RackFace.Front || Twin(p, RackFace.Front) is not null;
                if (p.Face == RackFace.Back && hasFront)
                {
                    // Regleta punch-down.
                    return structured.TryGetValue(p.Id, out var s) ? Cap(s.Status) : PortLinkState.Free;
                }
                var outlet = OutletOfPanel(p);
                if (!patch.TryGetValue(p.Id, out var pc)) return outlet is null ? PortLinkState.Free : PortLinkState.Down;
                return ChainComplete(outlet) ? Cap(pc.Status) : PortLinkState.Down;
            }

            if (structured.TryGetValue(p.Id, out var direct))
            {
                // Equipo activo cableado directamente a una roseta (poco habitual, pero admitido por el modelo).
                return ChainComplete(direct) ? PortLinkState.Up : PortLinkState.Down;
            }
            if (!patch.TryGetValue(p.Id, out var cord)) return PortLinkState.Free;
            if (!info.TryGetValue(cord.Partner, out var partner) || !partner.IsPanel) return Cap(cord.Status);
            return ChainComplete(OutletOfPanel(partner)) ? Cap(cord.Status) : PortLinkState.Down;
        }

        // 3) Aplicar.
        var ids = ports.ToList();
        var tracked = await db.Ports.Where(p => ids.Contains(p.Id)).ToListAsync(ct).ConfigureAwait(false);
        var changed = 0;
        foreach (var port in tracked)
        {
            if (port.State == PortLinkState.Disabled || !info.TryGetValue(port.Id, out var row)) continue;
            var state = Compute(row);
            if (port.State == state) continue;
            port.State = state;
            changed++;
        }
        return changed;
    }

    private static async Task LoadInfoAsync(RackPulseDbContext db, HashSet<Guid> ports, Dictionary<Guid, PortRow> info, HashSet<Guid> missing, CancellationToken ct)
    {
        var unknown = ports.Where(p => !info.ContainsKey(p) && !missing.Contains(p)).ToList();
        if (unknown.Count == 0) return;
        var rows = await db.Ports.AsNoTracking()
            .Where(p => unknown.Contains(p.Id))
            .Select(p => new PortRow(p.Id, p.DeviceId, p.Face, p.Number, p.Device!.Kind == DeviceKind.PatchPanel))
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var r in rows) info[r.Id] = r;
        foreach (var u in unknown.Where(u => !info.ContainsKey(u))) missing.Add(u);
    }

    private sealed record PortRow(Guid Id, Guid DeviceId, RackFace Face, int Number, bool IsPanel);
}
