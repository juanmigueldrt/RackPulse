using Microsoft.UI;
using Microsoft.UI.Xaml;
using Windows.UI;

namespace RackPulse.App.Services;

public sealed class ThemeService : IThemeService
{
    private Window? _window;
    private FrameworkElement? _root;

    /// <summary>Tema activo. El claro es el tema por defecto; el oscuro se elige en Configuración.</summary>
    public ElementTheme CurrentTheme { get; private set; } = ElementTheme.Light;

    public event EventHandler<ElementTheme>? ThemeChanged;

    public void Initialize(Window window, FrameworkElement root)
    {
        _window = window;
        _root = root;
        Apply();
    }

    public void SetTheme(ElementTheme theme)
    {
        var next = theme == ElementTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
        var changed = next != CurrentTheme;
        CurrentTheme = next;
        Apply();
        if (changed)
        {
            ThemeChanged?.Invoke(this, next);
        }
    }

    private void Apply()
    {
        if (_window is null || _root is null)
        {
            return;
        }

        _root.RequestedTheme = CurrentTheme;

        // Botones de sistema: colores tomados de los tokens Rp* del tema activo.
        var key = CurrentTheme == ElementTheme.Light ? "Light" : "Default";
        var titleBar = _window.AppWindow.TitleBar;
        var primary = Lookup(key, "RpTextPrimaryColor");
        var secondary = Lookup(key, "RpTextSecondaryColor");
        var hover = Lookup(key, "RpSurfaceHoverColor");
        var pressed = Lookup(key, "RpElevatedColor");

        titleBar.ButtonBackgroundColor = Colors.Transparent;
        titleBar.ButtonInactiveBackgroundColor = Colors.Transparent;
        titleBar.ButtonForegroundColor = primary;
        titleBar.ButtonInactiveForegroundColor = secondary;
        titleBar.ButtonHoverBackgroundColor = hover;
        titleBar.ButtonHoverForegroundColor = primary;
        titleBar.ButtonPressedBackgroundColor = pressed;
        titleBar.ButtonPressedForegroundColor = primary;
    }

    private static Color Lookup(string themeKey, string colorKey)
    {
        return Find(Application.Current.Resources, themeKey, colorKey) ?? Colors.Gray;
    }

    private static Color? Find(ResourceDictionary dictionary, string themeKey, string colorKey)
    {
        if (dictionary.ThemeDictionaries.TryGetValue(themeKey, out var theme)
            && theme is ResourceDictionary themeDictionary
            && themeDictionary.TryGetValue(colorKey, out var value)
            && value is Color color)
        {
            return color;
        }

        foreach (var merged in dictionary.MergedDictionaries)
        {
            var found = Find(merged, themeKey, colorKey);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }
}
