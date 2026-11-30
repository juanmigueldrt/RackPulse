using System.Globalization;
using RackPulse.Contracts;
using RackPulse.Contracts.Security;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Seeding;

/// <summary>Réplica de <c>MockWorkspaceStore.Seed</c>: locales, planos, cables UTP en L, redes, librería, usuarios, proyectos, pagos, actividad y configuración.</summary>
internal sealed partial class Phase1DemoDataset
{
    private const double PlanWidth = 880;
    private const double PlanHeight = 740;
    private const double Margin = 40;
    private const double PxPerMeter = 20;
    private static readonly TimeSpan Cet = TimeSpan.FromHours(1);

    public List<SiteEntity> Sites { get; } = new();
    public List<FloorEntity> Floors { get; } = new();
    public List<RoomEntity> Rooms { get; } = new();
    public List<CableRunEntity> CableRuns { get; } = new();
    public List<NetworkEntity> Networks { get; } = new();
    public List<WlanEntity> Wlans { get; } = new();
    public List<PortAssignmentEntity> PortAssignments { get; } = new();
    public List<DeviceTemplateEntity> Templates { get; } = new();
    public List<TemplatePortEntity> TemplatePorts { get; } = new();
    public List<RoleEntity> Roles { get; } = new();
    public List<UserEntity> Users { get; } = new();
    public List<ProjectEntity> Projects { get; } = new();
    public List<ProjectSiteEntity> ProjectSites { get; } = new();
    public List<ProjectRackEntity> ProjectRacks { get; } = new();
    public List<PlanEntity> Plans { get; } = new();
    public List<CustomerEntity> Customers { get; } = new();
    public List<SubscriptionEntity> Subscriptions { get; } = new();
    public List<InvoiceEntity> Invoices { get; } = new();
    public List<ActivityEntryEntity> Activity { get; } = new();
    public AppSettingsEntity Settings { get; private set; } = new();

    private Guid _hqId;

    /// <summary>Rosetas colocadas por planta, en el orden del mock (orden de inserción de la planta).</summary>
    private readonly Dictionary<Guid, List<OutletEntity>> _outletPlacements = new();

    /// <summary>Racks colocados por planta, en orden.</summary>
    private readonly Dictionary<Guid, List<RackEntity>> _rackPlacements = new();

    // ------------------------------------------------------------------ locales, plantas, habitaciones, plano

    private void BuildSites()
    {
        _hqId = AddSite("HQ", "HQ Madrid · Sede Central", "Calle de Alcalá 120, 28009 Madrid", "Madrid", "Operativo",
            40.4168, -3.7038, "CPD · MDF en planta 0 con RACK-CPD-01 (42U). Cuarto técnico en P1 con RACK-P1-01 (24U).");

        var p0 = AddFloor(_hqId, "HQ", 0, "P0 · Planta baja");
        AddRoom(p0, "CPD · MDF", "Técnica", Rect(0, 0, 200, 225));
        AddRoom(p0, "Recepción", "Atención", Rect(200, 0, 215, 225));
        AddRoom(p0, "Sala Reuniones", "Reuniones", Rect(415, 0, 375, 225));
        AddRoom(p0, "Pasillo", "Circulación", Rect(0, 225, 790, 90));
        AddRoom(p0, "Oficinas", "Oficina", new[]
        {
            new PlanVertex(0, 315), new PlanVertex(555, 315), new PlanVertex(555, 659),
            new PlanVertex(160, 659), new PlanVertex(160, 540), new PlanVertex(0, 540),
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

        PlaceRack(p0, "RACK-CPD-01", Margin + 100, Margin + 112);
        PlaceRack(p1, "RACK-P1-01", Margin + 90, Margin + 100);

        // Rosetas en rejilla dentro de su habitación (orden por código, como MockNetworkDataService).
        var floorsByLevel = new Dictionary<int, FloorEntity> { [0] = p0, [1] = p1, [2] = p2 };
        var perRoom = new Dictionary<Guid, int>();
        foreach (var outlet in Outlets.OrderBy(o => o.Code, StringComparer.Ordinal))
        {
            if (outlet.Code.StartsWith("RP-", StringComparison.Ordinal)) continue;
            if (!TryParseLocation(outlet.Location, out var level, out var area)) continue;
            if (!floorsByLevel.TryGetValue(level, out var floor)) continue;
            var room = FindRoom(floor.Id, area);
            if (room is null) continue;

            var i = perRoom.GetValueOrDefault(room.Id);
            perRoom[room.Id] = i + 1;
            var minX = room.Outline.Min(p => p.X);
            var maxX = room.Outline.Max(p => p.X);
            var maxY = room.Outline.Max(p => p.Y);
            var cols = Math.Max(1, (int)((maxX - minX - 40) / 32));
            outlet.FloorId = floor.Id;
            outlet.RoomId = room.Id;
            outlet.PlanX = minX + 24 + (i % cols) * 32;
            outlet.PlanY = maxY - 24 - (i / cols) * 32;
            ListFor(_outletPlacements, floor.Id).Add(outlet);
        }

        SeedCableRuns(p0);
        SeedCableRuns(p1);

        var bcn = AddSite("BCN", "Delegación Barcelona", "Passeig de Gràcia 85, 08008 Barcelona", "Barcelona", "Operativo", 41.3874, 2.1686,
            "Migración del CPD prevista en el proyecto «Migración Barcelona».");
        var bcn0 = AddFloor(bcn, "BCN", 0, "P0 · Planta baja");
        AddRoom(bcn0, "CPD · MDF", "Técnica", Rect(0, 0, 180, 220));
        AddRoom(bcn0, "Recepción", "Atención", Rect(180, 0, 300, 220));
        AddRoom(bcn0, "Sala Reuniones", "Reuniones", Rect(480, 0, 310, 220));
        AddRoom(bcn0, "Oficinas", "Oficina", Rect(0, 220, 790, 439));
        var bcn1 = AddFloor(bcn, "BCN", 1, "P1 · Oficinas");
        AddRoom(bcn1, "Oficinas", "Oficina", Rect(0, 0, 560, 659));
        AddRoom(bcn1, "Almacén", "Almacén", Rect(560, 0, 230, 659));

        var vlc = AddSite("VLC", "Centro Logístico Valencia", "Carrer de la Fusta 12, 46014 València", "València", "Pendiente de documentar", 39.4699, -0.3763,
            "Nave logística: cobertura Wi-Fi en almacén pendiente de estudio.");
        var vlc0 = AddFloor(vlc, "VLC", 0, "P0 · Nave");
        AddRoom(vlc0, "Almacén", "Almacén", new[]
        {
            new PlanVertex(0, 0), new PlanVertex(790, 0), new PlanVertex(790, 659),
            new PlanVertex(260, 659), new PlanVertex(260, 420), new PlanVertex(0, 420),
        });
        AddRoom(vlc0, "Oficinas", "Oficina", Rect(0, 420, 160, 239));
        AddRoom(vlc0, "CPD · MDF", "Técnica", Rect(160, 420, 100, 239));

        var bio = AddSite("BIO", "Oficina Bilbao", "Gran Vía de Don Diego López de Haro 45, 48011 Bilbao", "Bilbao", "En despliegue", 43.2630, -2.9350,
            "Oficina comercial en planta 1; rack mural pendiente de instalar.");
        var bio1 = AddFloor(bio, "BIO", 1, "P1 · Oficina");
        AddRoom(bio1, "Recepción", "Atención", Rect(0, 0, 260, 240));
        AddRoom(bio1, "Sala Reuniones", "Reuniones", Rect(260, 0, 530, 240));
        AddRoom(bio1, "Oficinas", "Oficina", Rect(0, 240, 790, 419));

        // P1 · ORC-212: sala DEFAULT (sin contorno) al final de cada planta y habitación de cada rack colocado.
        foreach (var floor in Floors)
        {
            Rooms.Add(Services.RoomAssignment.NewDefaultRoom(floor.Id, Rooms.Count(r => r.FloorId == floor.Id), SeedIds.Workspace($"room:{floor.Id}:DEFAULT")));
        }
        foreach (var rack in Racks.Where(r => r.FloorId is not null && r.PlanX is not null && r.PlanY is not null))
        {
            rack.RoomId = Services.RoomAssignment.RoomFor(Rooms.Where(r => r.FloorId == rack.FloorId).OrderBy(r => r.SortOrder), rack.PlanX!.Value, rack.PlanY!.Value)?.Id;
        }
    }

    // ------------------------------------------------------------------ inventario (P1 · ORC-211)

    private void BuildInventory()
    {
        var start = new DateOnly(2023, 2, 6);
        var i = 0;
        foreach (var device in Devices)
        {
            device.Manufacturer = device.Kind switch
            {
                DeviceKind.Router => "MikroTik",
                DeviceKind.Switch => "Ubiquiti",
                DeviceKind.PatchPanel => "Panduit",
                DeviceKind.Server => "Dell",
                DeviceKind.Ups => "APC",
                DeviceKind.Firewall => "Fortinet",
                _ => "Genérico",
            };
            var prefix = device.Kind switch
            {
                DeviceKind.Router => "MT",
                DeviceKind.Switch => "UBNT",
                DeviceKind.PatchPanel => "PAN",
                DeviceKind.Server => "DELL",
                DeviceKind.Ups => "APC",
                DeviceKind.Firewall => "FGT",
                _ => "GEN",
            };
            // Número de serie estable (derivado del GUID determinista del equipo).
            device.SerialNumber = $"{prefix}-{device.Id.ToString("N")[..10].ToUpperInvariant()}";
            device.PurchaseDate = start.AddDays(i * 23 % 640);
            device.CommissionDate = device.PurchaseDate.Value.AddDays(9 + i % 12);
            i++;
        }
    }

    private Guid AddSite(string code, string name, string address, string city, string status, double lat, double lon, string notes)
    {
        var site = new SiteEntity
        {
            Id = SeedIds.Workspace($"site:{code}"),
            Name = name,
            Address = address,
            City = city,
            Status = status,
            Latitude = lat,
            Longitude = lon,
            Notes = notes,
            SortOrder = Sites.Count,
        };
        Sites.Add(site);
        return site.Id;
    }

    private FloorEntity AddFloor(Guid siteId, string siteCode, int level, string name)
    {
        var floor = new FloorEntity
        {
            Id = SeedIds.Workspace($"floor:{siteCode}:P{level}"),
            SiteId = siteId,
            Name = name,
            Level = level,
            PlanWidthPx = PlanWidth,
            PlanHeightPx = PlanHeight,
            PxPerMeter = PxPerMeter,
        };
        Floors.Add(floor);
        return floor;
    }

    private void AddRoom(FloorEntity floor, string name, string category, IReadOnlyList<PlanVertex> outline)
    {
        Rooms.Add(new RoomEntity
        {
            Id = SeedIds.Workspace($"room:{floor.Id}:{name}"),
            FloorId = floor.Id,
            Name = name,
            Category = category,
            Outline = outline.Select(p => new PlanVertex(p.X + Margin, p.Y + Margin)).ToList(),
            ShapeKind = Core.Geometry.RoomGeometryHelper.ShapeOf(outline.Select(p => new Contracts.Dtos.PlanPoint(p.X, p.Y)).ToArray()),
            SortOrder = Rooms.Count(r => r.FloorId == floor.Id),
        });
    }

    private void PlaceRack(FloorEntity floor, string rackName, double x, double y)
    {
        var rack = Racks.FirstOrDefault(r => r.Name == rackName);
        if (rack is null) return;
        rack.FloorId = floor.Id;
        rack.PlanX = x;
        rack.PlanY = y;
        rack.RotationDeg = 0;
        rack.FootprintWidthPx = 44;
        rack.FootprintDepthPx = 56;
        ListFor(_rackPlacements, floor.Id).Add(rack);
        var room = Rooms.FirstOrDefault(r => r.FloorId == floor.Id && Contains(r.Outline, x, y));
        if (room is not null) rack.Location = $"{floor.Name} · {room.Name}";
    }

    private void SeedCableRuns(FloorEntity floor)
    {
        var rack = _rackPlacements.GetValueOrDefault(floor.Id)?.FirstOrDefault();
        if (rack is null) return;
        var lane = 0;
        var perRoom = new Dictionary<Guid, int>();
        foreach (var outlet in _outletPlacements.GetValueOrDefault(floor.Id) ?? new List<OutletEntity>())
        {
            if (lane >= 6) break;
            var endpoint = EndpointOf(outlet.Id);
            if (outlet.RoomId is null || endpoint is null || perRoom.GetValueOrDefault(outlet.RoomId.Value) >= 2) continue;
            var link = PanelOf(outlet.Id);
            if (link is null || link.Value.Panel.RackId != rack.Id) continue;
            perRoom[outlet.RoomId.Value] = perRoom.GetValueOrDefault(outlet.RoomId.Value) + 1;

            var startX = rack.PlanX!.Value + rack.FootprintWidthPx / 2;
            var startY = rack.PlanY!.Value - 6 + lane * 3;
            CableRuns.Add(new CableRunEntity
            {
                Id = SeedIds.Workspace($"cable:{outlet.Code}"),
                FloorId = floor.Id,
                FromPortId = link.Value.Port.Id,
                ToOutletId = outlet.Id,
                Vertices = new List<PlanVertex>
                {
                    new(startX, startY),
                    new(outlet.PlanX!.Value, startY),
                    new(outlet.PlanX!.Value, outlet.PlanY!.Value),
                },
                FirstBend = CableBendOrder.HorizontalFirst,
                Label = $"{link.Value.Panel.Name} p{link.Value.Port.Number} → {outlet.Code}",
                Category = "Cat6A",
                ColorTokenKey = endpoint.Kind switch
                {
                    EndpointKind.AccessPoint => "RpAccentBrush",
                    EndpointKind.IpCamera => "RpPoeBrush",
                    _ => "RpLinkUpBrush",
                },
                SortOrder = lane,
            });
            lane++;
        }
    }

    private RoomEntity? FindRoom(Guid floorId, string area)
    {
        var name = area == "Entrada" ? "Recepción" : area;
        return Rooms.FirstOrDefault(r => r.FloorId == floorId && string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))
            ?? Rooms.FirstOrDefault(r => r.FloorId == floorId && r.Category == "Oficina");
    }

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

    private static bool Contains(IReadOnlyList<PlanVertex> poly, double x, double y)
    {
        var inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
        {
            var a = poly[i];
            var b = poly[j];
            if ((a.Y > y) != (b.Y > y) && x < (b.X - a.X) * (y - a.Y) / (b.Y - a.Y) + a.X) inside = !inside;
        }
        return inside;
    }

    private static IReadOnlyList<PlanVertex> Rect(double x, double y, double w, double h)
        => new[] { new PlanVertex(x, y), new PlanVertex(x + w, y), new PlanVertex(x + w, y + h), new PlanVertex(x, y + h) };

    private static List<T> ListFor<T>(Dictionary<Guid, List<T>> map, Guid key)
    {
        if (!map.TryGetValue(key, out var list))
        {
            list = new List<T>();
            map[key] = list;
        }
        return list;
    }

    // ------------------------------------------------------------------ redes

    private Guid _vlanWifi, _vlanData, _vlanCctv, _vlanGuest, _vlanIot;

    private void BuildNetworks()
    {
        Guid Add(NetworkKind kind, string name, int? tag, string cidr, string gw, string color, string? description)
        {
            var id = SeedIds.Workspace($"network:{tag?.ToString(CultureInfo.InvariantCulture) ?? "lan"}");
            Networks.Add(new NetworkEntity
            {
                Id = id, Kind = kind, Name = name, VlanTag = tag, Cidr = cidr, Gateway = gw, ColorTokenKey = color,
                Description = description, SortOrder = Networks.Count,
            });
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
            Wlans.Add(new WlanEntity
            {
                Id = SeedIds.Workspace($"wlan:{ssid}"), Ssid = ssid, Security = security, Band = band, NetworkId = net.Id,
                Hidden = hidden, SortOrder = Wlans.Count,
            });
        }

        Wlan("Acme-Corp", WlanSecurity.Wpa2Enterprise, WlanBand.Dual, 10, false);
        Wlan("Acme-Guest", WlanSecurity.Wpa2Personal, WlanBand.Dual, 3, false);
        Wlan("Acme-IoT", WlanSecurity.Wpa2Personal, WlanBand.Ghz24, 2, false);
        Wlan("Acme-VoIP", WlanSecurity.Wpa3Personal, WlanBand.Ghz5, 40, false);
        Wlan("Acme-OT-P1", WlanSecurity.Wpa2Enterprise, WlanBand.Ghz5, 50, true);
    }

    private void BuildPortAssignments()
    {
        void Add(Guid floorId, Guid? portId, Guid? outletId, string label, Guid networkId, double? x, double? y, bool wireless = false)
        {
            var order = PortAssignments.Count(a => a.FloorId == floorId);
            PortAssignments.Add(new PortAssignmentEntity
            {
                Id = SeedIds.Data($"assignment:{floorId}:{order}"),
                FloorId = floorId,
                PortId = portId,
                OutletId = outletId,
                Label = label,
                NetworkId = networkId,
                PlanX = x,
                PlanY = y,
                IsWireless = wireless,
                SortOrder = order,
            });
        }

        foreach (var (floorId, outlets) in _outletPlacements)
        {
            foreach (var outlet in outlets)
            {
                var endpoint = EndpointOf(outlet.Id);
                if (endpoint is null) continue;
                var network = endpoint.Kind switch
                {
                    EndpointKind.AccessPoint => _vlanWifi,
                    EndpointKind.IpCamera => _vlanCctv,
                    _ => _vlanData,
                };
                Add(floorId, null, outlet.Id, $"{outlet.Code} · {endpoint.Name}", network, outlet.PlanX, outlet.PlanY);
                if (endpoint.Kind == EndpointKind.AccessPoint)
                {
                    Add(floorId, null, outlet.Id, $"{endpoint.Name} · wlan0 · Acme-Corp", _vlanWifi, outlet.PlanX, outlet.PlanY, true);
                    Add(floorId, null, outlet.Id, $"{endpoint.Name} · wlan0 · Acme-Guest", _vlanGuest, outlet.PlanX, outlet.PlanY, true);
                    Add(floorId, null, outlet.Id, $"{endpoint.Name} · wlan1 · Acme-IoT", _vlanIot, outlet.PlanX, outlet.PlanY, true);
                }
            }
        }

        // Puertos de acceso de los switches del rack de cada planta (según su VLAN).
        foreach (var (floorId, racks) in _rackPlacements)
        {
            foreach (var rack in racks)
            {
                var switches = Devices.Where(d => d.RackId == rack.Id && d.Kind == DeviceKind.Switch).OrderByDescending(d => d.PositionU);
                foreach (var device in switches)
                {
                    foreach (var port in Ports.Where(p => p.DeviceId == device.Id && p.Face == RackFace.Front && p.VlanLabel is not null))
                    {
                        var tag = int.Parse(port.VlanLabel!.Replace("VLAN ", string.Empty, StringComparison.Ordinal), CultureInfo.InvariantCulture);
                        var net = Networks.FirstOrDefault(n => n.VlanTag == tag);
                        if (net is null) continue;
                        Add(floorId, port.Id, null, $"{device.Name} · p{port.Number}", net.Id, rack.PlanX, rack.PlanY);
                    }
                }
            }
        }
    }

    // ------------------------------------------------------------------ librería

    private sealed record TemplatePort(int Number, PortMedium Medium, RackFace Face, int Row, int Column, bool PoE, string? Label = null);

    private void BuildTemplates()
    {
        static IEnumerable<TemplatePort> SwitchFront(int rj45, int sfp, bool poe)
        {
            for (var n = 1; n <= rj45; n++) yield return new TemplatePort(n, PortMedium.Rj45, RackFace.Front, n % 2 == 0 ? 1 : 0, (n - 1) / 2, poe);
            for (var i = 0; i < sfp; i++) yield return new TemplatePort(rj45 + 1 + i, PortMedium.SfpPlus, RackFace.Front, 0, rj45 / 2 + i, false);
        }

        static IEnumerable<TemplatePort> RowPorts(int count, RackFace face, PortMedium medium, int firstNumber = 1, string? label = null)
        {
            for (var i = 0; i < count; i++)
            {
                var second = count > 24 && i >= 24;
                yield return new TemplatePort(firstNumber + i, medium, face, second ? 1 : 0, second ? i - 24 : i, false, label);
            }
        }

        void Add(string vendor, string model, DeviceKind kind, int heightU, int depthMm, int watts, string notes, IEnumerable<TemplatePort> ports)
        {
            var template = new DeviceTemplateEntity
            {
                Id = SeedIds.Workspace($"template:{vendor}:{model}"),
                Vendor = vendor,
                Model = model,
                Kind = kind,
                HeightU = heightU,
                DepthMm = depthMm,
                PowerWatts = watts,
                Notes = notes,
                SortOrder = Templates.Count,
            };
            Templates.Add(template);
            var order = 0;
            foreach (var p in ports)
            {
                TemplatePorts.Add(new TemplatePortEntity
                {
                    TemplateId = template.Id, Face = p.Face, Number = p.Number, Medium = p.Medium, Row = p.Row, Column = p.Column,
                    PoE = p.PoE, Label = p.Label, SortOrder = order++,
                });
            }
        }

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
        Add("Genérico", "TRAY-1U-450", DeviceKind.Accessory, 1, 450, 0, "Bandeja rack 1U", Array.Empty<TemplatePort>());
        Add("Panduit", "NCMHAF1", DeviceKind.Accessory, 1, 100, 0, "Organizador de cables 1U", Array.Empty<TemplatePort>());
    }

    // ------------------------------------------------------------------ usuarios y roles

    private const Permission AllPermissions = Permission.View | Permission.EditRacks | Permission.EditCabling | Permission.EditNetworks
        | Permission.ManageUsers | Permission.ManageBilling | Permission.ImportExport;

    /// <summary>Permisos por defecto de un rol (igual que <c>MockWorkspaceStore.DefaultsFor</c>).</summary>
    internal static Permission DefaultsFor(UserRole role) => role switch
    {
        UserRole.Owner => AllPermissions,
        UserRole.Admin => AllPermissions & ~Permission.ManageBilling,
        UserRole.Technician => Permission.View | Permission.EditRacks | Permission.EditCabling | Permission.EditNetworks,
        _ => Permission.View,
    };

    private void BuildUsers()
    {
        void Role(string key, UserRole role, string name)
            => Roles.Add(new RoleEntity { Id = SeedIds.Workspace($"role:{key}"), Role = role, DisplayName = name, DefaultPermissions = DefaultsFor(role) });

        Role("owner", UserRole.Owner, "Propietario");
        Role("admin", UserRole.Admin, "Administrador");
        Role("technician", UserRole.Technician, "Técnico");
        Role("viewer", UserRole.Viewer, "Lector");

        // P1 · ORC-210: contraseña demo por rol (admin/editor/viewer, ver LocalPasswordHasher) y ámbito estructurado.
        void Add(string name, string email, UserRole role, bool active, DateTimeOffset? lastSeen, string scope,
            ScopeLevel level = ScopeLevel.Global, Guid? scopeResource = null)
            => Users.Add(new UserEntity
            {
                Id = SeedIds.Workspace($"user:{email}"), Name = name, Email = email, Role = role, Permissions = DefaultsFor(role),
                Active = active, LastSeen = lastSeen, Scope = scope, SortOrder = Users.Count,
                PasswordHash = Security.LocalPasswordHasher.DemoHashFor(role), ScopeLevel = level, ScopeResourceId = scopeResource,
            });
        var hqP1 = SeedIds.Workspace("floor:HQ:P1");

        Add("Ana Torres", "ana.torres@acme-industrial.es", UserRole.Owner, true, At(2026, 11, 27, 19, 10), "Acceso total · Acme Industrial S.L.");
        Add("Laura Gómez", "laura.gomez@acme-industrial.es", UserRole.Admin, true, At(2026, 11, 28, 9, 42), "Acceso total");
        Add("Iván Ruiz", "ivan.ruiz@acme-industrial.es", UserRole.Admin, true, At(2026, 11, 27, 18, 3), "Acceso total");
        Add("Carlos Méndez", "carlos.mendez@acme-industrial.es", UserRole.Technician, true, At(2026, 11, 26, 12, 30), "Escritura: HQ Madrid, Migración Barcelona", ScopeLevel.Site, _hqId);
        Add("Hugo Medina", "hugo.medina@acme-industrial.es", UserRole.Technician, true, At(2026, 11, 27, 12, 48), "Escritura: HQ Madrid · P1 Producción", ScopeLevel.Floor, hqP1);
        Add("Sara Benítez", "sara.benitez@acme-industrial.es", UserRole.Viewer, true, At(2026, 11, 25, 9, 0), "Lectura: HQ Madrid, Migración CPD 2027", ScopeLevel.Site, _hqId);
        Add("Javier Ruiz", "javier.ruiz@acme-industrial.es", UserRole.Viewer, true, At(2026, 11, 20, 16, 15), "Lectura: Renovación Wi-Fi 6E", ScopeLevel.Organization);
        Add("Nuria Peña", "nuria.pena@acme-industrial.es", UserRole.Viewer, false, At(2026, 10, 30, 11, 5), "Lectura: Acme Industrial (org.)", ScopeLevel.Organization);
    }

    // ------------------------------------------------------------------ proyectos

    private void BuildProjects()
    {
        var bySite = Sites.ToDictionary(s => s.Name, s => s.Id);
        Guid Rack(string name) => Racks.First(r => r.Name == name).Id;

        void Add(string code, string name, Guid[] sites, Guid[] racks, DateOnly created, string status, string summary)
        {
            var id = SeedIds.Workspace($"project:{code}");
            Projects.Add(new ProjectEntity
            {
                Id = id, Code = code, Name = name, Customer = "Acme Industrial S.L.", Created = created, Status = status, Summary = summary,
            });
            for (var i = 0; i < sites.Length; i++) ProjectSites.Add(new ProjectSiteEntity { ProjectId = id, SiteId = sites[i], SortOrder = i });
            for (var i = 0; i < racks.Length; i++) ProjectRacks.Add(new ProjectRackEntity { ProjectId = id, RackId = racks[i], SortOrder = i });
        }

        Add("PRJ-2026-001", "HQ Madrid 2026", new[] { _hqId }, new[] { Rack("RACK-CPD-01"), Rack("RACK-P1-01") }, new DateOnly(2026, 1, 12), "Activo",
            "Documentación completa de la sede central: CPD · MDF, cuarto técnico P1, rosetas y VLANs.");
        Add("PRJ-2026-002", "Migración Barcelona", new[] { bySite["Delegación Barcelona"] }, Array.Empty<Guid>(), new DateOnly(2026, 6, 3), "Activo",
            "Traslado del CPD de la delegación y nuevo cableado Cat6A.");
        Add("PRJ-2026-003", "Renovación Wi-Fi 6E", new[] { _hqId, bySite["Oficina Bilbao"], bySite["Centro Logístico Valencia"] }, Array.Empty<Guid>(), new DateOnly(2026, 9, 15), "Activo",
            "Sustitución de APs por modelos 6 GHz y revisión de SSID Acme-Corp / Acme-Guest / Acme-IoT.");
        Add("PRJ-2027-001", "Migración CPD 2027", new[] { _hqId }, Array.Empty<Guid>(), new DateOnly(2026, 11, 20), "Borrador",
            "Borrador: consolidación de racks en el nuevo CPD.");
    }

    // ------------------------------------------------------------------ pagos y suscripciones 24x7

    private void BuildBilling()
    {
        void Plan(SubscriptionPlan plan, string name, decimal price, string sla, params string[] features)
            => Plans.Add(new PlanEntity { Plan = plan, Name = name, MonthlyPrice = price, SlaBadge = sla, Features = features.ToList(), SortOrder = Plans.Count });

        Plan(SubscriptionPlan.Basic, "Básico", 49m, "SLA 8×5 · siguiente día laborable", "1 local", "Inventario de racks y rosetas", "Soporte por correo");
        Plan(SubscriptionPlan.Pro, "Profesional", 190m, "SLA 8×5 · 4 h", "Locales ilimitados", "Planos y trazado UTP", "Redes LAN/VLAN/WLAN", "Soporte telefónico laborable");
        Plan(SubscriptionPlan.Support24x7, "Asistencia 24x7", 590m, "24x7 · SLA Crítico 15 min", "Todo lo de Profesional", "Línea 24x7", "Técnico asignado", "Trato especial y protocolo VIP");

        void Add(string key, string name, string taxId, string email, string phone, string contact, SubscriptionPlan plan, SubscriptionStatus status,
            DateOnly renews, decimal monthly, string lastInvoiceStatus, string specialCare, string siteLocation)
        {
            var id = SeedIds.Workspace($"customer:{key}");
            Customers.Add(new CustomerEntity
            {
                Id = id, Name = name, TaxIdMasked = taxId, Email = email, Phone = phone, SiteLocation = siteLocation,
                SpecialCareNotes = specialCare, ContactName = contact, SortOrder = Customers.Count,
            });
            Subscriptions.Add(new SubscriptionEntity
            {
                Id = SeedIds.Workspace($"subscription:{key}"), CustomerId = id, Plan = plan, Status = status, Renews = renews,
                Support24x7Included = plan == SubscriptionPlan.Support24x7,
            });
            for (var m = 0; m < 3; m++)
            {
                var number = $"FAC-2026-{Customers.Count:00}{9 + m:00}";
                Invoices.Add(new InvoiceEntity
                {
                    Id = SeedIds.Workspace($"invoice:{number}"), CustomerId = id, Number = number, IssuedOn = new DateOnly(2026, 9 + m, 1),
                    Amount = monthly, Status = m == 2 ? lastInvoiceStatus : "Pagada",
                });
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

    private void BuildActivity()
    {
        var n = 0;
        void Add(DateTimeOffset at, ActivitySeverity sev, ActivityCategory cat, string user, string message, string? target)
        {
            var u = Users.FirstOrDefault(x => x.Name == user);
            Activity.Add(new ActivityEntryEntity
            {
                Id = SeedIds.Workspace($"activity:{n++}"), At = at, Severity = sev, Category = cat, UserId = u?.Id, UserName = user,
                Message = message, Target = target,
            });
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

    // ------------------------------------------------------------------ configuración

    private void BuildSettings()
        => Settings = new AppSettingsEntity
        {
            Id = AppSettingsEntity.SingletonId,
            Theme = "Dark",
            // UX · ORC-235: OpenStreetMap Raster es el mapa por defecto (la URL de estilo vectorial queda como dato heredado).
            MapProvider = MapProvider.OsmRaster,
            MapStyleUrl = "https://demotiles.maplibre.org/style.json",
            MapTileUrlTemplate = "https://tile.openstreetmap.org/{z}/{x}/{y}.png",
            MapAttribution = "© OpenStreetMap contributors",
            MapCenterLatitude = 40.4168,
            MapCenterLongitude = -3.7038,
            MapDefaultZoom = 6,
        };
}
