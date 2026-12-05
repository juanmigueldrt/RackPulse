using Microsoft.EntityFrameworkCore;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Persistence;

/// <summary>
/// Contexto EF Core de RackPulse sobre SQLite. Acepta cualquier <see cref="DbContextOptions{TContext}"/>:
/// archivo real (<see cref="RackPulseDbPaths.DefaultDatabasePath"/>) o conexión <c>:memory:</c> abierta en pruebas.
/// </summary>
public class RackPulseDbContext : DbContext
{
    /// <summary>Crea el contexto con las opciones dadas.</summary>
    /// <param name="options">Opciones (proveedor SQLite y cadena de conexión).</param>
    public RackPulseDbContext(DbContextOptions<RackPulseDbContext> options) : base(options)
    {
    }

    // Infraestructura física
    /// <summary>Racks.</summary>
    public DbSet<RackEntity> Racks => Set<RackEntity>();

    /// <summary>Equipos montados.</summary>
    public DbSet<DeviceEntity> Devices => Set<DeviceEntity>();

    /// <summary>Puertos (Front y Back).</summary>
    public DbSet<PortEntity> Ports => Set<PortEntity>();

    /// <summary>Rosetas.</summary>
    public DbSet<OutletEntity> Outlets => Set<OutletEntity>();

    /// <summary>Equipos finales.</summary>
    public DbSet<EndpointEntity> Endpoints => Set<EndpointEntity>();

    /// <summary>Conexiones físicas (latiguillos, cableado estructurado, conexiones de usuario).</summary>
    public DbSet<ConnectionEntity> Connections => Set<ConnectionEntity>();

    // Locales y planos
    /// <summary>Locales.</summary>
    public DbSet<SiteEntity> Sites => Set<SiteEntity>();

    /// <summary>Plantas.</summary>
    public DbSet<FloorEntity> Floors => Set<FloorEntity>();

    /// <summary>Habitaciones.</summary>
    public DbSet<RoomEntity> Rooms => Set<RoomEntity>();

    /// <summary>Tendidos UTP en L del plano.</summary>
    public DbSet<CableRunEntity> CableRuns => Set<CableRunEntity>();

    /// <summary>Mobiliario y elementos arquitectónicos del plano (ORC-268).</summary>
    public DbSet<FurnitureEntity> Furniture => Set<FurnitureEntity>();
    public DbSet<FloorPlanWallEntity> FloorPlanWalls => Set<FloorPlanWallEntity>();

    // Redes
    /// <summary>Redes LAN/VLAN.</summary>
    public DbSet<NetworkEntity> Networks => Set<NetworkEntity>();

    /// <summary>Etiquetas (ORC-259).</summary>
    public DbSet<TagEntity> Tags => Set<TagEntity>();

    /// <summary>Etiquetas de equipos (ORC-259).</summary>
    public DbSet<DeviceTagEntity> DeviceTags => Set<DeviceTagEntity>();

    /// <summary>Etiquetas de locales (ORC-259).</summary>
    public DbSet<SiteTagEntity> SiteTags => Set<SiteTagEntity>();

    /// <summary>Etiquetas de redes (ORC-259).</summary>
    public DbSet<NetworkTagEntity> NetworkTags => Set<NetworkTagEntity>();

    /// <summary>Ejecuciones de descubrimiento (ORC-257).</summary>
    public DbSet<DiscoveryScanRunEntity> DiscoveryScanRuns => Set<DiscoveryScanRunEntity>();

    /// <summary>Propuestas de descubrimiento (ORC-257).</summary>
    public DbSet<DiscoveryProposalEntity> DiscoveryProposals => Set<DiscoveryProposalEntity>();

    /// <summary>Perfiles SNMP (ORC-258; la community va cifrada con DPAPI).</summary>
    public DbSet<SnmpProfileEntity> SnmpProfiles => Set<SnmpProfileEntity>();

    /// <summary>Redes inalámbricas.</summary>
    public DbSet<WlanEntity> Wlans => Set<WlanEntity>();

    /// <summary>Asignaciones de puertos/rosetas/radios a redes.</summary>
    public DbSet<PortAssignmentEntity> PortAssignments => Set<PortAssignmentEntity>();

    // Librería
    /// <summary>Plantillas de dispositivo.</summary>
    public DbSet<DeviceTemplateEntity> DeviceTemplates => Set<DeviceTemplateEntity>();

    /// <summary>Puertos de plantilla.</summary>
    public DbSet<TemplatePortEntity> TemplatePorts => Set<TemplatePortEntity>();

    // Proyectos
    /// <summary>Proyectos.</summary>
    public DbSet<ProjectEntity> Projects => Set<ProjectEntity>();

    /// <summary>Vínculos proyecto-local.</summary>
    public DbSet<ProjectSiteEntity> ProjectSites => Set<ProjectSiteEntity>();

    /// <summary>Vínculos proyecto-rack.</summary>
    public DbSet<ProjectRackEntity> ProjectRacks => Set<ProjectRackEntity>();

    // Usuarios y permisos
    /// <summary>Roles.</summary>
    public DbSet<RoleEntity> Roles => Set<RoleEntity>();

    /// <summary>Usuarios.</summary>
    public DbSet<UserEntity> Users => Set<UserEntity>();

    // Configuración
    /// <summary>Configuración de la app (fila única).</summary>
    public DbSet<AppSettingsEntity> AppSettings => Set<AppSettingsEntity>();

    /// <summary>Historial de siembras aplicadas.</summary>
    public DbSet<SeedHistoryEntity> SeedHistory => Set<SeedHistoryEntity>();

    // Pagos 24x7
    /// <summary>Planes.</summary>
    public DbSet<PlanEntity> Plans => Set<PlanEntity>();

    /// <summary>Clientes.</summary>
    public DbSet<CustomerEntity> Customers => Set<CustomerEntity>();

    /// <summary>Suscripciones.</summary>
    public DbSet<SubscriptionEntity> Subscriptions => Set<SubscriptionEntity>();

    /// <summary>Facturas.</summary>
    public DbSet<InvoiceEntity> Invoices => Set<InvoiceEntity>();

    // Actividad
    /// <summary>Registro de actividad.</summary>
    public DbSet<ActivityEntryEntity> ActivityEntries => Set<ActivityEntryEntity>();

    // P3 (ORC-222 a ORC-229)
    /// <summary>Organizaciones (tenants) (ORC-229).</summary>
    public DbSet<OrganizationEntity> Organizations => Set<OrganizationEntity>();

    /// <summary>Invitaciones de usuario (ORC-225).</summary>
    public DbSet<UserInvitationEntity> UserInvitations => Set<UserInvitationEntity>();

    /// <summary>Reglas del esquema de nombres (ORC-224).</summary>
    public DbSet<NamingSchemeRuleEntity> NamingSchemeRules => Set<NamingSchemeRuleEntity>();

    /// <inheritdoc />
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(RackPulseDbContext).Assembly);
    }
}
