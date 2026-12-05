using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Controls.Resources;

/// <summary>Forma de pintar una celda de <see cref="ResourceTable"/>.</summary>
public enum ResourceCellKind
{
    /// <summary>Texto normal (<c>RpBodyTextStyle</c>).</summary>
    Text,

    /// <summary>Código, ID o puerto (<c>RpMonoFontFamily</c>).</summary>
    Mono,

    /// <summary>Pill de estado coloreada según <see cref="ResourceTone"/>.</summary>
    Badge,

    /// <summary>Barra de ocupación con texto monoespaciado.</summary>
    Usage,

    /// <summary>
    /// Persona responsable (P3 · ORC-228): valor efectivo y, si viene heredado de la planta, una marca sutil
    /// «· heredado de planta» en <c>RpTextSecondaryBrush</c>.
    /// </summary>
    Responsible,

    /// <summary>Chips de etiquetas (ORC-259): hasta tres y «+N».</summary>
    Tags,
}

/// <summary>Tono semántico de una pill o barra; se traduce a un token <c>Rp*Brush</c>.</summary>
public enum ResourceTone
{
    /// <summary><c>RpTextSecondaryBrush</c>.</summary>
    Neutral,

    /// <summary><c>RpLinkUpBrush</c>.</summary>
    Positive,

    /// <summary><c>RpPoeBrush</c>.</summary>
    Warning,

    /// <summary><c>RpLinkDownBrush</c>.</summary>
    Negative,

    /// <summary><c>RpAccentBrush</c>.</summary>
    Accent,

    /// <summary><c>RpPortFreeBrush</c>.</summary>
    Muted,

    /// <summary><c>DsFillSystemAttentionBrush</c> (puerto planificado, ORC-271).</summary>
    Attention,
}

/// <summary>Columna de <see cref="ResourceTable"/>: cabecera, ancho y cómo sacar el valor de la fila.</summary>
public sealed class ResourceColumn
{
    private ResourceColumn(
        string header,
        GridLength width,
        ResourceCellKind kind,
        Func<object, string> text,
        Func<object, ResourceTone>? tone,
        Func<object, double>? ratio,
        Type? rowType = null,
        Func<object, bool>? inherited = null,
        Func<object, IReadOnlyList<RackPulse.Contracts.Tags.TagRefDto>?>? tags = null)
    {
        Header = header;
        Width = width;
        Kind = kind;
        Text = text;
        Tone = tone;
        Ratio = ratio;
        RowType = rowType;
        Inherited = inherited;
        TagList = tags;
    }

    /// <summary>Etiquetas de la fila (solo <see cref="ResourceCellKind.Tags"/>).</summary>
    public Func<object, IReadOnlyList<RackPulse.Contracts.Tags.TagRefDto>?>? TagList { get; }

    /// <summary>Clave localizada de la cabecera de la columna de etiquetas.</summary>
    public const string TagsHeaderKey = "Tags_ColumnHeader";

    /// <summary>Columna «Etiquetas» (ORC-259) para filas que las exponen.</summary>
    public static ResourceColumn Tags<T>(Func<T, IReadOnlyList<RackPulse.Contracts.Tags.TagRefDto>?> tags, GridLength? width = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(tags);
        return new ResourceColumn(
            RackPulse.App.Services.UiText.Get(TagsHeaderKey, TagsHeaderKey),
            width ?? Star(1.2),
            ResourceCellKind.Tags,
            row => row is T typed && tags(typed) is { Count: > 0 } list ? string.Join(' ', list.Select(t => "#" + t.Name)) : string.Empty,
            null,
            null,
            typeof(T),
            null,
            row => row is T typed ? tags(typed) : null);
    }

    /// <summary>Añade la columna «Etiquetas» al final para locales y dispositivos (ORC-259).</summary>
    public static IReadOnlyList<ResourceColumn>? WithTags(IReadOnlyList<ResourceColumn>? columns)
    {
        if (columns is null || columns.Count == 0 || columns.Any(c => c.Kind == ResourceCellKind.Tags))
        {
            return columns;
        }

        var rowType = columns.Select(c => c.RowType).FirstOrDefault(t => t is not null);
        ResourceColumn? column = rowType == typeof(SiteDto)
            ? Tags<SiteDto>(s => s.Tags)
            : rowType == typeof(DeviceRowDto) ? Tags<DeviceRowDto>(d => d.Tags) : null;
        return column is null ? columns : columns.Append(column).ToArray();
    }

    /// <summary>Cabecera de la columna de persona responsable (P3 · ORC-228).</summary>
    public const string ResponsibleHeader = "Responsable";

    /// <summary>Marca sutil que acompaña a un responsable heredado de la planta (P3 · ORC-228).</summary>
    public const string InheritedMark = " · heredado de planta";

    /// <summary>Texto de la cabecera.</summary>
    public string Header { get; }

    /// <summary>Ancho de la columna (fijo o proporcional).</summary>
    public GridLength Width { get; }

    /// <summary>Tipo de celda.</summary>
    public ResourceCellKind Kind { get; }

    /// <summary>Texto de la celda para una fila.</summary>
    public Func<object, string> Text { get; }

    /// <summary>Tono de la pill o la barra, o nulo (neutro).</summary>
    public Func<object, ResourceTone>? Tone { get; }

    /// <summary>Ocupación de 0 a 1 (solo <see cref="ResourceCellKind.Usage"/>).</summary>
    public Func<object, double>? Ratio { get; }

    /// <summary>Tipo de fila para el que se creó la columna (<see cref="For{T}"/>), o nulo.</summary>
    public Type? RowType { get; }

    /// <summary>Indica si el valor de la fila viene heredado (solo <see cref="ResourceCellKind.Responsible"/>).</summary>
    public Func<object, bool>? Inherited { get; }

    /// <summary>Crea una columna tipada. Si la fila no es <typeparamref name="T"/>, la celda queda vacía.</summary>
    public static ResourceColumn For<T>(
        string header,
        GridLength width,
        Func<T, string?> text,
        ResourceCellKind kind = ResourceCellKind.Text,
        Func<T, ResourceTone>? tone = null,
        Func<T, double>? ratio = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(text);
        return new ResourceColumn(
            header,
            width,
            kind,
            row => row is T typed ? text(typed) ?? string.Empty : string.Empty,
            tone is null ? null : (Func<object, ResourceTone>)(row => row is T typed ? tone(typed) : ResourceTone.Neutral),
            ratio is null ? null : (Func<object, double>)(row => row is T typed ? Math.Clamp(ratio(typed), 0, 1) : 0),
            typeof(T));
    }

    /// <summary>
    /// Columna «Responsable» (P3 · ORC-228): valor efectivo (o «—») y marca sutil si viene heredado de la planta.
    /// </summary>
    /// <typeparam name="T">Tipo de fila.</typeparam>
    /// <param name="effective">Responsable efectivo de la fila.</param>
    /// <param name="inherited">Si el efectivo viene de la planta.</param>
    /// <param name="width">Ancho, o nulo para proporcional 1.1.</param>
    /// <returns>La columna.</returns>
    public static ResourceColumn Responsible<T>(Func<T, string?> effective, Func<T, bool> inherited, GridLength? width = null)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(effective);
        ArgumentNullException.ThrowIfNull(inherited);
        return new ResourceColumn(
            ResponsibleHeader,
            width ?? Star(1.1),
            ResourceCellKind.Responsible,
            row => row is T typed ? ResponsibleText(effective(typed)) : string.Empty,
            null,
            null,
            typeof(T),
            row => row is T typed && !string.IsNullOrWhiteSpace(effective(typed)) && inherited(typed));
    }

    /// <summary>Texto de la celda «Responsable»: el nombre recortado o «—».</summary>
    /// <param name="value">Responsable efectivo.</param>
    /// <returns>Texto.</returns>
    public static string ResponsibleText(string? value) => string.IsNullOrWhiteSpace(value) ? "—" : value.Trim();

    /// <summary>
    /// Columna «Responsable» predefinida para las filas que exponen persona responsable (P3 · ORC-228): locales
    /// (<see cref="SiteDto"/>), plantas (<see cref="FloorRowDto"/>), habitaciones (<see cref="RoomRowDto"/>) y
    /// dispositivos (<see cref="DeviceRowDto"/>); nulo para cualquier otro tipo.
    /// </summary>
    /// <param name="rowType">Tipo de fila.</param>
    /// <returns>La columna, o nulo.</returns>
    public static ResourceColumn? ResponsibleFor(Type? rowType)
    {
        if (rowType == typeof(SiteDto))
        {
            return Responsible<SiteDto>(s => s.ResponsiblePerson, _ => false);
        }

        if (rowType == typeof(FloorRowDto))
        {
            return Responsible<FloorRowDto>(f => f.ResponsiblePerson, _ => false);
        }

        if (rowType == typeof(RoomRowDto))
        {
            return Responsible<RoomRowDto>(
                r => r.EffectiveResponsiblePerson ?? r.ResponsiblePerson,
                r => string.IsNullOrWhiteSpace(r.ResponsiblePerson) && !string.IsNullOrWhiteSpace(r.EffectiveResponsiblePerson));
        }

        if (rowType == typeof(DeviceRowDto))
        {
            return Responsible<DeviceRowDto>(
                d => d.EffectiveResponsiblePerson ?? d.ResponsiblePerson,
                d => string.IsNullOrWhiteSpace(d.ResponsiblePerson) && !string.IsNullOrWhiteSpace(d.EffectiveResponsiblePerson));
        }

        return null;
    }

    /// <summary>
    /// Añade la columna «Responsable» al final si las columnas son de un tipo de fila que la expone y aún no la tienen
    /// (P3 · ORC-228); si no, devuelve las mismas columnas.
    /// </summary>
    /// <param name="columns">Columnas configuradas.</param>
    /// <returns>Columnas a pintar.</returns>
    public static IReadOnlyList<ResourceColumn>? WithResponsible(IReadOnlyList<ResourceColumn>? columns)
    {
        if (columns is null || columns.Count == 0 || columns.Any(c => c.Kind == ResourceCellKind.Responsible || c.Header == ResponsibleHeader))
        {
            return columns;
        }

        var rowType = columns.Select(c => c.RowType).FirstOrDefault(t => t is not null);
        return ResponsibleFor(rowType) is { } responsible ? columns.Append(responsible).ToArray() : columns;
    }

    /// <summary>Ancho fijo en píxeles.</summary>
    public static GridLength Px(double value) => new(value, GridUnitType.Pixel);

    /// <summary>Ancho proporcional.</summary>
    public static GridLength Star(double value = 1) => new(value, GridUnitType.Star);
}

/// <summary>
/// Tabla UniFi ligera sin <c>DataGrid</c> (ORC-189, D19/D20): cabecera de 36 px, filas virtualizadas de 40 px
/// con separador de 1 px <c>RpBorderBrush</c> y hover <c>RpElevatedBrush</c>. Las celdas se pintan en código en
/// <see cref="ListViewBase.ContainerContentChanging"/>, sin bindings, y se reutilizan al reciclar contenedores.
/// </summary>
public sealed partial class ResourceTable : Grid
{
    /// <summary>Alto de la cabecera.</summary>
    public const double HeaderHeight = 36;

    /// <summary>Alto de cada fila.</summary>
    public const double RowHeight = 40;

    /// <summary>Ancho de la columna de acciones por fila (P3 · ORC-227).</summary>
    public const double ActionsColumnWidth = 40;

    private const double CellSpacing = 16;
    private const double UsageBarWidth = 56;

    public static readonly DependencyProperty ColumnsProperty = DependencyProperty.Register(
        nameof(Columns),
        typeof(IReadOnlyList<ResourceColumn>),
        typeof(ResourceTable),
        new PropertyMetadata(null, (d, _) => ((ResourceTable)d).OnColumnsChanged()));

    public static readonly DependencyProperty ItemsSourceProperty = DependencyProperty.Register(
        nameof(ItemsSource),
        typeof(object),
        typeof(ResourceTable),
        new PropertyMetadata(null, (d, e) => ((ResourceTable)d)._list.ItemsSource = e.NewValue));

    public static readonly DependencyProperty TableNameProperty = DependencyProperty.Register(
        nameof(TableName),
        typeof(string),
        typeof(ResourceTable),
        new PropertyMetadata(string.Empty, (d, e) =>
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(((ResourceTable)d)._list, e.NewValue as string ?? string.Empty)));

    private static readonly Lazy<DataTemplate> RowTemplate = new(() => (DataTemplate)XamlReader.Load(
        "<DataTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\"><Grid /></DataTemplate>"));

    private readonly Grid _header;
    private readonly ListView _list;
    private int _layoutVersion;
    private Palette? _palette;
    private IReadOnlyList<ResourceColumn>? _effectiveColumns;
    private Func<object, MenuFlyout?>? _rowMenuFactory;

    public ResourceTable()
    {
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(HeaderHeight) });
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _header = new Grid
        {
            Padding = new Thickness(CellSpacing, 0, CellSpacing, 0),
            ColumnSpacing = CellSpacing,
            BorderThickness = new Thickness(0, 0, 0, 1),
        };
        Children.Add(_header);

        _list = new ListView
        {
            SelectionMode = ListViewSelectionMode.None,
            IsItemClickEnabled = false,
            ItemTemplate = RowTemplate.Value,
            ItemContainerStyle = BuildContainerStyle(),
            ItemContainerTransitions = new TransitionCollection(),
            Padding = new Thickness(0),
        };

        // El hover lo pinta la propia fila (RpElevatedBrush, sensible al tema): el presentador queda neutro.
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        foreach (var key in new[]
                 {
                     "ListViewItemBackgroundPointerOver", "ListViewItemBackgroundPressed",
                     "ListViewItemBackgroundSelected", "ListViewItemBackgroundSelectedPointerOver",
                     "ListViewItemBackgroundSelectedPressed",
                 })
        {
            _list.Resources[key] = transparent;
        }

        _list.ContainerContentChanging += OnContainerContentChanging;
        SetRow(_list, 1);
        Children.Add(_list);

        Loaded += (_, _) => ApplyTheme();
        ActualThemeChanged += (_, _) => ApplyTheme();
    }

    /// <summary>Columnas visibles. Al cambiar se reconstruyen la cabecera y las filas realizadas.</summary>
    public IReadOnlyList<ResourceColumn>? Columns
    {
        get => (IReadOnlyList<ResourceColumn>?)GetValue(ColumnsProperty);
        set => SetValue(ColumnsProperty, value);
    }

    /// <summary>Filas (DTOs) a mostrar.</summary>
    public object? ItemsSource
    {
        get => GetValue(ItemsSourceProperty);
        set => SetValue(ItemsSourceProperty, value);
    }

    /// <summary>Nombre accesible de la lista de filas.</summary>
    public string TableName
    {
        get => (string)GetValue(TableNameProperty);
        set => SetValue(TableNameProperty, value);
    }

    /// <summary>
    /// P3 · ORC-227: constructor del menú de acciones de una fila (botón «⋯» al final de la fila y clic derecho). Recibe
    /// el DTO de la fila y devuelve el menú (o nulo si la fila no tiene acciones). Nulo = tabla de solo lectura (sin
    /// columna de acciones). La página decide qué acciones y permisos aplican; la tabla solo las presenta.
    /// </summary>
    public Func<object, MenuFlyout?>? RowMenuFactory
    {
        get => _rowMenuFactory;
        set
        {
            var hadActions = _rowMenuFactory is not null;
            _rowMenuFactory = value;
            if (hadActions != (value is not null))
            {
                _layoutVersion++;
                BuildHeader();
                RefreshRealizedRows();
            }
        }
    }

    /// <summary>P3 · ORC-227: doble clic (o Intro) sobre una fila: la página ejecuta su acción por defecto (ir al detalle).</summary>
    public event EventHandler<object>? RowInvoked;

    private bool HasRowActions => _rowMenuFactory is not null;

    private static Style BuildContainerStyle()
    {
        var style = new Style(typeof(ListViewItem));
        style.Setters.Add(new Setter(MinHeightProperty, RowHeight));
        style.Setters.Add(new Setter(HeightProperty, RowHeight));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(MarginProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(0)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(Control.VerticalContentAlignmentProperty, VerticalAlignment.Stretch));
        return style;
    }

    private static Style? AppStyle(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var value) == true ? value as Style : null;

    private void ApplyTheme()
    {
        _palette = Palette.Resolve(this);
        _header.BorderBrush = _palette.Border;
        RefreshRealizedRows();
    }

    private void OnColumnsChanged()
    {
        // P3 · ORC-228: columna «Responsable» automática en Locales, Plantas, Habitaciones y Dispositivos.
        _effectiveColumns = ResourceColumn.WithTags(ResourceColumn.WithResponsible(Columns));
        _layoutVersion++;
        BuildHeader();
        RefreshRealizedRows();
    }

    private void BuildHeader()
    {
        _header.Children.Clear();
        _header.ColumnDefinitions.Clear();
        var columns = _effectiveColumns;
        if (columns is null)
        {
            return;
        }

        var captionStyle = AppStyle("RpCaptionTextStyle");
        for (var i = 0; i < columns.Count; i++)
        {
            _header.ColumnDefinitions.Add(new ColumnDefinition { Width = columns[i].Width });
            var text = new TextBlock
            {
                Text = columns[i].Header,
                FontSize = 12,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            if (captionStyle is not null)
            {
                text.Style = captionStyle;
            }

            SetColumn(text, i);
            _header.Children.Add(text);
        }

        if (HasRowActions)
        {
            // Columna de acciones sin texto visible (nombre accesible para lectores de pantalla).
            _header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ActionsColumnWidth) });
        }
    }

    private void RefreshRealizedRows()
    {
        if (_list.ItemsPanelRoot is not Panel panel)
        {
            return;
        }

        foreach (var child in panel.Children)
        {
            if (child is ListViewItem { ContentTemplateRoot: Grid root } container && container.Content is { } item)
            {
                RenderRow(root, item);
            }
        }
    }

    private void OnContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (!args.InRecycleQueue && args.ItemContainer?.ContentTemplateRoot is Grid root && args.Item is { } item)
        {
            RenderRow(root, item);
        }

        args.Handled = true;
    }

    private void RenderRow(Grid root, object item)
    {
        var columns = _effectiveColumns;
        var palette = _palette ??= Palette.Resolve(this);
        if (root.Tag is not RowState state || state.Version != _layoutVersion)
        {
            state = BuildRow(root, columns);
        }

        state.Item = item;
        if (state.Actions is { } actions)
        {
            actions.Tag = item;
        }

        root.BorderBrush = palette.Border;
        root.Background = state.Hovered ? palette.Elevated : palette.Transparent;
        if (columns is null)
        {
            return;
        }

        for (var i = 0; i < columns.Count && i < state.Cells.Length; i++)
        {
            var column = columns[i];
            var text = column.Text(item);
            switch (state.Cells[i])
            {
                case StackPanel tagPanel when column.Kind == ResourceCellKind.Tags:
                    RenderTags(tagPanel, column.TagList?.Invoke(item), palette);
                    break;
                case TextBlock block when column.Kind == ResourceCellKind.Responsible:
                    RenderResponsible(block, text, column.Inherited?.Invoke(item) == true, palette);
                    break;
                case TextBlock block:
                    block.Text = text;
                    break;
                case Border { Child: TextBlock badgeText } badge:
                    var badgeBrush = palette.ForTone(column.Tone?.Invoke(item) ?? ResourceTone.Neutral);
                    badge.Visibility = text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
                    badge.BorderBrush = badgeBrush;
                    badge.Background = palette.Elevated;
                    badgeText.Foreground = badgeBrush;
                    badgeText.Text = text;
                    break;
                case Grid { Tag: UsageParts parts }:
                    var ratio = column.Ratio?.Invoke(item) ?? 0;
                    parts.Track.Background = palette.Border;
                    parts.Fill.Background = palette.ForTone(column.Tone?.Invoke(item) ?? ResourceTone.Positive);
                    parts.Fill.Width = UsageBarWidth * ratio;
                    parts.Label.Text = text;
                    break;
            }
        }
    }

    private RowState BuildRow(Grid root, IReadOnlyList<ResourceColumn>? columns)
    {
        var hovered = root.Tag is RowState previous && previous.Hovered;
        if (root.Tag is null)
        {
            root.Padding = new Thickness(CellSpacing, 0, CellSpacing, 0);
            root.ColumnSpacing = CellSpacing;
            root.BorderThickness = new Thickness(0, 0, 0, 1);
            root.PointerEntered += (_, _) => SetHover(root, true);
            root.PointerExited += (_, _) => SetHover(root, false);
            root.PointerCanceled += (_, _) => SetHover(root, false);
            root.PointerCaptureLost += (_, _) => SetHover(root, false);

            // P3 · ORC-227: menú contextual (clic derecho / mantener pulsado) y doble clic = acción por defecto.
            root.IsDoubleTapEnabled = true;
            root.RightTapped += (_, e) =>
            {
                if (root.Tag is RowState { Item: { } row } && ShowRowMenu(root, row, e.GetPosition(root)))
                {
                    e.Handled = true;
                }
            };
            root.DoubleTapped += (_, e) =>
            {
                if (root.Tag is RowState { Item: { } row })
                {
                    e.Handled = true;
                    RowInvoked?.Invoke(this, row);
                }
            };
        }

        root.Children.Clear();
        root.ColumnDefinitions.Clear();
        var count = columns?.Count ?? 0;
        var cells = new FrameworkElement[count];
        var bodyStyle = AppStyle("RpBodyTextStyle");
        var monoStyle = AppStyle("RpMonoTextStyle");
        var captionStyle = AppStyle("RpCaptionTextStyle");

        for (var i = 0; i < count; i++)
        {
            var column = columns![i];
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = column.Width });
            FrameworkElement cell = column.Kind switch
            {
                ResourceCellKind.Mono => CreateText(monoStyle),
                ResourceCellKind.Badge => CreateBadge(captionStyle),
                ResourceCellKind.Usage => CreateUsage(monoStyle),
                ResourceCellKind.Tags => new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center },
                _ => CreateText(bodyStyle),
            };
            SetColumn(cell, i);
            root.Children.Add(cell);
            cells[i] = cell;
        }

        Button? actions = null;
        if (HasRowActions)
        {
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(ActionsColumnWidth) });
            actions = CreateActionsButton();
            SetColumn(actions, count);
            root.Children.Add(actions);
        }

        var state = new RowState(_layoutVersion, cells) { Hovered = hovered, Actions = actions };
        root.Tag = state;
        return state;
    }

    /// <summary>Botón «⋯» de acciones de fila (FontIcon de 14 px: no usa PathIcon, así que no necesita Viewbox).</summary>
    private Button CreateActionsButton()
    {
        var button = new Button
        {
            Width = 32,
            Height = 28,
            Padding = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new FontIcon { Glyph = "\uE712", FontSize = 14 },
        };
        if (AppStyle("RpSubtleButtonStyle") is { } subtle)
        {
            button.Style = subtle;
        }

        ToolTipService.SetToolTip(button, "Acciones");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, "Acciones de la fila");
        button.Click += (sender, _) =>
        {
            if (sender is Button { Tag: { } row } b)
            {
                ShowRowMenu(b, row, null);
            }
        };
        return button;
    }

    /// <summary>Pide el menú a <see cref="RowMenuFactory"/> y lo abre junto a <paramref name="target"/>.</summary>
    private bool ShowRowMenu(FrameworkElement target, object row, Windows.Foundation.Point? position)
    {
        if (_rowMenuFactory?.Invoke(row) is not { } menu || menu.Items.Count == 0)
        {
            return false;
        }

        try
        {
            if (position is { } p)
            {
                menu.ShowAt(target, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions { Position = p });
            }
            else
            {
                menu.ShowAt(target, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
                {
                    Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.BottomEdgeAlignedRight,
                });
            }

            return true;
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"ResourceTable.ShowRowMenu: {ex.Message}");
            return false;
        }
    }

    private const int MaxTagChips = 3;

    /// <summary>Celda «Etiquetas» (ORC-259): chips con punto de color del token, hasta tres y «+N»; tooltip con todas.</summary>
    private void RenderTags(StackPanel panel, IReadOnlyList<RackPulse.Contracts.Tags.TagRefDto>? tags, Palette palette)
    {
        panel.Children.Clear();
        if (tags is not { Count: > 0 })
        {
            ToolTipService.SetToolTip(panel, null);
            return;
        }

        var pill = AppStyle("DsPillBorderStyle");
        var caption = AppStyle("RpCaptionTextStyle");
        var primary = NetworkTokenBrushes.Resolve("RpTextPrimaryBrush", this);
        foreach (var tag in tags.Take(MaxTagChips))
        {
            var text = CreateText(caption);
            text.Text = tag.Name;
            text.Foreground = primary;
            text.MaxWidth = 90;
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
            content.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 8,
                Height = 8,
                VerticalAlignment = VerticalAlignment.Center,
                Fill = NetworkTokenBrushes.Resolve(tag.ColorTokenKey, this),
            });
            content.Children.Add(text);
            var chip = new Border { Background = palette.Elevated, BorderBrush = palette.Border, Child = content };
            if (pill is not null)
            {
                chip.Style = pill;
            }

            panel.Children.Add(chip);
        }

        if (tags.Count > MaxTagChips)
        {
            var more = CreateText(caption);
            more.Text = "+" + (tags.Count - MaxTagChips).ToString(System.Globalization.CultureInfo.CurrentCulture);
            more.Foreground = palette.Neutral;
            panel.Children.Add(more);
        }

        ToolTipService.SetToolTip(panel, string.Join(' ', tags.Select(t => "#" + t.Name)));
    }

    /// <summary>Celda «Responsable»: nombre + marca sutil si es heredado (tooltip con el texto completo).</summary>
    private static void RenderResponsible(TextBlock block, string text, bool inherited, Palette palette)
    {
        block.Inlines.Clear();
        block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = text });
        if (inherited)
        {
            block.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
            {
                Text = ResourceColumn.InheritedMark,
                FontSize = 11,
                Foreground = palette.Neutral,
            });
        }

        ToolTipService.SetToolTip(block, inherited ? text + ResourceColumn.InheritedMark : null);
    }

    private void SetHover(Grid root, bool on)
    {
        if (root.Tag is RowState state)
        {
            state.Hovered = on;
        }

        var palette = _palette ??= Palette.Resolve(this);
        root.Background = on ? palette.Elevated : palette.Transparent;
    }

    private static TextBlock CreateText(Style? style)
    {
        var block = new TextBlock
        {
            VerticalAlignment = VerticalAlignment.Center,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
        };
        if (style is not null)
        {
            block.Style = style;
        }

        return block;
    }

    private static Border CreateBadge(Style? captionStyle)
    {
        var text = CreateText(captionStyle);
        text.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold;
        return new Border
        {
            Padding = new Thickness(8, 1, 8, 2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Child = text,
        };
    }

    private static Grid CreateUsage(Style? monoStyle)
    {
        var track = new Border
        {
            Width = UsageBarWidth,
            Height = 4,
            CornerRadius = new CornerRadius(2),
            VerticalAlignment = VerticalAlignment.Center,
        };
        var fill = new Border
        {
            Height = 4,
            Width = 0,
            CornerRadius = new CornerRadius(2),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = CreateText(monoStyle);
        var grid = new Grid { ColumnSpacing = 8, VerticalAlignment = VerticalAlignment.Center };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(UsageBarWidth) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(track);
        grid.Children.Add(fill);
        SetColumn(label, 1);
        grid.Children.Add(label);
        grid.Tag = new UsageParts(track, fill, label);
        return grid;
    }

    private sealed class RowState(int version, FrameworkElement[] cells)
    {
        public int Version { get; } = version;

        public FrameworkElement[] Cells { get; } = cells;

        public bool Hovered { get; set; }

        /// <summary>DTO pintado ahora mismo en la fila (contenedores reciclados).</summary>
        public object? Item { get; set; }

        /// <summary>Botón de acciones de la fila, o nulo en tablas de solo lectura.</summary>
        public Button? Actions { get; init; }
    }

    private sealed record UsageParts(Border Track, Border Fill, TextBlock Label);

    /// <summary>Pinceles de los tokens resueltos para el tema real del control.</summary>
    private sealed class Palette
    {
        private Palette(FrameworkElement scope)
        {
            Border = NetworkTokenBrushes.Resolve("RpBorderBrush", scope);
            Elevated = NetworkTokenBrushes.Resolve("RpElevatedBrush", scope);
            Neutral = NetworkTokenBrushes.Resolve("RpTextSecondaryBrush", scope);
            Positive = NetworkTokenBrushes.Resolve("RpLinkUpBrush", scope);
            Warning = NetworkTokenBrushes.Resolve("RpPoeBrush", scope);
            Negative = NetworkTokenBrushes.Resolve("RpLinkDownBrush", scope);
            Accent = NetworkTokenBrushes.Resolve("RpAccentBrush", scope);
            Muted = NetworkTokenBrushes.Resolve("RpPortFreeBrush", scope);
            Attention = NetworkTokenBrushes.ResolveSystem("DsFillSystemAttentionBrush", scope);
        }

        public Brush Attention { get; }

        public Brush Border { get; }

        public Brush Elevated { get; }

        public Brush Neutral { get; }

        public Brush Positive { get; }

        public Brush Warning { get; }

        public Brush Negative { get; }

        public Brush Accent { get; }

        public Brush Muted { get; }

        public Brush Transparent { get; } = new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        public static Palette Resolve(FrameworkElement scope) => new(scope);

        public Brush ForTone(ResourceTone tone) => tone switch
        {
            ResourceTone.Positive => Positive,
            ResourceTone.Warning => Warning,
            ResourceTone.Negative => Negative,
            ResourceTone.Accent => Accent,
            ResourceTone.Muted => Muted,
            ResourceTone.Attention => Attention,
            _ => Neutral,
        };
    }
}
