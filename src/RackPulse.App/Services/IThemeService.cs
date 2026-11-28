using Microsoft.UI.Xaml;

namespace RackPulse.App.Services;

/// <summary>Gestiona el tema Dark/Light de toda la ventana, incluida la barra de título.</summary>
public interface IThemeService
{
    ElementTheme CurrentTheme { get; }
    void Initialize(Window window, FrameworkElement root);
    void SetTheme(ElementTheme theme);

    /// <summary>Se lanza tras aplicar un tema distinto (desde el sidebar, Configuración o cualquier otro origen).</summary>
    event EventHandler<ElementTheme>? ThemeChanged;
}
