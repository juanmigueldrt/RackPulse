using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.App.Dialogs;

/// <summary>
/// ORC-253: diálogo compartido para crear y editar un proyecto (nombre obligatorio, cliente, estado, resumen y locales
/// vinculados de la organización activa). Guarda con <see cref="IProjectCommandService"/> (permisos + actividad); el código
/// <c>PRJ-AAAA-NNN</c> lo genera el servicio (se envía vacío). Los errores se muestran en la InfoBar sin cerrar.
/// </summary>
public sealed partial class ProjectEditDialog : ContentDialog
{
    /// <summary>Estados persistidos (valores canónicos del modelo) en el orden del selector.</summary>
    public static readonly IReadOnlyList<string> CanonicalStatuses = new[] { "Borrador", "Activo", "Completado" };

    private readonly IProjectCommandService _commands;
    private readonly ISiteQueryService _sites;
    private ProjectDto? _editing;

    /// <param name="commands">Comandos de proyectos.</param>
    /// <param name="sites">Consulta de locales (selector de locales vinculados).</param>
    /// <param name="theme">Tema de la página que abre el diálogo.</param>
    public ProjectEditDialog(IProjectCommandService commands, ISiteQueryService sites, ElementTheme theme)
    {
        _commands = commands ?? throw new ArgumentNullException(nameof(commands));
        _sites = sites ?? throw new ArgumentNullException(nameof(sites));
        InitializeComponent();
        RequestedTheme = theme;
        foreach (var status in CanonicalStatuses)
        {
            StatusCombo.Items.Add(new ComboBoxItem { Content = StatusDisplay(status), Tag = status });
        }

        StatusCombo.SelectedIndex = 0;
        PrimaryButtonText = UiText.Get("ProjectEdit_Create", "Crear proyecto");
        CloseButtonText = UiText.Get("Common_Cancel", "Cancelar");
    }

    /// <summary>Proyecto guardado, o nulo si se canceló.</summary>
    public ProjectDto? Saved { get; private set; }

    /// <summary>Texto localizado de un estado persistido.</summary>
    /// <param name="status">Valor canónico («Borrador», «Activo», «Completado»).</param>
    /// <returns>Texto visible.</returns>
    public static string StatusDisplay(string status) => status switch
    {
        "Borrador" => UiText.Get("Projects_Status_Draft", "Borrador"),
        "Activo" => UiText.Get("Projects_Status_Active", "Activo"),
        "Completado" => UiText.Get("Projects_Status_Completed", "Completado"),
        _ => status,
    };

    /// <summary>Carga los locales y, en edición, precarga el proyecto.</summary>
    /// <param name="existing">Proyecto a editar, o nulo para crear.</param>
    /// <param name="preselectedSiteIds">Locales marcados al crear, o nulo.</param>
    /// <returns>Tarea.</returns>
    public async Task InitializeAsync(ProjectDto? existing, IReadOnlyCollection<SiteId>? preselectedSiteIds = null)
    {
        _editing = existing;
        var linked = (IReadOnlyCollection<SiteId>?)existing?.SiteIds ?? preselectedSiteIds ?? Array.Empty<SiteId>();
        if (existing is not null)
        {
            Title = UiText.Get("ProjectEdit_TitleEdit", "Editar proyecto");
            PrimaryButtonText = UiText.Get("ProjectEdit_Save", "Guardar");
            NameBox.Text = existing.Name;
            CustomerBox.Text = existing.Customer;
            SummaryBox.Text = existing.Summary ?? string.Empty;
            var index = CanonicalStatuses.ToList().FindIndex(s => string.Equals(s, existing.Status, StringComparison.CurrentCultureIgnoreCase));
            if (index < 0)
            {
                StatusCombo.Items.Add(new ComboBoxItem { Content = existing.Status, Tag = existing.Status });
                index = StatusCombo.Items.Count - 1;
            }

            StatusCombo.SelectedIndex = index;
        }
        else
        {
            Title = UiText.Get("ProjectEdit_TitleNew", "Nuevo proyecto");
        }

        var sites = await _sites.GetSitesAsync().ConfigureAwait(true);
        SitesList.Items.Clear();
        foreach (var site in sites.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
        {
            var item = new ListViewItem { Content = site.Name, Tag = site.Id };
            SitesList.Items.Add(item);
            if (linked.Contains(site.Id))
            {
                SitesList.SelectedItems.Add(item);
            }
        }

        NoSitesText.Visibility = SitesList.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        SitesList.Visibility = SitesList.Items.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (NameBox.Text.Trim().Length > 0)
        {
            NameErrorText.Visibility = Visibility.Collapsed;
        }
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        var name = NameBox.Text.Trim();
        if (name.Length == 0)
        {
            args.Cancel = true;
            NameErrorText.Visibility = Visibility.Visible;
            NameBox.Focus(FocusState.Programmatic);
            return;
        }

        var status = (StatusCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? CanonicalStatuses[0];
        var summary = SummaryBox.Text.Trim();
        var siteIds = SitesList.SelectedItems.OfType<ListViewItem>().Select(i => (SiteId)i.Tag).ToArray();
        var draft = _editing is { } e
            ? e with { Name = name, Customer = CustomerBox.Text.Trim(), Status = status, Summary = summary.Length == 0 ? null : summary, SiteIds = siteIds }
            : new ProjectDto(new ProjectId(Guid.Empty), string.Empty, name, CustomerBox.Text.Trim(), siteIds, Array.Empty<RackId>(),
                DateOnly.FromDateTime(DateTime.Today), status, summary.Length == 0 ? null : summary);

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            var result = await _commands.SaveProjectAsync(draft).ConfigureAwait(true);
            if (result.Failed || result.Value is null)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            Saved = result.Value;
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
