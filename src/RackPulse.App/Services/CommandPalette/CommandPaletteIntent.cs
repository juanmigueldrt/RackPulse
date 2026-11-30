using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace RackPulse.App.Services.CommandPalette;

/// <summary>
/// P3 · ORC-226 — Petición de la paleta Ctrl+K que viaja como parámetro de navegación: la página destino abre su flujo
/// real (diálogo de alta, exportación…) en cuanto está cargada, con sus propias comprobaciones de permisos y su InfoBar.
/// </summary>
/// <param name="ActionId">Id de la acción de la paleta (<see cref="CommandPaletteActionIds"/>).</param>
public sealed record CommandPaletteIntent(string ActionId)
{
    /// <summary>
    /// Ejecuta <paramref name="action"/> cuando la página ya tiene <c>XamlRoot</c> (los diálogos lo necesitan); los
    /// errores se registran sin propagarse.
    /// </summary>
    /// <param name="page">Página destino.</param>
    /// <param name="action">Flujo a abrir.</param>
    public static void RunWhenLoaded(Page page, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(action);

        async void Run()
        {
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"CommandPaletteIntent: {page.GetType().Name} no pudo abrir la acción: {ex}");
            }
        }

        if (page.IsLoaded && page.XamlRoot is not null)
        {
            page.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Run);
            return;
        }

        void OnLoaded(object sender, RoutedEventArgs e)
        {
            page.Loaded -= OnLoaded;
            page.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Run);
        }

        page.Loaded += OnLoaded;
    }
}

/// <summary>Ids de las acciones de alta y exportación que se resuelven en una página.</summary>
public static class CommandPaletteActionIds
{
    /// <summary>Nuevo local.</summary>
    public const string CreateSite = "create.site";

    /// <summary>Nueva planta.</summary>
    public const string CreateFloor = "create.floor";

    /// <summary>Nueva sala.</summary>
    public const string CreateRoom = "create.room";

    /// <summary>Nuevo rack.</summary>
    public const string CreateRack = "create.rack";

    /// <summary>Nuevo dispositivo.</summary>
    public const string CreateDevice = "create.device";

    /// <summary>Invitar usuario (ORC-225).</summary>
    public const string InviteUser = "create.invite";

    /// <summary>Nueva organización (ORC-229).</summary>
    public const string CreateOrganization = "create.organization";

    /// <summary>Informe PDF del inventario.</summary>
    public const string ExportPdf = "export.pdf";

    /// <summary>CSV del inventario.</summary>
    public const string ExportCsv = "export.csv";

    /// <summary>Copia de seguridad JSON del espacio de trabajo.</summary>
    public const string ExportJson = "export.json";
}
