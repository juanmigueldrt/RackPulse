using Microsoft.UI.Xaml.Controls;

namespace RackPulse.App.Services;

/// <summary>Claves de página reconocidas por <see cref="INavigationService"/>.</summary>
public static class PageKeys
{
    // M2 (ORC-160/161/171).
    public const string Racks = "Racks";
    public const string RackDetail = "RackDetail";
    public const string Outlets = "Outlets";
    public const string Endpoints = "Endpoints";

    // Bloque C2 (ADR-002 §11.3/§11.4).
    public const string Sites = "Sites";
    public const string FloorPlan = "FloorPlan";
    public const string FloorPlanEditor = "FloorPlanEditor";
    public const string RackOnPlan = "RackOnPlan";
    public const string RackEditor = "RackEditor";
    public const string Networks = "Networks";
    public const string Wlan = "Wlan";
    public const string PortAssignment = "PortAssignment";
    public const string DiscoveryProposals = "DiscoveryProposals";
    public const string Resources = "Resources";
    public const string Activity = "Activity";
    public const string Library = "Library";
    public const string Projects = "Projects";
    public const string ProjectDetail = "ProjectDetail";
    public const string Users = "Users";
    public const string Settings = "Settings";
    public const string Billing = "Billing";

    // ORC-256: Ayuda y versiones.
    public const string Help = "Help";

    // P3 · ORC-229: gestión de organizaciones (tenants).
    public const string Organizations = "Organizations";

    // Desarrollo (GATE-01).
    public const string TooltipGallery = "TooltipGallery";
}

/// <summary>Navegación entre páginas dentro del <see cref="Frame"/> del shell.</summary>
public interface INavigationService
{
    void Initialize(Frame frame);
    bool NavigateTo(string pageKey, object? parameter = null);
    bool GoBack();
    bool CanGoBack { get; }

    /// <summary>Clave de la página mostrada, o nulo si aún no se ha navegado.</summary>
    string? CurrentPageKey { get; }

    /// <summary>
    /// Se lanza tras cada navegación completada (incluido <see cref="GoBack"/>) con la clave
    /// de la página mostrada. El shell lo usa para sincronizar la selección del menú.
    /// </summary>
    event EventHandler<string>? Navigated;
}
