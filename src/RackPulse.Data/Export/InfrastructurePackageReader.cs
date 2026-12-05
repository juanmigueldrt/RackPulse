using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RackPulse.Contracts.Export;

namespace RackPulse.Data.Export;

/// <summary>Resultado de leer un documento JSON de importación.</summary>
/// <param name="Package">Paquete normalizado, o nulo si el documento no se pudo interpretar.</param>
/// <param name="SourceFormat">Formato detectado («rackpulse.infrastructure», «rackpulse-sqlite» o vacío).</param>
/// <param name="SchemaVersion">Versión leída (0 si no se pudo leer).</param>
/// <param name="Errors">Errores de formato.</param>
internal sealed record InfrastructurePackageReadResult(
    InfrastructureExportPackage? Package,
    string SourceFormat,
    int SchemaVersion,
    IReadOnlyList<string> Errors);

/// <summary>
/// Opciones <c>System.Text.Json</c> del formato y lector tolerante: primero inspecciona <c>format</c> y
/// <c>schemaVersion</c> con <see cref="JsonDocument"/> (para rechazar versiones futuras con un mensaje claro aunque su
/// estructura haya cambiado) y después deserializa.
/// </summary>
/// <remarks>
/// Unificación con el backup completo heredado <c>rackpulse-sqlite</c> v2 (<c>SqliteDataExchangeService</c>): sus filas
/// de entidad tienen los mismos nombres de propiedad que este formato, así que su subconjunto de infraestructura se lee
/// directamente como un paquete <see cref="InfrastructureExportScope.FullInfrastructure"/>. Usuarios, proyectos,
/// facturación, actividad y ajustes de ese backup se ignoran aquí (los sigue restaurando su propio servicio).
/// </remarks>
internal static class InfrastructurePackageReader
{
    /// <summary>Formato del backup completo heredado.</summary>
    public const string LegacyFormatName = "rackpulse-sqlite";

    /// <summary>Única versión del backup heredado con conexiones físicas.</summary>
    public const int LegacySupportedVersion = 2;

    /// <summary>Opciones de escritura y lectura del formato.</summary>
    public static JsonSerializerOptions JsonOptions { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            WriteIndented = true,
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            NumberHandling = JsonNumberHandling.Strict,
            // Acentos y «» legibles en el archivo (el JSON sigue siendo válido; no se incrusta en HTML).
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }

    /// <summary>Serializa un paquete.</summary>
    /// <param name="package">Paquete.</param>
    /// <returns>JSON indentado.</returns>
    public static string Serialize(InfrastructureExportPackage package) => JsonSerializer.Serialize(package, JsonOptions);

    /// <summary>Lee y normaliza un documento.</summary>
    /// <param name="json">Texto JSON.</param>
    /// <returns>Resultado.</returns>
    public static InfrastructurePackageReadResult Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Fail(string.Empty, 0, "El archivo está vacío.");
        }

        string format;
        int version;
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return Fail(string.Empty, 0, "El archivo no es una exportación de RackPulse: el JSON raíz debe ser un objeto.");
            }

            format = TryGetString(doc.RootElement, "format") ?? string.Empty;
            var versionProperty = format == LegacyFormatName ? "version" : "schemaVersion";
            if (!TryGetInt(doc.RootElement, versionProperty, out version))
            {
                return Fail(format, 0, string.IsNullOrEmpty(format)
                    ? $"El archivo no es una exportación de infraestructura de RackPulse: falta la propiedad «format» (\"{InfrastructureExportPackage.FormatName}\")."
                    : $"El archivo no indica una versión de esquema válida («{versionProperty}»).");
            }
        }
        catch (JsonException ex)
        {
            return Fail(string.Empty, 0, $"El archivo no es un JSON válido: {ex.Message}");
        }

        if (format == LegacyFormatName)
        {
            return ReadLegacy(json, version);
        }

        if (format != InfrastructureExportPackage.FormatName)
        {
            return Fail(format, version,
                $"Formato «{format}» no reconocido: se esperaba «{InfrastructureExportPackage.FormatName}».");
        }

        if (version > InfrastructureExportPackage.CurrentSchemaVersion)
        {
            return Fail(format, version, string.Create(CultureInfo.InvariantCulture,
                $"El archivo usa la versión de esquema {version}, posterior a la versión {InfrastructureExportPackage.CurrentSchemaVersion} que entiende esta versión de RackPulse. Actualiza RackPulse para poder importarlo."));
        }

        if (version < 1)
        {
            return Fail(format, version, string.Create(CultureInfo.InvariantCulture, $"Versión de esquema {version} no válida."));
        }

        InfrastructureExportPackage? package;
        try
        {
            package = JsonSerializer.Deserialize<InfrastructureExportPackage>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return Fail(format, version, $"El contenido no encaja con el esquema {version}: {ex.Message}");
        }

        if (package is null)
        {
            return Fail(format, version, "El archivo no contiene un paquete de infraestructura.");
        }

        var errors = new List<string>();
        package = Normalize(package, errors);
        return new InfrastructurePackageReadResult(package, format, version, errors);
    }

    private static InfrastructurePackageReadResult ReadLegacy(string json, int version)
    {
        if (version != LegacySupportedVersion)
        {
            return Fail(LegacyFormatName, version, string.Create(CultureInfo.InvariantCulture,
                $"Backup «{LegacyFormatName}» v{version} no compatible: solo se importa la v{LegacySupportedVersion} (la v1 de la Fase 1 no contiene las conexiones físicas)."));
        }

        LegacySnapshot? legacy;
        try
        {
            legacy = JsonSerializer.Deserialize<LegacySnapshot>(json, JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or InvalidOperationException)
        {
            return Fail(LegacyFormatName, version, $"El backup «{LegacyFormatName}» está dañado: {ex.Message}");
        }

        if (legacy is null)
        {
            return Fail(LegacyFormatName, version, "El backup está vacío.");
        }

        var package = new InfrastructureExportPackage
        {
            ExportedAtUtc = legacy.ExportedAt.ToUniversalTime(),
            Scope = InfrastructureExportScope.FullInfrastructure,
            Sites = legacy.Sites ?? new(),
            Floors = legacy.Floors ?? new(),
            Rooms = legacy.Rooms ?? new(),
            DeviceTemplates = legacy.DeviceTemplates ?? new(),
            TemplatePorts = legacy.TemplatePorts ?? new(),
            Networks = legacy.Networks ?? new(),
            Wlans = legacy.Wlans ?? new(),
            Racks = legacy.Racks ?? new(),
            Devices = legacy.Devices ?? new(),
            Ports = legacy.Ports ?? new(),
            Outlets = legacy.Outlets ?? new(),
            Endpoints = legacy.Endpoints ?? new(),
            Connections = legacy.Connections ?? new(),
            FloorPlanCables = legacy.CableRuns ?? new(),
            PortAssignments = legacy.PortAssignments ?? new(),
        };
        var errors = new List<string>();
        package = Normalize(package, errors);
        return new InfrastructurePackageReadResult(package, LegacyFormatName, version, errors);
    }

    /// <summary>Sustituye listas nulas por vacías, descarta filas nulas y comprueba enumeraciones definidas.</summary>
    private static InfrastructureExportPackage Normalize(InfrastructureExportPackage p, List<string> errors)
    {
        if (!Enum.IsDefined(p.Scope))
        {
            errors.Add($"Alcance «{p.Scope}» no válido.");
        }

        if (p.Scope == InfrastructureExportScope.SingleRack && p.SourceRackId is null)
        {
            errors.Add("El paquete es de un único rack pero no indica «sourceRackId».");
        }

        var n = p with
        {
            Sites = Clean(p.Sites, "Locales", errors),
            Floors = Clean(p.Floors, "Plantas", errors),
            Rooms = Clean(p.Rooms, "Habitaciones", errors),
            Furniture = Clean(p.Furniture, "Mobiliario", errors),
            Walls = Clean(p.Walls, "Paredes", errors),
            DeviceTemplates = Clean(p.DeviceTemplates, "Plantillas", errors),
            TemplatePorts = Clean(p.TemplatePorts, "Puertos de plantilla", errors),
            Networks = Clean(p.Networks, "Redes", errors),
            Wlans = Clean(p.Wlans, "WLAN", errors),
            Racks = Clean(p.Racks, "Racks", errors),
            Devices = Clean(p.Devices, "Equipos", errors),
            Ports = Clean(p.Ports, "Puertos", errors),
            Outlets = Clean(p.Outlets, "Rosetas", errors),
            Endpoints = Clean(p.Endpoints, "Equipos finales", errors),
            Connections = Clean(p.Connections, "Conexiones", errors),
            FloorPlanCables = Clean(p.FloorPlanCables, "Cables de plano", errors),
            PortAssignments = Clean(p.PortAssignments, "Asignaciones de red", errors),
        };

        foreach (var t in n.DeviceTemplates) CheckEnum(t.Kind, $"plantilla {t.Id}", errors);
        foreach (var t in n.TemplatePorts) { CheckEnum(t.Face, $"puerto de plantilla {t.TemplateId}", errors); CheckEnum(t.Medium, $"puerto de plantilla {t.TemplateId}", errors); }
        foreach (var x in n.Networks) CheckEnum(x.Kind, $"red {x.Id}", errors);
        foreach (var x in n.Wlans) { CheckEnum(x.Security, $"WLAN {x.Id}", errors); CheckEnum(x.Band, $"WLAN {x.Id}", errors); }
        foreach (var x in n.Devices) CheckEnum(x.Kind, $"equipo {x.Id}", errors);
        foreach (var x in n.Ports) { CheckEnum(x.Face, $"puerto {x.Id}", errors); CheckEnum(x.Medium, $"puerto {x.Id}", errors); CheckEnum(x.State, $"puerto {x.Id}", errors); }
        foreach (var x in n.Endpoints) CheckEnum(x.Kind, $"equipo final {x.Id}", errors);
        foreach (var x in n.Connections)
        {
            CheckEnum(x.Kind, $"conexión {x.Id}", errors);
            CheckEnum(x.Status, $"conexión {x.Id}", errors);
            if (x.Face is { } face) CheckEnum(face, $"conexión {x.Id}", errors);
        }

        foreach (var x in n.Furniture) CheckEnum(x.Kind, $"mueble {x.Id}", errors);
        foreach (var x in n.Walls) CheckEnum(x.Kind, $"pared {x.Id}", errors);
        foreach (var x in n.FloorPlanCables) CheckEnum(x.FirstBend, $"cable de plano {x.Id}", errors);
        return n;
    }

    private static IReadOnlyList<T> Clean<T>(IReadOnlyList<T?>? rows, string label, List<string> errors) where T : class
    {
        if (rows is null) return Array.Empty<T>();
        var result = new List<T>(rows.Count);
        var nulls = 0;
        foreach (var row in rows)
        {
            if (row is null) nulls++;
            else result.Add(row);
        }

        if (nulls > 0) errors.Add(string.Create(CultureInfo.InvariantCulture, $"{label}: {nulls} elemento(s) nulos en la lista."));
        return result;
    }

    private static void CheckEnum<TEnum>(TEnum value, string owner, List<string> errors) where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value)) errors.Add($"Valor «{value}» no válido para {typeof(TEnum).Name} en {owner}.");
    }

    private static string? TryGetString(JsonElement root, string name)
    {
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.String)
            {
                return property.Value.GetString();
            }
        }

        return null;
    }

    private static bool TryGetInt(JsonElement root, string name, out int value)
    {
        value = 0;
        foreach (var property in root.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase) && property.Value.ValueKind == JsonValueKind.Number)
            {
                return property.Value.TryGetInt32(out value);
            }
        }

        return false;
    }

    private static InfrastructurePackageReadResult Fail(string format, int version, string error)
        => new(null, format, version, new[] { error });

    /// <summary>Subconjunto de infraestructura del backup heredado <c>rackpulse-sqlite</c> v2 (resto de propiedades ignoradas).</summary>
    private sealed record LegacySnapshot
    {
        public string? Format { get; init; }
        public int Version { get; init; }
        public DateTimeOffset ExportedAt { get; init; }
        public List<SiteExportDto>? Sites { get; init; }
        public List<FloorExportDto>? Floors { get; init; }
        public List<RoomExportDto>? Rooms { get; init; }
        public List<DeviceTemplateExportDto>? DeviceTemplates { get; init; }
        public List<TemplatePortExportDto>? TemplatePorts { get; init; }
        public List<RackExportDto>? Racks { get; init; }
        public List<DeviceExportDto>? Devices { get; init; }
        public List<PortExportDto>? Ports { get; init; }
        public List<OutletExportDto>? Outlets { get; init; }
        public List<EndpointExportDto>? Endpoints { get; init; }
        public List<ConnectionExportDto>? Connections { get; init; }
        public List<CableRunExportDto>? CableRuns { get; init; }
        public List<NetworkExportDto>? Networks { get; init; }
        public List<WlanExportDto>? Wlans { get; init; }
        public List<PortAssignmentExportDto>? PortAssignments { get; init; }
    }
}
