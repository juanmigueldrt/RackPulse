using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.App.ViewModels;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Views;

/// <summary>Shell: NavigationView lateral (design/source/ui.py · NAVITEMS) + Frame de contenido.</summary>
public sealed partial class ShellPage : Page
{
    private readonly INavigationService _navigation;
    private readonly RackPulse.Contracts.Localization.ILocalizationService? _localization;
    private PermissionUiHelper? _permissions;
    private RackPulse.Contracts.Discovery.INetworkDiscoveryService? _discovery;
    private RackPulse.Contracts.Discovery.ISnmpTopologyImportService? _snmpImport;

    public ShellPage()
    {
        ViewModel = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();

        _navigation = App.Services.GetRequiredService<INavigationService>();
        _navigation.Navigated += Navigation_Navigated;
        _navigation.Initialize(ContentFrame);
        Loaded += ShellPage_Loaded;
        Unloaded += ShellPage_Unloaded;
        _localization = App.Services.GetService<RackPulse.Contracts.Localization.ILocalizationService>();
        ViewModel.LanguageApplied += ViewModel_LanguageApplied;

        // Compatibilidad con M2-11: la app arranca en Racks; Locales queda a un clic.
        ViewModel.NavigateCommand.Execute(PageKeys.Racks);
    }

    public ShellViewModel ViewModel { get; }

    // P1 · ORC-210: el chip refleja la sesión real (Admin por defecto tras InitializeRackPulseDatabase).
    private void ShellPage_Loaded(object sender, RoutedEventArgs e)
    {
        // OPT-B0 (ORC-240): cierra app.start en el primer fotograma tras el primer Loaded (no-op sin RACKPULSE_PERF=1).
        RackPulse.App.Diagnostics.PerfProbe.EndAppStartOnNextFrame();
        if (_permissions is null)
        {
            _permissions = PermissionUiHelper.TryCreate();
            if (_permissions is not null)
            {
                _permissions.Changed += Permissions_Changed;
            }
        }

        UpdateUserChip();
        AttachDiscoveryBadge();

        // P2 · ORC-216: si un enlace rackpulse:// llegó antes de que el Frame estuviera listo, se navega ahora.
        if (App.Services.GetService<DeepLinkRouter>() is { PendingLink: not null } router)
        {
            _ = router.TryNavigatePendingAsync();
        }

        // P3 · ORC-225: invitación rackpulse://invite?token=… recibida en el arranque (nunca en AutoVerify: allí no se
        // enrutan enlaces ni se abren modales).
        if (!RackPulse.App.Diagnostics.AutoVerifyRunner.IsRequested
            && App.Services.GetService<DeepLinkRouter>() is { PendingInvitationToken: not null } inviteRouter)
        {
            _ = inviteRouter.TryOpenPendingInvitationAsync(this);
        }
    }

    private void ShellPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _navigation.Navigated -= Navigation_Navigated;
        ViewModel.LanguageApplied -= ViewModel_LanguageApplied;
        if (_discovery is not null)
        {
            _discovery.ProposalsChanged -= Discovery_ProposalsChanged;
            _discovery = null;
        }

        if (_snmpImport is not null)
        {
            _snmpImport.ProposalsChanged -= Discovery_ProposalsChanged;
            _snmpImport = null;
        }

        if (_permissions is not null)
        {
            _permissions.Changed -= Permissions_Changed;
            _permissions.Dispose();
            _permissions = null;
        }
    }

    // ORC-257: el indicador es pasivo (sin diálogos ni avisos): solo muestra cuántas propuestas esperan revisión.
    private void AttachDiscoveryBadge()
    {
        if (_discovery is not null)
        {
            return;
        }

        _discovery = App.Services.GetService<RackPulse.Contracts.Discovery.INetworkDiscoveryService>();
        if (_discovery is not null)
        {
            _discovery.ProposalsChanged += Discovery_ProposalsChanged;
            _snmpImport = App.Services.GetService<RackPulse.Contracts.Discovery.ISnmpTopologyImportService>();
            if (_snmpImport is not null)
            {
                _snmpImport.ProposalsChanged += Discovery_ProposalsChanged; // ORC-258: mismo indicador pasivo
            }

            _ = RefreshDiscoveryBadgeAsync();
        }
    }

    private void Discovery_ProposalsChanged(object? sender, EventArgs e)
        => DispatcherQueue.TryEnqueue(() => _ = RefreshDiscoveryBadgeAsync());

    /// <summary>Actualiza el número del indicador; también lo usa AutoVerify tras sembrar propuestas.</summary>
    internal async Task RefreshDiscoveryBadgeAsync()
    {
        if (_discovery is null)
        {
            return;
        }

        try
        {
            var count = await _discovery.CountPendingAsync();
            DiscoveryBadge.Value = count;
            DiscoveryBadge.Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            System.Diagnostics.Debug.WriteLine($"ShellPage: no se pudo contar propuestas: {ex.GetType().Name}");
        }
    }

    private void Permissions_Changed(object? sender, RackPulse.Contracts.Security.CurrentUserChangedEventArgs e) => UpdateUserChip();

    private void UpdateUserChip()
    {
        if (_permissions is null)
        {
            return; // datos simulados: se queda la ficha estática del ViewModel
        }

        var user = _permissions.CurrentUser;
        if (user is null)
        {
            UserInitialsText.Text = "?";
            UserNameText.Text = Text("Shell_NoSession", "Sin sesión");
            UserRoleText.Text = Text("Shell_SignInHint", "Pulsa para iniciar sesión");
            ToolTipService.SetToolTip(UserChipButton, Text("Shell_SignIn", "Iniciar sesión"));
            return;
        }

        var scope = PermissionUiHelper.DescribeScope(user);
        UserInitialsText.Text = Initials(user);
        UserNameText.Text = user.Name;
        UserRoleText.Text = $"{PermissionUiHelper.RoleLabel(user.Role)} · {scope}";
        ToolTipService.SetToolTip(UserChipButton, string.Format(
            System.Globalization.CultureInfo.CurrentCulture,
            Text("Shell_UserChipTooltipFormat", "{0} ({1}) · {2}. Pulsa para cambiar de usuario o cerrar sesión."),
            user.Name,
            PermissionUiHelper.RoleLabel(user.Role),
            scope));
    }

    private string Text(string key, string fallback)
    {
        var text = _localization?.GetString(key);
        return string.IsNullOrEmpty(text) || text == key ? fallback : text;
    }

    /// <summary>
    /// P3 · ORC-222 — Repinta en el idioma nuevo los textos del menú (los mismos recursos que sus x:Uid
    /// «Nav_{Tag}.Content») y la ficha de usuario; la página activa la recarga el ViewModel.
    /// </summary>
    private void ViewModel_LanguageApplied(object? sender, RackPulse.Contracts.Localization.LanguageChangedEventArgs e)
    {
        if (_localization is null)
        {
            return;
        }

        RefreshMenuTexts(NavView.MenuItems);
        RefreshMenuTexts(NavView.FooterMenuItems);
        ManagementHeader.Content = Text("Nav_ManagementHeader.Content", "GESTIÓN Y CATÁLOGO");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(UserChipButton, Text("Shell_UserChip.[using:Microsoft.UI.Xaml.Automation]AutomationProperties.Name", "Usuario activo"));
        UpdateUserChip();
    }

    private void RefreshMenuTexts(IList<object> items)
    {
        foreach (var item in items.OfType<NavigationViewItem>())
        {
            if (item.Tag is string tag)
            {
                var key = item.MenuItems.Count > 0 && tag == PageKeys.Networks ? "Nav_NetworksGroup" : "Nav_" + tag;
                var text = _localization!.GetString(key + ".Content");
                if (!string.IsNullOrEmpty(text) && text != key + ".Content")
                {
                    item.Content = text;
                }
            }

            if (item.MenuItems.Count > 0)
            {
                RefreshMenuTexts(item.MenuItems);
            }
        }
    }

    private static string Initials(UserDto user)
    {
        var parts = user.Name.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return parts.Length switch
        {
            0 => "?",
            1 => parts[0][..1].ToUpperInvariant(),
            _ => string.Concat(parts[0][..1], parts[1][..1]).ToUpperInvariant(),
        };
    }

    private async void UserChipButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await LoginDialog.ShowForAsync(this);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ShellPage: error al abrir el inicio de sesión: {ex}");
        }

        UpdateUserChip();
    }

    // ItemInvoked solo salta por acción del usuario: la selección programática no vuelve a navegar.
    private void NavView_ItemInvoked(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (args.InvokedItemContainer?.Tag is string key)
        {
            ViewModel.NavigateCommand.Execute(key);
        }
    }

    // Mantiene la selección alineada con la página actual (botones internos, GoBack…).
    private void Navigation_Navigated(object? sender, string pageKey)
    {
        var menuKey = SectionFor(pageKey);
        if (menuKey is null)
        {
            return;
        }

        var item = FindItem(NavView.MenuItems, menuKey) ?? FindItem(NavView.FooterMenuItems, menuKey);
        if (item is not null && !ReferenceEquals(NavView.SelectedItem, item))
        {
            NavView.SelectedItem = item;
        }
    }

    /// <summary>Ítem del menú que representa cada página (las de detalle marcan su sección).</summary>
    private static string? SectionFor(string pageKey) => pageKey switch
    {
        PageKeys.RackDetail or PageKeys.RackEditor => PageKeys.Racks,
        PageKeys.FloorPlan or PageKeys.FloorPlanEditor or PageKeys.RackOnPlan => PageKeys.Sites,
        PageKeys.ProjectDetail => PageKeys.Projects,
        PageKeys.TooltipGallery => null,
        _ => pageKey,
    };

    /// <summary>Busca primero en los hijos, para que Networks marque «LAN / VLAN» y no «Redes».</summary>
    private static NavigationViewItem? FindItem(IList<object> items, string key)
    {
        foreach (var item in items.OfType<NavigationViewItem>())
        {
            if (item.MenuItems.Count > 0 && FindItem(item.MenuItems, key) is { } child)
            {
                return child;
            }

            if (Equals(item.Tag, key))
            {
                return item;
            }
        }

        return null;
    }
}
