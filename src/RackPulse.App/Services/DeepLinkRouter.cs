using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Navigation;
using RackPulse.Contracts.Services;
using RackPulse.Contracts.Users;
using RackPulse.Core.Navigation;

namespace RackPulse.App.Services;

/// <summary>
/// P2 · ORC-216 — Enrutador interno de enlaces <c>rackpulse://{tipo}/{guid}</c>. Resuelve el destino con los servicios
/// de consulta y navega con la API existente de <see cref="INavigationService"/> (sin métodos nuevos):
/// <list type="bullet">
/// <item><c>site</c> → <see cref="PageKeys.Sites"/> con <see cref="SiteId"/> (la página enfoca el local).</item>
/// <item><c>floor</c> → <see cref="PageKeys.FloorPlan"/> con <see cref="FloorId"/>.</item>
/// <item><c>room</c> → <see cref="PageKeys.FloorPlan"/> con el <see cref="FloorId"/> de la planta que contiene la sala
/// (el plano no admite hoy preseleccionar sala).</item>
/// <item><c>rack</c> → <see cref="PageKeys.RackDetail"/> con <see cref="RackId"/>.</item>
/// <item><c>device</c> → <see cref="PageKeys.RackDetail"/> con <see cref="RackNavigationRequest"/> (equipo seleccionado).</item>
/// <item><c>port</c> → <see cref="PageKeys.RackDetail"/> con <see cref="RackNavigationRequest"/> (puerto resaltado y tooltip).</item>
/// </list>
/// Debe invocarse desde el hilo de UI (la navegación toca el <c>Frame</c>); las continuaciones no usan
/// <c>ConfigureAwait(false)</c>. Si el <c>Frame</c> aún no está inicializado (arranque en frío), el enlace queda en
/// <see cref="PendingLink"/> y se reintenta con <see cref="TryNavigatePendingAsync"/>. Nunca lanza salvo cancelación.
/// </summary>
public sealed class DeepLinkRouter
{
    private readonly INavigationService _navigation;
    private readonly ISiteQueryService _sites;
    private readonly IRackQueryService _racks;

    /// <param name="navigation">Navegación del shell.</param>
    /// <param name="sites">Consulta de locales/plantas/planos (resolución de salas).</param>
    /// <param name="racks">Consulta de racks (resolución de equipos y puertos).</param>
    public DeepLinkRouter(INavigationService navigation, ISiteQueryService sites, IRackQueryService racks)
    {
        _navigation = navigation ?? throw new ArgumentNullException(nameof(navigation));
        _sites = sites ?? throw new ArgumentNullException(nameof(sites));
        _racks = racks ?? throw new ArgumentNullException(nameof(racks));
    }

    /// <summary>Enlace recibido que no se pudo navegar porque el shell aún no estaba listo.</summary>
    public RackPulseDeepLink? PendingLink { get; private set; }

    /// <summary>Último error legible (destino inexistente, enlace inválido…), o nulo.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// P3 · ORC-225: token de un enlace <c>rackpulse://invite?token=…</c> recibido antes de que la ventana tuviera
    /// <c>XamlRoot</c>; se abre con <see cref="TryOpenPendingInvitationAsync"/>.
    /// </summary>
    public string? PendingInvitationToken { get; private set; }

    /// <summary>Guarda un token de invitación para abrir el diálogo de aceptación cuando la ventana esté lista.</summary>
    /// <param name="token">Token (o enlace completo).</param>
    public void QueueInvitation(string? token)
    {
        if (!string.IsNullOrWhiteSpace(token))
        {
            PendingInvitationToken = token;
        }
    }

    /// <summary>
    /// Abre <see cref="Dialogs.AcceptInvitationDialog"/> con el token pendiente sobre <paramref name="root"/> (o el
    /// contenido de la ventana principal). Sin <c>XamlRoot</c> el token sigue pendiente. Nunca lanza.
    /// </summary>
    /// <param name="root">Elemento visual cargado, o nulo para usar <c>App.MainWindow.Content</c>.</param>
    /// <returns>Verdadero si se mostró el diálogo.</returns>
    public async Task<bool> TryOpenPendingInvitationAsync(Microsoft.UI.Xaml.FrameworkElement? root = null)
    {
        if (PendingInvitationToken is not { } token)
        {
            return false;
        }

        root ??= App.MainWindow?.Content as Microsoft.UI.Xaml.FrameworkElement;
        if (root?.XamlRoot is null)
        {
            return false; // se reintenta en ShellPage.Loaded
        }

        PendingInvitationToken = null;
        try
        {
            return await Dialogs.AcceptInvitationDialog.ShowForAsync(root, token) is not null;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DeepLinkRouter: no se pudo abrir la invitación: {ex.Message}");
            return false;
        }
    }

    /// <summary>Interpreta y navega un enlace en texto.</summary>
    /// <param name="rawUri">Texto del enlace (<c>rackpulse://rack/{guid}</c> o <c>rackpulse://invite?token=…</c>).</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si se navegó al destino (o se gestionó la invitación).</returns>
    public Task<bool> TryNavigateAsync(string? rawUri, CancellationToken ct = default)
    {
        // P3 · ORC-225: las invitaciones no llevan GUID; abren el diálogo de aceptación en lugar de navegar.
        if (InvitationLinks.TryParseToken(rawUri, out var inviteToken))
        {
            QueueInvitation(inviteToken);
            _ = TryOpenPendingInvitationAsync();
            return Task.FromResult(true);
        }

        if (!RackPulseUriParser.TryParse(rawUri, out var link) || link is null)
        {
            LastError = "El enlace no es un enlace RackPulse válido.";
            return Task.FromResult(false);
        }

        return TryNavigateAsync(link, ct);
    }

    /// <summary>Navega un enlace ya validado.</summary>
    /// <param name="link">Enlace.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si se navegó al destino.</returns>
    public async Task<bool> TryNavigateAsync(RackPulseDeepLink? link, CancellationToken ct = default)
    {
        LastError = null;
        if (link is null || link.Id == Guid.Empty)
        {
            LastError = "Enlace vacío.";
            return false;
        }

        (string PageKey, object Parameter)? destination;
        try
        {
            destination = await ResolveAsync(link, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DeepLinkRouter: error resolviendo {RackPulseUriParser.Build(link)}: {ex.Message}");
            LastError = "No se pudo resolver el destino del enlace.";
            return false;
        }

        if (destination is not { } target)
        {
            LastError ??= "El elemento del enlace no existe o ya no está disponible.";
            return false;
        }

        ct.ThrowIfCancellationRequested();
        bool navigated;
        try
        {
            navigated = _navigation.NavigateTo(target.PageKey, target.Parameter);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"DeepLinkRouter: NavigateTo({target.PageKey}) falló: {ex.Message}");
            navigated = false;
        }

        if (!navigated)
        {
            // Frame aún sin inicializar (arranque en frío): se reintenta cuando el shell esté listo.
            PendingLink = link;
            LastError = "La ventana principal todavía no está lista.";
            return false;
        }

        PendingLink = null;
        return true;
    }

    /// <summary>Reintenta el enlace pendiente (llamar cuando el shell haya inicializado el <c>Frame</c>).</summary>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si había uno y se navegó.</returns>
    public async Task<bool> TryNavigatePendingAsync(CancellationToken ct = default)
    {
        if (PendingLink is not { } link)
        {
            return false;
        }

        PendingLink = null;
        return await TryNavigateAsync(link, ct);
    }

    /// <summary>Resuelve página y parámetro de navegación (sin navegar). Público para pruebas.</summary>
    /// <param name="link">Enlace.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Destino, o nulo si el elemento no existe.</returns>
    public async Task<(string PageKey, object Parameter)?> ResolveAsync(RackPulseDeepLink link, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(link);
        switch (link.Target)
        {
            case DeepLinkTarget.Site:
            {
                var siteId = new SiteId(link.Id);
                var sites = await _sites.GetSitesAsync(ct);
                return sites.Any(s => s.Id == siteId) ? (PageKeys.Sites, siteId) : null;
            }

            case DeepLinkTarget.Floor:
            {
                var floorId = new FloorId(link.Id);
                return await FloorExistsAsync(floorId, ct) ? (PageKeys.FloorPlan, floorId) : null;
            }

            case DeepLinkTarget.Room:
            {
                var roomId = new RoomId(link.Id);
                return await FindFloorOfRoomAsync(roomId, ct) is { } floorId ? (PageKeys.FloorPlan, floorId) : null;
            }

            case DeepLinkTarget.Rack:
            {
                var rackId = new RackId(link.Id);
                return await _racks.GetRackAsync(rackId, ct) is not null ? (PageKeys.RackDetail, rackId) : null;
            }

            case DeepLinkTarget.Device:
            {
                var deviceId = new DeviceId(link.Id);
                var rackId = await FindRackAsync(d => d.Id == deviceId, ct);
                return rackId is { } r
                    ? (PageKeys.RackDetail, new RackNavigationRequest(r, SelectDeviceId: deviceId))
                    : null;
            }

            case DeepLinkTarget.Port:
            {
                var portId = new PortId(link.Id);
                foreach (var summary in await _racks.GetRacksAsync(ct))
                {
                    ct.ThrowIfCancellationRequested();
                    var rack = await _racks.GetRackAsync(summary.Id, ct);
                    var device = rack?.Devices.FirstOrDefault(d => d.Ports.Any(p => p.Id == portId));
                    if (rack is not null && device is not null)
                    {
                        return (PageKeys.RackDetail, new RackNavigationRequest(rack.Id, portId, OpenTooltip: true, SelectDeviceId: device.Id));
                    }
                }

                return null;
            }

            default:
                LastError = "Tipo de enlace no soportado.";
                return null;
        }
    }

    private async Task<bool> FloorExistsAsync(FloorId floorId, CancellationToken ct)
    {
        foreach (var site in await _sites.GetSitesAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            if ((await _sites.GetFloorsAsync(site.Id, ct)).Any(f => f.Id == floorId))
            {
                return true;
            }
        }

        return false;
    }

    private async Task<FloorId?> FindFloorOfRoomAsync(RoomId roomId, CancellationToken ct)
    {
        foreach (var site in await _sites.GetSitesAsync(ct))
        {
            foreach (var floor in await _sites.GetFloorsAsync(site.Id, ct))
            {
                ct.ThrowIfCancellationRequested();
                var plan = await _sites.GetFloorPlanAsync(floor.Id, ct);
                if (plan?.Rooms.Any(r => r.Id == roomId) == true)
                {
                    return floor.Id;
                }
            }
        }

        return null;
    }

    private async Task<RackId?> FindRackAsync(Func<RackDeviceDto, bool> predicate, CancellationToken ct)
    {
        foreach (var summary in await _racks.GetRacksAsync(ct))
        {
            ct.ThrowIfCancellationRequested();
            var rack = await _racks.GetRackAsync(summary.Id, ct);
            if (rack?.Devices.Any(predicate) == true)
            {
                return rack.Id;
            }
        }

        return null;
    }
}
