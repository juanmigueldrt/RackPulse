using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Diagnostics;
using RackPulse.App.Views;
using RackPulse.App.Views.Activity;
using RackPulse.App.Views.Billing;
using RackPulse.App.Views.Dev;
using RackPulse.App.Views.Help;
using RackPulse.App.Views.Library;
using RackPulse.App.Views.Networks;
using RackPulse.App.Views.Organizations;
using RackPulse.App.Views.Projects;
using RackPulse.App.Views.Racks;
using RackPulse.App.Views.Resources;
using RackPulse.App.Views.Settings;
using RackPulse.App.Views.Sites;
using RackPulse.App.Views.Users;

namespace RackPulse.App.Services;

/// <summary>Navegación basada en un mapa clave -> tipo de página.</summary>
public sealed class NavigationService : INavigationService
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        [PageKeys.Racks] = typeof(RacksPage),
        [PageKeys.Outlets] = typeof(OutletsPage),
        [PageKeys.Endpoints] = typeof(EndpointsPage),
        [PageKeys.RackDetail] = typeof(RackDetailPage),

        // ORC-186
        [PageKeys.Sites] = typeof(SitesMapPage),
        [PageKeys.FloorPlan] = typeof(FloorPlanEditorPage), // ORC-252: vista y editor unificados
        // ORC-187
        [PageKeys.RackOnPlan] = typeof(RackOnPlanPage),
        [PageKeys.FloorPlanEditor] = typeof(FloorPlanEditorPage),
        [PageKeys.RackEditor] = typeof(RackEditorPage),
        // ORC-188
        [PageKeys.Networks] = typeof(NetworksPage),
        [PageKeys.Wlan] = typeof(WlanPage),
        [PageKeys.PortAssignment] = typeof(PortAssignmentPage),
        [PageKeys.DiscoveryProposals] = typeof(DiscoveryProposalsPage), // ORC-257
        // ORC-189
        [PageKeys.Resources] = typeof(ResourcesPage),
        [PageKeys.Activity] = typeof(ActivityPage),
        // ORC-190
        [PageKeys.Library] = typeof(DeviceLibraryPage),
        // ORC-191
        [PageKeys.Projects] = typeof(ProjectsPage),
        [PageKeys.ProjectDetail] = typeof(ProjectDetailPage),
        [PageKeys.Users] = typeof(UsersPage),
        [PageKeys.Settings] = typeof(SettingsPage),
        [PageKeys.Help] = typeof(HelpPage),
        [PageKeys.Billing] = typeof(BillingPage),
        // P3 · ORC-229
        [PageKeys.Organizations] = typeof(OrganizationsPage),

        // Desarrollo (GATE-01)
        [PageKeys.TooltipGallery] = typeof(TooltipGalleryPage),
    };

    // ORC-252: FloorPlan y FloorPlanEditor abren la misma página; la clave inversa es la primera (FloorPlan).
    private static readonly Dictionary<Type, string> KeysByPage =
        Pages.GroupBy(pair => pair.Value).ToDictionary(group => group.Key, group => group.First().Key);

    private Frame? _frame;

    public bool CanGoBack => _frame?.CanGoBack ?? false;

    public string? CurrentPageKey { get; private set; }

    public event EventHandler<string>? Navigated;

    public void Initialize(Frame frame)
    {
        if (_frame is not null)
        {
            _frame.Navigated -= Frame_Navigated;
        }

        _frame = frame;
        _frame.Navigated += Frame_Navigated;
    }

    public bool NavigateTo(string pageKey, object? parameter = null)
    {
        if (_frame is null || !Pages.TryGetValue(pageKey, out var pageType))
        {
            return false;
        }

        // OPT-B0 (ORC-240): nav.<PageKey> hasta el primer fotograma tras Loaded y fin de carga (solo RACKPULSE_PERF=1).
        var perfStart = PerfProbe.Begin("nav." + pageKey);
        var navigated = _frame.Navigate(pageType, parameter, new SuppressNavigationTransitionInfo());
        if (navigated && perfStart != 0)
        {
            NavigationPerfTracker.Track(_frame, pageKey, perfStart);
        }

        return navigated;
    }

    public bool GoBack()
    {
        if (_frame is null || !_frame.CanGoBack)
        {
            return false;
        }

        _frame.GoBack();
        return true;
    }

    private void Frame_Navigated(object sender, NavigationEventArgs e)
    {
        if (e.SourcePageType is not null && KeysByPage.TryGetValue(e.SourcePageType, out var key))
        {
            CurrentPageKey = key;
            Navigated?.Invoke(this, key);
        }
    }
}
