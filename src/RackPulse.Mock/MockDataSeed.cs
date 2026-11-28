using System.Security.Cryptography;
using System.Text;
using RackPulse.Contracts;

namespace RackPulse.Mock;

/// <summary>
/// Construye los datos simulados de la Fase 1 de forma determinista (sin Guid aleatorios ni Random).
///
/// Casos obligatorios (todos en RACK-CPD-01 salvo indicación):
/// 1. Cadena completa: SW-Core-01 puerto 14 - PP-01 puerto 14 - roseta R-114 - PC-REC-002 (PC, Recepción).
/// 2. MissingPatchCord: PP-02 puerto 5 - roseta R-128 - AP-P1-SalaReuniones-03 (Punto de Acceso). No hay latiguillo; SW-Core-01 puerto 29 queda libre.
/// 3. NoWallOutlet: SW-Core-01 puerto 24 - PP-01 puerto 24, que no tiene roseta.
/// 4. NoEndpoint: SW-Core-01 puerto 20 - PP-01 puerto 20 - roseta R-120, sin equipo.
/// 5. Free: SW-Core-01 puerto 29, sin cable.
/// 6. Uplink SFP+: SW-Core-01 puerto 49 - SW-Core-02 puerto 49 (10GbE SFP+), Complete.
/// 7. PoE: SW-Core-01 puerto 1 (PoE) - PP-01 puerto 1 - roseta R-101 - CAM-Entrada-01 (Cámara IP).
/// 8. Simetría: PP-01 puerto 14 devuelve los mismos hops que SW-Core-01 puerto 14.
///
/// Racks: RACK-CPD-01 (42U, Planta 0 - CPD) y RACK-P1-01 (24U, Planta 1 - Cuarto técnico).
/// Los puertos de switch ocupados (con latiguillo) van entre el 55 % y el 75 % del total de RJ45 de switch.
/// </summary>
internal static class MockDataSeed
{
    /// <summary>Área física donde se instala una roseta, con el tipo de equipo final que suele haber.</summary>
    private sealed record Area(string Location, EndpointKind? Kind, string Prefix);

    /// <summary>Áreas que se reparten cíclicamente entre las rosetas. Las que tienen Kind nulo no tienen equipo.</summary>
    private static readonly Area[] Areas =
    {
        new("Planta 0 - Entrada", EndpointKind.IpCamera, "CAM-Entrada"),
        new("Planta 0 - Recepción", EndpointKind.Pc, "PC-REC"),
        new("Planta 0 - Almacén", EndpointKind.Printer, "PRN-P0-Almacen"),
        new("Planta 1 - Sala Reuniones", EndpointKind.AccessPoint, "AP-P1-SalaReuniones"),
        new("Planta 1 - Pasillo", EndpointKind.AccessPoint, "AP-P1-Pasillo"),
        new("Planta 1 - Recepción", EndpointKind.Pc, "PC-P1-REC"),
        new("Planta 1 - Cuarto técnico", null, string.Empty),
        new("Planta 2 - Administración", EndpointKind.Pc, "PC-ADM"),
        new("Planta 2 - Contabilidad", EndpointKind.Pc, "PC-CON"),
        new("Planta 2 - Dirección", null, string.Empty),
        new("Planta 2 - Sala de impresión", EndpointKind.Printer, "PRN-P2-Color"),
        new("Planta 2 - Pasillo", EndpointKind.AccessPoint, "AP-P2-Pasillo"),
    };

    /// <summary>Nombres ficticios para asignar a los equipos de oficina.</summary>
    private static readonly string[] People =
    {
        "Marta Sánchez", "Javier Ortega", "Lucía Ramírez", "Hugo Medina",
        "Elena Vidal", "Pablo Ibáñez", "Carmen Lozano", "Iván Ruiz",
        "Sara Benítez", "Álvaro Castro", "Nuria Peña", "Diego Molina",
    };

    /// <summary>Paneles con roseta asociada: nombre del panel y número de puertos con roseta (1..N).</summary>
    private static readonly (string Panel, int Ports)[] OutletRanges =
    {
        ("PP-01", 23),
        ("PP-02", 23),
        ("PP-03", 40),
        ("PP-P1-01", 20),
    };

    /// <summary>Número de la roseta (orden global) que se deja sin equipo a propósito (caso NoEndpoint).</summary>
    private const int NoEndpointOutlet = 20;

    /// <summary>Construye el modelo completo de datos simulados.</summary>
    /// <param name="includePerfRack">Si es verdadero (o si RACKPULSE_PERF=1), añade RACK-PERF-42U con 1.616 puertos.</param>
    /// <returns>El modelo listo para calcular las trazas.</returns>
    public static MockModel Build(bool? includePerfRack = null)
    {
        var addPerfRack = includePerfRack ?? string.Equals(
            Environment.GetEnvironmentVariable("RACKPULSE_PERF"),
            "1",
            StringComparison.Ordinal);
        var cords = new Dictionary<PortId, PortId>();
        void Link(string deviceA, int portA, string deviceB, int portB)
        {
            var a = PortOf(deviceA, portA);
            var b = PortOf(deviceB, portB);
            cords[a] = b;
            cords[b] = a;
        }

        // Rack A: RACK-CPD-01 (42U). U1 es la posición más baja; los equipos se reparten en la parte alta.
        var rackA = RackIdFor("RACK-CPD-01");
        var rackAdevices = new List<MockDevice>
        {
            ActiveDevice(rackA, "RT-Edge-01", DeviceKind.Router, "Router 8 RJ45 + 2 SFP+", 42, 8, 2, false),
            ActiveDevice(rackA, "SW-Core-01", DeviceKind.Switch, "Switch 48 PoE + 4 SFP+", 38, 48, 4, true),
            ActiveDevice(rackA, "SW-Core-02", DeviceKind.Switch, "Switch 48 + 4 SFP+", 37, 48, 4, false),
            PanelDevice(rackA, "PP-01", "Patch Panel Cat6 24p", 35, 1, 24),
            PanelDevice(rackA, "PP-02", "Patch Panel Cat6 24p", 34, 1, 24),
            ActiveDevice(rackA, "SW-Access-01", DeviceKind.Switch, "Switch 24 PoE + 2 SFP+", 32, 24, 2, true),
            PanelDevice(rackA, "PP-03", "Patch Panel Cat6 48p 2U", 29, 2, 48),
        };

        // Rack B: RACK-P1-01 (24U).
        var rackB = RackIdFor("RACK-P1-01");
        var rackBdevices = new List<MockDevice>
        {
            ActiveDevice(rackB, "RT-P1-01", DeviceKind.Router, "Router 8 RJ45 + 2 SFP+", 24, 8, 2, false),
            ActiveDevice(rackB, "SW-P1-01", DeviceKind.Switch, "Switch 24 PoE + 2 SFP+", 20, 24, 2, true),
            PanelDevice(rackB, "PP-P1-01", "Patch Panel Cat6 24p", 18, 1, 24),
        };

        var racks = new List<MockRack>
        {
            new(rackA, "RACK-CPD-01", "Planta 0 - CPD", 42, rackAdevices),
            new(rackB, "RACK-P1-01", "Planta 1 - Cuarto técnico", 24, rackBdevices),
        };

        // Latiguillos switch-panel del rack A.
        for (var p = 1; p <= 24; p++) Link("SW-Core-01", p, "PP-01", p);
        for (var p = 25; p <= 36; p++)
        {
            if (p != 29) Link("SW-Core-01", p, "PP-02", p - 24); // SW-Core-01 puerto 29 queda libre (caso Free)
        }
        for (var p = 1; p <= 24; p++) Link("SW-Core-02", p, "PP-03", p);
        for (var p = 25; p <= 34; p++) Link("SW-Core-02", p, "PP-02", p - 12);
        for (var p = 1; p <= 16; p++) Link("SW-Access-01", p, "PP-03", p + 24);

        // Uplinks SFP+ del rack A.
        Link("SW-Core-01", 49, "SW-Core-02", 49);
        Link("SW-Core-01", 50, "SW-Access-01", 25);
        Link("SW-Core-02", 50, "SW-Access-01", 26);
        Link("SW-Core-01", 51, "RT-Edge-01", 9);

        // Latiguillos y uplink del rack B.
        for (var p = 1; p <= 16; p++) Link("SW-P1-01", p, "PP-P1-01", p);
        Link("SW-P1-01", 25, "RT-P1-01", 9);

        // Rosetas y equipos finales. Cada roseta va cableada a un puerto de panel (orden global k = 1..N).
        var outlets = new List<MockOutlet>();
        var endpoints = new List<MockEndpoint>();
        var outletByPanelPort = new Dictionary<PortId, OutletId>();
        var endpointByOutlet = new Dictionary<OutletId, EndpointId>();
        var nameCounters = new Dictionary<string, int>();
        var hostCounters = new Dictionary<int, int>();
        var k = 0;
        foreach (var (panel, ports) in OutletRanges)
        {
            for (var n = 1; n <= ports; n++)
            {
                k++;
                var code = $"R-{100 + k}";
                var area = Areas[(k - 1) % Areas.Length];
                var outletId = new OutletId(Det($"outlet:{code}"));
                outlets.Add(new MockOutlet(outletId, code, area.Location));
                outletByPanelPort[PortOf(panel, n)] = outletId;

                if (area.Kind is null || k == NoEndpointOutlet) continue;
                var kind = area.Kind.Value;

                var count = nameCounters.GetValueOrDefault(area.Prefix) + 1;
                nameCounters[area.Prefix] = count;
                var name = kind == EndpointKind.Pc
                    ? $"{area.Prefix}-{count:000}"
                    : $"{area.Prefix}-{count:00}";

                var subnet = SubnetOf(kind);
                var host = hostCounters.GetValueOrDefault(subnet, 10) + 1;
                hostCounters[subnet] = host;

                var index = endpoints.Count + 1;
                var macHigh = (index >> 8) & 0xFF;
                var macLow = index & 0xFF;
                var mac = $"02:4E:4D:00:{macHigh:X2}:{macLow:X2}";

                var endpointId = new EndpointId(Det($"endpoint:{name}"));
                endpoints.Add(new MockEndpoint(
                    endpointId,
                    name,
                    kind,
                    $"10.1.{subnet}.{host}",
                    mac,
                    AssignedFor(area, kind, count, index)));
                endpointByOutlet[outletId] = endpointId;
            }
        }

        if (addPerfRack)
        {
            AddPerfRack42U(racks, cords, outlets, endpoints, outletByPanelPort, endpointByOutlet, Link);
        }

        return new MockModel(
            racks,
            outlets,
            endpoints,
            cords,
            outletByPanelPort,
            endpointByOutlet,
            new HashSet<PortId> { PortOf("SW-Core-02", 47), PortOf("SW-Core-02", 48) });
    }

    /// <summary>
    /// Añade el rack denso RACK-PERF-42U (ADR-002 §9): 16 switches 48+4 SFP+ (1U), 16 paneles 48p (1U),
    /// 2 routers 8p (1U) y 8U libres = 42U y 1.616 puertos totales.
    /// </summary>
    private static void AddPerfRack42U(
        List<MockRack> racks,
        Dictionary<PortId, PortId> cords,
        List<MockOutlet> outlets,
        List<MockEndpoint> endpoints,
        Dictionary<PortId, OutletId> outletByPanelPort,
        Dictionary<OutletId, EndpointId> endpointByOutlet,
        Action<string, int, string, int> link)
    {
        var perfRack = RackIdFor("RACK-PERF-42U");
        var devices = new List<MockDevice>
        {
            ActiveDevice(perfRack, "RT-PERF-01", DeviceKind.Router, "Router 8 RJ45", 42, 8, 0, false),
            ActiveDevice(perfRack, "RT-PERF-02", DeviceKind.Router, "Router 8 RJ45", 41, 8, 0, false),
        };

        var u = 40;
        for (var i = 1; i <= 16; i++)
        {
            var swName = $"SW-PERF-{i:00}";
            var ppName = $"PP-PERF-{i:00}";
            devices.Add(ActiveDevice(perfRack, swName, DeviceKind.Switch, "Switch 48 PoE + 4 SFP+", u--, 48, 4, i % 2 == 1));
            devices.Add(PanelDevice(perfRack, ppName, "Patch Panel Cat6A 48p 1U", u--, 1, 48));

            for (var p = 1; p <= 48; p++)
            {
                var outletCode = $"RP-{i:00}-{p:00}";
                var outletId = new OutletId(Det($"outlet:{outletCode}"));

                if (p <= 34)
                {
                    // ~70% traza completa
                    link(swName, p, ppName, p);
                    var area = Areas[(i * 48 + p) % Areas.Length];
                    outlets.Add(new MockOutlet(outletId, outletCode, area.Location));
                    outletByPanelPort[PortOf(ppName, p)] = outletId;
                    var epName = $"EP-PERF-{i:00}-{p:00}";
                    var epId = new EndpointId(Det($"endpoint:{epName}"));
                    var kind = area.Kind ?? EndpointKind.Pc;
                    endpoints.Add(new MockEndpoint(epId, epName, kind, $"10.2.{i}.{p + 10}", $"02:4E:4D:{i:X2}:00:{p:X2}", "Benchmark M2-11"));
                    endpointByOutlet[outletId] = epId;
                }
                else if (p <= 38)
                {
                    // MissingPatchCord: panel -> roseta -> equipo, sin latiguillo
                    outlets.Add(new MockOutlet(outletId, outletCode, "Planta Perf - Zona B"));
                    outletByPanelPort[PortOf(ppName, p)] = outletId;
                    var epName = $"EP-PERF-ORPHAN-{i:00}-{p:00}";
                    var epId = new EndpointId(Det($"endpoint:{epName}"));
                    endpoints.Add(new MockEndpoint(epId, epName, EndpointKind.Pc, $"10.2.{i}.{p + 10}", $"02:4E:4D:{i:X2}:01:{p:X2}", "Sin latiguillo"));
                    endpointByOutlet[outletId] = epId;
                }
                else if (p <= 41)
                {
                    // NoWallOutlet: latiguillo sin roseta
                    link(swName, p, ppName, p);
                }
                else if (p <= 44)
                {
                    // NoEndpoint: latiguillo + roseta sin equipo
                    link(swName, p, ppName, p);
                    outlets.Add(new MockOutlet(outletId, outletCode, "Planta Perf - Zona C"));
                    outletByPanelPort[PortOf(ppName, p)] = outletId;
                }
                // 45..48: Free
            }

            if (i < 16)
            {
                link(swName, 49, $"SW-PERF-{i + 1:00}", 50);
            }
        }

        // 16 switches * 52 + 16 panels * 48 + 2 routers * 8 = 832 + 768 + 16 = 1616 puertos
        // 34U ocupadas (U9..U42), 8U libres (U1..U8)
        racks.Add(new MockRack(perfRack, "RACK-PERF-42U", "CPD Benchmark (42U · 1.616 puertos)", 42, devices));
    }

    /// <summary>Crea un switch o router con sus puertos RJ45 y SFP+.</summary>
    private static MockDevice ActiveDevice(
        RackId rack, string name, DeviceKind kind, string model, int positionU, int rj45Count, int sfpCount, bool poe)
    {
        var device = DeviceIdFor(name);
        var ports = new List<MockPort>();
        for (var n = 1; n <= rj45Count; n++)
        {
            // Switch: impares en la fila 0 y pares en la fila 1. Router: una sola fila.
            var row = kind == DeviceKind.Switch && n % 2 == 0 ? 1 : 0;
            var column = kind == DeviceKind.Switch ? (n - 1) / 2 : n - 1;
            ports.Add(new MockPort(PortOf(name, n), device, n, PortMedium.Rj45, "1GbE", poe, row, column));
        }
        for (var i = 0; i < sfpCount; i++)
        {
            var n = rj45Count + 1 + i;
            var column = kind == DeviceKind.Switch ? rj45Count / 2 + i : n - 1;
            ports.Add(new MockPort(PortOf(name, n), device, n, PortMedium.SfpPlus, "10GbE SFP+", false, 0, column));
        }
        return new MockDevice(device, rack, name, kind, model, positionU, 1, ports);
    }

    /// <summary>Crea un panel de parcheo. Con 2U y más de 24 puertos, los puertos 25..N van en la fila 1.</summary>
    private static MockDevice PanelDevice(RackId rack, string name, string model, int positionU, int heightU, int ports)
    {
        var device = DeviceIdFor(name);
        var list = new List<MockPort>();
        for (var n = 1; n <= ports; n++)
        {
            var second = ports > 24 && n > 24;
            list.Add(new MockPort(
                PortOf(name, n),
                device,
                n,
                PortMedium.Rj45,
                null,
                false,
                second ? 1 : 0,
                second ? n - 25 : n - 1));
        }
        return new MockDevice(device, rack, name, DeviceKind.PatchPanel, model, positionU, heightU, list);
    }

    /// <summary>Texto del nombre del puesto o del área para el campo AssignedTo.</summary>
    private static string AssignedFor(Area area, EndpointKind kind, int count, int index) => kind switch
    {
        EndpointKind.Pc when area.Location.Contains("Recepción") => $"Recepción · Puesto {count}",
        EndpointKind.Pc => People[index % People.Length],
        EndpointKind.IpCamera => "Seguridad",
        _ => "Uso compartido",
    };

    /// <summary>Subred de la VLAN del equipo final: 10 Wi-Fi, 20 datos, 30 cámaras.</summary>
    private static int SubnetOf(EndpointKind kind) => kind switch
    {
        EndpointKind.AccessPoint => 10,
        EndpointKind.IpCamera => 30,
        _ => 20,
    };

    private static RackId RackIdFor(string code) => new(Det($"rack:{code}"));

    private static DeviceId DeviceIdFor(string name) => new(Det($"device:{name}"));

    private static PortId PortOf(string device, int number) => new(Det($"port:{device}:{number}"));

    /// <summary>Guid determinista derivado de una clave estable (SHA-256 truncado a 128 bits).</summary>
    private static Guid Det(string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes("rackpulse/" + key));
        return new Guid(hash[..16]);
    }
}
