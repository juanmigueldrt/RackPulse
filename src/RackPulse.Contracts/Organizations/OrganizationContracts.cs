using RackPulse.Contracts.Commands;

namespace RackPulse.Contracts.Organizations;

// P3 · ORC-229 — Multi-organización (tenants). Esquema en P3SchemaUpdate: tabla Organizations, Sites.OrganizationId
// (obligatoria, FK RESTRICT) y Projects/Racks.OrganizationId (opcionales, FK SET NULL). Todo lo existente se rellena
// hacia la organización semilla «Acme Industrial S.L.» (OrganizationDefaults.DefaultOrganizationId).
//
// Reglas de aislamiento:
//  - Sitios: siempre pertenecen a una organización (Sites.OrganizationId).
//  - Plantas, salas, racks colocados, rosetas, equipos finales, tendidos y asignaciones: heredan la organización de su
//    sitio (Floor → Site). No llevan columna propia.
//  - Racks sin colocar (FloorId nulo): Racks.OrganizationId; nulo = visible en la organización por defecto.
//  - Proyectos: Projects.OrganizationId; nulo = organización por defecto.
//  - Usuarios, roles, redes/WLAN, librería, pagos y ajustes siguen siendo globales a la instalación.

/// <summary>Valores fijos de la organización semilla.</summary>
public static class OrganizationDefaults
{
    /// <summary>Id determinista de «Acme Industrial S.L.» (igual en la migración P3SchemaUpdate y en la semilla).</summary>
    public static readonly Guid DefaultOrganizationGuid = new("a7c3e100-0d1f-4a2b-8c3d-000000000001");

    /// <summary>Id fuerte de la organización semilla.</summary>
    public static OrganizationId DefaultOrganizationId => new(DefaultOrganizationGuid);

    /// <summary>Nombre de la organización semilla.</summary>
    public const string DefaultName = "Acme Industrial S.L.";

    /// <summary>Slug de la organización semilla.</summary>
    public const string DefaultSlug = "acme-industrial";

    /// <summary>Longitud máxima del nombre.</summary>
    public const int NameMaxLength = 128;

    /// <summary>Longitud máxima del slug.</summary>
    public const int SlugMaxLength = 64;

    /// <summary>Longitud máxima de la descripción.</summary>
    public const int DescriptionMaxLength = 512;

    /// <summary>
    /// Genera un slug estable a partir de un nombre: minúsculas, sin diacríticos, solo <c>[a-z0-9-]</c>, sin guiones
    /// repetidos ni en los extremos. Devuelve <c>"org"</c> si no queda nada.
    /// </summary>
    /// <param name="name">Nombre.</param>
    /// <returns>Slug (máximo <see cref="SlugMaxLength"/> caracteres).</returns>
    public static string Slugify(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "org";
        var normalized = name.Trim().Normalize(System.Text.NormalizationForm.FormD);
        var sb = new System.Text.StringBuilder(normalized.Length);
        var lastDash = true;
        foreach (var c in normalized)
        {
            var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat == System.Globalization.UnicodeCategory.NonSpacingMark) continue;
            var lower = char.ToLowerInvariant(c);
            if (lower is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                sb.Append(lower);
                lastDash = false;
            }
            else if (!lastDash)
            {
                sb.Append('-');
                lastDash = true;
            }
        }
        var slug = sb.ToString().Trim('-');
        if (slug.Length > SlugMaxLength) slug = slug[..SlugMaxLength].TrimEnd('-');
        return slug.Length == 0 ? "org" : slug;
    }

    /// <summary>Iniciales para el avatar del shell («Acme Industrial S.L.» → «AI»).</summary>
    /// <param name="name">Nombre.</param>
    /// <returns>Una o dos letras en mayúscula, o «?».</returns>
    public static string InitialsOf(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var words = name.Split(new[] { ' ', '-', '.', ',' }, StringSplitOptions.RemoveEmptyEntries)
            .Where(w => char.IsLetterOrDigit(w[0]) && w.Length > 1)
            .ToList();
        if (words.Count == 0) return char.ToUpperInvariant(name.Trim()[0]).ToString();
        return words.Count == 1
            ? char.ToUpperInvariant(words[0][0]).ToString()
            : string.Concat(char.ToUpperInvariant(words[0][0]), char.ToUpperInvariant(words[1][0]));
    }
}

/// <summary>Organización (tenant).</summary>
/// <param name="Id">Identificador.</param>
/// <param name="Name">Nombre (único).</param>
/// <param name="Slug">Slug (único, <c>[a-z0-9-]</c>).</param>
/// <param name="Description">Descripción, o nulo.</param>
/// <param name="IsDefault">Organización por defecto (exactamente una).</param>
/// <param name="CreatedAtUtc">Alta (UTC).</param>
/// <param name="UpdatedAtUtc">Última modificación (UTC).</param>
/// <param name="SiteCount">Número de sitios (0 si la consulta no lo calcula).</param>
public sealed record OrganizationDto(
    OrganizationId Id,
    string Name,
    string Slug,
    string? Description,
    bool IsDefault,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    int SiteCount = 0)
{
    /// <summary>Iniciales para el avatar del shell.</summary>
    public string Initials => OrganizationDefaults.InitialsOf(Name);
}

/// <summary>Alta de organización.</summary>
/// <param name="Name">Nombre (obligatorio, único).</param>
/// <param name="Slug">Slug, o nulo para generarlo con <see cref="OrganizationDefaults.Slugify"/>.</param>
/// <param name="Description">Descripción, o nulo.</param>
/// <param name="MakeDefault">Convertirla en la organización por defecto.</param>
public sealed record CreateOrganizationRequest(string Name, string? Slug = null, string? Description = null, bool MakeDefault = false);

/// <summary>Edición de organización.</summary>
/// <param name="Name">Nombre (obligatorio, único).</param>
/// <param name="Slug">Slug, o nulo para conservar el actual.</param>
/// <param name="Description">Descripción (nulo o vacío = quitarla).</param>
/// <param name="MakeDefault">Convertirla en la organización por defecto (no se puede «desmarcar» la por defecto).</param>
public sealed record UpdateOrganizationRequest(string Name, string? Slug = null, string? Description = null, bool MakeDefault = false);

/// <summary>Conteos de los datos que se borrarían en cascada al eliminar una organización (ORC-269).</summary>
public sealed record OrganizationDeleteSummary(
    int Sites, int Floors, int Rooms, int Furniture,
    int Racks, int Devices, int Ports,
    int Outlets, int Connections, int CableRuns, int PortAssignments,
    int Projects, int Tags,
    int DiscoveryRuns, int SnmpProfiles, int Invitations,
    int FloorPlans);

/// <summary>
/// Lecturas y comandos de organizaciones. Igual que el resto de comandos: nunca lanza por errores de negocio, valida
/// permisos con <c>PermissionGate</c> (<see cref="Permission.ManageUsers"/> para crear/editar/borrar) y registra
/// Actividad con <c>ActivityRecorder</c>.
/// </summary>
public interface IOrganizationService
{
    /// <summary>Todas las organizaciones (la por defecto primero, luego por nombre).</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Organizaciones.</returns>
    Task<IReadOnlyList<OrganizationDto>> GetOrganizationsAsync(CancellationToken ct = default);

    /// <summary>Una organización, o nulo si no existe.</summary>
    /// <param name="id">Organización.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La organización.</returns>
    Task<OrganizationDto?> GetOrganizationAsync(OrganizationId id, CancellationToken ct = default);

    /// <summary>La organización por defecto (se recrea si faltara).</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La organización por defecto.</returns>
    Task<OrganizationDto> GetDefaultOrganizationAsync(CancellationToken ct = default);

    /// <summary>Crea una organización (nombre y slug únicos → <see cref="CommandErrorCode.Conflict"/>).</summary>
    /// <param name="request">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La organización creada.</returns>
    Task<CommandResult<OrganizationDto>> CreateOrganizationAsync(CreateOrganizationRequest request, CancellationToken ct = default);

    /// <summary>Edita una organización.</summary>
    /// <param name="id">Organización.</param>
    /// <param name="request">Datos.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La organización actualizada.</returns>
    Task<CommandResult<OrganizationDto>> UpdateOrganizationAsync(OrganizationId id, UpdateOrganizationRequest request, CancellationToken ct = default);

    /// <summary>
    /// Conteos de los datos que se borrarían en cascada al eliminar <paramref name="id"/> (ORC-269). Devuelve nulo si
    /// la organización no existe.
    /// </summary>
    /// <param name="id">Organización.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resumen de datos, o nulo.</returns>
    Task<OrganizationDeleteSummary?> GetDeleteSummaryAsync(OrganizationId id, CancellationToken ct = default);

    /// <summary>
    /// Borra una organización en cascada (ORC-269): elimina todos sus datos (sitios, equipos, proyectos, etc.) sin
    /// necesidad de traspaso previo. Falla solo si es la última organización
    /// (<see cref="CommandErrorCode.InvalidInput"/>).
    /// </summary>
    /// <param name="id">Organización.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado.</returns>
    Task<CommandResult> DeleteOrganizationAsync(OrganizationId id, CancellationToken ct = default);

    /// <summary>Organización activa persistida (<c>AppSettings.ActiveOrganizationId</c>), o la por defecto si no hay o ya no existe.</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Id de la organización activa.</returns>
    Task<OrganizationId> GetPersistedActiveOrganizationIdAsync(CancellationToken ct = default);

    /// <summary>Persiste la organización activa en <c>AppSettings.ActiveOrganizationId</c> (no requiere permisos de gestión).</summary>
    /// <param name="id">Organización.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado (<see cref="CommandErrorCode.NotFound"/> si no existe).</returns>
    Task<CommandResult> SetPersistedActiveOrganizationAsync(OrganizationId id, CancellationToken ct = default);
}

/// <summary>Datos del cambio de organización activa.</summary>
/// <param name="Previous">Organización anterior, o nula en la primera carga.</param>
/// <param name="Current">Organización activa.</param>
public sealed record ActiveOrganizationChangedEventArgs(OrganizationDto? Previous, OrganizationDto Current);

/// <summary>
/// Organización activa de la sesión (singleton). <c>ShellViewModel</c> la muestra y la cambia; las consultas/comandos
/// org-scoped (<c>ISiteQueryService</c>, <c>IResourceQueryService</c>, búsqueda global, exportaciones…) filtran por
/// <see cref="CurrentId"/>. Los suscriptores de <see cref="Changed"/> deben refrescar sus vistas (el evento puede llegar
/// desde un hilo que no es el de la UI: usar el <c>DispatcherQueue</c>).
/// </summary>
public interface IActiveOrganizationContext
{
    /// <summary>Id de la organización activa (la por defecto hasta que se llama a <see cref="InitializeAsync"/>).</summary>
    OrganizationId CurrentId { get; }

    /// <summary>Organización activa, o nula antes de <see cref="InitializeAsync"/>.</summary>
    OrganizationDto? Current { get; }

    /// <summary>Se dispara tras cambiar la organización activa (también en la primera carga).</summary>
    event EventHandler<ActiveOrganizationChangedEventArgs>? Changed;

    /// <summary>Carga la organización persistida (idempotente).</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La organización activa.</returns>
    Task<OrganizationDto> InitializeAsync(CancellationToken ct = default);

    /// <summary>Cambia (y persiste) la organización activa.</summary>
    /// <param name="id">Organización.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Resultado (<see cref="CommandErrorCode.NotFound"/> si no existe).</returns>
    Task<CommandResult<OrganizationDto>> SwitchAsync(OrganizationId id, CancellationToken ct = default);

    /// <summary>
    /// Recarga la organización activa desde la base de datos (p. ej. tras borrar otra organización). Si la actual ya
    /// no existe, cambia a la por defecto y la persiste.
    /// </summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>La organización activa actualizada.</returns>
    Task<OrganizationDto> RefreshAsync(CancellationToken ct = default);
}
