using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using RackPulse.App.Diagnostics;
using RackPulse.App.Services;
using RackPulse.App.Services.CommandPalette;
using RackPulse.App.ViewModels;
using RackPulse.App.ViewModels.Activity;
using RackPulse.App.ViewModels.Billing;
using RackPulse.App.ViewModels.Library;
using RackPulse.App.ViewModels.Networks;
using RackPulse.App.ViewModels.Organizations;
using RackPulse.App.ViewModels.Projects;
using RackPulse.App.ViewModels.Racks;
using RackPulse.App.ViewModels.Resources;
using RackPulse.App.ViewModels.Settings;
using RackPulse.App.ViewModels.Sites;
using RackPulse.App.ViewModels.Users;
using RackPulse.Data.DependencyInjection;
using RackPulse.Data.Persistence;

namespace RackPulse.App;

/// <summary>
/// Punto de entrada de la aplicación y raíz de composición de servicios.
/// </summary>
public partial class App : Application
{
    private Window? _window;

    /// <summary>
    /// Migración + semilla idempotente + sesión + organización activa + idioma (ORC-194, ORC-229, ORC-222). Arranca en el
    /// pool de hilos desde el constructor para solaparse con el arranque de WinUI; <see cref="OnLaunched"/> la espera.
    /// La precarga del grafo de trazabilidad y de las consultas de rack ya no forma parte de esta espera (OPT-B3 · ORC-240):
    /// corre en segundo plano tras <c>Activate()</c> con <see cref="StartBackgroundWarmUp"/>.
    /// </summary>
    private readonly Task<bool> _databaseReady;

    public App()
    {
        // OPT-B0 (ORC-240): app.start / db.ready solo con RACKPULSE_PERF=1 (no-op en otro caso).
        PerfProbe.BeginAppStart();
        InitializeComponent();
        RegisterErrorHandlers();
        Services = ConfigureServices();
        var services = Services;
        var dbReadyStart = PerfProbe.Begin("db.ready");
        _databaseReady = Task.Run(async () =>
        {
            var dbInitStart = PerfProbe.Begin("db.ready.init");
            var ready = await services.PrepareRackPulseDatabaseAsync().ConfigureAwait(false);
            PerfProbe.End("db.ready.init", dbInitStart);

            // P3 · ORC-229: organización activa cargada antes de la primera navegación (las consultas filtran por ella).
            try
            {
                await services.GetRequiredService<RackPulse.Contracts.Organizations.IActiveOrganizationContext>().InitializeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"App: no se pudo cargar la organización activa (se usa la por defecto): {ex.Message}");
            }

            // P3 · ORC-222: idioma del perfil del usuario activo (o «es-ES») antes de crear la ventana, para que x:Uid
            // resuelva ya en ese idioma. Nunca bloquea el arranque.
            try
            {
                await services.GetRequiredService<RackPulse.Contracts.Localization.ILocalizationService>().InitializeAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"App: no se pudo aplicar el idioma del perfil (se usa es-ES): {ex.Message}");
            }

            PerfProbe.End("db.ready", dbReadyStart);
            return ready;
        });
    }

    /// <summary>
    /// Un error que escapa de un manejador de eventos o de un <c>async void</c> ya no cierra la aplicación: se anota
    /// en <see cref="ErrorLog"/> con su traza y la app sigue abierta. La verificación automática registra sus propios
    /// manejadores en <see cref="OnLaunched"/> y no usa estos.
    /// </summary>
    private void RegisterErrorHandlers()
    {
        if (AutoVerifyRunner.IsRequested)
        {
            return;
        }

        UnhandledException += (_, e) =>
        {
            ErrorLog.Write("UI", e.Exception, e.Message);
            e.Handled = true;
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            ErrorLog.Write("Task", e.Exception);
            e.SetObserved();
        };

        // Este no se puede evitar (el proceso termina), pero al menos queda la causa escrita.
        AppDomain.CurrentDomain.UnhandledException += (_, e) => ErrorLog.Write("AppDomain", e.ExceptionObject as Exception, e.ExceptionObject?.ToString());
    }

    /// <summary>Contenedor de servicios de la aplicación.</summary>
    public static IServiceProvider Services { get; private set; } = default!;

    /// <summary>Ventana principal, disponible tras el arranque.</summary>
    public static Window? MainWindow { get; private set; }

    /// <summary>
    /// Base SQLite de las mediciones M2-11 (RACKPULSE_PERF=1): archivo aparte para que RACK-PERF-42U
    /// (1.616 puertos) exista siempre en la medición y nunca se mezcle con los datos reales del usuario.
    /// </summary>
    private static string? PerfDatabasePath =>
        string.Equals(Environment.GetEnvironmentVariable("RACKPULSE_PERF"), "1", StringComparison.Ordinal)
            ? Path.Combine(RackPulseDbPaths.DefaultDataDirectory, "rackpulse-perf.db")
            : null;

    /// <summary>
    /// Único punto donde se elige la fuente de datos (ADR-001).
    /// Fase 1: AddMockData(). Fase 2 (ORC-194): AddSqliteData().
    /// </summary>
    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Fuente de datos (ADR-001): SQLite en %LocalApplicationData%\RackPulse\rackpulse.db (ORC-194).
        // ORC-257: AutoVerify nunca barre la red real: sonda simulada (el TryAdd de AddSqliteData respeta este registro).
        if (AutoVerifyRunner.IsRequested && PerfDatabasePath is not null)
        {
            services.AddSingleton<RackPulse.Core.Discovery.IArpPingProbe, SimulatedArpPingProbe>();
            services.AddSingleton<RackPulse.Core.Snmp.ISnmpTransport, SimulatedSnmpTransport>(); // ORC-258: sin UDP real
        }

        services.AddSqliteData(PerfDatabasePath);

        // Navegación, tema y ViewModels (ORC-160).
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IThemeService, ThemeService>();

        // P3 · ORC-222: localización (.resw + x:Uid) e idioma por perfil.
        services.AddSingleton(sp => new LocalizationService(
            sp.GetService<RackPulse.Contracts.Localization.IUserLanguagePreferenceService>(),
            sp.GetService<RackPulse.Contracts.Security.ICurrentUserService>()));
        services.AddSingleton<RackPulse.Contracts.Localization.ILocalizationService>(sp => sp.GetRequiredService<LocalizationService>());
        services.AddSingleton<ShellViewModel>();
        services.AddTransient<RacksViewModel>();
        services.AddTransient<RackDetailViewModel>();
        services.AddTransient<OutletsViewModel>();
        services.AddTransient<EndpointsViewModel>();

        // Módulos de la Fase 1 UI (bloque C2, ADR-002 §11.4).
        services.AddTransient<SitesMapViewModel>();          // ORC-186
        services.AddTransient<RackOnPlanViewModel>();        // ORC-187
        services.AddTransient<FloorPlanEditorViewModel>();   // ORC-187
        services.AddTransient<RackEditorViewModel>();        // ORC-187
        services.AddTransient<NetworksViewModel>();          // ORC-188
        services.AddTransient<WlanViewModel>();              // ORC-188
        services.AddTransient<PortAssignmentViewModel>();    // ORC-188
        services.AddTransient<DiscoveryProposalsViewModel>(); // ORC-257
        services.AddTransient<ResourcesViewModel>();         // ORC-189
        services.AddTransient<ActivityViewModel>();          // ORC-189
        services.AddTransient<DeviceLibraryViewModel>();     // ORC-190
        services.AddTransient<DeviceTemplateEditorViewModel>(); // ORC-190
        services.AddTransient<ProjectsViewModel>();          // ORC-191
        services.AddTransient<ProjectDetailViewModel>();     // ORC-191
        services.AddTransient<UsersViewModel>();             // ORC-191
        services.AddTransient<SettingsViewModel>();          // ORC-191
        services.AddTransient<BillingViewModel>();           // ORC-191
        services.AddTransient<OrganizationsViewModel>();     // P3 · ORC-229
        services.AddTransient<RackPulse.App.Services.HierarchyMovePresenter>();               // P3 · ORC-223
        services.AddTransient<RackPulse.App.ViewModels.Settings.NamingSchemeSettingsViewModel>(); // P3 · ORC-224

        // P2 · ORC-213: exportación CSV desde las páginas de listado.
        services.AddSingleton<CsvExportUiHelper>();

        // P2 · ORC-216: enrutador de enlaces rackpulse://{tipo}/{guid} (arranque en frío e invocable en caliente).
        services.AddSingleton<DeepLinkRouter>();

        // P3 · ORC-226: paleta de comandos ejecutable en Ctrl+K (ICommandPaletteService + proveedores de navegación,
        // tema, organización, altas, exportación y sesión).
        services.AddCommandPalette();

        return services.BuildServiceProvider();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        // La base debe estar migrada y sembrada antes de abrir la ventana. _databaseReady corre en el pool de
        // hilos (Task.Run) y ninguna de sus continuaciones vuelve al SynchronizationContext de la UI, así que
        // esperarla aquí de forma síncrona no puede interbloquear. Si falló, la excepción se relanza aquí.
        _databaseReady.GetAwaiter().GetResult();

        // P3 · ORC-222: cultura del idioma activo también en el hilo de UI (el arranque la fijó en el pool de hilos).
        Services.GetRequiredService<LocalizationService>().ApplyToCurrentThread();

        _window = new MainWindow();
        MainWindow = _window;
        _window.Activate();

        // OPT-B3 (ORC-240): precargas no imprescindibles fuera del bloqueo de arranque.
        StartBackgroundWarmUp(Services);

        // P2 · ORC-216: protocolo rackpulse:// (registro HKCU + enlace de arranque). Nunca bloquea ni lanza, y en
        // AutoVerify no se toca el registro ni se navega para no alterar la verificación.
        if (!AutoVerifyRunner.IsRequested)
        {
            HandleProtocolActivation(args);
        }

        // M2-11 (ORC-173): verificación automática solo con RACKPULSE_PERF=1 y RACKPULSE_AUTO_VERIFY=1.
        // Sin esas variables no se engancha nada y la app arranca como siempre.
        if (AutoVerifyRunner.IsRequested)
        {
            UnhandledException += (_, e) =>
            {
                AutoVerifyRunner.UnhandledErrors.Add($"{e.Exception?.GetType().FullName}: {e.Message} | {e.Exception}");
                e.Handled = true;
            };
            TaskScheduler.UnobservedTaskException += (_, e) =>
            {
                AutoVerifyRunner.UnhandledErrors.Add($"UnobservedTaskException: {e.Exception}");
                e.SetObserved();
            };
            AutoVerifyRunner.Start(_window);
        }
    }

    /// <summary>
    /// Precarga en el pool de hilos el grafo de trazabilidad y las consultas de rack (OPT-B3 · ORC-240). No bloquea el hilo
    /// de UI ni lanza: si falla, el grafo se carga bajo demanda en el primer hover o en la primera apertura de un rack (la
    /// reconstrucción del grafo está serializada, así que una carga bajo demanda concurrente reutiliza el mismo índice).
    /// Se mide con <c>db.warmup</c> (solo con RACKPULSE_PERF=1).
    /// </summary>
    private static void StartBackgroundWarmUp(IServiceProvider services)
    {
        _ = Task.Run(async () =>
        {
            var warmUpStart = PerfProbe.Begin("db.warmup");
            try
            {
                await services.WarmUpRackPulseCachesAsync().ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"App: precarga en segundo plano no completada (se cargará bajo demanda): {ex.Message}");
            }
            finally
            {
                PerfProbe.End("db.warmup", warmUpStart);
            }
        });
    }

    /// <summary>
    /// Registra <c>rackpulse://</c> en segundo plano (idempotente) y, si la app se abrió con un enlace, navega a su
    /// destino cuando el shell ya ha hecho su navegación inicial (el <c>Frame</c> se inicializa en <c>ShellPage</c>).
    /// </summary>
    private void HandleProtocolActivation(LaunchActivatedEventArgs args)
    {
        _ = Task.Run(() => ProtocolRegistration.EnsureRegistered());

        RackPulse.Contracts.Navigation.RackPulseDeepLink? link = null;
        string? inviteToken = null;
        try
        {
            // P3 · ORC-225: rackpulse://invite?token=… abre el diálogo de aceptación (necesita XamlRoot: se abre cuando
            // la ventana ha cargado, desde aquí o desde ShellPage.Loaded).
            inviteToken = ProtocolRegistration.ExtractInvitationTokenFromCommandLine(args?.Arguments)
                ?? ProtocolRegistration.ExtractInvitationTokenFromArgs(Environment.GetCommandLineArgs());

            link = ProtocolRegistration.ExtractDeepLinkFromCommandLine(args?.Arguments)
                ?? ProtocolRegistration.ExtractDeepLinkFromArgs(Environment.GetCommandLineArgs());
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"App: no se pudo leer el enlace de arranque: {ex.Message}");
        }

        if (inviteToken is not null && _window is not null)
        {
            var inviteRouter = Services.GetRequiredService<DeepLinkRouter>();
            inviteRouter.QueueInvitation(inviteToken);
            _window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
            {
                try
                {
                    await inviteRouter.TryOpenPendingInvitationAsync();
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"App: invitación de arranque no abierta: {ex.Message}");
                }
            });
            return;
        }

        if (link is null || _window is null)
        {
            return;
        }

        var router = Services.GetRequiredService<DeepLinkRouter>();
        _window.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
        {
            try
            {
                if (!await router.TryNavigateAsync(link))
                {
                    await router.TryNavigatePendingAsync();
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"App: enlace de arranque no navegado: {ex.Message}");
            }
        });
    }
}
