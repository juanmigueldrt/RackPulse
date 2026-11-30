using RackPulse.Contracts.Commands;

namespace RackPulse.Contracts.Naming;

// P3 · ORC-224 — Esquema de nombres configurable (paleta de dispositivos del plano + Configuración).
// Tabla NamingSchemeRules (P3SchemaUpdate): una regla por (OrganizationId, Category); OrganizationId nulo = regla global
// (la única que se siembra). Resolución: regla de la organización activa → regla global → NamingSchemeDefaults.
// El formateo puro vive en RackPulse.Core.Naming.DeviceNameFormatter (mismo resultado que el código previo
// «{prefijo}-{rack sin "RACK-"}-{n:00}» de SqliteRackLayoutEditService/SqliteInfrastructureCommandService con las reglas
// por defecto → 0 regresiones).
//
// Tokens de Pattern: {prefix} {sep} {n} {rack} {room} {floor} {site}. {n} se rellena con ZeroPadding ceros.

/// <summary>Claves de categoría de las reglas.</summary>
public static class NamingCategory
{
    /// <summary>Prefijo de las categorías de equipos de rack («Device.Switch»…).</summary>
    public const string DevicePrefix = "Device.";

    /// <summary>Prefijo de las categorías de equipos finales («Endpoint.Pc»…).</summary>
    public const string EndpointPrefix = "Endpoint.";

    /// <summary>Racks.</summary>
    public const string Rack = "Rack";

    /// <summary>Rosetas.</summary>
    public const string Outlet = "Outlet";

    /// <summary>Categoría de un tipo de equipo de rack.</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Clave («Device.Switch»).</returns>
    public static string ForDevice(DeviceKind kind) => DevicePrefix + kind;

    /// <summary>Categoría de un tipo de equipo final.</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Clave («Endpoint.AccessPoint»).</returns>
    public static string ForEndpoint(EndpointKind kind) => EndpointPrefix + kind;
}

/// <summary>Regla de nombres de una categoría.</summary>
/// <param name="Id">Identificador (vacío en reglas aún no persistidas o por defecto).</param>
/// <param name="OrganizationId">Organización, o nula = global.</param>
/// <param name="Category">Categoría (<see cref="NamingCategory"/>).</param>
/// <param name="DisplayName">Nombre visible («Switch», «Punto de acceso»…).</param>
/// <param name="Prefix">Prefijo («SW»).</param>
/// <param name="Separator">Separador («-»; puede ser vacío).</param>
/// <param name="ZeroPadding">Dígitos mínimos del contador (0–6).</param>
/// <param name="StartIndex">Primer valor del contador (≥ 0).</param>
/// <param name="Pattern">Patrón con tokens, o nulo para el patrón por defecto de la categoría.</param>
/// <param name="SortOrder">Orden de presentación.</param>
public sealed record NamingSchemeRuleDto(
    NamingSchemeRuleId Id,
    OrganizationId? OrganizationId,
    string Category,
    string DisplayName,
    string Prefix,
    string Separator = "-",
    int ZeroPadding = 2,
    int StartIndex = 1,
    string? Pattern = null,
    int SortOrder = 0)
{
    /// <summary>Patrón efectivo (<see cref="Pattern"/> o el de la categoría).</summary>
    public string EffectivePattern => string.IsNullOrWhiteSpace(Pattern) ? NamingSchemeDefaults.DefaultPatternFor(Category) : Pattern!;
}

/// <summary>Configuración completa resuelta para una organización.</summary>
/// <param name="OrganizationId">Organización, o nula = global.</param>
/// <param name="Rules">Una regla por categoría (ya resuelta organización → global → defecto).</param>
public sealed record NamingSchemeConfigDto(OrganizationId? OrganizationId, IReadOnlyList<NamingSchemeRuleDto> Rules)
{
    /// <summary>Regla de una categoría, o la por defecto si falta.</summary>
    /// <param name="category">Categoría.</param>
    /// <returns>Regla.</returns>
    public NamingSchemeRuleDto RuleFor(string category)
        => Rules.FirstOrDefault(r => string.Equals(r.Category, category, StringComparison.OrdinalIgnoreCase))
           ?? NamingSchemeDefaults.RuleFor(category);
}

/// <summary>Contexto de un nombre a generar.</summary>
/// <param name="Category">Categoría (<see cref="NamingCategory"/>).</param>
/// <param name="RackId">Rack (equipos de rack: el contador es único dentro del rack), o nulo.</param>
/// <param name="FloorId">Planta (equipos finales, rosetas y racks colocados), o nula.</param>
/// <param name="RoomId">Sala, o nula.</param>
/// <param name="OrganizationId">Organización, o nula para la activa.</param>
public sealed record GenerateDeviceNameRequest(
    string Category,
    RackId? RackId = null,
    FloorId? FloorId = null,
    RoomId? RoomId = null,
    OrganizationId? OrganizationId = null);

/// <summary>Variables de sustitución de un patrón.</summary>
/// <param name="Rack">Código del rack (nombre sin «RACK-»), o nulo.</param>
/// <param name="Room">Nombre/código de la sala, o nulo.</param>
/// <param name="Floor">Código de la planta, o nulo.</param>
/// <param name="Site">Código del sitio, o nulo.</param>
public sealed record NamingContext(string? Rack = null, string? Room = null, string? Floor = null, string? Site = null)
{
    /// <summary>Contexto vacío.</summary>
    public static NamingContext Empty { get; } = new();
}

/// <summary>Reglas por defecto (equivalentes a los prefijos históricos).</summary>
public static class NamingSchemeDefaults
{
    /// <summary>Patrón por defecto de equipos de rack (histórico «SW-CPD-01»).</summary>
    public const string DevicePattern = "{prefix}{sep}{rack}{sep}{n}";

    /// <summary>Patrón por defecto del resto de categorías («AP-01», «R-114», «RACK-01», «TPV-01»).</summary>
    public const string SimplePattern = "{prefix}{sep}{n}";

    /// <summary>Patrón por defecto de una categoría.</summary>
    /// <param name="category">Categoría.</param>
    /// <returns>Patrón.</returns>
    public static string DefaultPatternFor(string category)
        => category.StartsWith(NamingCategory.DevicePrefix, StringComparison.OrdinalIgnoreCase) ? DevicePattern : SimplePattern;

    /// <summary>Reglas por defecto (globales, Id vacío), en orden de presentación.</summary>
    public static IReadOnlyList<NamingSchemeRuleDto> Rules { get; } = Build();

    /// <summary>Regla por defecto de una categoría (o genérica «EQ» si la categoría es desconocida).</summary>
    /// <param name="category">Categoría.</param>
    /// <returns>Regla.</returns>
    public static NamingSchemeRuleDto RuleFor(string category)
        => Rules.FirstOrDefault(r => string.Equals(r.Category, category, StringComparison.OrdinalIgnoreCase))
           ?? new NamingSchemeRuleDto(default, null, category, category, "EQ", SortOrder: 999);

    /// <summary>Prefijo histórico de un tipo de equipo de rack («SW», «RT», «PP», «SRV», «UPS», «FW», «ACC»).</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Prefijo.</returns>
    public static string DevicePrefixFor(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => "SW",
        DeviceKind.Router => "RT",
        DeviceKind.PatchPanel => "PP",
        DeviceKind.Server => "SRV",
        DeviceKind.Ups => "UPS",
        DeviceKind.Firewall => "FW",
        _ => "ACC",
    };

    private static IReadOnlyList<NamingSchemeRuleDto> Build()
    {
        var list = new List<NamingSchemeRuleDto>();
        var order = 0;
        void Add(string category, string display, string prefix, int pad) =>
            list.Add(new NamingSchemeRuleDto(default, null, category, display, prefix, "-", pad, 1, null, order++));

        Add(NamingCategory.ForDevice(DeviceKind.Switch), "Switch", DevicePrefixFor(DeviceKind.Switch), 2);
        Add(NamingCategory.ForDevice(DeviceKind.Router), "Router", DevicePrefixFor(DeviceKind.Router), 2);
        Add(NamingCategory.ForDevice(DeviceKind.PatchPanel), "Patch panel", DevicePrefixFor(DeviceKind.PatchPanel), 2);
        Add(NamingCategory.ForDevice(DeviceKind.Server), "Servidor", DevicePrefixFor(DeviceKind.Server), 2);
        Add(NamingCategory.ForDevice(DeviceKind.Ups), "SAI", DevicePrefixFor(DeviceKind.Ups), 2);
        Add(NamingCategory.ForDevice(DeviceKind.Firewall), "Firewall", DevicePrefixFor(DeviceKind.Firewall), 2);
        Add(NamingCategory.ForDevice(DeviceKind.Accessory), "Accesorio", DevicePrefixFor(DeviceKind.Accessory), 2);
        Add(NamingCategory.ForEndpoint(EndpointKind.Pc), "PC", "PC", 3);
        Add(NamingCategory.ForEndpoint(EndpointKind.AccessPoint), "Punto de acceso", "AP", 2);
        Add(NamingCategory.ForEndpoint(EndpointKind.IpCamera), "Cámara IP", "CAM", 2);
        Add(NamingCategory.ForEndpoint(EndpointKind.Printer), "Impresora", "PRN", 2);
        Add(NamingCategory.ForEndpoint(EndpointKind.Other), "Otro equipo", "EQ", 2);
        Add(NamingCategory.Rack, "Rack", "RACK", 2);
        Add(NamingCategory.Outlet, "Roseta", "R", 3);

        // ORC-236 · Hostelería y oficina: prefijos del catálogo único (TPV, IMC, PDA, DAT, KDS, ALT, TV, TEL). Se añaden al
        // final para no alterar el SortOrder de las reglas ya sembradas (P3DataUpgrade siembra las categorías que falten).
        foreach (var info in Catalogs.EndpointKindCatalog.All.Where(e => e.IsHospitality))
            Add(NamingCategory.ForEndpoint(info.Kind), info.LabelEs, info.Prefix, info.ZeroPadding);
        return list;
    }
}

/// <summary>
/// Esquema de nombres. Lo consumen <c>FloorPlanEditorPage</c> (paleta: alta con nombre sugerido) y <c>SettingsPage</c>
/// (edición de reglas). Guardar/restablecer exige <see cref="Permission.EditRacks"/> (PermissionGate) y registra Actividad.
/// </summary>
public interface INamingSchemeService
{
    /// <summary>Configuración resuelta (organización → global → defecto).</summary>
    /// <param name="organizationId">Organización, o nula para la activa.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Configuración.</returns>
    Task<NamingSchemeConfigDto> GetConfigAsync(OrganizationId? organizationId = null, CancellationToken ct = default);

    /// <summary>Guarda (alta o edición por categoría) una regla. Valida prefijo no vacío, padding 0–6, inicio ≥ 0 y patrón con <c>{n}</c>.</summary>
    /// <param name="rule">Regla.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La regla guardada.</returns>
    Task<CommandResult<NamingSchemeRuleDto>> SaveRuleAsync(NamingSchemeRuleDto rule, CancellationToken ct = default);

    /// <summary>Restablece las reglas de una organización (borra sus reglas propias) o, si es nula, las globales a <see cref="NamingSchemeDefaults"/>.</summary>
    /// <param name="organizationId">Organización, o nula = global.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> ResetToDefaultsAsync(OrganizationId? organizationId = null, CancellationToken ct = default);

    /// <summary>Siguiente nombre libre para el contexto (no reserva: el alta real vuelve a validar unicidad).</summary>
    /// <param name="request">Contexto.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Nombre sugerido.</returns>
    Task<CommandResult<string>> GenerateNameAsync(GenerateDeviceNameRequest request, CancellationToken ct = default);
}
