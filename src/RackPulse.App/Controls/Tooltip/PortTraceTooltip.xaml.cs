using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.Contracts;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Connections;

namespace RackPulse.App.Controls.Tooltip;

/// <summary>
/// Tooltip de traza física de un puerto (ADR-002 §1, ORC-170). Hay una única instancia
/// reutilizada por rack: <see cref="SetTrace"/> solo cambia <c>Text</c>, <c>Visibility</c>
/// y la geometría de los iconos de las 4 filas preparadas en XAML.
/// </summary>
public sealed partial class PortTraceTooltip : UserControl
{
    /// <summary>Traza que se muestra; asignarla equivale a llamar a <see cref="SetTrace"/>.</summary>
    public static readonly DependencyProperty TraceProperty = DependencyProperty.Register(
        nameof(Trace),
        typeof(PortTraceDto),
        typeof(PortTraceTooltip),
        new PropertyMetadata(null, OnTraceChanged));

    /// <summary>
    /// Muestra la fila de acciones rápidas de cableado al pie (M3-06b / ORC-203). Por defecto
    /// <c>false</c>: el tooltip se pinta exactamente igual que antes.
    /// </summary>
    public static readonly DependencyProperty ShowQuickActionsProperty = DependencyProperty.Register(
        nameof(ShowQuickActions),
        typeof(bool),
        typeof(PortTraceTooltip),
        new PropertyMetadata(false, OnShowQuickActionsChanged));

    /// <summary>
    /// Modo incrustado (ORC-206): el tooltip vive dentro del marco lateral «Traza física» de <c>RackDetailPage</c>
    /// en lugar de un <c>Popup</c>. Sin ancho fijo (rellena el marco), sin borde, fondo, sombra ni elevación propios
    /// (el marco <c>RpCardStyle</c> ya los aporta). Por defecto <c>false</c>: tarjeta flotante de 320 px.
    /// </summary>
    public static readonly DependencyProperty IsEmbeddedProperty = DependencyProperty.Register(
        nameof(IsEmbedded),
        typeof(bool),
        typeof(PortTraceTooltip),
        new PropertyMetadata(false, OnIsEmbeddedChanged));

    private static readonly Thickness QuickActionsAfterRowMargin = new(0);
    private static readonly Thickness QuickActionsAfterNoteMargin = new(0, 10, 0, 0);

    private readonly TraceHopPresenter _presenter = new();
    private readonly SlotView[] _slots;
    private bool _settingFromApi;
    private ConnectionVisualTheme _cableTheme = ConnectionVisualTheme.Dark;
    private Brush? _floatingBackground;

    // Estado ya aplicado a la fila de acciones (coincide con el XAML inicial: margen 0, «Cablear», sin «Liberar»).
    private bool _quickActionsAfterNote;
    private bool _quickActionsConnected;

    // Geometrías por fila e icono, creadas una sola vez (una Geometry no se comparte entre elementos).
    private readonly Geometry?[,] _iconCache = new Geometry?[TraceHopPresenter.SlotCount, (int)TraceIconKind.EndpointOther + 1];

    /// <summary>Crea el tooltip con sus 4 filas de salto preparadas.</summary>
    public PortTraceTooltip()
    {
        InitializeComponent();

        _slots = new[]
        {
            new SlotView(S0Root, S0Icon, S0MissingFrame, S0ConnHost, S0ConnSolid, S0ConnDash, S0Title, S0MissingText, S0Subtitle, S0Pills, S0Pill1, S0Pill1Text, S0Pill2, S0Pill2Text, S0Pill3, S0Pill3Text, S0Poe, S0Note, S0NoteText, S0CableSolid, S0CableDash, S0Cable, S0CableChipSolid, S0CableChipDash, S0CableText),
            new SlotView(S1Root, S1Icon, S1MissingFrame, S1ConnHost, S1ConnSolid, S1ConnDash, S1Title, S1MissingText, S1Subtitle, S1Pills, S1Pill1, S1Pill1Text, S1Pill2, S1Pill2Text, S1Pill3, S1Pill3Text, S1Poe, S1Note, S1NoteText, S1CableSolid, S1CableDash, S1Cable, S1CableChipSolid, S1CableChipDash, S1CableText),
            new SlotView(S2Root, S2Icon, S2MissingFrame, S2ConnHost, S2ConnSolid, S2ConnDash, S2Title, S2MissingText, S2Subtitle, S2Pills, S2Pill1, S2Pill1Text, S2Pill2, S2Pill2Text, S2Pill3, S2Pill3Text, S2Poe, S2Note, S2NoteText, S2CableSolid, S2CableDash, S2Cable, S2CableChipSolid, S2CableChipDash, S2CableText),
            new SlotView(S3Root, S3Icon, S3MissingFrame, S3ConnHost, S3ConnSolid, S3ConnDash, S3Title, S3MissingText, S3Subtitle, S3Pills, S3Pill1, S3Pill1Text, S3Pill2, S3Pill2Text, S3Pill3, S3Pill3Text, S3Poe, S3Note, S3NoteText, S3CableSolid, S3CableDash, S3Cable, S3CableChipSolid, S3CableChipDash, S3CableText),
        };

        // La línea discontinua sigue la altura de su celda (un único manejador compartido).
        foreach (var slot in _slots)
        {
            slot.ConnHost.SizeChanged += OnConnectorHostSizeChanged;
        }

        FreeNote.Text = TraceHopPresenter.FreeNoteText;

        // ORC-218: los colores de cable dependen del tema (contraste ≥ 3:1): se repintan al cambiarlo.
        ActualThemeChanged += (_, _) => Apply();
        Apply();
    }

    /// <summary>Traza que se muestra, o nulo para ocultar el contenido.</summary>
    public PortTraceDto? Trace
    {
        get => (PortTraceDto?)GetValue(TraceProperty);
        set => SetValue(TraceProperty, value);
    }

    /// <summary>Muestra la fila de acciones rápidas (<c>Cablear</c>/<c>Editar</c> y <c>Liberar</c>).</summary>
    public bool ShowQuickActions
    {
        get => (bool)GetValue(ShowQuickActionsProperty);
        set => SetValue(ShowQuickActionsProperty, value);
    }

    /// <summary>Tooltip incrustado en un marco lateral (sin ancho fijo, borde ni sombra propios).</summary>
    public bool IsEmbedded
    {
        get => (bool)GetValue(IsEmbeddedProperty);
        set => SetValue(IsEmbeddedProperty, value);
    }

    /// <summary>
    /// El usuario pide cablear (puerto libre) o editar el cableado (puerto conectado) del puerto mostrado.
    /// El argumento es el <c>Guid</c> del <see cref="PortId"/> de la traza.
    /// </summary>
    public event EventHandler<Guid>? WirePortRequested;

    /// <summary>El usuario pide liberar el puerto mostrado (solo se ofrece si tiene conexión).</summary>
    public event EventHandler<Guid>? FreePortRequested;

    /// <summary>
    /// Muestra una traza actualizando directamente los elementos preparados (sin bindings ni
    /// recreación de controles). Mantiene sincronizada la propiedad <see cref="Trace"/>.
    /// </summary>
    /// <param name="trace">Traza del puerto, o nulo.</param>
    public void SetTrace(PortTraceDto? trace)
    {
        if (!ReferenceEquals(Trace, trace))
        {
            _settingFromApi = true;
            try
            {
                Trace = trace;
            }
            finally
            {
                _settingFromApi = false;
            }
        }

        _presenter.Present(trace);
        Apply();
    }

    private static void OnTraceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var tooltip = (PortTraceTooltip)d;
        if (!tooltip._settingFromApi)
        {
            tooltip._presenter.Present(e.NewValue as PortTraceDto);
            tooltip.Apply();
        }
    }

    private static void OnConnectorHostSizeChanged(object sender, SizeChangedEventArgs e)
    {
        // La línea discontinua vive en un Canvas (tamaño deseado 0): ajustar Y2 aquí ya no cambia el alto
        // del host. Antes la Line era hija directa del Grid: Y2 = alto → el host crecía 1 px → SizeChanged →
        // bucle hasta LayoutCycleException (M2-11, ORC-173).
        if (sender is Grid host && host.Children.Count > 1 && host.Children[1] is Canvas canvas)
        {
            // Línea de cadena incompleta (1 px) y línea del cable estructurado (2 px, ORC-218).
            var x = Math.Floor(e.NewSize.Width / 2);
            foreach (var child in canvas.Children)
            {
                if (child is Line dash)
                {
                    dash.X1 = dash.X2 = dash.StrokeThickness > 1 ? x : x + 0.5;
                    dash.Y2 = e.NewSize.Height;
                }
            }
        }
    }

    private void Apply()
    {
        var p = _presenter;
        Card.Visibility = p.HasTrace ? Visibility.Visible : Visibility.Collapsed;
        if (!p.HasTrace)
        {
            return;
        }

        _cableTheme = ConnectionBrushFactory.ThemeOf(this);
        HeaderTitle.Text = p.HeaderTitle;
        BadgeComplete.Visibility = Vis(p.Badge == TraceBadgeKind.Complete);
        BadgeUplink.Visibility = Vis(p.Badge == TraceBadgeKind.Uplink);
        BadgeFree.Visibility = Vis(p.Badge == TraceBadgeKind.Free);
        BadgeIncomplete.Visibility = Vis(p.Badge == TraceBadgeKind.Incomplete);
        if (p.Badge == TraceBadgeKind.Incomplete)
        {
            BadgeIncompleteText.Text = p.BadgeText;
        }

        for (var i = 0; i < TraceHopPresenter.SlotCount; i++)
        {
            ApplySlot(i, p.Slots[i], _slots[i]);
        }

        FreeNote.Visibility = Vis(p.ShowFreeNote);
        WarningBand.Visibility = Vis(p.WarningText is not null);
        if (p.WarningText is not null)
        {
            WarningText.Text = p.WarningText;
        }

        ApplyQuickActions();
    }

    // Solo escribe propiedades que cambian: con ShowQuickActions = false (por defecto) no toca el layout.
    private void ApplyQuickActions()
    {
        var p = _presenter;
        var show = ShowQuickActions && p.HasTrace;
        var visibility = Vis(show);
        if (QuickActions.Visibility != visibility)
        {
            QuickActions.Visibility = visibility;
        }

        if (!show)
        {
            return;
        }

        // Las filas de salto ya dejan 12 px por debajo; la nota de puerto libre y la banda de aviso, no.
        var afterNote = p.ShowFreeNote || p.WarningText is not null;
        if (_quickActionsAfterNote != afterNote)
        {
            _quickActionsAfterNote = afterNote;
            QuickActions.Margin = afterNote ? QuickActionsAfterNoteMargin : QuickActionsAfterRowMargin;
        }

        var connected = p.Badge != TraceBadgeKind.Free;
        if (_quickActionsConnected != connected)
        {
            _quickActionsConnected = connected;
            WireButton.Content = connected ? "Editar" : "Cablear";
            FreeButton.Visibility = Vis(connected);
        }
    }

    private static void OnShowQuickActionsChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        ((PortTraceTooltip)d).ApplyQuickActions();

    private static void OnIsEmbeddedChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var tooltip = (PortTraceTooltip)d;
        var card = tooltip.Card;
        if ((bool)e.NewValue)
        {
            tooltip.Width = double.NaN;
            tooltip.HorizontalAlignment = HorizontalAlignment.Stretch;
            card.Width = double.NaN;
            tooltip._floatingBackground ??= card.Background;
            card.Background = null;
            card.BorderThickness = new Thickness(0);
            card.CornerRadius = new CornerRadius(0);
            card.Padding = new Thickness(0);
            card.Shadow = null;
            card.Translation = System.Numerics.Vector3.Zero;
            // ORC-232: el host (panel lateral) ya rotula "Traza física"; se oculta la caption duplicada.
            tooltip.HeaderCaption.Visibility = Visibility.Collapsed;
        }
        else
        {
            tooltip.Width = 320;
            card.Width = 320;
            card.Background = tooltip._floatingBackground;
            card.BorderThickness = new Thickness(1);
            card.CornerRadius = new CornerRadius(8);
            card.Padding = new Thickness(12);
            card.Shadow = new ThemeShadow();
            card.Translation = new System.Numerics.Vector3(0, 0, 16);
            tooltip.HeaderCaption.Visibility = Visibility.Visible;
        }
    }

    private void OnWireButtonClick(object sender, RoutedEventArgs e)
    {
        if (Trace is { } trace)
        {
            WirePortRequested?.Invoke(this, trace.PortId.Value);
        }
    }

    private void OnFreeButtonClick(object sender, RoutedEventArgs e)
    {
        if (Trace is { } trace)
        {
            FreePortRequested?.Invoke(this, trace.PortId.Value);
        }
    }

    private void ApplySlot(int index, TraceSlotModel m, SlotView v)
    {
        v.Root.Visibility = Vis(m.IsVisible);
        if (!m.IsVisible)
        {
            return;
        }

        // Icono o marcador vacío.
        v.MissingFrame.Visibility = Vis(m.IsMissing);
        v.Icon.Visibility = Vis(!m.IsMissing);
        if (!m.IsMissing)
        {
            var geometry = GetIcon(index, m.Icon);
            if (!ReferenceEquals(v.Icon.Data, geometry))
            {
                v.Icon.Data = geometry;
            }
        }

        // Textos.
        v.Title.Visibility = Vis(!m.IsMissing);
        v.MissingText.Visibility = Vis(m.IsMissing);
        if (m.IsMissing)
        {
            v.MissingText.Text = m.Title;
        }
        else
        {
            v.Title.Text = m.Title;
        }

        SetText(v.Subtitle, m.IsMissing ? null : m.Subtitle);
        SetPill(v.Pill1, v.Pill1Text, m.Pill1);
        SetPill(v.Pill2, v.Pill2Text, m.Pill2);
        SetPill(v.Pill3, v.Pill3Text, m.Pill3);
        v.Poe.Visibility = Vis(m.HasPoe);
        v.Pills.Visibility = Vis(m.Pill1 is not null || m.HasPoe);
        SetPill(v.Note, v.NoteText, m.Note);

        // Conector hacia el salto siguiente: con cable real (ORC-218) se pinta con su color y estilo
        // (estructurado = discontinuo, latiguillo = continuo); sin él, el conector genérico de siempre.
        var cable = m.Connector == TraceConnectorStyle.Solid ? m.Cable : null;
        v.ConnHost.Visibility = Vis(m.Connector != TraceConnectorStyle.Hidden);
        v.ConnSolid.Visibility = Vis(m.Connector == TraceConnectorStyle.Solid && cable is null);
        v.ConnDash.Visibility = Vis(m.Connector == TraceConnectorStyle.Dashed);
        ApplyCable(v, cable, m.CableText);
    }

    /// <summary>Pinta el cable real de una fila con pinceles cacheados por <see cref="ConnectionBrushFactory"/> (sin reservas en hover).</summary>
    private void ApplyCable(SlotView v, CableVisualDto? cable, string? text)
    {
        if (cable is null)
        {
            v.CableSolid.Visibility = Visibility.Collapsed;
            v.CableDash.Visibility = Visibility.Collapsed;
            v.Cable.Visibility = Visibility.Collapsed;
            return;
        }

        var style = ConnectionBrushFactory.Get(cable, _cableTheme);
        var dashed = style.IsDashed;
        var brush = style.Brush;
        if (dashed)
        {
            SetStroke(v.CableDash, brush);
            SetStroke(v.CableChipDash, brush);
        }
        else
        {
            SetFill(v.CableSolid, brush);
            SetFill(v.CableChipSolid, brush);
        }

        v.CableSolid.Visibility = Vis(!dashed);
        v.CableDash.Visibility = Vis(dashed);
        v.CableChipSolid.Visibility = Vis(!dashed);
        v.CableChipDash.Visibility = Vis(dashed);
        v.CableSolid.Opacity = v.CableDash.Opacity = v.Cable.Opacity = style.Opacity;
        v.Cable.Visibility = Visibility.Visible;
        v.CableText.Text = text ?? string.Empty;
    }

    private static void SetFill(Shape shape, Brush brush)
    {
        if (!ReferenceEquals(shape.Fill, brush))
        {
            shape.Fill = brush;
        }
    }

    private static void SetStroke(Shape shape, Brush brush)
    {
        if (!ReferenceEquals(shape.Stroke, brush))
        {
            shape.Stroke = brush;
        }
    }

    private Geometry? GetIcon(int slot, TraceIconKind kind)
    {
        if (kind == TraceIconKind.None)
        {
            return null;
        }

        var cached = _iconCache[slot, (int)kind];
        if (cached is not null)
        {
            return cached;
        }

        var key = kind switch
        {
            TraceIconKind.Switch => "RpIconSwitch",
            TraceIconKind.Router => "RpIconRouter",
            TraceIconKind.PatchPanel => "RpIconPatchPanel",
            TraceIconKind.WallOutlet => "RpIconWallOutlet",
            TraceIconKind.EndpointPc => "RpIconEndpointPc",
            TraceIconKind.EndpointAp => "RpIconEndpointAp",
            TraceIconKind.EndpointCamera => "RpIconEndpointCamera",
            TraceIconKind.EndpointPrinter => "RpIconEndpointPrinter",
            _ => "RpIconDevices",
        };

        if (FindResource(Application.Current.Resources, key) is string data)
        {
            cached = (Geometry)XamlBindingHelper.ConvertValue(typeof(Geometry), data);
            _iconCache[slot, (int)kind] = cached;
        }

        return cached;
    }

    // Busca en el diccionario y en sus MergedDictionaries (Icons.xaml va fusionado en App.xaml).
    private static object? FindResource(ResourceDictionary dictionary, string key)
    {
        if (dictionary.TryGetValue(key, out var value))
        {
            return value;
        }

        foreach (var merged in dictionary.MergedDictionaries)
        {
            var found = FindResource(merged, key);
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private static void SetText(TextBlock block, string? text)
    {
        block.Visibility = Vis(text is not null);
        if (text is not null)
        {
            block.Text = text;
        }
    }

    private static void SetPill(Border pill, TextBlock text, string? value)
    {
        pill.Visibility = Vis(value is not null);
        if (value is not null)
        {
            text.Text = value;
        }
    }

    private static Visibility Vis(bool visible) => visible ? Visibility.Visible : Visibility.Collapsed;

    private sealed record SlotView(
        Grid Root,
        PathIcon Icon,
        Grid MissingFrame,
        Grid ConnHost,
        Rectangle ConnSolid,
        Line ConnDash,
        TextBlock Title,
        TextBlock MissingText,
        TextBlock Subtitle,
        StackPanel Pills,
        Border Pill1,
        TextBlock Pill1Text,
        Border Pill2,
        TextBlock Pill2Text,
        Border Pill3,
        TextBlock Pill3Text,
        Border Poe,
        Border Note,
        TextBlock NoteText,
        Rectangle CableSolid,
        Line CableDash,
        StackPanel Cable,
        Rectangle CableChipSolid,
        Line CableChipDash,
        TextBlock CableText);
}
