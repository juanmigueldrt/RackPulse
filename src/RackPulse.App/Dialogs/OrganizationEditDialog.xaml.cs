using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Organizations;

namespace RackPulse.App.Dialogs;

/// <summary>
/// Crear / editar organización (P3 · ORC-229) con <see cref="IOrganizationService"/>. Validación inline (nombre
/// obligatorio y no repetido entre las organizaciones conocidas, vista previa del slug normalizado); los errores del
/// servicio (duplicados, permisos) se muestran en el <see cref="InfoBar"/> sin cerrar el diálogo. Con éxito, el resultado
/// queda en <see cref="Result"/>. El llamador fija <see cref="ContentDialog.XamlRoot"/> antes de <c>ShowAsync()</c>.
/// </summary>
public sealed partial class OrganizationEditDialog : ContentDialog
{
    private readonly IOrganizationService _organizations;
    private readonly OrganizationDto? _existing;
    private readonly IReadOnlyList<OrganizationDto> _others;
    private bool _slugEdited;
    private string _autoSlug = string.Empty;

    /// <param name="organizations">Servicio de organizaciones.</param>
    /// <param name="existing">Organización a editar, o nula para crear.</param>
    /// <param name="known">Organizaciones ya cargadas (validación inline de duplicados), o nulo.</param>
    /// <param name="theme">Tema real de la página que abre el diálogo.</param>
    public OrganizationEditDialog(IOrganizationService organizations, OrganizationDto? existing, IEnumerable<OrganizationDto>? known, ElementTheme theme)
    {
        _organizations = organizations ?? throw new ArgumentNullException(nameof(organizations));
        _existing = existing;
        _others = (known ?? Enumerable.Empty<OrganizationDto>()).Where(o => existing is null || o.Id != existing.Id).ToList();
        InitializeComponent();
        RequestedTheme = theme;

        if (existing is not null)
        {
            Title = "Editar organización";
            PrimaryButtonText = "Guardar";
            SubtitleText.Text = existing.IsDefault ? $"{existing.Name} · organización por defecto" : existing.Name;
            NameBox.Text = existing.Name;
            SlugBox.Text = existing.Slug;
            _slugEdited = true; // al editar, renombrar no cambia el slug salvo que el usuario lo toque
            DescriptionBox.Text = existing.Description ?? string.Empty;
            DefaultCheck.IsChecked = existing.IsDefault;
            DefaultCheck.IsEnabled = !existing.IsDefault;
            if (existing.IsDefault)
            {
                DefaultHint.Text = "Ya es la organización por defecto. Para cambiarla, marca otra organización como predeterminada.";
            }
        }
    }

    /// <summary>Resultado del comando que tuvo éxito, o nulo si se canceló.</summary>
    public CommandResult<OrganizationDto>? Result { get; private set; }

    private void NameBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        HideError(NameError);
        if (!_slugEdited)
        {
            _autoSlug = NameBox.Text.Trim().Length == 0 ? string.Empty : OrganizationDefaults.Slugify(NameBox.Text);
            SlugBox.Text = _autoSlug;
        }
    }

    private void SlugBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        // TextChanged llega de forma asíncrona: se distingue la edición manual comparando con el último slug automático.
        if (_existing is null)
        {
            var text = SlugBox.Text.Trim();
            _slugEdited = text.Length > 0 && !string.Equals(text, _autoSlug, StringComparison.Ordinal);
        }

        UpdateSlugHint();
    }

    private void UpdateSlugHint()
    {
        var raw = SlugBox.Text.Trim();
        if (raw.Length == 0)
        {
            SlugHint.Text = "Minúsculas, números y guiones. Se genera a partir del nombre si lo dejas vacío.";
            return;
        }

        var normalized = OrganizationDefaults.Slugify(raw);
        SlugHint.Text = string.Equals(normalized, raw, StringComparison.Ordinal)
            ? "Minúsculas, números y guiones."
            : $"Se guardará como «{normalized}».";
        if (_others.Any(o => string.Equals(o.Slug, normalized, StringComparison.OrdinalIgnoreCase)))
        {
            SlugHint.Text = $"«{normalized}» ya lo usa otra organización.";
        }
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        CommandFeedback.Clear(ErrorBar);
        HideError(NameError);

        var name = string.Join(' ', NameBox.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        var slugText = SlugBox.Text.Trim();
        var slug = slugText.Length == 0 ? null : OrganizationDefaults.Slugify(slugText);
        if (name.Length == 0)
        {
            args.Cancel = true;
            ShowError(NameError, "El nombre de la organización es obligatorio.");
            NameBox.Focus(FocusState.Programmatic);
            return;
        }

        if (_others.Any(o => string.Equals(o.Name, name, StringComparison.CurrentCultureIgnoreCase)))
        {
            args.Cancel = true;
            ShowError(NameError, $"Ya existe una organización llamada «{name}».");
            NameBox.Focus(FocusState.Programmatic);
            return;
        }

        if (slug is not null && _others.Any(o => string.Equals(o.Slug, slug, StringComparison.OrdinalIgnoreCase)))
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, $"El identificador «{slug}» ya lo usa otra organización.");
            SlugBox.Focus(FocusState.Programmatic);
            return;
        }

        var description = DescriptionBox.Text.Trim();
        var makeDefault = DefaultCheck.IsChecked == true && _existing is not { IsDefault: true };

        var deferral = args.GetDeferral();
        IsPrimaryButtonEnabled = false;
        try
        {
            // En el alta con slug autogenerado se pasa nulo: el servicio lo desambigua (-2, -3…) si choca.
            var result = _existing is { } org
                ? await _organizations.UpdateOrganizationAsync(org.Id, new UpdateOrganizationRequest(name, slug, description, makeDefault)).ConfigureAwait(true)
                : await _organizations.CreateOrganizationAsync(new CreateOrganizationRequest(name, _slugEdited ? slug : null, description, makeDefault)).ConfigureAwait(true);
            if (result.Failed)
            {
                args.Cancel = true;
                CommandFeedback.ShowErrors(ErrorBar, result);
                return;
            }

            Result = result;
        }
        catch (Exception ex)
        {
            args.Cancel = true;
            CommandFeedback.ShowError(ErrorBar, $"No se pudo guardar la organización: {ex.Message}");
        }
        finally
        {
            IsPrimaryButtonEnabled = true;
            deferral.Complete();
        }
    }

    private static void ShowError(TextBlock target, string message)
    {
        target.Text = message;
        target.Visibility = Visibility.Visible;
    }

    private static void HideError(TextBlock target)
    {
        target.Text = string.Empty;
        target.Visibility = Visibility.Collapsed;
    }
}
