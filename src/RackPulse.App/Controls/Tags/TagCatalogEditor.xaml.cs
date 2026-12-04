using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.Contracts.Tags;

namespace RackPulse.App.Controls.Tags;

/// <summary>Fila editable del catálogo de etiquetas.</summary>
public sealed class TagCatalogRow : ObservableObject
{
    private string _name;
    private string _colorKey;
    private Brush? _brush;

    /// <summary>Crea la fila.</summary>
    /// <param name="tag">Etiqueta del catálogo.</param>
    /// <param name="scope">Elemento cuyo tema resuelve el color.</param>
    public TagCatalogRow(TagDto tag, FrameworkElement scope)
    {
        Tag = tag;
        _name = tag.Name;
        _colorKey = tag.ColorTokenKey;
        _brush = NetworkTokenBrushes.Resolve(tag.ColorTokenKey, scope);
    }

    /// <summary>Etiqueta original.</summary>
    public TagDto Tag { get; }

    /// <summary>Nombre editable.</summary>
    public string Name { get => _name; set => SetProperty(ref _name, value); }

    /// <summary>Token de color elegido.</summary>
    public string ColorKey => _colorKey;

    /// <summary>Pincel del token.</summary>
    public Brush? Brush => _brush;

    /// <summary>Cambia el color.</summary>
    public void SetColor(string key, FrameworkElement scope)
    {
        _colorKey = key;
        _brush = NetworkTokenBrushes.Resolve(key, scope);
        OnPropertyChanged(nameof(ColorKey));
        OnPropertyChanged(nameof(Brush));
    }

    /// <summary>Usos: «2 equipos · 1 local · 0 redes».</summary>
    public string UsageText => string.Format(CultureInfo.CurrentCulture, UiText.Get("Tags_UsageFormat", "Tags_UsageFormat"), Tag.DeviceCount, Tag.SiteCount, Tag.NetworkCount);

    /// <summary>Nombre accesible del botón eliminar.</summary>
    public string DeleteLabel => string.Format(CultureInfo.CurrentCulture, UiText.Get("Tags_DeleteFormat", "Tags_DeleteFormat"), Tag.Name);

    /// <summary>Aviso previo a eliminar.</summary>
    public string DeleteWarning => string.Format(CultureInfo.CurrentCulture, UiText.Get("Tags_DeleteWarningFormat", "Tags_DeleteWarningFormat"), Tag.Name, Tag.DeviceCount + Tag.SiteCount + Tag.NetworkCount);
}

/// <summary>Gestión del catálogo de etiquetas (renombrar, color, eliminar). Se aloja en un Flyout o en Configuración.</summary>
public sealed partial class TagCatalogEditor : UserControl
{
    private ITagService? _service;
    private bool _busy;

    /// <summary>Crea el editor.</summary>
    public TagCatalogEditor() => InitializeComponent();

    /// <summary>Se lanza tras cualquier cambio confirmado en el catálogo.</summary>
    public event EventHandler? CatalogChanged;

    /// <summary>Recarga la lista desde el servicio.</summary>
    public async void Reload()
    {
        _service ??= App.Services.GetService<ITagService>();
        if (_service is null)
        {
            return;
        }

        var tags = await _service.GetTagsAsync();
        Rows.ItemsSource = tags.Select(t => new TagCatalogRow(t, this)).ToList();
        EmptyText.Visibility = tags.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowError(Contracts.Commands.CommandResult result)
    {
        ErrorText.Text = CommandFeedback.FormatErrors(result);
        ErrorText.Visibility = Visibility.Visible;
    }

    private async Task SaveAsync(TagCatalogRow row)
    {
        if (_service is null || _busy)
        {
            return;
        }

        var name = row.Name.Trim();
        if (name == row.Tag.Name && row.ColorKey == row.Tag.ColorTokenKey)
        {
            return;
        }

        _busy = true;
        try
        {
            ErrorText.Visibility = Visibility.Collapsed;
            var result = await _service.SaveTagAsync(row.Tag.Id, new TagDraft(name, row.ColorKey));
            if (result.Failed)
            {
                ShowError(result);
                Reload();
                return;
            }

            Reload();
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }
        finally
        {
            _busy = false;
        }
    }

    private async void OnNameLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TagCatalogRow row })
        {
            await SaveAsync(row);
        }
    }

    private void OnNameKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Enter && sender is Control control)
        {
            control.Focus(FocusState.Programmatic);
            Rows.Focus(FocusState.Programmatic);
        }
    }

    private void OnColorClick(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TagCatalogRow row } anchor)
        {
            return;
        }

        var flyout = new MenuFlyout();
        foreach (var key in TagColorTokens.Keys)
        {
            var token = key;
            var item = new MenuFlyoutItem
            {
                Text = TagChipItem.ColorName(token),
                Icon = new FontIcon { Glyph = "", Foreground = NetworkTokenBrushes.Resolve(token, this) },
            };
            item.Click += async (_, _) =>
            {
                row.SetColor(token, this);
                await SaveAsync(row);
            };
            flyout.Items.Add(item);
        }

        flyout.ShowAt(anchor);
    }

    private async void OnDeleteConfirmed(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: TagCatalogRow row } || _service is null)
        {
            return;
        }

        var result = await _service.DeleteTagAsync(row.Tag.Id);
        if (result.Failed)
        {
            ShowError(result);
            return;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        Reload();
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }
}
