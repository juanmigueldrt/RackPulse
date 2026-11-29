using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Commands;

/// <summary>
/// Genera los <see cref="PortEntity"/> de un equipo nuevo, a partir de una plantilla de la librería o de un
/// <see cref="DevicePortProfile"/>. Rejillas iguales a la semilla de la Fase 1: switch en dos filas (impares arriba),
/// SFP+ a la derecha; patch panel 24 por fila con regleta trasera gemela; router/firewall en una fila con WAN en el 1.
/// </summary>
internal static class DevicePortFactory
{
    /// <summary>Resuelve el perfil efectivo.</summary>
    public static DevicePortProfile Resolve(DeviceKind kind, int heightU, DevicePortProfile profile)
    {
        if (profile != DevicePortProfile.Auto) return profile;
        return kind switch
        {
            DeviceKind.Switch => heightU >= 2 ? DevicePortProfile.Switch48 : DevicePortProfile.Switch24,
            DeviceKind.PatchPanel => heightU >= 2 ? DevicePortProfile.PatchPanel48 : DevicePortProfile.PatchPanel24,
            DeviceKind.Router => DevicePortProfile.Router,
            DeviceKind.Firewall => DevicePortProfile.Firewall,
            DeviceKind.Server => DevicePortProfile.Server,
            DeviceKind.Ups => DevicePortProfile.Ups,
            _ => DevicePortProfile.None,
        };
    }

    /// <summary>Modelo genérico legible para un perfil.</summary>
    public static string DefaultModel(DevicePortProfile profile, int rj45, int sfp, bool poe) => profile switch
    {
        DevicePortProfile.Switch24 or DevicePortProfile.Switch48 => $"Switch {rj45}{(poe ? " PoE" : string.Empty)}{(sfp > 0 ? $" + {sfp} SFP+" : string.Empty)}",
        DevicePortProfile.PatchPanel24 or DevicePortProfile.PatchPanel48 => $"Patch Panel Cat6A {rj45}p",
        DevicePortProfile.Router => $"Router {rj45} RJ45{(sfp > 0 ? $" + {sfp} SFP+" : string.Empty)}",
        DevicePortProfile.Firewall => $"Firewall {rj45} RJ45{(sfp > 0 ? $" + {sfp} SFP+" : string.Empty)}",
        DevicePortProfile.Server => "Servidor rack",
        DevicePortProfile.Ups => "SAI rack",
        _ => "Accesorio",
    };

    /// <summary>Número por defecto de RJ45 y SFP+ de un perfil.</summary>
    public static (int Rj45, int Sfp) DefaultCounts(DevicePortProfile profile) => profile switch
    {
        DevicePortProfile.Switch24 => (24, 4),
        DevicePortProfile.Switch48 => (48, 4),
        DevicePortProfile.PatchPanel24 => (24, 0),
        DevicePortProfile.PatchPanel48 => (48, 0),
        DevicePortProfile.Router or DevicePortProfile.Firewall => (8, 2),
        DevicePortProfile.Server => (2, 2),
        DevicePortProfile.Ups => (1, 0),
        _ => (0, 0),
    };

    /// <summary>Puertos de un perfil.</summary>
    public static List<PortEntity> FromProfile(Guid deviceId, DevicePortProfile profile, int rj45, int sfp, bool poe)
    {
        var ports = new List<PortEntity>();
        rj45 = Math.Max(0, rj45);
        sfp = Math.Max(0, sfp);
        switch (profile)
        {
            case DevicePortProfile.Switch24:
            case DevicePortProfile.Switch48:
                for (var n = 1; n <= rj45; n++)
                {
                    ports.Add(Port(deviceId, RackFace.Front, n, PortMedium.Rj45, "1GbE", poe, n % 2 == 0 ? 1 : 0, (n - 1) / 2));
                }
                for (var i = 0; i < sfp; i++)
                {
                    ports.Add(Port(deviceId, RackFace.Front, rj45 + 1 + i, PortMedium.SfpPlus, "10GbE SFP+", false, 0, (rj45 + 1) / 2 + i));
                }
                break;

            case DevicePortProfile.PatchPanel24:
            case DevicePortProfile.PatchPanel48:
                for (var n = 1; n <= rj45; n++)
                {
                    var row = (n - 1) / 24;
                    var column = (n - 1) % 24;
                    ports.Add(Port(deviceId, RackFace.Front, n, PortMedium.Rj45, null, false, row, column));
                    ports.Add(Port(deviceId, RackFace.Back, n, PortMedium.Rj45, null, false, row, column));
                }
                break;

            case DevicePortProfile.Router:
            case DevicePortProfile.Firewall:
                for (var n = 1; n <= rj45; n++)
                {
                    ports.Add(Port(deviceId, RackFace.Front, n, PortMedium.Rj45, "1GbE", false, 0, n - 1, n == 1 ? "WAN" : $"LAN {n - 1}"));
                }
                for (var i = 0; i < sfp; i++)
                {
                    var n = rj45 + 1 + i;
                    ports.Add(Port(deviceId, RackFace.Front, n, PortMedium.SfpPlus, "10GbE SFP+", false, 0, n - 1));
                }
                break;

            case DevicePortProfile.Server:
                ports.Add(Port(deviceId, RackFace.Back, 1, PortMedium.Rj45, "1GbE", false, 0, 0, "Mgmt"));
                for (var n = 2; n <= rj45 + 1; n++)
                {
                    ports.Add(Port(deviceId, RackFace.Back, n, PortMedium.Rj45, "1GbE", false, 0, n - 1));
                }
                for (var i = 0; i < sfp; i++)
                {
                    var n = rj45 + 2 + i;
                    ports.Add(Port(deviceId, RackFace.Back, n, PortMedium.SfpPlus, "10GbE SFP+", false, 0, n - 1));
                }
                break;

            case DevicePortProfile.Ups:
                for (var n = 1; n <= rj45; n++)
                {
                    ports.Add(Port(deviceId, RackFace.Back, n, PortMedium.Rj45, "100MbE", false, 0, n - 1, n == 1 ? "Mgmt" : null));
                }
                break;
        }
        return ports;
    }

    /// <summary>
    /// Puertos copiados de una plantilla. Si es un patch panel sin cara trasera definida, se añade la regleta trasera
    /// gemela (mismo número y rejilla) para que el cableado estructurado tenga dónde terminar.
    /// </summary>
    public static List<PortEntity> FromTemplate(Guid deviceId, DeviceKind kind, IReadOnlyList<TemplatePortEntity> templatePorts)
    {
        var ports = templatePorts.OrderBy(p => p.SortOrder).Select(p => Port(
            deviceId, p.Face, p.Number, p.Medium,
            kind == DeviceKind.PatchPanel ? null : p.Medium == PortMedium.SfpPlus ? "10GbE SFP+" : "1GbE",
            p.PoE, p.Row, p.Column, p.Label)).ToList();
        if (kind == DeviceKind.PatchPanel && ports.All(p => p.Face == RackFace.Front))
        {
            ports.AddRange(ports.ToList().Select(f => Port(deviceId, RackFace.Back, f.Number, PortMedium.Rj45, null, false, f.Row, f.Column)));
        }
        return ports;
    }

    private static PortEntity Port(Guid deviceId, RackFace face, int number, PortMedium medium, string? speed, bool poe, int row, int column, string? label = null) => new()
    {
        Id = Guid.NewGuid(),
        DeviceId = deviceId,
        Face = face,
        Number = number,
        Label = label,
        Medium = medium,
        State = PortLinkState.Free,
        SpeedLabel = speed,
        PoE = poe,
        Row = row,
        Column = column,
    };
}
