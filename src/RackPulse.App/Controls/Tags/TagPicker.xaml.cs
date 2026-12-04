using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Dialogs;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Security;
using RackPulse.Contracts.Tags;
using RackPulse.Core.Tags;

namespace RackPulse.App.Controls.Tags;

/// <summary>
/// Selector de etiquetas reutilizable (ORC-259): <see cref="AutoSuggestBox"/> + chips con botón quitar. Escribir un
/// nombre nuevo lo crea con el color elegido (si el usuario puede editar); «Gestionar» abre el editor del catálogo en
/// un <see cref="Flyout"/> (no es un ContentDialog: el picker vive dentro de diálogos de edición).
/// </summary>
public sealed partial class TagPicker : UserControl
{
    private readonly List<TagRefDto> _selected = new();
    private readonly HashSet<Guid> _initial = new();
    private IReadOnlyList<TagDto> _catalog = Array.Empty<TagDto>();
    private ITagService? _service;
    private TagTargetKind _kind;
    private string _newColor = TagColorTokens.Default;
    private PermissionUiHelper? _permissions;

    /// <summary>Crea el selector.</summary>
    public TagPicker()
    {
        InitializeComponent();
        BuildColorFlyout();
        UpdateColorDot();
        CatalogEditor.CatalogChanged += async (_, _) => await ReloadCatalogAsync();
        ActualThemeChanged += (_, _) => { UpdateColorDot(); RebuildChips(); };
        Unloaded += (_, _) => _permissions?.Dispose();
    }

    /// <summary>Etiquetas elegidas ahora mismo.</summary>
    public IReadOnlyList<TagRefDto> Selected => _selected;

    /// <summary>Indica si la selección difiere de la inicial.</summary>
    public bool IsDirty => !_initial.SetEquals(_selected.Select(t => t.Id.Value));

    /// <summary>Carga el catálogo y las etiquetas actuales de la entidad (nula = alta).</summary>
    /// <param name="kind">Tipo de entidad.</param>
    /// <param name="entityId">Identificador, o nulo si aún no existe.</param>
    public async Task InitializeAsync(TagTargetKind kind, Guid? entityId)
    {
        _kind = kind;
        _service = App.Services.GetService<ITagService>();
        if (_service is null)
        {
            Visibility = Visibility.Collapsed;
            return;
        }

        _selected.Clear();
        _initial.Clear();
        _catalog = await _service.GetTagsAsync();
        if (entityId is { } id && await _service.GetTagsForAsync(kind, id) is { Succeeded: true, Value: { } current })
        {
            _selected.AddRange(current);
            foreach (var t in current)
            {
                _initial.Add(t.Id.Value);
            }
        }

        RebuildChips();
        await ApplyPermissionsAsync();
    }

    /// <summary>Guarda la selección sobre la entidad (no hace nada si no cambió).</summary>
    /// <param name="entityId">Identificador ya existente.</param>
    public async Task<CommandResult> SaveAsync(Guid entityId)
    {
        if (_service is null || !IsDirty)
        {
            return CommandResult.Ok();
        }

        var ids = _selected.Select(t => t.Id).ToArray();
        var result = _kind switch
        {
            TagTargetKind.Device => await _service.SetDeviceTagsAsync(new DeviceId(entityId), ids),
            TagTargetKind.Site => await _service.SetSiteTagsAsync(new SiteId(entityId), ids),
            _ => await _service.SetNetworkTagsAsync(new NetworkId(entityId), ids),
        };
        if (result.Succeeded)
        {
            _initial.Clear();
            foreach (var t in _selected)
            {
                _initial.Add(t.Id.Value);
            }
        }

        return result;
    }

    private Permission RequiredPermission => _kind == TagTargetKind.Network ? Permission.EditNetworks : Permission.EditRacks;

    private async Task ApplyPermissionsAsync()
    {
        _permissions ??= PermissionUiHelper.TryCreate();
        if (_permissions is null)
        {
            return;
        }

        const string action = "gestionar etiquetas";
        await _permissions.ApplyAsync(Box, RequiredPermission, ResourceScopeTarget.Organization, action);
        await _permissions.ApplyAsync(ColorButton, RequiredPermission, ResourceScopeTarget.Organization, action);
        await _permissions.ApplyAsync(ManageButton, RequiredPermission, ResourceScopeTarget.Organization, action);
    }

    private async Task ReloadCatalogAsync()
    {
        if (_service is null)
        {
            return;
        }

        _catalog = await _service.GetTagsAsync();
        var byId = _catalog.ToDictionary(t => t.Id.Value);
        for (var i = _selected.Count - 1; i >= 0; i--)
        {
            if (byId.TryGetValue(_selected[i].Id.Value, out var fresh))
            {
                _selected[i] = fresh.ToRef();
            }
            else
            {
                _selected.RemoveAt(i);
            }
        }

        RebuildChips();
    }

    private void RebuildChips()
    {
        Chips.ItemsSource = TagChipItem.From(_selected, this);
        NoTagsText.Visibility = _selected.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnManageOpening(object? sender, object e) => CatalogEditor.Reload();

    private void OnRemoveClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: TagChipItem chip })
        {
            _selected.RemoveAll(t => t.Id == chip.Tag.Id);
            RebuildChips();
        }
    }

    // ---- Sugerencias y alta ----

    private sealed record Suggestion(TagRefDto? Existing, string CreateName)
    {
        public override string ToString() => Existing is { } t
            ? t.Name
            : string.Format(CultureInfo.CurrentCulture, UiText.Get("Tags_CreateFormat", "Tags_CreateFormat"), CreateName);
    }

    private void OnBoxTextChanged(AutoSuggestBox sender, AutoSuggestBoxTextChangedEventArgs args)
    {
        if (args.Reason != AutoSuggestionBoxTextChangeReason.UserInput)
        {
            return;
        }

        ErrorText.Visibility = Visibility.Collapsed;
        var text = sender.Text.Trim().TrimStart('#');
        var folded = TagQuery.Fold(text);
        var picked = _selected.Select(t => t.Id.Value).ToHashSet();
        var items = _catalog
            .Where(t => !picked.Contains(t.Id.Value) && (folded.Length == 0 || TagQuery.Fold(t.Name).Contains(folded, StringComparison.Ordinal)))
            .Select(t => new Suggestion(t.ToRef(), string.Empty))
            .ToList();
        if (text.Length > 0 && !_catalog.Any(t => TagQuery.Fold(t.Name) == folded))
        {
            items.Add(new Suggestion(null, text));
        }

        sender.ItemsSource = items;
    }

    private async void OnSuggestionChosen(AutoSuggestBox sender, AutoSuggestBoxSuggestionChosenEventArgs args)
    {
        if (args.SelectedItem is Suggestion s)
        {
            sender.Text = string.Empty;
            await AddAsync(s);
        }
    }

    private async void OnQuerySubmitted(AutoSuggestBox sender, AutoSuggestBoxQuerySubmittedEventArgs args)
    {
        if (args.ChosenSuggestion is Suggestion)
        {
            return; // ya lo trata SuggestionChosen
        }

        var text = args.QueryText.Trim().TrimStart('#');
        if (text.Length == 0)
        {
            return;
        }

        var folded = TagQuery.Fold(text);
        var existing = _catalog.FirstOrDefault(t => TagQuery.Fold(t.Name) == folded);
        sender.Text = string.Empty;
        await AddAsync(existing is null ? new Suggestion(null, text) : new Suggestion(existing.ToRef(), string.Empty));
    }

    private async Task AddAsync(Suggestion suggestion)
    {
        ErrorText.Visibility = Visibility.Collapsed;
        var tag = suggestion.Existing;
        if (tag is null)
        {
            if (_service is null)
            {
                return;
            }

            var created = await _service.SaveTagAsync(null, new TagDraft(suggestion.CreateName, _newColor));
            if (created.Failed || created.Value is not { } dto)
            {
                ErrorText.Text = CommandFeedback.FormatErrors(created);
                ErrorText.Visibility = Visibility.Visible;
                return;
            }

            _catalog = await _service.GetTagsAsync();
            tag = dto.ToRef();
        }

        if (_selected.All(t => t.Id != tag.Id))
        {
            _selected.Add(tag);
            RebuildChips();
        }
    }

    // ---- Color de las etiquetas nuevas (lista cerrada de tokens del tema) ----

    private void BuildColorFlyout()
    {
        foreach (var key in TagColorTokens.Keys)
        {
            var token = key;
            var item = new MenuFlyoutItem { Text = TagChipItem.ColorName(token), Tag = token };
            item.Icon = new FontIcon { Glyph = "", Foreground = NetworkTokenBrushes.Resolve(token, this) };
            item.Click += (_, _) =>
            {
                _newColor = token;
                UpdateColorDot();
            };
            ColorFlyout.Items.Add(item);
        }
    }

    private void UpdateColorDot()
    {
        ColorDot.Fill = NetworkTokenBrushes.Resolve(_newColor, this);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(ColorButton, TagChipItem.ColorName(_newColor));
    }
}
