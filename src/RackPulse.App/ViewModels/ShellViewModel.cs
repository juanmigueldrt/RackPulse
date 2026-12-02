using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Dispatching;
using RackPulse.App.Services;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Organizations;

namespace RackPulse.App.ViewModels;

public sealed partial class ShellViewModel : ObservableObject
{
    private readonly INavigationService _navigation;
    private readonly IThemeService _themeService;
    private readonly IActiveOrganizationContext? _activeOrganization;
    private readonly ILocalizationService? _localization;
    private readonly DispatcherQueue? _dispatcher;
    private ElementTheme _currentTheme;

    public ShellViewModel(
        INavigationService navigation,
        IThemeService themeService,
        IActiveOrganizationContext? activeOrganization = null,
        ILocalizationService? localization = null)
    {
        _localization = localization;
        _navigation = navigation;
        _themeService = themeService;
        _currentTheme = themeService.CurrentTheme;
        _activeOrganization = activeOrganization;
        _dispatcher = DispatcherQueue.GetForCurrentThread();

        // P3 · ORC-229: la cabecera y la página activa siguen a la organización activa (singleton, vive lo que la app).
        if (_activeOrganization is not null)
        {
            _activeOrganization.Changed += ActiveOrganization_Changed;
        }

        // El tema también puede cambiar desde Configuración: el conmutador del sidebar se mantiene al día.
        // ShellViewModel es singleton, igual que IThemeService: la suscripción vive lo que la app.
        _themeService.ThemeChanged += (_, theme) => CurrentTheme = theme;

        // P3 · ORC-222: textos del shell y página activa en el idioma nuevo (el evento llega en el hilo de UI).
        if (_localization is not null)
        {
            _localization.LanguageChanged += Localization_LanguageChanged;
        }
    }

    /// <summary>Se lanza tras aplicar un idioma nuevo, cuando el ViewModel ya ha refrescado sus textos.</summary>
    public event EventHandler<LanguageChangedEventArgs>? LanguageApplied;

    // Cabecera del panel (design/source/ui.py · shell): organización activa (P3 · ORC-229) y proyecto.
    public string OrganizationName => _activeOrganization?.Current?.Name ?? OrganizationDefaults.DefaultName;
    public string OrganizationInitials => OrganizationDefaults.InitialsOf(OrganizationName);
    public string ProjectLabel => Text("Shell_ProjectLabel", "Proyecto · HQ Madrid");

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
    public string ThemeLabel => CurrentTheme == ElementTheme.Dark ? Text("Shell_ThemeLight", "Tema claro") : Text("Shell_ThemeDark", "Tema oscuro");

    private string Text(string key, string fallback)
    {
        var text = _localization?.GetString(key);
        return string.IsNullOrEmpty(text) || text == key ? fallback : text;
    }

    private void Localization_LanguageChanged(object? sender, LanguageChangedEventArgs e)
    {
        OnPropertyChanged(nameof(ThemeLabel));
        OnPropertyChanged(nameof(ProjectLabel));
        LanguageApplied?.Invoke(this, e);

        // La página activa se recarga para que sus x:Uid y textos de código salgan en el idioma nuevo.
        var current = _navigation.CurrentPageKey;
        if (current is not null)
        {
            _navigation.NavigateTo(ReloadTargetFor(current));
        }
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        var next = CurrentTheme == ElementTheme.Dark
            ? RackPulse.Core.Appearance.ThemeMode.Light
            : RackPulse.Core.Appearance.ThemeMode.Dark;
        _themeService.SetMode(next);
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

    private void ActiveOrganization_Changed(object? sender, ActiveOrganizationChangedEventArgs e)
    {
        if (_dispatcher is null || _dispatcher.HasThreadAccess)
        {
            ApplyOrganizationChange(e);
        }
        else
        {
            _dispatcher.TryEnqueue(() => ApplyOrganizationChange(e));
        }
    }

    private void ApplyOrganizationChange(ActiveOrganizationChangedEventArgs e)
    {
        OnPropertyChanged(nameof(OrganizationName));
        OnPropertyChanged(nameof(OrganizationInitials));

        // Primera carga (Previous nulo) o misma organización: no hay nada que recargar.
        if (e.Previous is null || e.Previous.Id == e.Current.Id)
        {
            return;
        }

        // Se recarga la página activa; las de detalle vuelven a su listado porque su entidad puede no pertenecer a la
        // nueva organización.
        var current = _navigation.CurrentPageKey;
        if (current is not null)
        {
            _navigation.NavigateTo(ReloadTargetFor(current));
        }
    }

    private static string ReloadTargetFor(string pageKey) => pageKey switch
    {
        PageKeys.RackDetail or PageKeys.RackEditor => PageKeys.Racks,
        PageKeys.FloorPlan or PageKeys.FloorPlanEditor or PageKeys.RackOnPlan => PageKeys.Sites,
        PageKeys.ProjectDetail => PageKeys.Projects,
        _ => pageKey,
    };
}
