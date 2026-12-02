using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Mock;

/// <summary>Siembra determinista del estado de <see cref="MockWorkspaceStore"/> (datos de D01–D32 / L01–L32).</summary>
public sealed partial class MockWorkspaceStore
{
    private const double PlanWidth = 880;
    private const double PlanHeight = 740;
    private const double Margin = 40;
    private const double PxPerMeter = 20;
    private static readonly TimeSpan Cet = TimeSpan.FromHours(1);

    private SiteId _hqId;

    // ------------------------------------------------------------------ racks, rosetas y trazas (de MockNetworkDataService)

    private void SeedRacks(MockNetworkDataService network)
    {
        var outlets = network.GetWallOutletsAsync().GetAwaiter().GetResult();
        Outlets.AddRange(outlets);
        Endpoints.AddRange(network.GetEndpointsAsync().GetAwaiter().GetResult());
        var cabledPanelPorts = outlets
            .Where(o => o.PatchPanelName is not null && o.PatchPanelPort is not null)
            .Select(o => (o.PatchPanelName!, o.PatchPanelPort!.Value))
            .ToHashSet();

        foreach (var summary in network.GetRacksAsync().GetAwaiter().GetResult())
        {
            var detail = network.GetRackAsync(summary.Id).GetAwaiter().GetResult();
            if (detail is null) continue;

            var rack = new RackState(detail.Id, detail.Name, detail.Location, detail.HeightU);
            foreach (var device in detail.Devices)
            {
                rack.Front.Add(device);
                // Cara trasera: los paneles muestran su regleta de punch-down (cableado fijo); el resto, solo chasis.
                var backPorts = device.Kind == DeviceKind.PatchPanel
                    ? device.Ports.Select(p => new PortDto(
                        new PortId(Det($"back-port:{device.Name}:{p.Number}")),
                        p.Number,
                        PortMedium.Rj45,
                        cabledPanelPorts.Contains((device.Name, p.Number)) ? PortLinkState.Up : PortLinkState.Free,
                        null,
                        null,
                        false,
                        p.Row,
                        p.Column)).ToArray()
                    : Array.Empty<PortDto>();
                rack.Back.Add(device with { Ports = backPorts });
            }
            Racks.Add(rack);

            var traces = network.GetTracesForRackAsync(detail.Id).GetAwaiter().GetResult();
            foreach (var (portId, trace) in traces) Traces[portId] = trace;
        }
    }

    // ------------------------------------------------------------------ locales, plantas, habitaciones, plano

    private void SeedSites()
    {
        // HQ Madrid (Sede Central): 3 plantas coherentes con las ubicaciones de las rosetas de MockDataSeed.
        _hqId = new SiteId(Det("site:HQ"));
        Sites.Add(new SiteState(_hqId, "HQ Madrid · Sede Central", "Calle de Alcalá 120, 28009 Madrid", "Madrid", "Operativo",
            new GeoPoint(40.4168, -3.7038), "CPD · MDF en planta 0 con RACK-CPD-01 (42U). Cuarto técnico en P1 con RACK-P1-01 (24U)."));

        var p0 = AddFloor(_hqId, "HQ", 0, "P0 · Planta baja");
        AddRoom(p0, "CPD · MDF", "Técnica", Rect(0, 0, 200, 225));
        AddRoom(p0, "Recepción", "Atención", Rect(200, 0, 215, 225));
        AddRoom(p0, "Sala Reuniones", "Reuniones", Rect(415, 0, 375, 225));
        AddRoom(p0, "Pasillo", "Circulación", Rect(0, 225, 790, 90));
        AddRoom(p0, "Oficinas", "Oficina", new[]
        {
            new PlanPoint(0, 315), new PlanPoint(555, 315), new PlanPoint(555, 659),
            new PlanPoint(160, 659), new PlanPoint(160, 540), new PlanPoint(0, 540),
        });
        AddRoom(p0, "Archivo", "Almacén", Rect(0, 540, 160, 119));
        AddRoom(p0, "Almacén", "Almacén", Rect(555, 315, 235, 344));

        var p1 = AddFloor(_hqId, "HQ", 1, "P1 · Producción");
        AddRoom(p1, "Cuarto técnico", "Técnica", Rect(0, 0, 180, 200));
        AddRoom(p1, "Recepción", "Atención", Rect(180, 0, 240, 200));
        AddRoom(p1, "Sala Reuniones", "Reuniones", Rect(420, 0, 370, 200));
        AddRoom(p1, "Pasillo", "Circulación", Rect(0, 200, 790, 90));
        AddRoom(p1, "Oficinas", "Producción", Rect(0, 290, 790, 369));

        var p2 = AddFloor(_hqId, "HQ", 2, "P2 · Administración");
        AddRoom(p2, "Administración", "Oficina", Rect(0, 0, 300, 260));
        AddRoom(p2, "Contabilidad", "Oficina", Rect(300, 0, 250, 260));
        AddRoom(p2, "Dirección", "Oficina", Rect(550, 0, 240, 260));
        AddRoom(p2, "Pasillo", "Circulación", Rect(0, 260, 790, 90));
        AddRoom(p2, "Sala de impresión", "Servicios", Rect(0, 350, 240, 309));
        AddRoom(p2, "Oficinas", "Oficina", Rect(240, 350, 550, 309));

        // Racks en plano.
        PlaceSeedRack(p0, "RACK-CPD-01", new PlanPoint(Margin + 100, Margin + 112));
        PlaceSeedRack(p1, "RACK-P1-01", new PlanPoint(Margin + 90, Margin + 100));

        // Rosetas en plano, repartidas en rejilla dentro de su habitación.
        var floorsByLevel = new Dictionary<int, FloorId> { [0] = p0, [1] = p1, [2] = p2 };
        var perRoom = new Dictionary<RoomId, int>();
        foreach (var outlet in Outlets)
        {
            // Las rosetas sintéticas RP-xx-yy de RACK-PERF-42U (solo con RACKPULSE_PERF=1) no se proyectan en el plano.
            if (outlet.Code.StartsWith("RP-", StringComparison.Ordinal)) continue;
            if (!TryParseLocation(outlet.Location, out var level, out var area)) continue;
            if (!floorsByLevel.TryGetValue(level, out var floorId)) continue;
            var room = FindRoom(floorId, area);
            if (room is null) continue;

            var i = perRoom.GetValueOrDefault(room.Id);
            perRoom[room.Id] = i + 1;
            var minX = room.Outline.Min(p => p.X);
            var maxX = room.Outline.Max(p => p.X);
            var maxY = room.Outline.Max(p => p.Y);
            var cols = Math.Max(1, (int)((maxX - minX - 40) / 32));
            var pos = new PlanPoint(minX + 24 + (i % cols) * 32, maxY - 24 - (i / cols) * 32);
            ListFor(OutletPlacements, floorId).Add(new OutletPlacementDto(outlet.Id, outlet.Code, pos, room.Id, outlet.EndpointName, Endpoints.FirstOrDefault(e => e.Name == outlet.EndpointName)?.Kind));
        }

        // Cables UTP ortogonales en L (HorizontalFirst), carriles a 3 px (2 px de trazo + 1 px libre).
        SeedCableRuns(p0);
        SeedCableRuns(p1);

        // Resto de locales de demo (sin racks documentados todavía).
        var bcn = AddSite("BCN", "Delegación Barcelona", "Passeig de Gràcia 85, 08008 Barcelona", "Barcelona", "Operativo", new GeoPoint(41.3874, 2.1686),
            "Migración del CPD prevista en el proyecto «Migración Barcelona».");
        var bcn0 = AddFloor(bcn, "BCN", 0, "P0 · Planta baja");
        AddRoom(bcn0, "CPD · MDF", "Técnica", Rect(0, 0, 180, 220));
        AddRoom(bcn0, "Recepción", "Atención", Rect(180, 0, 300, 220));
        AddRoom(bcn0, "Sala Reuniones", "Reuniones", Rect(480, 0, 310, 220));
        AddRoom(bcn0, "Oficinas", "Oficina", Rect(0, 220, 790, 439));
        var bcn1 = AddFloor(bcn, "BCN", 1, "P1 · Oficinas");
        AddRoom(bcn1, "Oficinas", "Oficina", Rect(0, 0, 560, 659));
        AddRoom(bcn1, "Almacén", "Almacén", Rect(560, 0, 230, 659));

        var vlc = AddSite("VLC", "Centro Logístico Valencia", "Carrer de la Fusta 12, 46014 València", "València", "Pendiente de documentar", new GeoPoint(39.4699, -0.3763),
            "Nave logística: cobertura Wi-Fi en almacén pendiente de estudio.");
        var vlc0 = AddFloor(vlc, "VLC", 0, "P0 · Nave");
        AddRoom(vlc0, "Almacén", "Almacén", new[]
        {
            new PlanPoint(0, 0), new PlanPoint(790, 0), new PlanPoint(790, 659),
            new PlanPoint(260, 659), new PlanPoint(260, 420), new PlanPoint(0, 420),
        });
        AddRoom(vlc0, "Oficinas", "Oficina", Rect(0, 420, 160, 239));
        AddRoom(vlc0, "CPD · MDF", "Técnica", Rect(160, 420, 100, 239));

        var bio = AddSite("BIO", "Oficina Bilbao", "Gran Vía de Don Diego López de Haro 45, 48011 Bilbao", "Bilbao", "En despliegue", new GeoPoint(43.2630, -2.9350),
            "Oficina comercial en planta 1; rack mural pendiente de instalar.");
        var bio1 = AddFloor(bio, "BIO", 1, "P1 · Oficina");
        AddRoom(bio1, "Recepción", "Atención", Rect(0, 0, 260, 240));
        AddRoom(bio1, "Sala Reuniones", "Reuniones", Rect(260, 0, 530, 240));
        AddRoom(bio1, "Oficinas", "Oficina", Rect(0, 240, 790, 419));
    }

    private SiteId AddSite(string code, string name, string address, string city, string status, GeoPoint location, string notes)
    {
        var id = new SiteId(Det($"site:{code}"));
        Sites.Add(new SiteState(id, name, address, city, status, location, notes));
        return id;
    }

    private FloorId AddFloor(SiteId site, string siteCode, int level, string name)
    {
        var id = new FloorId(Det($"floor:{siteCode}:P{level}"));
        Floors.Add(new FloorDto(id, site, name, level, PlanWidth, PlanHeight, PxPerMeter));
        return id;
    }

    private void AddRoom(FloorId floor, string name, string category, IReadOnlyList<PlanPoint> outline)
    {
        var shifted = outline.Select(p => new PlanPoint(p.X + Margin, p.Y + Margin)).ToArray();
        Rooms.Add(new RoomDto(new RoomId(Det($"room:{floor.Value}:{name}")), floor, name, category, shifted));
    }

    private void PlaceSeedRack(FloorId floor, string rackName, PlanPoint position)
    {
        var rack = Racks.FirstOrDefault(r => r.Name == rackName);
        if (rack is null) return;
        ListFor(RackPlacements, floor).Add(new RackPlacementDto(rack.Id, rack.Name, position, 0));
        var room = RoomAt(floor, position);
        if (room is not null) rack.Location = $"{Floors.First(f => f.Id == floor).Name} · {room.Name}";
    }

    private void SeedCableRuns(FloorId floor)
    {
        var placement = RackPlacements.GetValueOrDefault(floor)?.FirstOrDefault();
        if (placement is null) return;
        var rack = RackOf(placement.RackId);
        var outletsOnFloor = OutletPlacements.GetValueOrDefault(floor) ?? new List<OutletPlacementDto>();
        var lane = 0;
        var perRoom = new Dictionary<RoomId, int>();
        foreach (var op in outletsOnFloor)
        {
            // Hasta 2 rosetas de la primera fila por habitación (X distintas) y 6 cables por planta.
            if (lane >= 6) break;
            if (op.RoomId is null || op.EndpointName is null || perRoom.GetValueOrDefault(op.RoomId.Value) >= 2) continue;
            var outlet = Outlets.First(o => o.Id == op.OutletId);
            var panel = rack.Front.FirstOrDefault(d => d.Name == outlet.PatchPanelName);
            var port = panel?.Ports.FirstOrDefault(p => p.Number == outlet.PatchPanelPort);
            if (panel is null || port is null) continue;
            perRoom[op.RoomId.Value] = perRoom.GetValueOrDefault(op.RoomId.Value) + 1;

            var start = new PlanPoint(placement.Position.X + placement.WidthPx / 2, placement.Position.Y - 6 + lane * 3);
            var vertices = new[] { start, new PlanPoint(op.Position.X, start.Y), op.Position };
            var color = TokenForEndpoint(op.EndpointName);
            ListFor(CableRuns, floor).Add(new CableRunDto(
                new CableRunId(Det($"cable:{outlet.Code}")),
                port.Id,
                op.OutletId,
                vertices,
                CableBendOrder.HorizontalFirst,
                $"{panel.Name} p{port.Number} → {outlet.Code}",
                "Cat6A",
                color));
            lane++;
        }
    }

    private RoomDto? FindRoom(FloorId floor, string area)
    {
        var name = area switch
        {
            "Entrada" => "Recepción",
            _ => area,
        };
        return Rooms.FirstOrDefault(r => r.FloorId == floor && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? Rooms.FirstOrDefault(r => r.FloorId == floor && r.Category == "Oficina");
    }

    /// <summary>Interpreta «Planta N - Área».</summary>
    private static bool TryParseLocation(string location, out int level, out string area)
    {
        level = 0;
        area = string.Empty;
        const string prefix = "Planta ";
        if (!location.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var dash = location.IndexOf(" - ", StringComparison.Ordinal);
        if (dash < 0 || !int.TryParse(location[prefix.Length..dash], out level)) return false;
        area = location[(dash + 3)..];
        return true;
    }

    internal static List<T> ListFor<T>(Dictionary<FloorId, List<T>> map, FloorId floor)
    {
        if (!map.TryGetValue(floor, out var list))
        {
            list = new List<T>();
            map[floor] = list;
        }
        return list;
    }

    // ------------------------------------------------------------------ redes

    private NetworkId _vlanWifi, _vlanData, _vlanCctv, _vlanGuest, _vlanIot;

    private void SeedNetworks()
    {
        NetworkId Add(NetworkKind kind, string name, int? tag, string cidr, string gw, string color, string? description)
        {
            var id = new NetworkId(Det($"network:{tag?.ToString() ?? "lan"}"));
            Networks.Add(new NetworkDto(id, kind, name, tag, cidr, gw, color, 0, description));
            return id;
        }

        Add(NetworkKind.Lan, "Default LAN", null, "10.1.0.0/24", "10.1.0.1", "RpPortFreeBrush", "Red nativa sin etiquetar.");
        _vlanWifi = Add(NetworkKind.Vlan, "Wi-Fi Corporativa", 10, "10.1.10.0/24", "10.1.10.1", "RpAccentBrush", "Puntos de acceso PoE+ y clientes inalámbricos corporativos.");
        _vlanData = Add(NetworkKind.Vlan, "Datos Oficina", 20, "10.1.20.0/24", "10.1.20.1", "RpLinkUpBrush", "Puestos de trabajo e impresoras de las rosetas.");
        _vlanCctv = Add(NetworkKind.Vlan, "Videovigilancia CCTV", 30, "10.1.30.0/24", "10.1.30.1", "RpPoeBrush", "VLAN aislada para CCTV. Grabador NVR en CPD (10.1.30.5). Sin salida a Internet salvo NTP.");
        Add(NetworkKind.Vlan, "VoIP", 40, "10.1.40.0/24", "10.1.40.1", "RpAccentHoverBrush", "Telefonía IP con QoS.");
        Add(NetworkKind.Vlan, "Producción P1 (OT)", 50, "10.5.0.0/24", "10.5.0.1", "RpTextSecondaryBrush", "Red de planta de producción aislada.");
        Add(NetworkKind.Vlan, "Gestión Red", 99, "10.1.99.0/24", "10.1.99.1", "RpTextSecondaryBrush", "Gestión de switches, routers y APs (MGMT).");
        _vlanGuest = Add(NetworkKind.Vlan, "Guest VLAN", 3, "10.3.0.0/22", "10.3.0.1", "RpPoeBrush", "Invitados con portal cautivo; solo Internet.");
        _vlanIot = Add(NetworkKind.Vlan, "IoT VLAN", 2, "10.2.0.0/24", "10.2.0.254", "RpLinkUpBrush", "Sensores y dispositivos IoT.");

        void Wlan(string ssid, WlanSecurity security, WlanBand band, int tag, bool hidden)
        {
            var net = Networks.First(n => n.VlanTag == tag);
            Wlans.Add(new WlanDto(new WlanId(Det($"wlan:{ssid}")), ssid, security, band, net.Id, $"VLAN {tag} · {net.Name}", hidden));
        }

        Wlan("Acme-Corp", WlanSecurity.Wpa2Enterprise, WlanBand.Dual, 10, false);
        Wlan("Acme-Guest", WlanSecurity.Wpa2Personal, WlanBand.Dual, 3, false);
        Wlan("Acme-IoT", WlanSecurity.Wpa2Personal, WlanBand.Ghz24, 2, false);
        Wlan("Acme-VoIP", WlanSecurity.Wpa3Personal, WlanBand.Ghz5, 40, false);
        Wlan("Acme-OT-P1", WlanSecurity.Wpa2Enterprise, WlanBand.Ghz5, 50, true);
    }

    private void SeedPortAssignments()
    {
        foreach (var (floor, placements) in OutletPlacements)
        {
            var list = ListFor(PortAssignments, floor);
            foreach (var op in placements.Where(p => p.EndpointName is not null))
            {
                var kind = Endpoints.FirstOrDefault(e => e.Name == op.EndpointName)?.Kind ?? EndpointKind.Other;
                var network = kind switch
                {
                    EndpointKind.AccessPoint => _vlanWifi,
                    EndpointKind.IpCamera => _vlanCctv,
                    _ => _vlanData,
                };
                list.Add(new PortAssignmentDto(null, op.OutletId, $"{op.Code} · {op.EndpointName}", network, op.Position));
                if (kind == EndpointKind.AccessPoint)
                {
                    list.Add(new PortAssignmentDto(null, op.OutletId, $"{op.EndpointName} · wlan0 · Acme-Corp", _vlanWifi, op.Position, true));
                    list.Add(new PortAssignmentDto(null, op.OutletId, $"{op.EndpointName} · wlan0 · Acme-Guest", _vlanGuest, op.Position, true));
                    list.Add(new PortAssignmentDto(null, op.OutletId, $"{op.EndpointName} · wlan1 · Acme-IoT", _vlanIot, op.Position, true));
                }
            }
        }

        // Puertos de acceso de los switches del rack de cada planta (según su etiqueta de VLAN).
        foreach (var (floor, placements) in RackPlacements)
        {
            var list = ListFor(PortAssignments, floor);
            foreach (var placement in placements)
            {
                foreach (var device in RackOf(placement.RackId).Front.Where(d => d.Kind == DeviceKind.Switch))
                {
                    foreach (var port in device.Ports.Where(p => p.VlanLabel is not null))
                    {
                        var tag = int.Parse(port.VlanLabel!.Replace("VLAN ", string.Empty, StringComparison.Ordinal), System.Globalization.CultureInfo.InvariantCulture);
                        var net = Networks.FirstOrDefault(n => n.VlanTag == tag);
                        if (net is null) continue;
                        list.Add(new PortAssignmentDto(port.Id, null, $"{device.Name} · p{port.Number}", net.Id, placement.Position));
                    }
                }
            }
        }
    }

    private string? TokenForEndpoint(string? endpointName)
    {
        var kind = Endpoints.FirstOrDefault(e => e.Name == endpointName)?.Kind;
        return kind switch
        {
            EndpointKind.AccessPoint => "RpAccentBrush",
            EndpointKind.IpCamera => "RpPoeBrush",
            null => null,
            _ => "RpLinkUpBrush",
        };
    }

    // ------------------------------------------------------------------ librería

    private void SeedTemplates()
    {
        static IEnumerable<TemplatePortDto> SwitchFront(int rj45, int sfp, bool poe)
        {
            for (var n = 1; n <= rj45; n++) yield return new TemplatePortDto(n, PortMedium.Rj45, RackFace.Front, n % 2 == 0 ? 1 : 0, (n - 1) / 2, poe);
            for (var i = 0; i < sfp; i++) yield return new TemplatePortDto(rj45 + 1 + i, PortMedium.SfpPlus, RackFace.Front, 0, rj45 / 2 + i, false);
        }

        static IEnumerable<TemplatePortDto> RowPorts(int count, RackFace face, PortMedium medium, int firstNumber = 1, string? label = null)
        {
            for (var i = 0; i < count; i++)
            {
                var n = firstNumber + i;
                var second = count > 24 && i >= 24;
                yield return new TemplatePortDto(n, medium, face, second ? 1 : 0, second ? i - 24 : i, false, label);
            }
        }

        void Add(string vendor, string model, DeviceKind kind, int heightU, int depthMm, int watts, string notes, IEnumerable<TemplatePortDto> ports)
            => Templates.Add(new DeviceTemplateDto(new DeviceTemplateId(Det($"template:{vendor}:{model}")), vendor, model, kind, heightU, depthMm, watts, notes, ports.ToArray()));

        Add("Ubiquiti", "USW-Pro-48-PoE", DeviceKind.Switch, 1, 400, 600, "Switch 48 PoE + 4 SFP+ · PoE+ · 10G", SwitchFront(48, 4, true));
        Add("Ubiquiti", "USW-Pro-48", DeviceKind.Switch, 1, 400, 66, "Switch 48 + 4 SFP+ · 10G", SwitchFront(48, 4, false));
        Add("Ubiquiti", "USW-Pro-24-PoE", DeviceKind.Switch, 1, 400, 400, "Switch 24 PoE + 2 SFP+ · PoE+", SwitchFront(24, 2, true));
        Add("Ubiquiti", "UDM-Pro", DeviceKind.Router, 1, 285, 33, "Router 8 RJ45 + 2 SFP+ · WAN · 10G",
            RowPorts(8, RackFace.Front, PortMedium.Rj45).Concat(RowPorts(2, RackFace.Front, PortMedium.SfpPlus, 9, "WAN")).Select((p, i) => p with { Column = i }));
        Add("Panduit", "CP24BLY", DeviceKind.PatchPanel, 1, 120, 0, "Patch Panel Cat6 24p · regleta punch-down trasera",
            RowPorts(24, RackFace.Front, PortMedium.Rj45).Concat(RowPorts(24, RackFace.Back, PortMedium.Rj45, 1, "Punch-down")));
        Add("Panduit", "CP48BLY", DeviceKind.PatchPanel, 2, 120, 0, "Patch Panel Cat6 48p 2U · regleta punch-down trasera",
            RowPorts(48, RackFace.Front, PortMedium.Rj45).Concat(RowPorts(48, RackFace.Back, PortMedium.Rj45, 1, "Punch-down")));
        Add("Fortinet", "FortiGate 100F", DeviceKind.Firewall, 1, 330, 100, "Firewall perimetral · HA",
            RowPorts(8, RackFace.Front, PortMedium.Rj45).Concat(RowPorts(2, RackFace.Front, PortMedium.SfpPlus, 9, "WAN")).Select((p, i) => p with { Column = i }));
        Add("Dell", "PowerEdge R750", DeviceKind.Server, 2, 750, 800, "Servidor de virtualización 2U · puertos de red en la cara trasera · iDRAC",
            RowPorts(4, RackFace.Back, PortMedium.Rj45, 1, "LOM 1GbE")
                .Concat(RowPorts(2, RackFace.Back, PortMedium.SfpPlus, 5, "10GbE"))
                .Concat(RowPorts(1, RackFace.Back, PortMedium.Rj45, 7, "iDRAC"))
                .Select((p, i) => p with { Column = i }));
        Add("APC", "SMT3000RMI2U", DeviceKind.Ups, 2, 680, 2700, "UPS 3000VA 2U · SAI A · tarjeta de red (NMC) trasera",
            RowPorts(1, RackFace.Back, PortMedium.Rj45, 1, "NMC"));
        Add("Genérico", "TRAY-1U-450", DeviceKind.Accessory, 1, 450, 0, "Bandeja rack 1U", Array.Empty<TemplatePortDto>());
        Add("Panduit", "NCMHAF1", DeviceKind.Accessory, 1, 100, 0, "Organizador de cables 1U", Array.Empty<TemplatePortDto>());
    }

    // ------------------------------------------------------------------ usuarios y roles

    private const Permission AllPermissions = Permission.View | Permission.EditRacks | Permission.EditCabling | Permission.EditNetworks
        | Permission.ManageUsers | Permission.ManageBilling | Permission.ImportExport;

    /// <summary>Permisos por defecto de un rol.</summary>
    internal static Permission DefaultsFor(UserRole role) => role switch
    {
        UserRole.Owner => AllPermissions,
        UserRole.Admin => AllPermissions & ~Permission.ManageBilling,
        UserRole.Technician => Permission.View | Permission.EditRacks | Permission.EditCabling | Permission.EditNetworks,
        _ => Permission.View,
    };

    private void SeedUsers()
    {
        Roles.Add(new RoleDto(new RoleId(Det("role:owner")), UserRole.Owner, "Propietario", DefaultsFor(UserRole.Owner)));
        Roles.Add(new RoleDto(new RoleId(Det("role:admin")), UserRole.Admin, "Administrador", DefaultsFor(UserRole.Admin)));
        Roles.Add(new RoleDto(new RoleId(Det("role:technician")), UserRole.Technician, "Técnico", DefaultsFor(UserRole.Technician)));
        Roles.Add(new RoleDto(new RoleId(Det("role:viewer")), UserRole.Viewer, "Lector", DefaultsFor(UserRole.Viewer)));

        void Add(string name, string email, UserRole role, bool active, DateTimeOffset? lastSeen, string scope, Permission? extra = null)
            => Users.Add(new UserDto(new UserId(Det($"user:{email}")), name, email, role, DefaultsFor(role) | (extra ?? Permission.None), active, lastSeen, scope));

        Add("Ana Torres", "ana.torres@acme-industrial.es", UserRole.Owner, true, At(2026, 11, 27, 19, 10), "Acceso total · Acme Industrial S.L.");
        Add("Laura Gómez", "laura.gomez@acme-industrial.es", UserRole.Admin, true, At(2026, 11, 28, 9, 42), "Acceso total");
        Add("Iván Ruiz", "ivan.ruiz@acme-industrial.es", UserRole.Admin, true, At(2026, 11, 27, 18, 3), "Acceso total");
        Add("Carlos Méndez", "carlos.mendez@acme-industrial.es", UserRole.Technician, true, At(2026, 11, 26, 12, 30), "Escritura: HQ Madrid, Migración Barcelona");
        Add("Hugo Medina", "hugo.medina@acme-industrial.es", UserRole.Technician, true, At(2026, 11, 27, 12, 48), "Escritura: HQ Madrid · Lectura: P1");
        Add("Sara Benítez", "sara.benitez@acme-industrial.es", UserRole.Viewer, true, At(2026, 11, 25, 9, 0), "Lectura: HQ Madrid, Migración CPD 2027");
        Add("Javier Ruiz", "javier.ruiz@acme-industrial.es", UserRole.Viewer, true, At(2026, 11, 20, 16, 15), "Lectura: Renovación Wi-Fi 6E");
        Add("Nuria Peña", "nuria.pena@acme-industrial.es", UserRole.Viewer, false, At(2026, 10, 30, 11, 5), "Lectura: Acme Industrial (org.)");
    }

    // ------------------------------------------------------------------ proyectos

    private void SeedProjects()
    {
        var bySite = Sites.ToDictionary(s => s.Name, s => s.Id);
        RackId Rack(string name) => Racks.First(r => r.Name == name).Id;

        Projects.Add(new ProjectDto(new ProjectId(Det("project:PRJ-2026-001")), "PRJ-2026-001", "HQ Madrid 2026", "Acme Industrial S.L.",
            new[] { _hqId }, new[] { Rack("RACK-CPD-01"), Rack("RACK-P1-01") }, new DateOnly(2026, 1, 12), "Activo",
            "Documentación completa de la sede central: CPD · MDF, cuarto técnico P1, rosetas y VLANs."));
        Projects.Add(new ProjectDto(new ProjectId(Det("project:PRJ-2026-002")), "PRJ-2026-002", "Migración Barcelona", "Acme Industrial S.L.",
            new[] { bySite["Delegación Barcelona"] }, Array.Empty<RackId>(), new DateOnly(2026, 6, 3), "Activo",
            "Traslado del CPD de la delegación y nuevo cableado Cat6A."));
        Projects.Add(new ProjectDto(new ProjectId(Det("project:PRJ-2026-003")), "PRJ-2026-003", "Renovación Wi-Fi 6E", "Acme Industrial S.L.",
            new[] { _hqId, bySite["Oficina Bilbao"], bySite["Centro Logístico Valencia"] }, Array.Empty<RackId>(), new DateOnly(2026, 9, 15), "Activo",
            "Sustitución de APs por modelos 6 GHz y revisión de SSID Acme-Corp / Acme-Guest / Acme-IoT."));
        Projects.Add(new ProjectDto(new ProjectId(Det("project:PRJ-2027-001")), "PRJ-2027-001", "Migración CPD 2027", "Acme Industrial S.L.",
            new[] { _hqId }, Array.Empty<RackId>(), new DateOnly(2026, 11, 20), "Borrador",
            "Borrador: consolidación de racks en el nuevo CPD."));
    }

    // ------------------------------------------------------------------ pagos y suscripciones

    private void SeedBilling()
    {
        Plans.Add(new PlanDto(SubscriptionPlan.Basic, "Básico", 49m, "SLA 8×5 · siguiente día laborable",
            new[] { "1 local", "Inventario de racks y rosetas", "Soporte por correo" }));
        Plans.Add(new PlanDto(SubscriptionPlan.Pro, "Profesional", 190m, "SLA 8×5 · 4 h",
            new[] { "Locales ilimitados", "Planos y trazado UTP", "Redes LAN/VLAN/WLAN", "Soporte telefónico laborable" }));
        Plans.Add(new PlanDto(SubscriptionPlan.Support24x7, "Asistencia 24x7", 590m, "24x7 · SLA Crítico 15 min",
            new[] { "Todo lo de Profesional", "Línea 24x7", "Técnico asignado", "Trato especial y protocolo VIP" }));

        void Add(string key, string name, string taxId, string email, string phone, string contact, SubscriptionPlan plan, SubscriptionStatus status,
            DateOnly renews, decimal monthly, string lastInvoiceStatus, string specialCare, string siteLocation)
        {
            var id = new CustomerId(Det($"customer:{key}"));
            var sub = new SubscriptionDto(new SubscriptionId(Det($"subscription:{key}")), id, plan, status, renews, plan == SubscriptionPlan.Support24x7);
            Customers.Add(new CustomerDto(id, name, taxId, email, phone, siteLocation, specialCare, contact, new[] { sub }));
            for (var m = 0; m < 3; m++)
            {
                var issued = new DateOnly(2026, 9 + m, 1);
                var number = $"FAC-2026-{Customers.Count:00}{9 + m:00}";
                Invoices.Add(new InvoiceDto(new InvoiceId(Det($"invoice:{number}")), id, number, issued, monthly, m == 2 ? lastInvoiceStatus : "Pagada"));
            }
        }

        Add("clinica-sur", "Clínica Sur S.A.", "A-****3187", "dra.vega@clinicasur.es", "+34 910 000 247", "Dra. Elena Vega",
            SubscriptionPlan.Support24x7, SubscriptionStatus.Active, new DateOnly(2026, 12, 1), 1250m, "Pagada",
            "• Protocolo VIP: respuesta < 15 min, técnico senior asignado (Iván Ruiz).\n• Canal directo: línea 24x7 +34 910 000 247 y Teams «Clínica Sur – Soporte».\n• Prioridad P1 para quirófanos y urgencias; avisar a la Dra. Vega antes de cualquier corte.",
            "• Acceso: entrada por muelle de servicio (C/ Sur 14), identificarse en recepción con DNI.\n• Llaves del CPD en conserjería (llavero rojo n.º 7); requiere firma.\n• Horario de entrada al CPD: 07:00–22:00; fuera de horario, aviso previo a seguridad.\n• CPD en sótano -1, suelo técnico y climatización redundante; no usar ascensor de camillas.");
        Add("acme-industrial", "Acme Industrial S.L.", "B-****4521", "it@acme-industrial.es", "+34 914 000 120", "Laura Gómez",
            SubscriptionPlan.Support24x7, SubscriptionStatus.Active, new DateOnly(2027, 1, 15), 890m, "Pagada",
            "• SLA Crítico en CPD · MDF de HQ Madrid.\n• Consultar con Laura Gómez antes de parchear cualquier puerto del CPD.",
            "• HQ Madrid: Calle de Alcalá 120, 28009 Madrid. CPD · MDF en planta 0 (RACK-CPD-01).\n• Cuarto técnico en planta 1 (RACK-P1-01); llave en recepción.");
        Add("hotel-miramar", "Hotel Miramar", "B-****7710", "direccion@hotelmiramar.es", "+34 965 000 310", "Marta Llorens",
            SubscriptionPlan.Support24x7, SubscriptionStatus.Active, new DateOnly(2026, 12, 5), 690m, "Pendiente",
            "• Trato especial: evitar intervenciones en recepción entre 12:00 y 15:00 (check-in/out).",
            "• Rack en sótano junto a lavandería; acceso acompañado por mantenimiento.");
        Add("logistica-henares", "Logística Henares", "B-****9034", "sistemas@logihenares.es", "+34 949 000 455", "Rubén Sanz",
            SubscriptionPlan.Support24x7, SubscriptionStatus.Active, new DateOnly(2027, 2, 20), 590m, "Pagada",
            "• Turnos 24h: coordinar cortes con el jefe de turno.",
            "• Nave 3, Polígono Henares (Guadalajara). EPI obligatorio en zona de muelles.");
        Add("acme-retail", "Acme Retail", "B-****4522", "retail@acme.es", "+34 914 000 121", "Hugo Medina",
            SubscriptionPlan.Pro, SubscriptionStatus.Active, new DateOnly(2027, 3, 10), 290m, "Pagada",
            "• Sin requisitos especiales.",
            "• Tiendas Norte: racks murales en trastienda de cada tienda.");
        Add("colegio-san-rafael", "Colegio San Rafael", "R-****2205", "admin@colegiosanrafael.es", "+34 913 000 777", "Pilar Ortiz",
            SubscriptionPlan.Pro, SubscriptionStatus.PastDue, new DateOnly(2026, 11, 30), 190m, "Vencida",
            "• Trato especial: intervenciones solo fuera de horario lectivo.\n• Renovación próxima: factura de noviembre vencida.",
            "• Cuarto de comunicaciones junto a secretaría; solicitar llave a conserjería.");
        Add("estudio-arquia", "Estudio Arquia", "B-****6618", "hola@arquia.es", "+34 932 000 018", "Jordi Puig",
            SubscriptionPlan.Basic, SubscriptionStatus.Active, new DateOnly(2027, 4, 2), 49m, "Pagada",
            "• Sin requisitos especiales.",
            "• Oficina única en Barcelona; armario de red bajo la escalera.");
    }

    // ------------------------------------------------------------------ actividad

    private static DateTimeOffset At(int y, int mo, int d, int h, int mi) => new(y, mo, d, h, mi, 0, Cet);

    private void SeedActivity()
    {
        var n = 0;
        void Add(DateTimeOffset at, ActivitySeverity sev, ActivityCategory cat, string user, string message, string? target)
        {
            var u = Users.FirstOrDefault(x => x.Name == user);
            Activity.Add(new ActivityEntryDto(new ActivityEntryId(Det($"activity:{n++}")), at, sev, cat, u?.Id, user, message, target));
        }

        Add(At(2026, 11, 20, 10, 0), ActivitySeverity.Info, ActivityCategory.User, "Ana Torres", "Usuario invitado como Lector", "Javier Ruiz");
        Add(At(2026, 11, 22, 11, 20), ActivitySeverity.Info, ActivityCategory.Billing, "Ana Torres", "Suscripción renovada · Asistencia 24x7", "Acme Industrial S.L.");
        Add(At(2026, 11, 24, 13, 44), ActivitySeverity.Info, ActivityCategory.Cable, "Iván Ruiz", "Uplink SFP+ → RT-P1-01 p9 (10GbE)", "SW-P1-01 · p25");
        Add(At(2026, 11, 25, 9, 0), ActivitySeverity.Warning, ActivityCategory.Rack, "Sara Benítez", "Puertos deshabilitados (mantenimiento)", "SW-Core-02 · p47–48");
        Add(At(2026, 11, 25, 19, 12), ActivitySeverity.Info, ActivityCategory.Rack, "Iván Ruiz", "Rack creado: 24U · Cuarto técnico P1", "RACK-P1-01");
        Add(At(2026, 11, 26, 10, 31), ActivitySeverity.Info, ActivityCategory.Network, "Laura Gómez", "Gateway 10.2.0.1 → 10.2.0.254", "VLAN 2 · IoT VLAN");
        Add(At(2026, 11, 26, 16, 5), ActivitySeverity.Info, ActivityCategory.Rack, "Hugo Medina", "Cámara colocada en Almacén · P0", "CAM02");
        Add(At(2026, 11, 27, 12, 48), ActivitySeverity.Warning, ActivityCategory.Cable, "Hugo Medina", "Latiguillo retirado (traza: Sin latiguillo)", "PP-02 · p5");
        Add(At(2026, 11, 27, 17, 20), ActivitySeverity.Info, ActivityCategory.Network, "Iván Ruiz", "wlan0: añadido SSID Acme-Guest (VLAN 3)", "AP01");
        Add(At(2026, 11, 27, 18, 3), ActivitySeverity.Info, ActivityCategory.Network, "Iván Ruiz", "VLAN creada: subred 10.1.30.0/24 · DHCP activo", "VLAN 30 · Videovigilancia CCTV");
        Add(At(2026, 11, 27, 19, 30), ActivitySeverity.Error, ActivityCategory.Billing, "Ana Torres", "Factura vencida sin cobrar", "Colegio San Rafael");
        Add(At(2026, 11, 28, 9, 15), ActivitySeverity.Info, ActivityCategory.Rack, "Laura Gómez", "Reglas: añadido aviso «Consultar antes de parchear»", "RACK-CPD-01");
        Add(At(2026, 11, 28, 9, 42), ActivitySeverity.Info, ActivityCategory.Cable, "Laura Gómez", "Latiguillo PP-01 p14 → SW-Core-01 p14 (VLAN 20)", "SW-Core-01 · p14");
    }
}
