using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts;
using RackPulse.Contracts.Security;

namespace RackPulse.App.Services;

/// <summary>
/// Bloqueo por permisos de una página (P1 · ORC-210) sobre <see cref="PermissionUiHelper"/>: crea el ayudante en
/// <see cref="FrameworkElement.Loaded"/>, lo libera en <see cref="FrameworkElement.Unloaded"/> (sin fugas de la suscripción a
/// <see cref="ICurrentUserService.CurrentUserChanged"/>) y vuelve a registrar los controles de la página cada vez que se
/// carga. Los botones de fila (plantillas de lista) se apuntan desde su propio <c>Loaded</c> con <see cref="AddRow"/>; su
/// objetivo se calcula con el <see cref="FrameworkElement.Tag"/> vigente, así sobreviven al reciclado de contenedores.
/// </summary>
/// <remarks>
/// Con los datos simulados (sin <see cref="IPermissionService"/>) no restringe nada. La seguridad real está en los
/// comandos; esto solo deshabilita lo que va a ser rechazado y explica el motivo en el tooltip.
/// </remarks>
public sealed class PageGate
{
    private readonly List<Entry> _entries = new();
    private PermissionUiHelper? _helper;

    /// <summary>Crea el bloqueo de <paramref name="page"/> (normalmente en el constructor de la página).</summary>
    /// <param name="page">Página o control raíz.</param>
    public PageGate(FrameworkElement page)
    {
        ArgumentNullException.ThrowIfNull(page);
        page.Loaded += Page_Loaded;
        page.Unloaded += Page_Unloaded;
        if (page.IsLoaded)
        {
            Attach();
        }
    }

    /// <summary>Se lanza en el hilo de UI tras un cambio de usuario (después de reevaluar los controles).</summary>
    public event EventHandler? Changed;

    /// <summary>Ayudante activo (nulo con la página descargada o con datos simulados).</summary>
    public PermissionUiHelper? Helper => _helper;

    /// <summary>Registra un control fijo de la página.</summary>
    /// <param name="control">Control.</param>
    /// <param name="required">Permisos requeridos.</param>
    /// <param name="target">Objetivo (perezoso), o nulo para comprobar solo los permisos del rol.</param>
    /// <param name="action">Acción en infinitivo para el tooltip.</param>
    /// <returns>El mismo bloqueo, para encadenar.</returns>
    public PageGate Add(Control control, Permission required, Func<ResourceScopeTarget?>? target = null, string? action = null)
    {
        ArgumentNullException.ThrowIfNull(control);
        _entries.RemoveAll(e => !e.Control.TryGetTarget(out var c) || ReferenceEquals(c, control));
        _entries.Add(new Entry(new WeakReference<Control>(control), required, target, action));
        if (_helper is not null)
        {
            _helper.Register(control, required, target, action);
            _ = _helper.ApplyAsync(control, required, SafeTarget(target), action);
        }

        return this;
    }

    /// <summary>Registra un botón de fila desde su evento <c>Loaded</c>; el objetivo se deduce de su <c>Tag</c>.</summary>
    /// <param name="sender">Botón (remitente del evento).</param>
    /// <param name="required">Permisos requeridos.</param>
    /// <param name="targetFromTag">Objetivo a partir del <c>Tag</c>, o nulo para solo flags.</param>
    /// <param name="action">Acción en infinitivo para el tooltip.</param>
    public void AddRow(object sender, Permission required, Func<object?, ResourceScopeTarget?>? targetFromTag = null, string? action = null)
    {
        if (sender is Control control)
        {
            Add(control, required, targetFromTag is null ? null : () => targetFromTag(control.Tag), action);
        }
    }

    /// <summary>Reevalúa todos los controles (p. ej. al cambiar la selección).</summary>
    /// <returns>Tarea.</returns>
    public Task RefreshAsync() => _helper?.RefreshAsync() ?? Task.CompletedTask;

    /// <summary>Indica si el usuario actual puede (verdadero sin servicios de permisos).</summary>
    /// <param name="required">Permisos.</param>
    /// <param name="target">Objetivo, o nulo.</param>
    /// <returns>Verdadero si puede.</returns>
    public Task<bool> CanAsync(Permission required, ResourceScopeTarget? target = null)
        => _helper?.CanAsync(required, target) ?? Task.FromResult(true);

    /// <summary>
    /// Comprobación en el clic (para botones cuyo <c>IsEnabled</c> ya depende del ViewModel): si falta el permiso, explica
    /// el motivo en un diálogo con el tema de <paramref name="owner"/> y devuelve falso.
    /// </summary>
    /// <param name="owner">Elemento de la página (aporta <c>XamlRoot</c> y tema).</param>
    /// <param name="required">Permisos.</param>
    /// <param name="target">Objetivo, o nulo.</param>
    /// <param name="action">Acción en infinitivo.</param>
    /// <returns>Verdadero si puede continuar.</returns>
    public async Task<bool> EnsureAsync(FrameworkElement owner, Permission required, ResourceScopeTarget? target = null, string? action = null)
    {
        ArgumentNullException.ThrowIfNull(owner);
        if (await CanAsync(required, target))
        {
            return true;
        }

        if (owner.XamlRoot is { } root)
        {
            var dialog = new ContentDialog
            {
                XamlRoot = root,
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["DsBgSolidBaseBrush"],
                RequestedTheme = owner.ActualTheme,
                Title = "Permiso denegado",
                Content = DeniedReason(required, action),
                CloseButtonText = "Cerrar",
            };
            try
            {
                await dialog.ShowAsync();
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"PageGate: no se pudo mostrar el aviso de permisos: {ex}");
            }
        }

        return false;
    }

    /// <summary>Motivo legible de una denegación para el usuario actual.</summary>
    /// <param name="required">Permisos.</param>
    /// <param name="action">Acción en infinitivo.</param>
    /// <returns>Texto.</returns>
    public string DeniedReason(Permission required, string? action = null)
        => PermissionUiHelper.DeniedReason(_helper?.CurrentUser, required, action);

    private void Page_Loaded(object sender, RoutedEventArgs e) => Attach();

    private void Page_Unloaded(object sender, RoutedEventArgs e) => Detach();

    private void Attach()
    {
        if (_helper is not null)
        {
            return;
        }

        _helper = PermissionUiHelper.TryCreate();
        if (_helper is null)
        {
            return;
        }

        _helper.Changed += Helper_Changed;
        _entries.RemoveAll(e => !e.Control.TryGetTarget(out _));
        foreach (var entry in _entries)
        {
            if (entry.Control.TryGetTarget(out var control))
            {
                _helper.Register(control, entry.Required, entry.Target, entry.Action);
            }
        }

        _ = SafeRefreshAsync();
    }

    private void Detach()
    {
        if (_helper is null)
        {
            return;
        }

        _helper.Changed -= Helper_Changed;
        _helper.Dispose();
        _helper = null;
    }

    private async Task SafeRefreshAsync()
    {
        try
        {
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"PageGate: error al aplicar permisos: {ex}");
        }
    }

    private void Helper_Changed(object? sender, CurrentUserChangedEventArgs e) => Changed?.Invoke(this, EventArgs.Empty);

    private static ResourceScopeTarget? SafeTarget(Func<ResourceScopeTarget?>? target)
    {
        try
        {
            return target?.Invoke();
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed record Entry(WeakReference<Control> Control, Permission Required, Func<ResourceScopeTarget?>? Target, string? Action);
}
