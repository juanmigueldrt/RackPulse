using RackPulse.Contracts;
using RackPulse.Contracts.Organizations;
using RackPulse.Data.Entities;
using RackPulse.Data.Persistence;

namespace RackPulse.Data.Organizations;

/// <summary>Uso de una organización (pantalla de gestión, P3 · ORC-229).</summary>
/// <param name="Sites">Locales.</param>
/// <param name="Racks">Racks (colocados por su local + sin colocar por su <c>OrganizationId</c>).</param>
/// <param name="Projects">Proyectos.</param>
public sealed record OrganizationUsage(int Sites, int Racks, int Projects)
{
    /// <summary>Sin uso.</summary>
    public static OrganizationUsage Empty { get; } = new(0, 0, 0);

    /// <summary>Indica si tiene algo que impida borrarla (locales, racks o proyectos).</summary>
    public bool IsInUse => Sites + Racks + Projects > 0;
}

/// <summary>
/// Ámbito de organización (tenant) de una consulta (P3 · ORC-229). Inmutable y barato: se resuelve al inicio de cada
/// consulta/exportación con <see cref="From(IActiveOrganizationContext?)"/> y se pasa a las extensiones de
/// <see cref="OrganizationScopeQueryExtensions"/>.
/// <para>Reglas (ver <c>OrganizationContracts.cs</c>):</para>
/// <list type="bullet">
/// <item>Locales: <c>Sites.OrganizationId</c>.</item>
/// <item>Plantas, salas, racks colocados, equipos, puertos, rosetas con planta, tendidos y asignaciones: heredan la
/// organización de su local.</item>
/// <item>Racks sin colocar y proyectos: su <c>OrganizationId</c>; nulo = organización por defecto
/// (<see cref="IncludesUnassigned"/>).</item>
/// <item>Rosetas sin planta: solo visibles en la organización por defecto.</item>
/// <item>Conexiones: visibles si alguno de sus extremos (puerto o roseta) pertenece a la organización.</item>
/// </list>
/// </summary>
public sealed record OrganizationScope
{
    /// <summary>Crea un ámbito.</summary>
    /// <param name="organizationId">Organización.</param>
    /// <param name="isDefault">Si es la organización por defecto (incluye los registros sin organización).</param>
    public OrganizationScope(OrganizationId organizationId, bool isDefault)
    {
        OrganizationId = organizationId;
        IncludesUnassigned = isDefault;
    }

    /// <summary>Ámbito de la organización semilla (fallback seguro).</summary>
    public static OrganizationScope Default { get; } = new(OrganizationDefaults.DefaultOrganizationId, true);

    /// <summary>Organización del ámbito.</summary>
    public OrganizationId OrganizationId { get; }

    /// <summary>GUID de <see cref="OrganizationId"/> (para las expresiones LINQ).</summary>
    public Guid Id => OrganizationId.Value;

    /// <summary>Verdadero en la organización por defecto: incluye racks sin colocar/proyectos/rosetas sin organización.</summary>
    public bool IncludesUnassigned { get; }

    /// <summary>
    /// Ámbito de la organización activa. Sin contexto (tests, herramientas) o antes de
    /// <see cref="IActiveOrganizationContext.InitializeAsync"/> devuelve la organización por defecto.
    /// </summary>
    /// <param name="context">Contexto activo, o nulo.</param>
    /// <returns>Ámbito.</returns>
    public static OrganizationScope From(IActiveOrganizationContext? context)
    {
        if (context is null) return Default;
        if (context.Current is { } current) return new OrganizationScope(current.Id, current.IsDefault);
        var id = context.CurrentId;
        return id.Value == Guid.Empty ? Default : new OrganizationScope(id, id == OrganizationDefaults.DefaultOrganizationId);
    }

    /// <summary>Ámbito de la organización activa, inicializando el contexto si aún no lo está.</summary>
    /// <param name="context">Contexto activo, o nulo.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Ámbito (por defecto si no hay contexto o falla la carga).</returns>
    public static async Task<OrganizationScope> ResolveAsync(IActiveOrganizationContext? context, CancellationToken ct = default)
    {
        if (context is null) return Default;
        if (context.Current is null)
        {
            try
            {
                await context.InitializeAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                return Default; // base sin tabla Organizations (no migrada): mejor ver todo lo de la por defecto que fallar
            }
        }
        return From(context);
    }

    /// <summary>Indica si un registro con <c>OrganizationId</c> opcional (rack sin colocar, proyecto) pertenece al ámbito.</summary>
    /// <param name="organizationId">Organización del registro, o nula.</param>
    /// <returns>Verdadero si pertenece.</returns>
    public bool Owns(Guid? organizationId) => organizationId is { } id ? id == Id : IncludesUnassigned;

    /// <summary>Como <see cref="Owns(Guid?)"/> para IDs fuertes (p. ej. <c>SiteDto.OrganizationId</c>).</summary>
    /// <param name="organizationId">Organización, o nula.</param>
    /// <returns>Verdadero si pertenece.</returns>
    public bool Owns(OrganizationId? organizationId) => Owns(organizationId?.Value);
}

/// <summary>
/// Filtros <see cref="IQueryable{T}"/> por organización (P3 · ORC-229). Todas las expresiones son traducibles por EF Core
/// (solo navegaciones y comparaciones de GUID); se aplican antes de proyectar:
/// <code>
/// var scope = await OrganizationScope.ResolveAsync(_activeOrganization, ct);
/// var sites = await db.Sites.ForOrganization(scope).OrderBy(s =&gt; s.Name).ToListAsync(ct);
/// </code>
/// </summary>
public static class OrganizationScopeQueryExtensions
{
    /// <summary>Locales de la organización.</summary>
    public static IQueryable<SiteEntity> ForOrganization(this IQueryable<SiteEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        return query.Where(s => s.OrganizationId == id);
    }

    /// <summary>Plantas de los locales de la organización.</summary>
    public static IQueryable<FloorEntity> ForOrganization(this IQueryable<FloorEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        return query.Where(f => f.Site!.OrganizationId == id);
    }

    /// <summary>Salas de las plantas de la organización.</summary>
    public static IQueryable<RoomEntity> ForOrganization(this IQueryable<RoomEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        return query.Where(r => r.Floor!.Site!.OrganizationId == id);
    }

    /// <summary>Racks colocados en la organización y racks sin colocar asignados a ella (o sin asignar, en la por defecto).</summary>
    public static IQueryable<RackEntity> ForOrganization(this IQueryable<RackEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        var unassigned = scope.IncludesUnassigned;
        return query.Where(r =>
            (r.FloorId != null && r.Floor!.Site!.OrganizationId == id)
            || (r.FloorId == null && (r.OrganizationId == id || (unassigned && r.OrganizationId == null))));
    }

    /// <summary>Equipos de los racks de la organización.</summary>
    public static IQueryable<DeviceEntity> ForOrganization(this IQueryable<DeviceEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        var unassigned = scope.IncludesUnassigned;
        return query.Where(d =>
            (d.Rack!.FloorId != null && d.Rack.Floor!.Site!.OrganizationId == id)
            || (d.Rack.FloorId == null && (d.Rack.OrganizationId == id || (unassigned && d.Rack.OrganizationId == null))));
    }

    /// <summary>Puertos de los equipos de la organización.</summary>
    public static IQueryable<PortEntity> ForOrganization(this IQueryable<PortEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        var unassigned = scope.IncludesUnassigned;
        return query.Where(p =>
            (p.Device!.Rack!.FloorId != null && p.Device.Rack.Floor!.Site!.OrganizationId == id)
            || (p.Device.Rack.FloorId == null && (p.Device.Rack.OrganizationId == id || (unassigned && p.Device.Rack.OrganizationId == null))));
    }

    /// <summary>Rosetas de las plantas de la organización (las rosetas sin planta solo en la por defecto).</summary>
    public static IQueryable<OutletEntity> ForOrganization(this IQueryable<OutletEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        var unassigned = scope.IncludesUnassigned;
        return query.Where(o => (o.FloorId != null && o.Floor!.Site!.OrganizationId == id) || (unassigned && o.FloorId == null));
    }

    /// <summary>Tendidos de las plantas de la organización.</summary>
    public static IQueryable<CableRunEntity> ForOrganization(this IQueryable<CableRunEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        return query.Where(c => c.Floor!.Site!.OrganizationId == id);
    }

    /// <summary>Mobiliario de las plantas de la organización (ORC-268; se deriva de Planta → Local).</summary>
    public static IQueryable<FurnitureEntity> ForOrganization(this IQueryable<FurnitureEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        return query.Where(f => f.Floor!.Site!.OrganizationId == id);
    }

    /// <summary>Paredes de las plantas de la organización (editor de planos v2; se deriva de Planta → Local).</summary>
    public static IQueryable<FloorPlanWallEntity> ForOrganization(this IQueryable<FloorPlanWallEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        return query.Where(w => w.Floor!.Site!.OrganizationId == id);
    }

    /// <summary>Asignaciones de red de las plantas de la organización.</summary>
    public static IQueryable<PortAssignmentEntity> ForOrganization(this IQueryable<PortAssignmentEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        return query.Where(a => a.Floor!.Site!.OrganizationId == id);
    }

    /// <summary>Proyectos de la organización (sin organización = por defecto).</summary>
    public static IQueryable<ProjectEntity> ForOrganization(this IQueryable<ProjectEntity> query, OrganizationScope scope)
    {
        var id = Check(query, scope).Id;
        var unassigned = scope.IncludesUnassigned;
        return query.Where(p => p.OrganizationId == id || (unassigned && p.OrganizationId == null));
    }

    /// <summary>
    /// Conexiones con algún extremo (puerto o roseta) en la organización. Necesita el contexto para las subconsultas
    /// (<c>IN (SELECT …)</c>).
    /// </summary>
    /// <param name="query">Conexiones.</param>
    /// <param name="db">Contexto de la misma unidad de trabajo.</param>
    /// <param name="scope">Ámbito.</param>
    /// <returns>Consulta filtrada.</returns>
    public static IQueryable<ConnectionEntity> ForOrganization(this IQueryable<ConnectionEntity> query, RackPulseDbContext db, OrganizationScope scope)
    {
        ArgumentNullException.ThrowIfNull(db);
        Check(query, scope);
        var ports = db.Ports.ForOrganization(scope).Select(p => (Guid?)p.Id);
        var outlets = db.Outlets.ForOrganization(scope).Select(o => (Guid?)o.Id);
        return query.Where(c =>
            ports.Contains(c.FromPortId) || ports.Contains(c.ToPortId)
            || outlets.Contains(c.FromOutletId) || outlets.Contains(c.ToOutletId));
    }

    /// <summary>Equipos finales conectados a alguna roseta o puerto de la organización (los sueltos, solo en la por defecto).</summary>
    /// <param name="query">Equipos finales.</param>
    /// <param name="db">Contexto de la misma unidad de trabajo.</param>
    /// <param name="scope">Ámbito.</param>
    /// <returns>Consulta filtrada.</returns>
    public static IQueryable<EndpointEntity> ForOrganization(this IQueryable<EndpointEntity> query, RackPulseDbContext db, OrganizationScope scope)
    {
        ArgumentNullException.ThrowIfNull(db);
        Check(query, scope);
        var unassigned = scope.IncludesUnassigned;
        var scoped = db.Connections.ForOrganization(db, scope).Where(c => c.ToEndpointId != null).Select(c => c.ToEndpointId);
        var connected = db.Connections.Where(c => c.ToEndpointId != null).Select(c => c.ToEndpointId);
        return query.Where(e => scoped.Contains((Guid?)e.Id) || (unassigned && !connected.Contains((Guid?)e.Id)));
    }

    private static OrganizationScope Check<T>(IQueryable<T> query, OrganizationScope scope)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(scope);
        return scope;
    }
}
