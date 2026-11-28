using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using RackPulse.App.Views;

namespace RackPulse.App.Services;

/// <summary>Navegación basada en un mapa clave -> tipo de página.</summary>
public sealed class NavigationService : INavigationService
{
    private static readonly Dictionary<string, Type> Pages = new()
    {
        [PageKeys.Racks] = typeof(RacksPage),
        [PageKeys.Outlets] = typeof(OutletsPage),
        [PageKeys.Endpoints] = typeof(EndpointsPage),
        // [PageKeys.RackDetail] = typeof(RackDetailPage), // llegará en otro issue
    };

    private Frame? _frame;

    public bool CanGoBack => _frame?.CanGoBack ?? false;

    public void Initialize(Frame frame) => _frame = frame;

    public bool NavigateTo(string pageKey, object? parameter = null)
    {
        if (_frame is null || !Pages.TryGetValue(pageKey, out var pageType))
        {
            return false;
        }

        return _frame.Navigate(pageType, parameter, new SuppressNavigationTransitionInfo());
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
}
