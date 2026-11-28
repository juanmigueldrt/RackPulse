using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;

namespace RackPulse.App.Controls.Chassis;

/// <summary>
/// Base de los frontales de equipo dibujados en el rack. Proporciona un <see cref="Canvas"/> raíz
/// de 880 px × (HeightU × 44 px), la paleta de pinceles cacheada por chasis, el registro de puertos
/// para resaltado O(1) y los eventos de hover compartidos.
/// </summary>
/// <remarks>
/// Las subclases solo implementan <see cref="BuildFaceplate"/>: dibujan con
/// <see cref="DrawChassisFrame"/> y añaden puertos con <see cref="AddPort"/> (o
/// <see cref="PortVisualFactory"/> + <see cref="RegisterPort"/>). Todo lo que dependa del tema
/// fuera de los puertos se registra con <see cref="RegisterThemeApplier"/>.
/// </remarks>
public abstract partial class ChassisBase : Control
{
    /// <summary>Alto de una unidad de rack (1U) en píxeles.</summary>
    public const double RackUnitHeight = 44;

    /// <summary>Ancho de un frontal de 19" en píxeles (orejas incluidas).</summary>
    public const double ChassisWidth = 880;

    /// <summary>Ancho de cada oreja de montaje.</summary>
    public const double EarWidth = 20;

    /// <summary>Ancho reservado a nombre y modelo a la izquierda del frontal.</summary>
    public const double LabelColumnWidth = 160;

    /// <summary>Ancho reservado al badge de <see cref="DeviceKind"/> a la derecha del frontal.</summary>
    public const double BadgeWidth = 72;

    /// <summary>Margen interior del frontal.</summary>
    public const double FaceplatePadding = 10;

    /// <summary>Nombre de la parte de plantilla que aloja el frontal.</summary>
    public const string SurfacePartName = "PART_Surface";

    /// <summary>Equipo representado.</summary>
    public static readonly DependencyProperty DeviceProperty = DependencyProperty.Register(
        nameof(Device),
        typeof(object),
        typeof(ChassisBase),
        new PropertyMetadata(null, OnDeviceChanged));

    [ThreadStatic]
    private static ControlTemplate? sharedTemplate;

    private readonly Dictionary<PortId, PortEntry> ports = new();
    private readonly List<Action<PortBrushPalette>> themeAppliers = new();
    private Canvas? surface;
    private PortBrushPalette? palette;
    private bool needsRebuild = true;

    /// <summary>Inicializa el chasis con su plantilla programática (un único <see cref="Canvas"/>).</summary>
    protected ChassisBase()
    {
        Template = sharedTemplate ??= CreateTemplate();
        UseLayoutRounding = true;
        IsTabStop = false;
        Width = ChassisWidth;
        Height = RackUnitHeight;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;

        ActualThemeChanged += OnActualThemeChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    /// <summary>Se lanza cuando el puntero entra en un puerto.</summary>
    public event EventHandler<PortHoverEventArgs>? PortHoverStarted;

    /// <summary>Se lanza cuando el puntero sale de un puerto (o se cancela).</summary>
    public event EventHandler<PortHoverEventArgs>? PortHoverEnded;

    /// <summary>Equipo representado; al cambiar se reconstruye el frontal.</summary>
    public RackDeviceDto? Device
    {
        get => GetValue(DeviceProperty) as RackDeviceDto;
        set => SetValue(DeviceProperty, value);
    }

    /// <summary>Paleta de pinceles del chasis, resuelta una vez según <see cref="FrameworkElement.ActualTheme"/>.</summary>
    protected PortBrushPalette Palette => palette ??= PortBrushPalette.Resolve(this);

    /// <summary>Alto en píxeles para una altura en U (mínimo 1U).</summary>
    public static double GetHeightForUnits(int heightU) => Math.Max(1, heightU) * RackUnitHeight;

    /// <summary>Visual registrado de un puerto, o nulo si no existe.</summary>
    public FrameworkElement? GetPortVisual(PortId id) => ports.TryGetValue(id, out var entry) ? entry.Visual : null;

    /// <summary>Activa o desactiva el resaltado de un puerto (O(1)).</summary>
    public void SetPortHighlight(PortId id, bool on)
    {
        if (ports.TryGetValue(id, out var entry) && entry.Highlighted != on)
        {
            entry.Highlighted = on;
            PortVisualState.Apply(entry.Visual, entry.State, on, Palette);
        }
    }

    /// <summary>Quita el resaltado de todos los puertos.</summary>
    public void ClearPortHighlights()
    {
        foreach (var entry in ports.Values)
        {
            if (entry.Highlighted)
            {
                entry.Highlighted = false;
                PortVisualState.Apply(entry.Visual, entry.State, false, Palette);
            }
        }
    }

    /// <summary>Actualiza el estado de enlace de un puerto sin reconstruir el frontal (O(1)).</summary>
    public void SetPortState(PortId id, PortLinkState state)
    {
        if (ports.TryGetValue(id, out var entry) && entry.State != state)
        {
            entry.State = state;
            PortVisualState.Apply(entry.Visual, state, entry.Highlighted, Palette);
        }
    }

    /// <inheritdoc />
    protected override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        ClearFaceplate();
        surface = GetTemplateChild(SurfacePartName) as Canvas;
        Rebuild();
    }

    /// <summary>Dibuja el frontal del equipo sobre <paramref name="surface"/> (ya vacío y dimensionado).</summary>
    protected abstract void BuildFaceplate(Canvas surface, RackDeviceDto device);

    /// <summary>
    /// Registra un visual de puerto ya añadido al <see cref="Canvas"/>: lo indexa por <see cref="PortId"/>,
    /// le suscribe una sola vez los manejadores de hover compartidos y le aplica su estado inicial.
    /// </summary>
    protected void RegisterPort(PortDto port, FrameworkElement visual)
    {
        ArgumentNullException.ThrowIfNull(port);
        ArgumentNullException.ThrowIfNull(visual);

        if (ports.TryGetValue(port.Id, out var existing))
        {
            Detach(existing.Visual);
        }

        visual.Tag = port.Id;
        visual.PointerEntered += OnPortPointerEntered;
        visual.PointerExited += OnPortPointerExited;
        visual.PointerCanceled += OnPortPointerExited;
        ports[port.Id] = new PortEntry(visual, port.State);
        PortVisualState.Apply(visual, port.State, false, Palette);
    }

    /// <summary>
    /// Crea el visual de <paramref name="port"/> con la paleta del chasis, lo coloca en
    /// (<paramref name="left"/>, <paramref name="top"/>) dentro de <paramref name="surface"/> y lo registra.
    /// </summary>
    protected FrameworkElement AddPort(Canvas surface, PortDto port, double left, double top, bool labelAbove)
    {
        ArgumentNullException.ThrowIfNull(surface);
        var visual = PortVisualFactory.Create(port, Palette, labelAbove);
        Canvas.SetLeft(visual, left);
        Canvas.SetTop(visual, top);
        surface.Children.Add(visual);
        RegisterPort(port, visual);
        return visual;
    }

    /// <summary>
    /// Registra una acción que pinta elementos del chasis con la paleta; se ejecuta ahora y en cada
    /// cambio de tema. Se descarta al reconstruir el frontal.
    /// </summary>
    protected void RegisterThemeApplier(Action<PortBrushPalette> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        themeAppliers.Add(apply);
        apply(Palette);
    }

    /// <summary>
    /// Zona libre del frontal para puertos: entre la columna de nombre/modelo y el badge (si lo hay).
    /// </summary>
    protected static Rect GetPortArea(RackDeviceDto device, bool reserveBadge = true)
    {
        ArgumentNullException.ThrowIfNull(device);
        var left = EarWidth + FaceplatePadding + LabelColumnWidth;
        var right = ChassisWidth - EarWidth - FaceplatePadding - (reserveBadge ? BadgeWidth + FaceplatePadding : 0);
        var height = GetHeightForUnits(device.HeightU);
        return new Rect(left, 2, Math.Max(0, right - left), Math.Max(0, height - 4));
    }

    /// <summary>
    /// Dibuja el marco común: cuerpo del chasis, orejas de montaje con ranuras por U, nombre, modelo
    /// y, opcionalmente, el badge de <see cref="DeviceKind"/>. Devuelve la zona libre para puertos.
    /// </summary>
    protected Rect DrawChassisFrame(Canvas surface, RackDeviceDto device, bool showKindBadge)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(device);

        var units = Math.Max(1, device.HeightU);
        var height = GetHeightForUnits(units);

        var body = new Rectangle
        {
            Width = ChassisWidth - (2 * EarWidth),
            Height = height,
            RadiusX = 2,
            RadiusY = 2,
            StrokeThickness = 1,
        };
        Canvas.SetLeft(body, EarWidth);
        surface.Children.Add(body);

        var ears = new List<Rectangle>(2);
        var slots = new List<Rectangle>(units * 2);
        foreach (var earLeft in new[] { 0.0, ChassisWidth - EarWidth })
        {
            var ear = new Rectangle { Width = EarWidth, Height = height, StrokeThickness = 1 };
            Canvas.SetLeft(ear, earLeft);
            surface.Children.Add(ear);
            ears.Add(ear);

            for (var u = 0; u < units; u++)
            {
                var slot = new Rectangle { Width = 6, Height = 10, RadiusX = 3, RadiusY = 3, StrokeThickness = 1 };
                Canvas.SetLeft(slot, earLeft + ((EarWidth - 6) / 2));
                Canvas.SetTop(slot, (u * RackUnitHeight) + ((RackUnitHeight - 10) / 2));
                surface.Children.Add(slot);
                slots.Add(slot);
            }
        }

        var textLeft = EarWidth + FaceplatePadding;
        var textTop = (Math.Min(height, RackUnitHeight) - 26) / 2;

        var name = new TextBlock
        {
            Text = device.Name,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            MaxWidth = LabelColumnWidth - FaceplatePadding,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(name, textLeft);
        Canvas.SetTop(name, textTop);
        surface.Children.Add(name);

        var model = new TextBlock
        {
            Text = device.Model,
            FontSize = 9,
            MaxWidth = LabelColumnWidth - FaceplatePadding,
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap,
            IsHitTestVisible = false,
        };
        Canvas.SetLeft(model, textLeft);
        Canvas.SetTop(model, textTop + 15);
        surface.Children.Add(model);

        Border? badge = null;
        TextBlock? badgeText = null;
        if (showKindBadge)
        {
            badgeText = new TextBlock
            {
                Text = GetKindLabel(device.Kind),
                FontSize = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                IsHitTestVisible = false,
            };
            badge = new Border
            {
                Width = BadgeWidth,
                Height = 16,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(3),
                Child = badgeText,
                IsHitTestVisible = false,
                UseLayoutRounding = true,
            };
            Canvas.SetLeft(badge, ChassisWidth - EarWidth - FaceplatePadding - BadgeWidth);
            Canvas.SetTop(badge, (Math.Min(height, RackUnitHeight) - 16) / 2);
            surface.Children.Add(badge);
        }

        RegisterThemeApplier(p =>
        {
            body.Fill = p.Surface;
            body.Stroke = p.Border;
            foreach (var ear in ears)
            {
                ear.Fill = p.Elevated;
                ear.Stroke = p.Border;
            }

            foreach (var slot in slots)
            {
                slot.Fill = p.Canvas;
                slot.Stroke = p.Border;
            }

            name.Foreground = p.TextPrimary;
            name.FontFamily = p.UiFont;
            model.Foreground = p.TextSecondary;
            model.FontFamily = p.UiFont;

            if (badge is not null && badgeText is not null)
            {
                badge.Background = p.Elevated;
                badge.BorderBrush = p.Border;
                badgeText.Foreground = p.TextSecondary;
                badgeText.FontFamily = p.MonoFont;
            }
        });

        return GetPortArea(device, showKindBadge);
    }

    /// <summary>Texto del badge para un tipo de equipo.</summary>
    protected static string GetKindLabel(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => "SWITCH",
        DeviceKind.PatchPanel => "PATCH PANEL",
        DeviceKind.Router => "ROUTER",
        _ => kind.ToString().ToUpperInvariant(),
    };

    private static void OnDeviceChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var chassis = (ChassisBase)d;
        chassis.Height = GetHeightForUnits((e.NewValue as RackDeviceDto)?.HeightU ?? 1);
        chassis.Rebuild();
    }

    private static ControlTemplate CreateTemplate()
    {
        const string xaml =
            "<ControlTemplate xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" "
            + "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" TargetType=\"Control\">"
            + "<Canvas x:Name=\"" + SurfacePartName + "\" UseLayoutRounding=\"True\" />"
            + "</ControlTemplate>";
        return (ControlTemplate)XamlReader.Load(xaml);
    }

    private void Rebuild()
    {
        ClearFaceplate();
        if (surface is null)
        {
            return;
        }

        var device = Device;
        var height = GetHeightForUnits(device?.HeightU ?? 1);
        surface.Width = ChassisWidth;
        surface.Height = height;
        Height = height;

        if (device is null)
        {
            needsRebuild = false;
            return;
        }

        BuildFaceplate(surface, device);
        needsRebuild = false;
    }

    private void ClearFaceplate()
    {
        foreach (var entry in ports.Values)
        {
            Detach(entry.Visual);
        }

        ports.Clear();
        themeAppliers.Clear();
        surface?.Children.Clear();
    }

    private void Detach(FrameworkElement visual)
    {
        visual.PointerEntered -= OnPortPointerEntered;
        visual.PointerExited -= OnPortPointerExited;
        visual.PointerCanceled -= OnPortPointerExited;
    }

    private void OnPortPointerEntered(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PortId id } && ports.TryGetValue(id, out var entry))
        {
            PortHoverStarted?.Invoke(this, new PortHoverEventArgs(id, entry.Visual));
        }
    }

    private void OnPortPointerExited(object sender, PointerRoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PortId id } && ports.TryGetValue(id, out var entry))
        {
            PortHoverEnded?.Invoke(this, new PortHoverEventArgs(id, entry.Visual));
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args) => RefreshTheme();

    private void RefreshTheme()
    {
        palette = PortBrushPalette.Resolve(this);
        foreach (var apply in themeAppliers)
        {
            apply(palette);
        }

        foreach (var entry in ports.Values)
        {
            PortVisualState.Apply(entry.Visual, entry.State, entry.Highlighted, palette);
        }
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (needsRebuild)
        {
            // El tema efectivo solo es fiable dentro del árbol: se resuelve de nuevo al cargar.
            palette = null;
            Rebuild();
        }
        else if (palette is not null && palette.Theme != ActualTheme)
        {
            RefreshTheme();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Al re-parentar, WinUI puede lanzar Loaded antes que Unloaded: no se limpia un chasis vivo.
        if (IsLoaded)
        {
            return;
        }

        ClearFaceplate();
        needsRebuild = true;
    }

    private sealed class PortEntry
    {
        public PortEntry(FrameworkElement visual, PortLinkState state)
        {
            Visual = visual;
            State = state;
        }

        public FrameworkElement Visual { get; }

        public PortLinkState State { get; set; }

        public bool Highlighted { get; set; }
    }
}
