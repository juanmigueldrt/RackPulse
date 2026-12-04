using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Services;
using RackPulse.Contracts.Discovery;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Perfiles SNMP v1/v2c (ORC-258). Solo se abre por clic del usuario. La community se escribe en un <see cref="PasswordBox"/>
/// y nunca se muestra: al editar queda vacío («sin cambios») y los DTO de lectura no la contienen.
/// </summary>
public sealed partial class SnmpProfilesDialog : ContentDialog
{
    private readonly ISnmpTopologyImportService _service;
    private IReadOnlyList<SnmpProfileDto> _profiles = Array.Empty<SnmpProfileDto>();
    private SnmpProfileDto? _editing;
    private bool _changingSelection;

    /// <summary>Crea el diálogo.</summary>
    /// <param name="service">Servicio de importación SNMP (perfiles).</param>
    /// <param name="theme">Tema real de la página.</param>
    public SnmpProfilesDialog(ISnmpTopologyImportService service, ElementTheme theme)
    {
        _service = service ?? throw new ArgumentNullException(nameof(service));
        InitializeComponent();
        RequestedTheme = theme;
        Title = UiText.Get("SnmpProfiles_Title", "SnmpProfiles_Title");
        CloseButtonText = UiText.Get("SnmpProfiles_Close", "SnmpProfiles_Close");
        VersionCombo.Items.Add(new ComboBoxItem { Content = "SNMP v1", Tag = SnmpProfileVersion.V1 });
        VersionCombo.Items.Add(new ComboBoxItem { Content = "SNMP v2c", Tag = SnmpProfileVersion.V2c });
        VersionCombo.SelectedIndex = 1;
        Opened += async (_, _) => await ReloadAsync(null);
        ShowForm(null);
    }

    private async Task ReloadAsync(SnmpProfileId? select)
    {
        try
        {
            _profiles = await _service.GetProfilesAsync();
        }
        catch (Exception ex) when (ex is InvalidOperationException or Microsoft.Data.Sqlite.SqliteException)
        {
            ErrorBar.Message = ex.Message;
            ErrorBar.IsOpen = true;
            return;
        }

        _changingSelection = true;
        ProfileList.Items.Clear();
        foreach (var p in _profiles)
        {
            var text = string.Format(CultureInfo.CurrentCulture, UiText.Get("SnmpProfiles_RowFormat", "SnmpProfiles_RowFormat"),
                p.Name, p.Version == SnmpProfileVersion.V1 ? "v1" : "v2c", p.Port, p.DeviceCount);
            ProfileList.Items.Add(new ListViewItem { Content = text, Tag = p });
        }

        var target = select is { } id ? _profiles.FirstOrDefault(p => p.Id == id) : null;
        if (target is not null)
        {
            ProfileList.SelectedIndex = _profiles.ToList().IndexOf(target);
        }

        _changingSelection = false;
        ShowForm(target);
    }

    private void ShowForm(SnmpProfileDto? profile)
    {
        _editing = profile;
        NameBox.Text = profile?.Name ?? string.Empty;
        VersionCombo.SelectedIndex = profile?.Version == SnmpProfileVersion.V1 ? 0 : 1;
        PortBox.Value = profile?.Port ?? 161;
        TimeoutBox.Value = profile?.TimeoutMs ?? 2000;
        RetriesBox.Value = profile?.Retries ?? 2;
        CommunityBox.Password = string.Empty;
        CommunityHint.Text = UiText.Get(profile is null ? "SnmpProfiles_CommunityHintNew" : "SnmpProfiles_CommunityHintEdit", "SnmpProfiles_CommunityHint");
        DeleteButton.Visibility = profile is null ? Visibility.Collapsed : Visibility.Visible;
        ErrorBar.IsOpen = false;
    }

    private void OnProfileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!_changingSelection && (ProfileList.SelectedItem as ListViewItem)?.Tag is SnmpProfileDto p)
        {
            ShowForm(p);
        }
    }

    private void OnNewClick(object sender, RoutedEventArgs e)
    {
        _changingSelection = true;
        ProfileList.SelectedIndex = -1;
        _changingSelection = false;
        ShowForm(null);
    }

    private async void OnSaveClick(object sender, RoutedEventArgs e)
    {
        var community = CommunityBox.Password;
        var draft = new SnmpProfileDraft(
            _editing?.Id,
            NameBox.Text,
            (VersionCombo.SelectedItem as ComboBoxItem)?.Tag is SnmpProfileVersion v ? v : SnmpProfileVersion.V2c,
            double.IsNaN(PortBox.Value) ? 161 : (int)PortBox.Value,
            double.IsNaN(TimeoutBox.Value) ? 2000 : (int)TimeoutBox.Value,
            double.IsNaN(RetriesBox.Value) ? 2 : (int)RetriesBox.Value,
            community.Length == 0 ? null : community);
        var result = await _service.SaveProfileAsync(draft);
        CommunityBox.Password = string.Empty;
        if (result.Failed)
        {
            ErrorBar.Message = result.ErrorMessage;
            ErrorBar.IsOpen = true;
            return;
        }

        await ReloadAsync(result.Value!.Id);
    }

    private async void OnDeleteClick(object sender, RoutedEventArgs e)
    {
        if (_editing is null)
        {
            return;
        }

        var result = await _service.DeleteProfileAsync(_editing.Id);
        if (result.Failed)
        {
            ErrorBar.Message = result.ErrorMessage;
            ErrorBar.IsOpen = true;
            return;
        }

        await ReloadAsync(null);
    }
}
