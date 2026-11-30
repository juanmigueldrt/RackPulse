using System.Windows.Input;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Organizations;

namespace RackPulse.App.Controls.Shell;

/// <summary>
/// Selector de organización activa (P3 · ORC-229) para la cabecera del panel de <c>ShellPage</c>.
/// <list type="bullet">
/// <item>Muestra iniciales y nombre de <see cref="IActiveOrganizationContext.Current"/> y se actualiza solo con
/// <see cref="IActiveOrganizationContext.Changed"/> (despachado al hilo de UI).</item>
/// <item>El menú se rellena al abrirse con <see cref="IOrganizationService.GetOrganizationsAsync"/>; elegir una llama a
/// <see cref="IActiveOrganizationContext.SwitchAsync"/>, que persiste <c>AppSettings.ActiveOrganizationId</c> (vía
/// <see cref="IOrganizationService.SetPersistedActiveOrganizationAsync"/>) y avisa a todos los suscriptores.</item>
/// <item>«Gestionar organizaciones…» lanza <see cref="ManageRequested"/> y ejecuta <see cref="ManageCommand"/> (si hay)
/// para que el shell navegue a <c>OrganizationsPage</c>.</item>
/// </list>
/// Los servicios se resuelven de <c>App.Services</c>; también pueden inyectarse con <see cref="Initialize"/>.
/// </summary>
public sealed partial class OrganizationSwitcher : UserControl
{
    /// <summary>Propiedad de dependencia de <see cref="ManageCommand"/>.</summary>
    public static readonly DependencyProperty ManageCommandProperty = DependencyProperty.Register(
        nameof(ManageCommand), typeof(ICommand), typeof(OrganizationSwitcher), new PropertyMetadata(null));

    /// <summary>Propiedad de dependencia de <see cref="Subtitle"/>.</summary>
    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle), typeof(string), typeof(OrganizationSwitcher), new PropertyMetadata(null, (d, _) => ((OrganizationSwitcher)d).UpdateHeader()));

    private IOrganizationService? _organizations;
    private IActiveOrganizationContext? _active;
    private bool _subscribed;
    private bool _switching;
    private IReadOnlyList<OrganizationDto> _cached = Array.Empty<OrganizationDto>();

    public OrganizationSwitcher()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Se lanza al elegir «Gestionar organizaciones…» (el shell navega a <c>OrganizationsPage</c>).</summary>
    public event EventHandler? ManageRequested;

    /// <summary>Se lanza tras cambiar de organización con éxito.</summary>
    public event EventHandler<OrganizationDto>? OrganizationSwitched;

    /// <summary>Se lanza si no se pudo cambiar de organización (mensaje legible en español).</summary>
    public event EventHandler<string>? SwitchFailed;

    /// <summary>Comando opcional que se ejecuta con «Gestionar organizaciones…» (p. ej. <c>NavigateCommand</c> del shell).</summary>
    public ICommand? ManageCommand
    {
        get => (ICommand?)GetValue(ManageCommandProperty);
        set => SetValue(ManageCommandProperty, value);
    }

    /// <summary>Parámetro de <see cref="ManageCommand"/> (por defecto, la clave de página «Organizations»).</summary>
    public object? ManageCommandParameter { get; set; } = "Organizations";

    /// <summary>Segunda línea fija (p. ej. el proyecto actual); nula = «N locales».</summary>
    public string? Subtitle
    {
        get => (string?)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    /// <summary>Inyecta los servicios (tests o hosts sin <c>App.Services</c>).</summary>
    /// <param name="organizations">Servicio de organizaciones.</param>
    /// <param name="active">Contexto de organización activa.</param>
    public void Initialize(IOrganizationService organizations, IActiveOrganizationContext active)
    {
        Unsubscribe();
        _organizations = organizations ?? throw new ArgumentNullException(nameof(organizations));
        _active = active ?? throw new ArgumentNullException(nameof(active));
        if (IsLoaded)
        {
            Subscribe();
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        EnsureServices();
        Subscribe();
        UpdateHeader();
        if (await LoadOrganizationsAsync() is { } list)
        {
            _cached = list;
        }

        if (_active is { Current: null } active)
        {
            try
            {
                await active.InitializeAsync(); // dispara Changed → UpdateHeader
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"OrganizationSwitcher: no se pudo cargar la organización activa: {ex}");
            }
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => Unsubscribe();

    private void EnsureServices()
    {
        if (_organizations is not null && _active is not null)
        {
            return;
        }

        try
        {
            _organizations ??= App.Services.GetService<IOrganizationService>();
            _active ??= App.Services.GetService<IActiveOrganizationContext>();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OrganizationSwitcher: servicios no disponibles: {ex.Message}");
        }
    }

    private void Subscribe()
    {
        if (_subscribed || _active is null)
        {
            return;
        }

        _active.Changed += Active_Changed;
        _subscribed = true;
    }

    private void Unsubscribe()
    {
        if (!_subscribed || _active is null)
        {
            return;
        }

        _active.Changed -= Active_Changed;
        _subscribed = false;
    }

    private void Active_Changed(object? sender, ActiveOrganizationChangedEventArgs e)
    {
        if (DispatcherQueue is null || DispatcherQueue.HasThreadAccess)
        {
            UpdateHeader();
        }
        else
        {
            DispatcherQueue.TryEnqueue(UpdateHeader);
        }
    }

    private void UpdateHeader()
    {
        var org = _active?.Current;
        var name = org?.Name ?? OrganizationDefaults.DefaultName;
        NameText.Text = name;
        InitialsText.Text = OrganizationDefaults.InitialsOf(name);
        SubtitleText.Text = Subtitle
            ?? (org is null ? "Organización activa" : org.SiteCount == 1 ? "1 local" : $"{org.SiteCount} locales");
        ToolTipService.SetToolTip(RootButton, $"{name} · Cambiar de organización");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(RootButton, $"Organización activa: {name}");
    }

    private async void Menu_Opening(object sender, object e)
    {
        // Se construye al instante con la última lista conocida y se actualiza en segundo plano si cambió.
        BuildMenu(_cached);
        var fresh = await LoadOrganizationsAsync();
        if (fresh is not null && !fresh.SequenceEqual(_cached))
        {
            _cached = fresh;
            BuildMenu(fresh);
        }
    }

    private async Task<IReadOnlyList<OrganizationDto>?> LoadOrganizationsAsync()
    {
        try
        {
            EnsureServices();
            return _organizations is null ? null : await _organizations.GetOrganizationsAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OrganizationSwitcher: error al listar organizaciones: {ex}");
            return null;
        }
    }

    private void BuildMenu(IReadOnlyList<OrganizationDto> organizations)
    {
        Menu.Items.Clear();
        var activeId = _active?.CurrentId ?? OrganizationDefaults.DefaultOrganizationId;
        if (organizations.Count == 0)
        {
            Menu.Items.Add(new MenuFlyoutItem { Text = "Cargando organizaciones…", IsEnabled = false, MinWidth = 240 });
        }

        foreach (var org in organizations)
        {
            var item = new RadioMenuFlyoutItem
            {
                Text = org.IsDefault ? $"{org.Name}  ·  por defecto" : org.Name,
                GroupName = "RpActiveOrganization",
                IsChecked = org.Id == activeId,
                Tag = org,
                MinWidth = 240,
            };
            ToolTipService.SetToolTip(item, org.SiteCount == 1 ? $"{org.Slug} · 1 local" : $"{org.Slug} · {org.SiteCount} locales");
            item.Click += OrganizationItem_Click;
            Menu.Items.Add(item);
        }

        Menu.Items.Add(new MenuFlyoutSeparator());
        var manage = new MenuFlyoutItem
        {
            Text = "Gestionar organizaciones…",
            Icon = new FontIcon { Glyph = "\uE713" },
        };
        manage.Click += Manage_Click;
        Menu.Items.Add(manage);
    }

    private async void OrganizationItem_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: OrganizationDto org } || _active is null || _switching)
        {
            return;
        }

        if (org.Id == _active.CurrentId)
        {
            return;
        }

        _switching = true;
        RootButton.IsEnabled = false;
        try
        {
            // OPT-B0 (ORC-240): org.switch solo con RACKPULSE_PERF=1.
            var perfStart = RackPulse.App.Diagnostics.PerfProbe.Begin("org.switch");
            var result = await _active.SwitchAsync(org.Id);
            if (result.Failed)
            {
                SwitchFailed?.Invoke(this, string.IsNullOrWhiteSpace(result.ErrorMessage) ? "No se pudo cambiar de organización." : result.ErrorMessage!);
                return;
            }

            UpdateHeader();
            RackPulse.App.Diagnostics.PerfProbe.End("org.switch", perfStart);
            if (result.Value is { } current)
            {
                OrganizationSwitched?.Invoke(this, current);
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"OrganizationSwitcher: error al cambiar de organización: {ex}");
            SwitchFailed?.Invoke(this, $"No se pudo cambiar de organización: {ex.Message}");
        }
        finally
        {
            RootButton.IsEnabled = true;
            _switching = false;
        }
    }

    private void Manage_Click(object sender, RoutedEventArgs e)
    {
        ManageRequested?.Invoke(this, EventArgs.Empty);
        var command = ManageCommand;
        var parameter = ManageCommandParameter;
        if (command?.CanExecute(parameter) == true)
        {
            command.Execute(parameter);
        }
    }
}
