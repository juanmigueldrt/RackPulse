using Microsoft.UI.Xaml;

namespace RackPulse.App.Services;

/// <summary>Gestiona el tema Dark/Light de toda la ventana, incluida la barra de título.</summary>
public interface IThemeService
{
    ElementTheme CurrentTheme { get; }
    void Initialize(Window window, FrameworkElement root);
    void SetTheme(ElementTheme theme);
}
