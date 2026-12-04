using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Geocoding;
using RackPulse.Contracts.Hierarchy;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Naming;
using RackPulse.Contracts.Organizations;
using RackPulse.Contracts.Resources;
using RackPulse.Contracts.Users;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Search;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Tags;
using RackPulse.Contracts.Validation;
using RackPulse.Core.Traceability;
using RackPulse.Core.Validation;
using RackPulse.Data.Commands;
using RackPulse.Data.Export;
using RackPulse.Data.Persistence;
using RackPulse.Data.Reports;
using RackPulse.Data.Repositories;
using RackPulse.Data.Security;
using RackPulse.Data.Seeding;
using RackPulse.Data.Services;
using RackPulse.Data.Traceability;
using RackPulse.Data.Validation;

namespace RackPulse.Data.DependencyInjection;

/// <summary>
/// Registro de la fuente de datos SQLite (Fase 2, ADR-001): sustituye a <c>AddMockData()</c> registrando las mismas
/// interfaces de <c>RackPulse.Contracts</c> que consume la UI, más el motor de trazabilidad y los repositorios.
/// </summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra RackPulse sobre un archivo SQLite. Por defecto <c>%LocalApplicationData%\RackPulse\rackpulse.db</c>
    /// (<see cref="RackPulseDbPaths.DefaultDatabasePath"/>); la carpeta se crea si no existe.
    /// </summary>
    /// <param name="services">Colección de servicios.</param>
    /// <param name="databasePath">Ruta del archivo, o nulo para la ruta por defecto.</param>
    /// <returns>La misma colección, para encadenar.</returns>
    public static IServiceCollection AddSqliteData(this IServiceCollection services, string? databasePath = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var path = RackPulseDbPaths.EnsureDatabaseDirectory(databasePath);
        return services.AddSqliteData(options => options.UseRackPulseSqlite(path));
    }

    /// <summary>
    /// Registra RackPulse sobre una conexión SQLite ya abierta, típicamente <c>Data Source=:memory:</c> en pruebas
    /// (cada conexión <c>:memory:</c> nueva sería una base vacía distinta). El llamador gestiona la conexión.
    /// </summary>
    /// <param name="services">Colección de servicios.</param>
    /// <param name="connection">Conexión abierta compartida por todos los contextos.</param>
    /// <returns>La misma colección, para encadenar.</returns>
    public static IServiceCollection AddSqliteData(this IServiceCollection services, SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return services.AddSqliteData(options => options.UseRackPulseSqlite(connection));
    }

    /// <summary>Registra RackPulse con opciones de contexto arbitrarias (p. ej. pruebas en memoria).</summary>
    /// <param name="services">Colección de servicios.</param>
    /// <param name="configureDbContext">Configuración del proveedor (debe usar SQLite: las migraciones son de SQLite).</param>
    /// <returns>La misma colección, para encadenar.</returns>
    public static IServiceCollection AddSqliteData(this IServiceCollection services, Action<DbContextOptionsBuilder> configureDbContext)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configureDbContext);

        // Persistencia: fábrica singleton (los servicios singleton abren un contexto corto por operación) y,
        // para quien lo necesite, el propio contexto como transitorio creado por la fábrica.
        services.AddDbContextFactory<RackPulseDbContext>(configureDbContext, ServiceLifetime.Singleton);
        services.TryAddTransient(sp => sp.GetRequiredService<IDbContextFactory<RackPulseDbContext>>().CreateDbContext());
        services.TryAddSingleton(new RackPulseSeedOptions());
        services.TryAddSingleton<IRackPulseDbSeeder>(sp => new RackPulseDbSeeder(sp.GetService<RackPulseSeedOptions>()));

        // Repositorios de infraestructura física (reutilizables por M3-05 / M3-07).
        services.TryAddSingleton<IRackRepository, RackRepository>();
        services.TryAddSingleton<IDeviceRepository, DeviceRepository>();
        services.TryAddSingleton<IPortRepository, PortRepository>();
        services.TryAddSingleton<IOutletRepository, OutletRepository>();
        services.TryAddSingleton<IEndpointRepository, EndpointRepository>();
        services.TryAddSingleton<IConnectionRepository, ConnectionRepository>();
        services.TryAddSingleton<ActivityRecorder>();

        // Trazabilidad: fuente SQLite → índice en memoria (singleton) → adaptador del tooltip.
        services.TryAddSingleton<ITraceabilityGraphSource, SqliteTraceabilityGraphSource>();
        services.TryAddSingleton<ITraceabilityGraphService, TraceabilityGraphService>();
        // Una única instancia sirve ambas interfaces: quien invalida (IPortTraceInvalidationSource) y quien consulta
        // el tooltip (IPortTraceTooltipService) deben compartir la misma caché.
        services.TryAddSingleton<GraphPortTraceTooltipService>();
        services.TryAddSingleton<IPortTraceTooltipService>(sp => sp.GetRequiredService<GraphPortTraceTooltipService>());
        services.TryAddSingleton<IPortTraceInvalidationSource>(sp => sp.GetRequiredService<GraphPortTraceTooltipService>());

        // Validación de topología (M4-01): fuente SQLite → motor de reglas PoE/IP/MAC.
        services.TryAddSingleton<ITopologyValidationSource, SqliteTopologyValidationSource>();
        services.TryAddSingleton<ITopologyValidationService, TopologyValidationService>();

        // Búsqueda global Ctrl+K (M4-02).
        services.TryAddSingleton<IGlobalSearchService, SqliteGlobalSearchService>();

        // Contratos de la UI (mismas 14 interfaces que AddMockData(), salvo IMockNetworkDataService que es del mock).
        services.TryAddSingleton<IRackQueryService, SqliteRackQueryService>();
        services.TryAddSingleton<ISiteQueryService, SqliteSiteQueryService>();
        services.TryAddSingleton<IFloorPlanEditService, SqliteFloorPlanEditService>();
        services.TryAddSingleton<IRackLayoutEditService, SqliteRackLayoutEditService>();
        services.TryAddSingleton<INetworkService, SqliteNetworkService>();
        services.TryAddSingleton<ITagService, SqliteTagService>();
        services.TryAddSingleton<IResourceQueryService, SqliteResourceQueryService>();
        services.TryAddSingleton<IActivityLogService, SqliteActivityLogService>();
        services.TryAddSingleton<IDeviceLibraryService, SqliteDeviceLibraryService>();
        services.TryAddSingleton<IProjectService, SqliteProjectService>();
        services.TryAddSingleton<IProjectExportService, SqliteProjectExportService>();
        services.TryAddSingleton<IUserDirectoryService, SqliteUserDirectoryService>();
        services.TryAddSingleton<IAppSettingsService, SqliteAppSettingsService>();
        services.TryAddSingleton<IDataExchangeService, SqliteDataExchangeService>();
        services.TryAddSingleton<IBillingService, SqliteBillingService>();

        // Comandos CRUD (M3-05): una única instancia por servicio, reenviada a su interfaz agregada y a cada interfaz
        // por módulo, para que todas compartan estado e invalidación del grafo.
        services.TryAddSingleton<SqliteInfrastructureCommandService>();
        services.TryAddSingleton<IInfrastructureCommandService>(sp => sp.GetRequiredService<SqliteInfrastructureCommandService>());
        services.TryAddSingleton<IRackCommandService>(sp => sp.GetRequiredService<SqliteInfrastructureCommandService>());
        services.TryAddSingleton<IConnectionCommandService>(sp => sp.GetRequiredService<SqliteInfrastructureCommandService>());
        services.TryAddSingleton<IOutletEndpointCommandService>(sp => sp.GetRequiredService<SqliteInfrastructureCommandService>());
        services.TryAddSingleton<IBatchInfraCommandService>(sp => sp.GetRequiredService<SqliteInfrastructureCommandService>());

        services.TryAddSingleton<SqliteWorkspaceCommandService>();
        services.TryAddSingleton<IWorkspaceCommandService>(sp => sp.GetRequiredService<SqliteWorkspaceCommandService>());
        services.TryAddSingleton<ISiteCommandService>(sp => sp.GetRequiredService<SqliteWorkspaceCommandService>());
        services.TryAddSingleton<INetworkCommandService>(sp => sp.GetRequiredService<SqliteWorkspaceCommandService>());
        services.TryAddSingleton<ILibraryCommandService>(sp => sp.GetRequiredService<SqliteWorkspaceCommandService>());
        services.TryAddSingleton<IProjectCommandService>(sp => sp.GetRequiredService<SqliteWorkspaceCommandService>());
        services.TryAddSingleton<IUserCommandService>(sp => sp.GetRequiredService<SqliteWorkspaceCommandService>());
        services.TryAddSingleton<ISettingsCommandService>(sp => sp.GetRequiredService<SqliteWorkspaceCommandService>());
        services.TryAddSingleton<IBillingCommandService>(sp => sp.GetRequiredService<SqliteWorkspaceCommandService>());

        // Exportación/importación JSON versionada de la infraestructura (M4-03).
        services.TryAddSingleton<IInfrastructureJsonPortService, SqliteInfrastructureJsonPortService>();

        // P1 · ORC-210: sesión local (singleton, abierta por defecto con el administrador) y permisos en cascada.
        services.TryAddSingleton<ICurrentUserService, SqliteCurrentUserService>();
        services.TryAddSingleton<IPermissionService, SqlitePermissionService>();

        // P1 · ORC-209: informes PDF (QuestPDF + QRCoder) de local, planta, sala y rack.
        services.TryAddSingleton<IPdfReportService, PdfReportService>();

        // P2 · ORC-213: exportación CSV de listados (Recursos, Racks, VLAN, WLAN, Usuarios, Actividad).
        services.TryAddSingleton<ICsvExportService, SqliteCsvExportService>();
        services.TryAddSingleton<IJsonExportService, SqliteJsonExportService>();            // ORC-255

        // P2 · ORC-214: lista de materiales (BOM) del rack y su CSV.
        services.TryAddSingleton<IRackBomService, SqliteRackBomService>();

        // P2 · ORC-217: geocodificación de direcciones con Nominatim/OSM (factory: evita ambigüedad de constructores).
        services.TryAddSingleton<IGeocodingService>(_ => new RackPulse.Data.Geocoding.NominatimGeocodingService());

        // P3 (Ola P3-0): contratos ORC-222 a ORC-229 con su implementación base. Cada worker de P3-A/B/C completa SU
        // archivo de implementación; estas líneas no deberían volver a tocarse salvo para añadir servicios nuevos.
        services.TryAddSingleton<IOrganizationService, RackPulse.Data.Organizations.SqliteOrganizationService>();          // ORC-229
        services.TryAddSingleton<IActiveOrganizationContext, RackPulse.Data.Organizations.ActiveOrganizationContext>();    // ORC-229
        services.TryAddSingleton<IUserInvitationService, RackPulse.Data.Users.SqliteUserInvitationService>();              // ORC-225
        services.TryAddSingleton<IHierarchyMoveService, RackPulse.Data.Hierarchy.SqliteHierarchyMoveService>();            // ORC-223
        services.TryAddSingleton<INamingSchemeService, RackPulse.Data.Naming.SqliteNamingSchemeService>();                 // ORC-224
        services.TryAddSingleton<IResourceExportService, SqliteResourceExportService>();                                   // ORC-227
        services.TryAddSingleton<IUserLanguagePreferenceService, RackPulse.Data.Localization.SqliteUserLanguagePreferenceService>(); // ORC-222
        services.TryAddSingleton<IReportTextProvider>(_ => RackPulse.Data.Localization.ReportTextProvider.Default);                 // ORC-222

        // ORC-257: descubrimiento ICMP/ARP en segundo plano con propuestas revisables.
        services.TryAddSingleton<RackPulse.Core.Discovery.IOuiLookupService, RackPulse.Data.Discovery.StaticOuiLookupService>();
        services.TryAddSingleton<RackPulse.Core.Discovery.IArpPingProbe>(_ => OperatingSystem.IsWindows()
            ? new RackPulse.Data.Discovery.WindowsArpPingProbe()
            : new RackPulse.Data.Discovery.NullArpPingProbe());
        services.TryAddSingleton<RackPulse.Data.Snmp.ISecretProtector>(_ => OperatingSystem.IsWindows()
            ? new RackPulse.Data.Snmp.DpapiSecretProtector()
            : new RackPulse.Data.Snmp.UnsupportedSecretProtector());
        services.TryAddSingleton<RackPulse.Core.Snmp.ISnmpTransport, RackPulse.Data.Snmp.UdpSnmpTransport>();
        services.TryAddSingleton<RackPulse.Data.Snmp.SqliteSnmpTopologyImportService>();
        services.TryAddSingleton<RackPulse.Contracts.Discovery.ISnmpTopologyImportService>(sp => sp.GetRequiredService<RackPulse.Data.Snmp.SqliteSnmpTopologyImportService>());
        services.TryAddSingleton<RackPulse.Data.Discovery.SqliteNetworkDiscoveryService>();
        services.TryAddSingleton<RackPulse.Contracts.Discovery.INetworkDiscoveryService>(sp => sp.GetRequiredService<RackPulse.Data.Discovery.SqliteNetworkDiscoveryService>());
        return services;
    }

    /// <summary>
    /// Aplica las migraciones pendientes, siembra la demo de la Fase 1 si la base está vacía (idempotente) y precarga
    /// el grafo de trazabilidad para que el primer hover no espere a SQLite.
    /// </summary>
    /// <remarks>
    /// Equivale a <see cref="PrepareRackPulseDatabaseAsync"/> seguido de <see cref="WarmUpRackPulseCachesAsync"/>. La app
    /// (OPT-B3 · ORC-240) llama a las dos por separado: la primera bloquea el arranque y la segunda corre en segundo
    /// plano tras mostrar la ventana.
    /// </remarks>
    /// <param name="services">Proveedor de servicios construido con <see cref="AddSqliteData(IServiceCollection, string?)"/>.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si en esta llamada se insertó la semilla demo.</returns>
    public static async Task<bool> InitializeRackPulseDatabaseAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        var seeded = await services.PrepareRackPulseDatabaseAsync(ct).ConfigureAwait(false);
        await services.WarmUpRackPulseCachesAsync(ct).ConfigureAwait(false);
        return seeded;
    }

    /// <summary>
    /// Parte imprescindible del arranque (OPT-B3 · ORC-240): migraciones, semilla idempotente (con las mejoras de datos
    /// P1/P3/Ux) y sesión por defecto. Si se sembró, invalida el grafo de trazabilidad para que se reconstruya.
    /// </summary>
    /// <param name="services">Proveedor de servicios construido con <see cref="AddSqliteData(IServiceCollection, string?)"/>.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si en esta llamada se insertó la semilla demo.</returns>
    public static async Task<bool> PrepareRackPulseDatabaseAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var factory = services.GetRequiredService<IDbContextFactory<RackPulseDbContext>>();
        bool seeded;
        await using (var db = await factory.CreateDbContextAsync(ct).ConfigureAwait(false))
        {
            seeded = await RackPulseDatabaseInitializer.MigrateAndSeedAsync(db, services.GetService<IRackPulseDbSeeder>(), ct).ConfigureAwait(false);
        }

        // P1 · ORC-210: sesión abierta por defecto con el administrador (sin muro de login para AutoVerify).
        if (services.GetService<ICurrentUserService>() is { } session)
            await session.EnsureDefaultSessionAsync(ct).ConfigureAwait(false);

        if (seeded) services.GetRequiredService<ITraceabilityGraphService>().Invalidate();
        return seeded;
    }

    /// <summary>
    /// Precargas no imprescindibles (OPT-B3 · ORC-240): grafo de trazabilidad y compilación/JIT de las consultas de rack,
    /// en paralelo. Es seguro llamarla en segundo plano: el grafo serializa su reconstrucción y, si un hover o la
    /// apertura de un rack llega antes, lo carga bajo demanda y esta precarga reutiliza el mismo índice.
    /// </summary>
    /// <param name="services">Proveedor de servicios.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la precarga.</returns>
    public static async Task WarmUpRackPulseCachesAsync(this IServiceProvider services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        var graph = services.GetRequiredService<ITraceabilityGraphService>();
        await Task.WhenAll(
            graph.GetIndexAsync(ct).AsTask(),
            WarmUpRackQueriesAsync(services.GetService<IRackQueryService>(), ct)).ConfigureAwait(false);
    }

    private static async Task WarmUpRackQueriesAsync(IRackQueryService? racks, CancellationToken ct)
    {
        if (racks is null) return;
        var summaries = await racks.GetRacksAsync(ct).ConfigureAwait(false);
        if (summaries.Count == 0) return;

        // El rack con más puertos ejercita todas las ramas de la proyección (equipos, puertos, cables) con el volumen real.
        var largest = summaries[0];
        foreach (var summary in summaries)
        {
            if (summary.TotalPorts > largest.TotalPorts) largest = summary;
        }

        await racks.GetRackAsync(largest.Id, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Versión síncrona de <see cref="InitializeRackPulseDatabaseAsync"/> para el arranque de la app
    /// (<c>App.OnLaunched</c>, antes de crear la ventana). Ejecuta todo en el pool de hilos con
    /// <see cref="Task.Run(Func{Task})"/>, así que bloquear el hilo de UI no provoca interbloqueo con su
    /// <see cref="SynchronizationContext"/>: ninguna continuación necesita volver a él.
    /// </summary>
    /// <param name="services">Proveedor de servicios.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si en esta llamada se insertó la semilla demo.</returns>
    public static bool InitializeRackPulseDatabase(this IServiceProvider services, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(services);
        return Task.Run(() => services.InitializeRackPulseDatabaseAsync(ct), ct).GetAwaiter().GetResult();
    }
}
