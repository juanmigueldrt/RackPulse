using System.Text.Json;
using Microsoft.UI;
using Microsoft.UI.Xaml;
using RackPulse.App.Diagnostics;
using RackPulse.Core.Appearance;
using RackPulse.Data.Persistence;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace RackPulse.App.Services;

public sealed class ThemeService : IThemeService
{
    private const string PreferencesFileName = "ui-preferences.json";
    private const string ThemeKey = "theme";

    // Se guarda la referencia: sin ella el evento ColorValuesChanged deja de llegar.
    private readonly UISettings _uiSettings = new();
    private Window? _window;
    private FrameworkElement? _root;

    public ThemeService()
    {
        // La verificación automática no lee ni escribe las preferencias del usuario.
        Mode = AutoVerifyRunner.IsRequested ? ThemeModePolicy.Default : LoadMode();
        CurrentTheme = Resolve(Mode);
        _uiSettings.ColorValuesChanged += (_, _) => _root?.DispatcherQueue.TryEnqueue(OnSystemThemeChanged);
    }

    /// <inheritdoc />
    public ThemeMode Mode { get; private set; }

    /// <inheritdoc />
    public ElementTheme CurrentTheme { get; private set; }

    public event EventHandler<ElementTheme>? ThemeChanged;

    public void Initialize(Window window, FrameworkElement root)
    {
        _window = window;
        _root = root;
        CurrentTheme = Resolve(Mode);
        Apply();
    }

    /// <inheritdoc />
    public void SetMode(ThemeMode mode)
    {
        Mode = mode;
        SaveMode(mode);
        Update();
    }

    /// <inheritdoc />
    public void SetTheme(ElementTheme theme)
    {
        Mode = theme == ElementTheme.Light ? ThemeMode.Light : ThemeMode.Dark;
        Update();
    }

    private static string PreferencesPath => Path.Combine(RackPulseDbPaths.DefaultDataDirectory, PreferencesFileName);

    private void OnSystemThemeChanged()
    {
        if (Mode == ThemeMode.System)
        {
            Update();
        }
    }

    private void Update()
    {
        var next = Resolve(Mode);
        var changed = next != CurrentTheme;
        CurrentTheme = next;
        Apply();
        if (changed)
        {
            ThemeChanged?.Invoke(this, next);
        }
    }

    private ElementTheme Resolve(ThemeMode mode) =>
        ThemeModePolicy.IsDark(mode, SystemIsDark()) ? ElementTheme.Dark : ElementTheme.Light;

    /// <summary>Modo de aplicaciones de Windows: el fondo de sistema es oscuro cuando el modo oscuro está activo.</summary>
    private bool SystemIsDark()
    {
        try
        {
            var background = _uiSettings.GetColorValue(UIColorType.Background);
            return background.R + background.G + background.B < 384;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ThemeService: no se pudo leer el tema de Windows: {ex.Message}");
            return false;
        }
    }

    private static ThemeMode LoadMode()
    {
        try
        {
            var path = PreferencesPath;
            if (!File.Exists(path))
            {
                return ThemeModePolicy.Default;
            }

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(ThemeKey, out var value)
                && value.ValueKind == JsonValueKind.String
                ? ThemeModePolicy.Parse(value.GetString())
                : ThemeModePolicy.Default;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ThemeService: preferencias ilegibles, se usa el tema por defecto: {ex.Message}");
            return ThemeModePolicy.Default;
        }
    }

    private static void SaveMode(ThemeMode mode)
    {
        if (AutoVerifyRunner.IsRequested)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(RackPulseDbPaths.DefaultDataDirectory);
            var json = JsonSerializer.Serialize(new Dictionary<string, string> { [ThemeKey] = ThemeModePolicy.ToStorage(mode) });
            File.WriteAllText(PreferencesPath, json);
        }
        catch (Exception ex)
        {
            // No poder guardar la preferencia no impide cambiar el tema en esta sesión.
            System.Diagnostics.Debug.WriteLine($"ThemeService: no se pudo guardar el tema: {ex.Message}");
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
