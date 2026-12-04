namespace RackPulse.Contracts.Commands;

// Borradores (drafts) de alta/edición de los módulos. Donde ya existe un DTO completo en RackPulse.Contracts.Dtos
// (NetworkDto, WlanDto, PortAssignmentDto, DeviceTemplateDto, ProjectDto, UserDto, MapSettingsDto, RackPlacementDto)
// los comandos lo reutilizan tal cual para que los ViewModels de M3-06 no tengan que mapear nada.

/// <summary>Datos de un local (alta y edición).</summary>
/// <param name="Name">Nombre único.</param>
/// <param name="Address">Dirección postal.</param>
/// <param name="City">Ciudad.</param>
/// <param name="Status">Estado legible («Operativo», «En obra»…).</param>
/// <param name="Location">Coordenadas para el mapa.</param>
/// <param name="Notes">Notas, o nulo.</param>
/// <param name="ResponsiblePerson">Persona responsable (P3 · ORC-228): nulo = conservar la actual; vacío = quitarla.</param>
/// <param name="OrganizationId">
/// Organización (P3 · ORC-229): en el alta, nulo = organización activa (<c>IActiveOrganizationContext</c>) o la por
/// defecto; en la edición se ignora (para cambiarla, <c>IHierarchyMoveService.MoveSiteToOrganizationAsync</c>).
/// </param>
/// <param name="Category">
/// Categoría del local (ORC-236; clave de <c>Catalogs.SiteCategoryCatalog</c>, máx. 32): nulo = conservar la actual
/// (en el alta: sin categoría); vacío = quitarla.
/// </param>
public sealed record SiteDraft(string Name, string Address, string City, string Status, Dtos.GeoPoint Location, string? Notes = null,
    string? ResponsiblePerson = null, OrganizationId? OrganizationId = null, string? Category = null);

/// <summary>Datos de una planta (alta y edición).</summary>
/// <param name="SiteId">Local al que pertenece.</param>
/// <param name="Name">Nombre («Planta 1»).</param>
/// <param name="Level">Nivel (único por local; 0 = baja, negativos = sótanos).</param>
/// <param name="PlanWidthPx">Ancho del plano (px).</param>
/// <param name="PlanHeightPx">Alto del plano (px).</param>
/// <param name="PxPerMeter">Escala (px por metro).</param>
/// <param name="ResponsiblePerson">Persona responsable (P3 · ORC-228): nulo = conservar la actual; vacío = quitarla.</param>
public sealed record FloorDraft(SiteId SiteId, string Name, int Level, double PlanWidthPx, double PlanHeightPx, double PxPerMeter,
    string? ResponsiblePerson = null);

/// <summary>Ajustes editables de una planta (ORC-252).</summary>
/// <param name="Code">ID corto único por local; nulo o vacío = sin código.</param>
/// <param name="Name">Nombre.</param>
/// <param name="Level">Nivel (único por local).</param>
/// <param name="Notes">Notas (≤ 4000); nulo o vacío = sin notas.</param>
/// <param name="ResponsiblePerson">Persona responsable: nulo = conservar; vacío = quitarla.</param>
public sealed record FloorSettingsDraft(string? Code, string Name, int Level, string? Notes, string? ResponsiblePerson = null);

/// <summary>Datos de una habitación (alta y edición).</summary>
/// <param name="FloorId">Planta.</param>
/// <param name="Name">Nombre único en la planta.</param>
/// <param name="Category">Categoría («Oficina», «CPD»…).</param>
/// <param name="Outline">Contorno (al menos 3 vértices, en px).</param>
/// <param name="ResponsiblePerson">Persona responsable (P3 · ORC-228): nulo = conservar la actual; vacío = quitarla.</param>
/// <param name="Code">Código corto (≤ 32; ORC-267): nulo = conservar el actual.</param>
/// <param name="Notes">Notas (≤ 1000; ORC-267): nulo = conservar las actuales.</param>
public sealed record RoomDraft(FloorId FloorId, string Name, string Category, IReadOnlyList<Dtos.PlanPoint> Outline,
    string? ResponsiblePerson = null, string? Code = null, string? Notes = null);

/// <summary>
/// Trazado de cable UTP en el plano. Si <paramref name="Vertices"/> es nulo se genera una L ortogonal de
/// <paramref name="Start"/> a <paramref name="End"/> según <paramref name="FirstBend"/> (H→V o V→H) y
/// <paramref name="SeparationPx"/> (ver <see cref="CableRouteBuilder"/>); si no, se usan esos vértices (todos los tramos
/// deben ser horizontales o verticales).
/// </summary>
/// <param name="FromPort">Puerto de origen en el rack, o nulo.</param>
/// <param name="ToOutlet">Roseta de destino, o nulo.</param>
/// <param name="Start">Punto inicial (px).</param>
/// <param name="End">Punto final (px).</param>
/// <param name="FirstBend">Orden del primer tramo de la L.</param>
/// <param name="Label">Etiqueta.</param>
/// <param name="Category">Categoría.</param>
/// <param name="ColorTokenKey">Color, o nulo.</param>
/// <param name="SeparationPx">Separación (carril) respecto a otros cables paralelos, en px.</param>
/// <param name="Vertices">Vértices explícitos (waypoints), o nulo para generar la L.</param>
public sealed record CableRunDraft(
    PortId? FromPort,
    OutletId? ToOutlet,
    Dtos.PlanPoint Start,
    Dtos.PlanPoint End,
    CableBendOrder FirstBend,
    string Label,
    string Category = "Cat6A",
    string? ColorTokenKey = null,
    double SeparationPx = 0,
    IReadOnlyList<Dtos.PlanPoint>? Vertices = null);

/// <summary>Datos de un cliente de la asistencia 24x7 (alta y edición).</summary>
/// <param name="Name">Razón social.</param>
/// <param name="TaxIdMasked">NIF/CIF enmascarado.</param>
/// <param name="Email">Correo.</param>
/// <param name="Phone">Teléfono.</param>
/// <param name="SiteLocation">Ubicación del local.</param>
/// <param name="SpecialCareNotes">Comentarios de trato especial.</param>
/// <param name="ContactName">Persona de contacto.</param>
public sealed record CustomerDraft(
    string Name,
    string TaxIdMasked,
    string Email,
    string Phone,
    string SiteLocation,
    string SpecialCareNotes,
    string ContactName);

/// <summary>Datos de una suscripción (alta y edición).</summary>
/// <param name="CustomerId">Cliente.</param>
/// <param name="Plan">Plan.</param>
/// <param name="Status">Estado.</param>
/// <param name="Renews">Fecha de renovación.</param>
/// <param name="Support24x7Included">Incluye asistencia 24x7.</param>
public sealed record SubscriptionDraft(CustomerId CustomerId, SubscriptionPlan Plan, SubscriptionStatus Status, DateOnly Renews, bool Support24x7Included);

/// <summary>Datos de una factura/pago (alta).</summary>
/// <param name="CustomerId">Cliente.</param>
/// <param name="IssuedOn">Fecha de emisión.</param>
/// <param name="Amount">Importe.</param>
/// <param name="Status">Estado legible («Pagada», «Pendiente», «Vencida»).</param>
/// <param name="Number">Número único, o nulo para generarlo («F-2026-0042»).</param>
public sealed record InvoiceDraft(CustomerId CustomerId, DateOnly IssuedOn, decimal Amount, string Status, string? Number = null);
