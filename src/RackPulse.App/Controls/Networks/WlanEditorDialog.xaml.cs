using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.ViewModels.Networks;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Controls.Networks;

/// <summary>
/// Editor de WLAN (ORC-188, D17 / L17): crea o edita un <see cref="WlanDto"/> vinculado a una red
/// existente de <see cref="INetworkService.GetNetworksAsync"/> y lo guarda con <see cref="INetworkService.SaveWlanAsync"/>.
/// El llamador fija <see cref="ContentDialog.XamlRoot"/> antes de <c>ShowAsync()</c>.
/// </summary>
public sealed partial class WlanEditorDialog : ContentDialog
{
    private static readonly WlanSecurity[] Securities =
    {
        WlanSecurity.Wpa3Personal,
        WlanSecurity.Wpa2Personal,
        WlanSecurity.Wpa2Enterprise,
        WlanSecurity.Open,
    };

    private static readonly WlanBand[] Bands =
    {
        WlanBand.Dual,
        WlanBand.Ghz24,
        WlanBand.Ghz5,
        WlanBand.Ghz6,
    };

    private readonly INetworkService _networkService;
    private readonly WlanDto? _existing;
    private readonly IReadOnlyList<NetworkDto> _networks;
    private readonly IReadOnlyList<string> _otherSsids;

    /// <param name="networkService">Servicio con el que se guarda.</param>
    /// <param name="networks">Redes cableadas a las que se puede vincular.</param>
    /// <param name="existingWlans">WLAN existentes (para validar que el SSID no se repita).</param>
    /// <param name="existing">WLAN a editar, o nulo para crear.</param>
    /// <param name="themeScope">Elemento cuyo tema real adopta el modal (la página).</param>
    public WlanEditorDialog(
        INetworkService networkService,
        IReadOnlyList<NetworkDto> networks,
        IReadOnlyList<WlanDto> existingWlans,
        WlanDto? existing,
        FrameworkElement themeScope)
    {
        ArgumentNullException.ThrowIfNull(themeScope);
        _networkService = networkService ?? throw new ArgumentNullException(nameof(networkService));
        _networks = networks ?? Array.Empty<NetworkDto>();
        _existing = existing;
        _otherSsids = (existingWlans ?? Array.Empty<WlanDto>())
            .Where(w => existing is null || w.Id != existing.Id)
            .Select(w => w.Ssid)
            .ToList();

        InitializeComponent();
        RequestedTheme = themeScope.ActualTheme;

        foreach (var security in Securities)
        {
            SecurityCombo.Items.Add(WlanText.Security(security));
        }

        foreach (var band in Bands)
        {
            BandCombo.Items.Add(WlanText.Band(band));
        }

        foreach (var network in _networks)
        {
            NetworkCombo.Items.Add(WlanText.Network(network));
        }

        if (existing is not null)
        {
            Title = "Editar WLAN";
            SubtitleText.Text = string.Create(CultureInfo.CurrentCulture, $"{existing.Ssid} · emitida por {existing.AccessPointCount} AP");
            SsidBox.Text = existing.Ssid;
            SecurityCombo.SelectedIndex = Math.Max(0, Array.IndexOf(Securities, existing.Security));
            BandCombo.SelectedIndex = Math.Max(0, Array.IndexOf(Bands, existing.Band));
            NetworkCombo.SelectedIndex = IndexOfNetwork(existing.NetworkId);
            HiddenSwitch.IsOn = existing.Hidden;
        }
        else
        {
            SecurityCombo.SelectedIndex = 0;
            BandCombo.SelectedIndex = 0;
            NetworkCombo.SelectedIndex = _networks.Count > 0 ? 0 : -1;
        }

        if (_networks.Count == 0)
        {
            ShowError("No hay redes LAN / VLAN. Crea primero una red para vincular la WLAN.");
            IsPrimaryButtonEnabled = false;
        }
    }

    /// <summary>WLAN guardada tras pulsar «Guardar», o nulo si se canceló.</summary>
    public WlanDto? SavedWlan { get; private set; }

    private int IndexOfNetwork(NetworkId id)
    {
        for (var i = 0; i < _networks.Count; i++)
        {
            if (_networks[i].Id == id)
            {
                return i;
            }
        }

        return -1;
    }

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
            SavedWlan = await _networkService.SaveWlanAsync(dto).ConfigureAwait(true);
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

    private WlanDto? Validate(out string error)
    {
        var ssid = SsidBox.Text.Trim();
        if (ssid.Length == 0)
        {
            error = "El SSID es obligatorio.";
            return null;
        }

        if (System.Text.Encoding.UTF8.GetByteCount(ssid) > 32)
        {
            error = "El SSID no puede superar 32 bytes.";
            return null;
        }

        if (_otherSsids.Any(s => string.Equals(s, ssid, StringComparison.Ordinal)))
        {
            error = $"Ya existe una WLAN con el SSID «{ssid}».";
            return null;
        }

        if (NetworkCombo.SelectedIndex < 0 || NetworkCombo.SelectedIndex >= _networks.Count)
        {
            error = "Selecciona la red LAN / VLAN a la que se vincula la WLAN.";
            return null;
        }

        var network = _networks[NetworkCombo.SelectedIndex];
        var security = Securities[Math.Max(0, SecurityCombo.SelectedIndex)];
        var band = Bands[Math.Max(0, BandCombo.SelectedIndex)];

        error = string.Empty;
        return new WlanDto(
            _existing?.Id ?? default,
            ssid,
            security,
            band,
            network.Id,
            WlanText.Network(network),
            HiddenSwitch.IsOn,
            _existing?.AccessPointCount ?? 0);
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorPanel.Visibility = Visibility.Visible;
    }
}
