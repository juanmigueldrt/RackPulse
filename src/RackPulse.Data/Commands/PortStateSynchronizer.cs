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
/// <item>Precedencia (ORC-271): algún cable <see cref="ConnectionStatus.Faulty"/> → Faulty; si no, algún cable
/// <see cref="ConnectionStatus.Planned"/> → Planned; si no, cadena incompleta → Down («Incompleto»); si no, Up. Es estado
/// documentado, no telemetría.</item>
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
        var (ports, states) = await ComputeAsync(db, seedPorts, seedOutlets, ct).ConfigureAwait(false);
        return ports.Count == 0 ? 0 : await ApplyStatesAsync(db, ports, states, ct).ConfigureAwait(false);
    }

    /// <summary>Cierra la cadena física y calcula los estados sin aplicarlos (los puertos Disabled los filtra quien aplica).</summary>
    internal static async Task<(HashSet<Guid> Ports, Dictionary<Guid, PortLinkState> States)> ComputeAsync(
        RackPulseDbContext db, IEnumerable<Guid> seedPorts, IEnumerable<Guid> seedOutlets, CancellationToken ct)
    {
        var ports = new HashSet<Guid>(seedPorts.Where(p => p != Guid.Empty));
        var outlets = new HashSet<Guid>(seedOutlets.Where(o => o != Guid.Empty));
        if (ports.Count == 0 && outlets.Count == 0) return (ports, new Dictionary<Guid, PortLinkState>());

        // 1) Cierre de la cadena física.
        var info = await CloseChainAsync(db, ports, outlets, ct).ConfigureAwait(false);
        if (ports.Count == 0) return (ports, new Dictionary<Guid, PortLinkState>());

        // 2) Estado del cableado alrededor del cierre.
        var cabling = await LoadCablingAsync(db, ports, outlets, ct).ConfigureAwait(false);

        // 3) Calcular (puro).
        return (ports, ComputeStates(info, cabling));
    }

    /// <summary>
    /// Amplía <paramref name="ports"/> y <paramref name="outlets"/> con la cadena física (gemelos de panel, otro extremo del
    /// latiguillo, rosetas y regleta del cableado estructurado) en como mucho <see cref="MaxRounds"/> rondas.
    /// </summary>
    /// <returns>Datos de cada puerto del cierre (los inexistentes se descartan de <paramref name="ports"/>).</returns>
    private static async Task<Dictionary<Guid, PortRow>> CloseChainAsync(
        RackPulseDbContext db,
        HashSet<Guid> ports,
        HashSet<Guid> outlets,
        CancellationToken ct)
    {
        var info = new Dictionary<Guid, PortRow>();
        var missing = new HashSet<Guid>();
        for (var round = 0; round < MaxRounds; round++)
        {
            var before = ports.Count + outlets.Count;

            await AddBackPortsOfOutletsAsync(db, ports, outlets, ct).ConfigureAwait(false);
            await LoadInfoAsync(db, ports, info, missing, ct).ConfigureAwait(false);
            ports.ExceptWith(missing);

            await AddPanelTwinsAsync(db, ports, info, ct).ConfigureAwait(false);
            await AddCableNeighboursAsync(db, ports, outlets, ct).ConfigureAwait(false);

            await LoadInfoAsync(db, ports, info, missing, ct).ConfigureAwait(false);
            ports.ExceptWith(missing);
            if (ports.Count + outlets.Count == before) break;
        }

        return info;
    }

    /// <summary>Puertos de regleta cableados (estructurado) a las rosetas conocidas.</summary>
    private static async Task AddBackPortsOfOutletsAsync(RackPulseDbContext db, HashSet<Guid> ports, HashSet<Guid> outlets, CancellationToken ct)
    {
        if (outlets.Count == 0) return;

        var o = outlets.Select(x => (Guid?)x).ToList();
        var backPorts = await db.Connections.AsNoTracking()
            .Where(c => c.Kind == ConnectionKind.StructuredCabling && o.Contains(c.ToOutletId) && c.FromPortId != null)
            .Select(c => c.FromPortId!.Value)
            .ToListAsync(ct).ConfigureAwait(false);
        ports.UnionWith(backPorts);
    }

    /// <summary>Gemelos de panel (misma numeración, otra cara).</summary>
    private static async Task AddPanelTwinsAsync(RackPulseDbContext db, HashSet<Guid> ports, Dictionary<Guid, PortRow> info, CancellationToken ct)
    {
        var panelPorts = ports.Where(p => info.TryGetValue(p, out var r) && r.IsPanel).Select(p => info[p]).ToList();
        if (panelPorts.Count == 0) return;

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

    /// <summary>Otro extremo de los latiguillos y rosetas de la regleta.</summary>
    private static async Task AddCableNeighboursAsync(RackPulseDbContext db, HashSet<Guid> ports, HashSet<Guid> outlets, CancellationToken ct)
    {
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
    }

    /// <summary>
    /// Latiguillos y cableado estructurado de los puertos del cierre, y conexiones de usuario de sus rosetas.
    /// Añade a <paramref name="outlets"/> las rosetas del cableado estructurado encontrado.
    /// </summary>
    private static async Task<CablingSnapshot> LoadCablingAsync(
        RackPulseDbContext db,
        HashSet<Guid> ports,
        HashSet<Guid> outlets,
        CancellationToken ct)
    {
        var cabling = new CablingSnapshot();
        var portList = ports.Select(x => (Guid?)x).ToList();
        var links = await db.Connections.AsNoTracking()
            .Where(c => portList.Contains(c.FromPortId) || portList.Contains(c.ToPortId))
            .Select(c => new { c.Kind, c.FromPortId, c.ToPortId, c.ToOutletId, c.Status })
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var c in links)
        {
            if (c.Kind == ConnectionKind.PatchCable && c.FromPortId is { } f && c.ToPortId is { } t)
            {
                cabling.Patch[f] = (t, c.Status);
                cabling.Patch[t] = (f, c.Status);
            }
            else if (c.Kind == ConnectionKind.StructuredCabling && c.FromPortId is { } p && c.ToOutletId is { } o)
            {
                cabling.Structured[p] = (o, c.Status);
                outlets.Add(o);
            }
        }

        var outletList = outlets.Select(x => (Guid?)x).ToList();
        var drops = await db.Connections.AsNoTracking()
            .Where(c => c.Kind == ConnectionKind.UserDrop && outletList.Contains(c.FromOutletId) && c.ToEndpointId != null)
            .Select(c => new { Outlet = c.FromOutletId!.Value, c.Status })
            .ToListAsync(ct).ConfigureAwait(false);
        foreach (var d in drops)
        {
            // Misma semántica que ToDictionary: una roseta solo admite una conexión de usuario (si hubiera dos, falla igual).
            cabling.Drops.Add(d.Outlet, d.Status);
        }

        return cabling;
    }

    /// <summary>
    /// Máquina de estados de puertos, pura y sin base de datos: calcula el estado de cada puerto de
    /// <paramref name="info"/> a partir del cableado de <paramref name="cabling"/> (reglas del resumen de la clase).
    /// </summary>
    /// <param name="info">Datos de los puertos del cierre (equipo, cara, número y si es de panel), por id.</param>
    /// <param name="cabling">Latiguillos, cableado estructurado y conexiones de usuario alrededor del cierre.</param>
    /// <returns>Estado calculado por id de puerto (no contempla <see cref="PortLinkState.Disabled"/>: lo filtra quien aplica).</returns>
    internal static Dictionary<Guid, PortLinkState> ComputeStates(IReadOnlyDictionary<Guid, PortRow> info, CablingSnapshot cabling)
    {
        var states = new Dictionary<Guid, PortLinkState>(info.Count);
        foreach (var row in info.Values)
        {
            states[row.Id] = ComputeState(row, info, cabling);
        }

        return states;
    }

    private static PortLinkState ComputeState(PortRow p, IReadOnlyDictionary<Guid, PortRow> info, CablingSnapshot cabling)
    {
        return p.IsPanel ? ComputePanelState(p, info, cabling) : ComputeActiveState(p, info, cabling);
    }

    /// <summary>Puerto de panel: regleta trasera o cara frontal (con o sin latiguillo).</summary>
    private static PortLinkState ComputePanelState(PortRow p, IReadOnlyDictionary<Guid, PortRow> info, CablingSnapshot cabling)
    {
        var hasFront = p.Face == RackFace.Front || Twin(info, p, RackFace.Front) is not null;
        if (p.Face == RackFace.Back && hasFront)
        {
            // Regleta punch-down.
            return cabling.Structured.TryGetValue(p.Id, out var s) ? Cap(s.Status) : PortLinkState.Free;
        }

        var outlet = OutletOfPanel(p, info, cabling);
        if (!cabling.Patch.TryGetValue(p.Id, out var pc))
        {
            return outlet is null ? PortLinkState.Free : Combine(false, ChainStatuses(null, outlet, cabling));
        }

        return Combine(ChainComplete(outlet, cabling), ChainStatuses(pc.Status, outlet, cabling));
    }

    /// <summary>Puerto de equipo activo: directo a roseta, libre, uplink o parcheado a un panel.</summary>
    private static PortLinkState ComputeActiveState(PortRow p, IReadOnlyDictionary<Guid, PortRow> info, CablingSnapshot cabling)
    {
        if (cabling.Structured.TryGetValue(p.Id, out var direct))
        {
            // Equipo activo cableado directamente a una roseta (poco habitual, pero admitido por el modelo).
            return Combine(ChainComplete(direct, cabling), ChainStatuses(null, direct, cabling));
        }

        if (!cabling.Patch.TryGetValue(p.Id, out var cord)) return PortLinkState.Free;
        if (!info.TryGetValue(cord.Partner, out var partner) || !partner.IsPanel) return Cap(cord.Status);
        var outlet = OutletOfPanel(partner, info, cabling);
        return Combine(ChainComplete(outlet, cabling), ChainStatuses(cord.Status, outlet, cabling));
    }

    private static PortRow? Twin(IReadOnlyDictionary<Guid, PortRow> info, PortRow p, RackFace face)
        => info.Values.FirstOrDefault(r => r.DeviceId == p.DeviceId && r.Number == p.Number && r.Face == face);

    private static (Guid Outlet, ConnectionStatus Status)? OutletOfPanel(PortRow panelPort, IReadOnlyDictionary<Guid, PortRow> info, CablingSnapshot cabling)
    {
        var back = panelPort.Face == RackFace.Back ? panelPort : Twin(info, panelPort, RackFace.Back);
        if (back is not null && cabling.Structured.TryGetValue(back.Id, out var s)) return s;
        return cabling.Structured.TryGetValue(panelPort.Id, out var own) ? own : null;
    }

    /// <summary>La cadena llega al final: roseta cableada y con equipo final (el estado de los cables se evalúa aparte).</summary>
    private static bool ChainComplete((Guid Outlet, ConnectionStatus Status)? outlet, CablingSnapshot cabling)
        => outlet is { } o && cabling.Drops.ContainsKey(o.Outlet);

    /// <summary>Estados de todos los cables documentados de la cadena (latiguillo, cableado estructurado y conexión de usuario).</summary>
    private static IEnumerable<ConnectionStatus> ChainStatuses(ConnectionStatus? cord, (Guid Outlet, ConnectionStatus Status)? outlet, CablingSnapshot cabling)
    {
        if (cord is { } c) yield return c;
        if (outlet is not { } o) yield break;
        yield return o.Status;
        if (cabling.Drops.TryGetValue(o.Outlet, out var d)) yield return d;
    }

    /// <summary>Precedencia ORC-271: Faulty &gt; Planned &gt; Down (incompleto) &gt; Up.</summary>
    internal static PortLinkState Combine(bool complete, IEnumerable<ConnectionStatus> statuses)
    {
        var list = statuses as IReadOnlyCollection<ConnectionStatus> ?? statuses.ToList();
        if (list.Contains(ConnectionStatus.Faulty)) return PortLinkState.Faulty;
        if (list.Contains(ConnectionStatus.Planned)) return PortLinkState.Planned;
        return complete ? PortLinkState.Up : PortLinkState.Down;
    }

    private static PortLinkState Cap(ConnectionStatus status) => status switch
    {
        ConnectionStatus.Planned => PortLinkState.Planned,
        ConnectionStatus.Faulty => PortLinkState.Faulty,
        _ => PortLinkState.Up,
    };

    /// <summary>Aplica los estados calculados a los puertos rastreados (salvo los deshabilitados).</summary>
    /// <returns>Número de puertos cuyo estado cambió.</returns>
    private static async Task<int> ApplyStatesAsync(
        RackPulseDbContext db,
        HashSet<Guid> ports,
        IReadOnlyDictionary<Guid, PortLinkState> states,
        CancellationToken ct)
    {
        var ids = ports.ToList();
        var tracked = await db.Ports.Where(p => ids.Contains(p.Id)).ToListAsync(ct).ConfigureAwait(false);
        var changed = 0;
        foreach (var port in tracked)
        {
            if (port.State == PortLinkState.Disabled || !states.TryGetValue(port.Id, out var state)) continue;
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

    /// <summary>Datos mínimos de un puerto para la máquina de estados.</summary>
    internal sealed record PortRow(Guid Id, Guid DeviceId, RackFace Face, int Number, bool IsPanel);

    /// <summary>Cableado alrededor del cierre, indexado para la máquina de estados.</summary>
    internal sealed class CablingSnapshot
    {
        /// <summary>Latiguillo de cada puerto: el otro extremo y el estado del cable (en ambos sentidos).</summary>
        public Dictionary<Guid, (Guid Partner, ConnectionStatus Status)> Patch { get; } = new();

        /// <summary>Cableado estructurado de cada puerto (regleta o equipo activo): roseta y estado.</summary>
        public Dictionary<Guid, (Guid Outlet, ConnectionStatus Status)> Structured { get; } = new();

        /// <summary>Estado de la conexión de usuario (roseta → equipo final) de cada roseta.</summary>
        public Dictionary<Guid, ConnectionStatus> Drops { get; } = new();
    }
}
