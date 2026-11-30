using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Dialogs;

/// <summary>
/// P2 · ORC-216 — Edición de <c>SiteEntity.Notes</c> desde la tarjeta del local. Guarda con
/// <see cref="ISiteCommandService.UpdateSiteAsync"/> reenviando intactos el resto de campos del local (nombre,
/// dirección, ciudad, estado y coordenadas); solo cambian las notas. Los errores del <see cref="CommandResult"/>
/// (incluido <c>Forbidden</c>) se muestran en la InfoBar sin cerrar el diálogo; con éxito el local actualizado queda en
/// <see cref="Updated"/>. El llamador fija <see cref="ContentDialog.XamlRoot"/>.
/// </summary>
public sealed partial class SiteNotesDialog : ContentDialog
{
    /// <summary>Longitud máxima de las notas (coincide con <c>MaxLength</c> del cuadro de texto).</summary>
    public const int MaxNotesLength = 4000;

    private readonly ISiteCommandService _commands;
    private readonly SiteDto _site;

    /// <param name="commands">Servicio de comandos de locales.</param>
    /// <param name="site">Local cuyas notas se editan (fuente del resto de campos).</param>
    /// <param name="theme">Tema real de la página que abre el diálogo.</param>
    public SiteNotesDialog(ISiteCommandService commands, SiteDto site, ElementTheme theme)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _site = site ?? throw new ArgumentNullException(nameof(site));
        InitializeComponent();
        RequestedTheme = theme;
        SiteNameText.Text = string.IsNullOrWhiteSpace(site.City) ? site.Name : $"{site.Name} · {site.City}";
        NotesBox.Text = site.Notes ?? string.Empty;
        UpdateCounter();
    }

    /// <summary>Local actualizado, o nulo si se canceló o no se guardó.</summary>
    public SiteDto? Updated { get; private set; }

    /// <summary>
    /// Compone el borrador de actualización a partir del local actual cambiando solo las notas (vacías → nulo).
    /// </summary>
    /// <param name="site">Local actual.</param>
    /// <param name="notes">Notas nuevas.</param>
    /// <returns>El borrador.</returns>
    public static SiteDraft BuildDraft(SiteDto site, string? notes)
    {
        ArgumentNullException.ThrowIfNull(site);
        var clean = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (clean is { Length: > MaxNotesLength })
        {
            clean = clean[..MaxNotesLength];
        }

        return new SiteDraft(site.Name, site.Address, site.City, site.Status, site.Location, clean);
    }

    private void NotesBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateCounter();

    private void UpdateCounter()
        => CounterText.Text = string.Format(CultureInfo.CurrentCulture, "{0} / {1}", NotesBox.Text.Length, MaxNotesLength);

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var draft = BuildDraft(_site, NotesBox.Text);
        if (string.Equals(draft.Notes ?? string.Empty, _site.Notes?.Trim() ?? string.Empty, StringComparison.Ordinal))
        {
            // Sin cambios: se cierra sin escribir ni registrar actividad.
            return;
        }

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = await _commands.UpdateSiteAsync(_site.Id, draft).ConfigureAwait(true);
            if (result.Failed || result.Value is null)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            Updated = result.Value;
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
