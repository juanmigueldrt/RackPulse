using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Discovery;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Confirmación editable al aceptar una propuesta de descubrimiento (ORC-257). Solo se abre por clic del usuario.
/// Una alta permite editar nombre y tipo; una actualización solo sobrescribe los campos marcados (por defecto, solo
/// los que están vacíos: nada documentado se pisa sin que el usuario lo marque).
/// </summary>
public sealed partial class DiscoveryAcceptDialog : ContentDialog
{
    private static readonly EndpointKind[] KindsInOrder =
        RackPulse.Contracts.Catalogs.EndpointKindCatalog.All.Select(i => i.Kind).ToArray();

    private readonly DiscoveryProposalDto _proposal;

    public DiscoveryAcceptDialog(DiscoveryProposalDto proposal, ElementTheme theme)
    {
        _proposal = proposal ?? throw new ArgumentNullException(nameof(proposal));
        InitializeComponent();
        RequestedTheme = theme;
        PrimaryButtonText = UiText.Get("DiscoveryAccept_Primary", "DiscoveryAccept_Primary");
        CloseButtonText = UiText.Get("DiscoveryAccept_Cancel", "DiscoveryAccept_Cancel");

        var isNew = proposal.Kind == DiscoveryProposalKind.NewEndpoint;
        NewPanel.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;
        UpdatePanel.Visibility = isNew ? Visibility.Collapsed : Visibility.Visible;
        Title = UiText.Get(isNew ? "DiscoveryAccept_TitleNew" : "DiscoveryAccept_TitleUpdate", "DiscoveryAccept_Title");
        SubtitleText.Text = UiText.Get(isNew ? "DiscoveryAccept_SubtitleNew" : "DiscoveryAccept_SubtitleUpdate", "DiscoveryAccept_Subtitle");

        if (isNew)
        {
            NameBox.Text = proposal.SuggestedName ?? string.Empty;
            foreach (var kind in KindsInOrder)
            {
                KindCombo.Items.Add(new ComboBoxItem { Content = WiringCatalog.EndpointKindLabel(kind), Tag = kind });
            }

            KindCombo.SelectedIndex = Math.Max(Array.IndexOf(KindsInOrder, EndpointKind.Other), 0);
            NewSummaryText.Text = string.Format(CultureInfo.CurrentCulture, UiText.Get("DiscoveryAccept_NewSummary", "DiscoveryAccept_NewSummary"),
                proposal.Ip ?? "—", proposal.Mac ?? "—", proposal.Vendor ?? "—");
        }
        else
        {
            Configure(IpCheck, "DiscoveryAccept_FieldIp", _proposal.CurrentIp, _proposal.Ip);
            Configure(MacCheck, "DiscoveryAccept_FieldMac", _proposal.CurrentMac, _proposal.Mac);
            Configure(VendorCheck, "DiscoveryAccept_FieldVendor", null, _proposal.Vendor);
        }
    }

    /// <summary>Opciones confirmadas, o nulo si se cancela.</summary>
    public DiscoveryAcceptOptions? Options { get; private set; }

    private static void Configure(CheckBox box, string key, string? current, string? proposed)
    {
        var empty = UiText.Get("DiscoveryAccept_Empty", "DiscoveryAccept_Empty");
        box.Content = string.Format(CultureInfo.CurrentCulture, UiText.Get(key, key), string.IsNullOrEmpty(current) ? empty : current, proposed ?? empty);
        box.Visibility = string.IsNullOrEmpty(proposed) ? Visibility.Collapsed : Visibility.Visible;
        box.IsChecked = string.IsNullOrEmpty(current) && !string.IsNullOrEmpty(proposed); // lo ya documentado no se marca por defecto
    }

    private void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        if (_proposal.Kind == DiscoveryProposalKind.NewEndpoint)
        {
            var name = NameBox.Text.Trim();
            if (name.Length == 0)
            {
                Fail(args, "DiscoveryAccept_NameRequired");
                return;
            }

            var kind = (KindCombo.SelectedItem as ComboBoxItem)?.Tag is EndpointKind k ? k : EndpointKind.Other;
            Options = new DiscoveryAcceptOptions(name, kind);
            return;
        }

        var fields = new List<DiscoveryField>();
        if (IpCheck.IsChecked == true && IpCheck.Visibility == Visibility.Visible) fields.Add(DiscoveryField.Ip);
        if (MacCheck.IsChecked == true && MacCheck.Visibility == Visibility.Visible) fields.Add(DiscoveryField.Mac);
        if (VendorCheck.IsChecked == true && VendorCheck.Visibility == Visibility.Visible) fields.Add(DiscoveryField.Vendor);
        if (fields.Count == 0)
        {
            Fail(args, "DiscoveryAccept_NoFields");
            return;
        }

        Options = new DiscoveryAcceptOptions(Fields: fields);
    }

    private void Fail(ContentDialogButtonClickEventArgs args, string key)
    {
        args.Cancel = true;
        ErrorBar.Message = UiText.Get(key, key);
        ErrorBar.IsOpen = true;
    }
}
