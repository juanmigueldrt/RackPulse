using Microsoft.UI.Xaml.Controls;

namespace RackPulse.App.Services;

/// <summary>Claves de página reconocidas por <see cref="INavigationService"/>.</summary>
public static class PageKeys
{
    public const string Racks = "Racks";
    public const string RackDetail = "RackDetail";
    public const string Outlets = "Outlets";
    public const string Endpoints = "Endpoints";
}

/// <summary>Navegación entre páginas dentro del <see cref="Frame"/> del shell.</summary>
public interface INavigationService
{
    void Initialize(Frame frame);
    bool NavigateTo(string pageKey, object? parameter = null);
    bool GoBack();
    bool CanGoBack { get; }
}
