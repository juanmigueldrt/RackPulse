using Microsoft.UI.Xaml;
using RackPulse.Core.Appearance;

namespace RackPulse.App.Services;

/// <summary>Gestiona el tema (claro, oscuro o automático) de toda la ventana, incluida la barra de título.</summary>
public interface IThemeService
{
    /// <summary>Modo elegido por el usuario. En <see cref="ThemeMode.System"/> el tema sigue a Windows.</summary>
    ThemeMode Mode { get; }

    /// <summary>Tema que se está aplicando de verdad (nunca <see cref="ElementTheme.Default"/>).</summary>
    ElementTheme CurrentTheme { get; }

    void Initialize(Window window, FrameworkElement root);

    /// <summary>Elección del usuario: aplica el modo y lo guarda para el siguiente arranque.</summary>
    void SetMode(ThemeMode mode);

    /// <summary>Fuerza claro u oscuro solo para esta sesión, sin guardarlo (verificación automática).</summary>
    void SetTheme(ElementTheme theme);

    /// <summary>Se lanza cuando cambia el tema aplicado (por elección del usuario o porque cambia el de Windows).</summary>
    event EventHandler<ElementTheme>? ThemeChanged;
}
