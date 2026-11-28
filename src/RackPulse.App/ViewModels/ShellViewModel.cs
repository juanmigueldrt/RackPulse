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
    }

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
        if (!string.IsNullOrEmpty(pageKey))
        {
            _navigation.NavigateTo(pageKey);
        }
    }
}
