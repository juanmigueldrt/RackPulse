using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Alta de local (P1 · ORC-207) con <see cref="ISiteCommandService.CreateSiteAsync"/>. Los errores de validación y los
/// del <see cref="CommandResult"/> (incluido <c>Forbidden</c>) se muestran en la InfoBar sin cerrar el diálogo; con
/// éxito el local queda en <see cref="Created"/>. El llamador fija <see cref="ContentDialog.XamlRoot"/>.
/// </summary>
public sealed partial class SiteEditDialog : ContentDialog
{
    /// <summary>Centro por defecto cuando no se indican coordenadas (Puerta del Sol, Madrid).</summary>
    public static readonly GeoPoint DefaultLocation = new(40.4168, -3.7038);

    private static readonly string[] Statuses = { "Operativo", "En obra", "Planificado", "Inactivo" };

    private readonly ISiteCommandService _commands;

    /// <param name="commands">Servicio de comandos de locales.</param>
    /// <param name="theme">Tema real de la página que abre el diálogo.</param>
    public SiteEditDialog(ISiteCommandService commands, ElementTheme theme)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        InitializeComponent();
        RequestedTheme = theme;
        foreach (var status in Statuses)
        {
            StatusCombo.Items.Add(status);
        }

        StatusCombo.SelectedIndex = 0;
        LatBox.Value = double.NaN;
        LonBox.Value = double.NaN;
    }

    /// <summary>Local creado, o nulo si se canceló.</summary>
    public SiteDto? Created { get; private set; }

    /// <summary>Valida los campos y compone el borrador (o devuelve el error legible).</summary>
    /// <param name="name">Nombre.</param>
    /// <param name="address">Dirección.</param>
    /// <param name="city">Ciudad.</param>
    /// <param name="status">Estado.</param>
    /// <param name="lat">Latitud (NaN = vacía).</param>
    /// <param name="lon">Longitud (NaN = vacía).</param>
    /// <param name="notes">Notas.</param>
    /// <param name="error">Error, o nulo.</param>
    /// <returns>El borrador, o nulo si hay error.</returns>
    public static SiteDraft? BuildDraft(string? name, string? address, string? city, string? status, double lat, double lon, string? notes, out string? error)
    {
        error = null;
        var cleanName = name?.Trim() ?? string.Empty;
        if (cleanName.Length == 0)
        {
            error = "El nombre del local es obligatorio.";
            return null;
        }

        var hasLat = !double.IsNaN(lat);
        var hasLon = !double.IsNaN(lon);
        if (hasLat != hasLon)
        {
            error = "Indica latitud y longitud a la vez, o deja ambas vacías.";
            return null;
        }

        if (hasLat && (lat is < -90 or > 90 || double.IsInfinity(lat)))
        {
            error = "La latitud debe estar entre -90 y 90.";
            return null;
        }

        if (hasLon && (lon is < -180 or > 180 || double.IsInfinity(lon)))
        {
            error = "La longitud debe estar entre -180 y 180.";
            return null;
        }

        var location = hasLat ? new GeoPoint(lat, lon) : DefaultLocation;
        var cleanNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        return new SiteDraft(cleanName, address?.Trim() ?? string.Empty, city?.Trim() ?? string.Empty, status?.Trim() ?? string.Empty, location, cleanNotes);
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var status = StatusCombo.SelectedItem as string ?? StatusCombo.Text;
        var draft = BuildDraft(NameBox.Text, AddressBox.Text, CityBox.Text, status, LatBox.Value, LonBox.Value, NotesBox.Text, out var error);
        if (draft is null)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, error ?? "Revisa los datos del local.");
            return;
        }

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = await _commands.CreateSiteAsync(draft).ConfigureAwait(true);
            if (result.Failed || result.Value is null)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            Created = result.Value;
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, ex.Message);
        }
        finally
        {
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }
}
