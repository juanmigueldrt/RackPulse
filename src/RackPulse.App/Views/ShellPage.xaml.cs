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
    private PermissionUiHelper? _permissions;

    public ShellPage()
    {
        ViewModel = App.Services.GetRequiredService<ShellViewModel>();
        InitializeComponent();

        _navigation = App.Services.GetRequiredService<INavigationService>();
        _navigation.Navigated += Navigation_Navigated;
        _navigation.Initialize(ContentFrame);
        Loaded += ShellPage_Loaded;
        Unloaded += ShellPage_Unloaded;

        // Compatibilidad con M2-11: la app arranca en Racks; Locales queda a un clic.
        ViewModel.NavigateCommand.Execute(PageKeys.Racks);
    }

    public ShellViewModel ViewModel { get; }

    // P1 · ORC-210: el chip refleja la sesión real (Admin por defecto tras InitializeRackPulseDatabase).
    private void ShellPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (_permissions is null)
        {
            _permissions = PermissionUiHelper.TryCreate();
            if (_permissions is not null)
            {
                _permissions.Changed += Permissions_Changed;
            }
        }

        UpdateUserChip();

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
        if (_permissions is not null)
        {
            _permissions.Changed -= Permissions_Changed;
            _permissions.Dispose();
            _permissions = null;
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
            UserNameText.Text = "Sin sesión";
            UserRoleText.Text = "Pulsa para iniciar sesión";
            ToolTipService.SetToolTip(UserChipButton, "Iniciar sesión");
            return;
        }

        var scope = PermissionUiHelper.DescribeScope(user);
        UserInitialsText.Text = Initials(user);
        UserNameText.Text = user.Name;
        UserRoleText.Text = $"{PermissionUiHelper.RoleLabel(user.Role)} · {scope}";
        ToolTipService.SetToolTip(UserChipButton, $"{user.Name} ({PermissionUiHelper.RoleLabel(user.Role)}) · {scope}. Pulsa para cambiar de usuario o cerrar sesión.");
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

        var item = FindItem(NavView.MenuItems, menuKey);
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
