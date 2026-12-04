using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Dialogs;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Controls.Networks;

/// <summary>
/// Modal crear / editar LAN-VLAN (ORC-188, D16 / L16). Valida nombre, VLAN ID (1–4094, único),
/// CIDR y gateway, y guarda con <see cref="INetworkService.SaveNetworkAsync"/>.
/// El llamador fija <see cref="ContentDialog.XamlRoot"/> antes de <c>ShowAsync()</c>.
/// </summary>
public sealed partial class NetworkEditorDialog : ContentDialog
{
    private readonly INetworkService _networkService;
    private readonly NetworkDto? _existing;
    private readonly IReadOnlyList<NetworkDto> _otherNetworks;
    private readonly FrameworkElement _themeScope;
    private string _colorTokenKey;
    private NetworkKind _kind;

    /// <param name="networkService">Servicio con el que se guarda.</param>
    /// <param name="existing">Red a editar, o nulo para crear.</param>
    /// <param name="allNetworks">Redes existentes (para validar que el VLAN ID no se repita).</param>
    /// <param name="themeScope">Elemento cuyo tema real se usa para los colores del selector (la página).</param>
    public NetworkEditorDialog(
        INetworkService networkService,
        NetworkDto? existing,
        IReadOnlyList<NetworkDto> allNetworks,
        FrameworkElement themeScope)
    {
        _networkService = networkService ?? throw new ArgumentNullException(nameof(networkService));
        _themeScope = themeScope ?? throw new ArgumentNullException(nameof(themeScope));
        _existing = existing;
        _otherNetworks = (allNetworks ?? Array.Empty<NetworkDto>())
            .Where(n => existing is null || n.Id != existing.Id)
            .ToList();

        InitializeComponent();

        RequestedTheme = themeScope.ActualTheme;
        _kind = existing?.Kind ?? NetworkKind.Vlan;
        _colorTokenKey = existing?.ColorTokenKey is { } key && NetworkTokenBrushes.IsTokenKey(key)
            ? key
            : NetworkTokenBrushes.PaletteKeys[1];

        if (existing is not null)
        {
            Title = "Editar LAN / VLAN";
            SubtitleText.Text = existing.VlanTag is int tag
                ? string.Create(CultureInfo.CurrentCulture, $"{existing.Name} · VLAN {tag} · {existing.AssignedPorts} puertos asignados")
                : string.Create(CultureInfo.CurrentCulture, $"{existing.Name} · LAN nativa · {existing.AssignedPorts} puertos asignados");
            NameBox.Text = existing.Name;
            CidrBox.Text = existing.Cidr;
            GatewayBox.Text = existing.Gateway ?? string.Empty;
            DescriptionBox.Text = existing.Description ?? string.Empty;
            VlanIdBox.Value = existing.VlanTag ?? double.NaN;
        }
        else
        {
            VlanIdBox.Value = SuggestVlanId();
        }

        ApplyKind();
        BuildColorPalette();
        ActualThemeChanged += (_, _) => BuildColorPalette();
    }

    /// <summary>Red guardada tras pulsar «Guardar», o nulo si se canceló.</summary>
    public NetworkDto? SavedNetwork { get; private set; }

    private void OnKindToggleClick(object sender, RoutedEventArgs e)
    {
        _kind = ReferenceEquals(sender, LanToggle) ? NetworkKind.Lan : NetworkKind.Vlan;
        ApplyKind();
    }

    private void ApplyKind()
    {
        var isVlan = _kind == NetworkKind.Vlan;
        LanToggle.IsChecked = !isVlan;
        VlanToggle.IsChecked = isVlan;
        VlanIdBox.IsEnabled = isVlan;
        VlanLabel.Opacity = isVlan ? 1 : 0.5;
        if (isVlan && double.IsNaN(VlanIdBox.Value))
        {
            VlanIdBox.Value = SuggestVlanId();
        }
    }

    private int SuggestVlanId()
    {
        var used = _otherNetworks.Where(n => n.VlanTag is not null).Select(n => n.VlanTag!.Value).ToHashSet();
        for (var candidate = 10; candidate <= 4094; candidate += 10)
        {
            if (!used.Contains(candidate))
            {
                return candidate;
            }
        }

        return Enumerable.Range(1, 4094).FirstOrDefault(i => !used.Contains(i), 1);
    }

    private void BuildColorPalette()
    {
        ColorPanel.Children.Clear();
        var ring = NetworkTokenBrushes.Resolve("RpTextPrimaryBrush", _themeScope);
        var onAccent = NetworkTokenBrushes.Resolve("RpOnAccentBrush", _themeScope);

        foreach (var key in NetworkTokenBrushes.PaletteKeys)
        {
            var selected = string.Equals(key, _colorTokenKey, StringComparison.Ordinal);
            var swatch = new Grid { Width = 32, Height = 32 };
            swatch.Children.Add(new Ellipse
            {
                Width = 26,
                Height = 26,
                Fill = NetworkTokenBrushes.Resolve(key, _themeScope),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            });
            if (selected)
            {
                swatch.Children.Add(new Ellipse { Width = 32, Height = 32, Stroke = ring, StrokeThickness = 2 });
                swatch.Children.Add(new FontIcon
                {
                    Glyph = "",
                    FontSize = 12,
                    Foreground = onAccent,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                });
            }

            var button = new Button
            {
                Content = swatch,
                Tag = key,
                Padding = new Thickness(0),
                MinWidth = 0,
                MinHeight = 0,
                BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                CornerRadius = new CornerRadius(16),
            };
            var name = NetworkTokenBrushes.DisplayName(key) + (selected ? " (seleccionado)" : string.Empty);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Color " + name);
            ToolTipService.SetToolTip(button, NetworkTokenBrushes.DisplayName(key));
            button.Click += OnColorClick;
            ColorPanel.Children.Add(button);
        }
    }

    private void OnColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string key })
        {
            _colorTokenKey = key;
            BuildColorPalette();
        }
    }

    private async void OnOpened(ContentDialog sender, ContentDialogOpenedEventArgs args)
        => await TagsPicker.InitializeAsync(RackPulse.Contracts.Tags.TagTargetKind.Network, _existing?.Id.Value).ConfigureAwait(true);

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var dto = Validate(out var error);
        if (dto is null)
        {
            args.Cancel = true;
            ShowError(error);
            return;
        }

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            // Si la red ya se guardó y solo falló el guardado de etiquetas, el reintento actualiza la misma red.
            SavedNetwork = await _networkService.SaveNetworkAsync(SavedNetwork is { } prior ? dto with { Id = prior.Id } : dto).ConfigureAwait(true);

            // ORC-259: etiquetas de la red (las asignaciones son de la organización activa).
            if (await TagsPicker.SaveAsync(SavedNetwork.Id.Value).ConfigureAwait(true) is { Failed: true } tagFailure)
            {
                args.Cancel = true;
                ShowError(CommandFeedback.FormatErrors(tagFailure));
            }
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or KeyNotFoundException)
        {
            args.Cancel = true;
            ShowError(ex.Message);
        }
        finally
        {
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }

    private NetworkDto? Validate(out string error)
    {
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            error = "El nombre es obligatorio.";
            return null;
        }

        if (_otherNetworks.Any(n => string.Equals(n.Name, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            error = $"Ya existe una red llamada «{name}».";
            return null;
        }

        int? vlanTag = null;
        if (_kind == NetworkKind.Vlan)
        {
            var value = VlanIdBox.Value;
            if (double.IsNaN(value) || value != Math.Floor(value) || value < 1 || value > 4094)
            {
                error = "El VLAN ID debe ser un número entero entre 1 y 4094.";
                return null;
            }

            vlanTag = (int)value;
            if (_otherNetworks.Any(n => n.VlanTag == vlanTag))
            {
                error = string.Create(CultureInfo.CurrentCulture, $"El VLAN ID {vlanTag} ya está en uso.");
                return null;
            }
        }

        var cidr = CidrBox.Text.Trim();
        if (!TryParseCidr(cidr, out var networkAddress, out var prefix))
        {
            error = "La subred debe estar en notación CIDR, por ejemplo 10.1.30.0/24.";
            return null;
        }

        var gatewayText = GatewayBox.Text.Trim();
        string? gateway = null;
        if (gatewayText.Length > 0)
        {
            if (!IPAddress.TryParse(gatewayText, out var gatewayAddress) || gatewayAddress.AddressFamily != networkAddress.AddressFamily)
            {
                error = "El gateway debe ser una dirección IP válida de la misma familia que la subred.";
                return null;
            }

            if (!IsInSubnet(gatewayAddress, networkAddress, prefix))
            {
                error = $"El gateway {gatewayText} no pertenece a la subred {cidr}.";
                return null;
            }

            gateway = gatewayAddress.ToString();
        }

        var description = DescriptionBox.Text.Trim();
        error = string.Empty;
        return new NetworkDto(
            _existing?.Id ?? default,
            _kind,
            name,
            vlanTag,
            string.Create(CultureInfo.InvariantCulture, $"{networkAddress}/{prefix}"),
            gateway,
            _colorTokenKey,
            _existing?.AssignedPorts ?? 0,
            description.Length == 0 ? null : description);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }

    /// <summary>Analiza «a.b.c.d/n» (o IPv6) y normaliza la dirección a la de red.</summary>
    private static bool TryParseCidr(string text, out IPAddress network, out int prefix)
    {
        network = IPAddress.None;
        prefix = 0;
        var slash = text.IndexOf('/', StringComparison.Ordinal);
        if (slash <= 0 || slash == text.Length - 1)
        {
            return false;
        }

        if (!IPAddress.TryParse(text[..slash], out var address)
            || !int.TryParse(text[(slash + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out prefix))
        {
            return false;
        }

        var maxPrefix = address.AddressFamily == AddressFamily.InterNetwork ? 32 : 128;
        if (prefix < 0 || prefix > maxPrefix)
        {
            return false;
        }

        network = Mask(address, prefix);
        return true;
    }

    private static bool IsInSubnet(IPAddress address, IPAddress network, int prefix) =>
        Mask(address, prefix).Equals(network);

    private static IPAddress Mask(IPAddress address, int prefix)
    {
        var bytes = address.GetAddressBytes();
        for (var i = 0; i < bytes.Length; i++)
        {
            var bits = Math.Clamp(prefix - (i * 8), 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - bits));
        }

        return new IPAddress(bytes);
    }
}
