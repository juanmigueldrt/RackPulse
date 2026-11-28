using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using RackPulse.App.Services;

namespace RackPulse.App.ViewModels;

public sealed partial class ShellViewModel : ObservableObject
{
    private readonly INavigationService _navigation;
    private readonly IThemeService _themeService;
    private ElementTheme _currentTheme;

    public ShellViewModel(INavigationService navigation, IThemeService themeService)
    {
        _navigation = navigation;
        _themeService = themeService;
        _currentTheme = themeService.CurrentTheme;

        // El tema también puede cambiar desde Configuración: el conmutador del sidebar se mantiene al día.
        // ShellViewModel es singleton, igual que IThemeService: la suscripción vive lo que la app.
        _themeService.ThemeChanged += (_, theme) => CurrentTheme = theme;
    }

    // Cabecera del panel (design/source/ui.py · shell): organización y proyecto activos del mock.
    public string OrganizationName => "Acme Industrial S.L.";
    public string OrganizationInitials => "AI";
    public string ProjectLabel => "Proyecto · HQ Madrid";

    // Ficha de perfil del pie del panel.
    public string UserName => "Laura Gómez";
    public string UserInitials => "LG";
    public string UserRole => "Administradora";

    /// <summary>Tema actual de la interfaz.</summary>
    public ElementTheme CurrentTheme
    {
        get => _currentTheme;
        private set
        {
            if (SetProperty(ref _currentTheme, value))
            {
                OnPropertyChanged(nameof(ThemeLabel));
            }
        }
    }

    /// <summary>Texto del conmutador: indica el tema al que se cambiará.</summary>
    public string ThemeLabel => CurrentTheme == ElementTheme.Dark ? "Tema claro" : "Tema oscuro";

    [RelayCommand]
    private void ToggleTheme()
    {
        var next = CurrentTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
        _themeService.SetTheme(next);
        CurrentTheme = _themeService.CurrentTheme;
    }

    [RelayCommand]
    private void Navigate(string? pageKey)
    {
        // Volver a pulsar la sección activa no apila otra copia de la página.
        if (!string.IsNullOrEmpty(pageKey) && pageKey != _navigation.CurrentPageKey)
        {
            _navigation.NavigateTo(pageKey);
        }
    }
}
