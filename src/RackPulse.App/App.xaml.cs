using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;

namespace RackPulse.App;

/// <summary>
/// Punto de entrada de la aplicación y raíz de composición de servicios.
/// </summary>
public partial class App : Application
{
    private Window? _window;

    public App()
    {
        InitializeComponent();
        Services = ConfigureServices();
    }

    /// <summary>Contenedor de servicios de la aplicación.</summary>
    public static IServiceProvider Services { get; private set; } = default!;

    /// <summary>Ventana principal, disponible tras el arranque.</summary>
    public static Window? MainWindow { get; private set; }

    /// <summary>
    /// Único punto donde se elige la fuente de datos (ADR-001).
    /// Fase 1: AddMockData(). Fase 2: AddSqliteData().
    /// </summary>
    private static IServiceProvider ConfigureServices()
    {
        var services = new ServiceCollection();

        // Datos (M1-06): services.AddMockData();
        // Navegación y ViewModels (M1-07 en adelante).

        return services.BuildServiceProvider();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        _window = new MainWindow();
        MainWindow = _window;
        _window.Activate();
    }
}
