using System.Globalization;
using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.App.Diagnostics;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Connections;
using Windows.Foundation;

namespace RackPulse.App.Controls.Chassis;

/// <summary>
/// Base de los frontales de equipo dibujados en el rack (ADR-002 §7, Plan B). El chasis es un único
/// <see cref="Canvas"/> de 880 px × (HeightU × 44 px): el marco, el nombre y los números de puerto son
/// unos pocos elementos XAML, y los conectores, LED, puntos PoE y resaltados son <see cref="SpriteVisual"/>
/// de composición bajo un único host (<see cref="ElementCompositionPreview.SetElementChildVisual"/>).
/// El hover se resuelve con hit-testing matemático en <c>PointerMoved</c>, sin un elemento por puerto.
/// </summary>
/// <remarks>
/// <para>
/// Las subclases solo implementan <see cref="BuildFaceplate"/>: dibujan con <see cref="DrawChassisFrame"/>,
/// crean una o varias capas con <see cref="CreatePortLayer"/> y añaden puertos con <see cref="AddPort"/> o
/// <see cref="AddPassivePort"/>. Todo lo XAML que dependa del tema se registra con <see cref="RegisterThemeApplier"/>.
/// </para>
/// <para>
/// Los pinceles de composición (<see cref="CompositionPortPalette"/>) se comparten entre todos los puertos del
/// chasis: el cambio de tema solo actualiza su <c>Color</c>, igual que los dos pinceles XAML de los números.
/// </para>
/// </remarks>
public abstract partial class ChassisBase : Canvas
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

    /// <summary>Opacidad de un puerto deshabilitado.</summary>
    public const double DisabledOpacity = 0.4;

    /// <summary>Opacidad del contorno de un puerto incompleto (Down).</summary>
    public const double DownOutlineOpacity = 0.5;

    /// <summary>Equipo representado.</summary>
    public static readonly DependencyProperty DeviceProperty = DependencyProperty.Register(
        nameof(Device),
        typeof(object),
        typeof(ChassisBase),
        new PropertyMetadata(null, OnDeviceChanged));

    [ThreadStatic]
    private static Compositor? sharedCompositor;

    private readonly Dictionary<PortId, PortHitCell> ports = new();
    private readonly List<PortHitCell> cells = new();
    private readonly List<PortLayer> layers = new();
    private readonly List<Action<PortBrushPalette>> themeAppliers = new();
    private readonly Canvas portHost;
    private readonly ContainerVisual portRoot;
    private readonly Compositor compositor;
    private PortBrushPalette? palette;
    private CompositionPortPalette? compositionPalette;
    private SolidColorBrush? labelBrush;
    private SolidColorBrush? labelHighlightBrush;
    private CompositionEllipseGeometry? poeGeometry;
    private CompositionGeometricClip? poeClip;

    // ORC-218: un pincel de composición por estilo de cable distinto (tipo + color + estado), compartido por
    // todos los puertos del chasis; el cambio de tema solo reescribe su Color.
    private readonly Dictionary<CableVisualDto, CompositionColorBrush> cableBrushes = new();
    private PortHitCell? hoverCell;
    private Rect cellsBounds = Rect.Empty;
    private bool needsRebuild = true;

    // OPT-B3 · ORC-240: reutilización del frontal entre reconstrucciones de RackCanvas (ver ParkForReuse / TryAdopt).
    private bool keepFaceplateWhenUnloaded;
    private bool adoptingDevice;

    /// <summary>Inicializa el chasis: un <see cref="Canvas"/> con un único host de composición para los puertos.</summary>
    protected ChassisBase()
    {
        UseLayoutRounding = true;
        Width = ChassisWidth;
        Height = RackUnitHeight;
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;

        compositor = sharedCompositor ??= ElementCompositionPreview.GetElementVisual(this).Compositor;
        portHost = new Canvas { IsHitTestVisible = false, Width = 0, Height = 0 };
        portRoot = compositor.CreateContainerVisual();
        ElementCompositionPreview.SetElementChildVisual(portHost, portRoot);

        ActualThemeChanged += OnActualThemeChanged;
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PointerMoved += OnChassisPointerMoved;
        PointerExited += OnChassisPointerLeft;
        PointerCanceled += OnChassisPointerLeft;
        PointerCaptureLost += OnChassisPointerLeft;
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

    /// <summary>
    /// Paleta inicial opcional (p. ej. la ya resuelta por <c>RackCanvas</c>), para no resolver los tokens
    /// una vez por chasis. Se asigna antes que <see cref="Device"/>; al cargar se comprueba el tema real.
    /// </summary>
    public PortBrushPalette? InitialPalette
    {
        get => palette;
        set
        {
            if (value is not null && palette is null)
            {
                palette = value;
            }
        }
    }

    /// <summary>Número de puertos registrados.</summary>
    public int PortCount => cells.Count;

    /// <summary>Paleta de pinceles del chasis, resuelta una vez según <see cref="FrameworkElement.ActualTheme"/>.</summary>
    protected PortBrushPalette Palette => palette ??= PortBrushPalette.ResolveShared(this);

    private CompositionPortPalette Brushes => compositionPalette ??= new CompositionPortPalette(compositor, Palette);

    /// <summary>Alto en píxeles para una altura en U (mínimo 1U).</summary>
    public static double GetHeightForUnits(int heightU) => Math.Max(1, heightU) * RackUnitHeight;

    /// <summary>
    /// Ancla del tooltip para un puerto: en el Plan B es el propio chasis (los límites del puerto dentro de él
    /// los da <see cref="TryGetPortBounds"/>). Nulo si el puerto no pertenece a este chasis.
    /// </summary>
    public FrameworkElement? GetPortVisual(PortId id) => ports.ContainsKey(id) ? this : null;

    /// <summary>Rectángulo de la celda del puerto en coordenadas del chasis.</summary>
    public bool TryGetPortBounds(PortId id, out Rect bounds)
    {
        if (ports.TryGetValue(id, out var cell))
        {
            bounds = cell.BoundsInChassis;
            return true;
        }

        bounds = Rect.Empty;
        return false;
    }

    /// <summary>Puerto bajo <paramref name="point"/> (coordenadas del chasis), o nulo. Recorre ≤ 52 celdas.</summary>
    public PortId? HitTestPort(Point point) => FindCell(point)?.PortId;

    /// <summary>Activa o desactiva el resaltado de un puerto (O(1)).</summary>
    public void SetPortHighlight(PortId id, bool on)
    {
        if (ports.TryGetValue(id, out var cell) && cell.Highlighted != on)
        {
            cell.Highlighted = on;
            ApplyHighlight(cell);
        }
    }

    /// <summary>Quita el resaltado de todos los puertos.</summary>
    public void ClearPortHighlights()
    {
        foreach (var cell in cells)
        {
            if (cell.Highlighted)
            {
                cell.Highlighted = false;
                ApplyHighlight(cell);
            }
        }
    }

    /// <summary>Actualiza el estado de enlace de un puerto sin reconstruir el frontal (O(1)).</summary>
    public void SetPortState(PortId id, PortLinkState state)
    {
        if (ports.TryGetValue(id, out var cell) && cell.State != state)
        {
            cell.State = state;
            ApplyState(cell, initial: false);
        }
    }

    /// <summary>
    /// OPT-B3 · ORC-240: aparca el chasis para reutilizarlo (lo llama <c>RackCanvas</c> antes de sacarlo del árbol): quita
    /// hover, arrastre y resaltados sin lanzar eventos y conserva el frontal aunque se descargue.
    /// </summary>
    internal void ParkForReuse()
    {
        ResetInteractionState();
        keepFaceplateWhenUnloaded = true;
    }

    /// <summary>
    /// OPT-B3 · ORC-240: adopta <paramref name="device"/> sin reconstruir si dibuja exactamente el mismo frontal que el
    /// equipo actual (mismo id, nombre, modelo, tipo, alto y puertos con el mismo estado, medio, PoE, posición y cable).
    /// Falso si hay que crear un chasis nuevo. El tema se vuelve a comprobar al cargarse (<see cref="OnLoaded"/>).
    /// </summary>
    internal bool TryAdopt(RackDeviceDto device)
    {
        ArgumentNullException.ThrowIfNull(device);
        if (needsRebuild || Device is not { } current || !DrawsSameFaceplate(current, device) || !CellsMatch(device))
        {
            return false;
        }

        ResetInteractionState();
        adoptingDevice = true;
        try
        {
            Device = device;
        }
        finally
        {
            adoptingDevice = false;
        }

        return true;
    }

    /// <summary>OPT-B3 · ORC-240: el chasis aparcado no se reutilizó; si está fuera del árbol libera ya su frontal.</summary>
    internal void ReleaseParked()
    {
        keepFaceplateWhenUnloaded = false;
        if (!IsLoaded)
        {
            ClearFaceplate();
            needsRebuild = true;
        }
    }

    /// <summary>Indica si dos equipos producen exactamente el mismo frontal (los puertos se comparan por valor).</summary>
    internal static bool DrawsSameFaceplate(RackDeviceDto a, RackDeviceDto b)
    {
        if (a.Id != b.Id
            || a.Kind != b.Kind
            || a.HeightU != b.HeightU
            || !string.Equals(a.Name, b.Name, StringComparison.Ordinal)
            || !string.Equals(a.Model, b.Model, StringComparison.Ordinal)
            || a.Ports.Count != b.Ports.Count)
        {
            return false;
        }

        for (var i = 0; i < a.Ports.Count; i++)
        {
            if (!Equals(a.Ports[i], b.Ports[i]))
            {
                return false;
            }
        }

        return true;
    }

    // El estado de enlace puede haber cambiado en vivo con SetPortState sin cambiar el DTO: se compara con las celdas.
    private bool CellsMatch(RackDeviceDto device)
    {
        if (cells.Count != device.Ports.Count)
        {
            return false;
        }

        foreach (var port in device.Ports)
        {
            if (!ports.TryGetValue(port.Id, out var cell) || cell.State != port.State)
            {
                return false;
            }
        }

        return true;
    }

    private void ResetInteractionState()
    {
        CancelPortDrag();
        hoverCell = null;
        ClearPortHighlights();
    }

    /// <summary>Dibuja el frontal del equipo sobre <paramref name="surface"/> (el propio chasis, ya vacío y dimensionado).</summary>
    protected abstract void BuildFaceplate(Canvas surface, RackDeviceDto device);

    /// <summary>
    /// Crea una capa de puertos en (<paramref name="left"/>, <paramref name="top"/>) con una escala uniforme
    /// compartida (un solo transform por capa, nunca por puerto). Los puertos se colocan en unidades sin escalar.
    /// </summary>
    protected PortLayer CreatePortLayer(double left, double top, double scale = 1)
    {
        var visual = compositor.CreateContainerVisual();
        visual.Offset = new Vector3((float)left, (float)top, 0);
        if (Math.Abs(scale - 1) > 1e-6)
        {
            visual.Scale = new Vector3((float)scale, (float)scale, 1);
        }

        portRoot.Children.InsertAtTop(visual);

        var labels = new Canvas { IsHitTestVisible = false };
        if (Math.Abs(scale - 1) > 1e-6)
        {
            labels.RenderTransform = new ScaleTransform { ScaleX = scale, ScaleY = scale };
        }

        Canvas.SetLeft(labels, left);
        Canvas.SetTop(labels, top);

        var layer = new PortLayer(left, top, scale, visual, labels);
        layers.Add(layer);
        return layer;
    }

    /// <summary>
    /// Añade un puerto activo (RJ45 o SFP+) con la huella de <see cref="PortVisualFactory.GetFootprint"/>: número,
    /// conector, LED de estado, punto PoE y marco de resaltado. (<paramref name="x"/>, <paramref name="y"/>) es la
    /// esquina de la huella en unidades sin escalar de <paramref name="layer"/>.
    /// </summary>
    protected void AddPort(PortLayer layer, PortDto port, double x, double y, bool labelAbove)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(port);

        var b = Brushes;
        var isRj45 = port.Medium == PortMedium.Rj45;
        var footprint = PortVisualFactory.GetFootprint(port.Medium);
        var inset = (float)PortVisualFactory.ChromeInset;
        var bodyW = (float)(isRj45 ? PortVisualFactory.Rj45Width : PortVisualFactory.SfpWidth);
        var bodyH = (float)(isRj45 ? PortVisualFactory.Rj45Height : PortVisualFactory.SfpHeight);
        var labelH = (float)PortVisualFactory.LabelHeight;
        var bodyX = inset;
        var bodyY = labelAbove ? inset + labelH : inset;
        var labelY = labelAbove ? inset : inset + bodyH;

        var root = compositor.CreateContainerVisual();
        root.Offset = new Vector3((float)x, (float)y, 0);
        layer.VisualChildren.InsertAtTop(root);
        var children = root.Children;

        SpriteVisual[] outline;
        float ledX, ledY, poeX;
        if (isRj45)
        {
            // Silueta del RJ45 con trazo de 1 px: boca 22×15 y pestaña del clip 12×4 en el lado opuesto al número.
            var notchAtTop = !labelAbove;
            float mouthY = notchAtTop ? 3 : 0;
            float tabY = notchAtTop ? 0 : 14;
            outline =
            [
                Sprite(children, b.Border, bodyX, bodyY + mouthY, 22, 15),
                Sprite(children, b.Border, bodyX + 5, bodyY + tabY, 12, 4),
                Sprite(children, b.Socket, bodyX + 1, bodyY + mouthY + 1, 20, 13),
                Sprite(children, b.Socket, bodyX + 6, bodyY + (notchAtTop ? 1 : 13), 10, 4),
            ];
            ledX = 3;
            poeX = bodyW - 3 - (float)PortVisualFactory.LedSize;
            ledY = notchAtTop ? bodyH - 3 - (float)PortVisualFactory.LedSize : 3;
        }
        else
        {
            // Jaula SFP+: marco exterior (superficie) y boca interior (hueco), ambos con trazo de 1 px.
            outline =
            [
                Sprite(children, b.Border, bodyX, bodyY, bodyW, bodyH),
                Sprite(children, b.Surface, bodyX + 1, bodyY + 1, bodyW - 2, bodyH - 2),
                Sprite(children, b.Border, bodyX + 3, bodyY + 3, bodyW - 6, bodyH - 6),
                Sprite(children, b.Socket, bodyX + 4, bodyY + 4, bodyW - 8, bodyH - 8),
            ];
            ledX = 5;
            poeX = bodyW - 5 - (float)PortVisualFactory.LedSize;
            ledY = (bodyH - (float)PortVisualFactory.LedSize) / 2;
        }

        var ledSize = (float)PortVisualFactory.LedSize;
        var led = Sprite(children, LedBrush(port.State), bodyX + ledX, bodyY + ledY, ledSize, ledSize);
        if (port.PoE)
        {
            var poe = Sprite(children, b.Poe, bodyX + poeX, bodyY + ledY, ledSize, ledSize);
            poe.Clip = PoeClip;
        }

        if (port.Cable is { } cable)
        {
            // Marca de cable en la franja exterior del lado del conector (el número queda al otro lado).
            var markY = labelAbove ? (float)footprint.Height - inset : 0;
            AddCableMark(children, cable, bodyX, markY, bodyW, inset);
        }

        var label = CreateLabel(layer, port.Number, x + bodyX, y + labelY, bodyW, labelH);
        var visuals = new PortSpriteVisuals(root, outline, led, null, null, footprint.Width, footprint.Height);
        Register(layer, port, x, y, footprint.Width, footprint.Height, visuals, label);
    }

    /// <summary>
    /// Añade un puerto pasivo de panel de parcheo (sin LED): número, cuerpo de conector plano coloreado según
    /// estado documentado y marca ámbar (<c>RpPoeBrush</c>) visible solo en <see cref="PortLinkState.Down"/> (Incompleto).
    /// </summary>
    protected void AddPassivePort(PortLayer layer, PortDto port, double x, double y, PassivePortGeometry g)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(port);

        var b = Brushes;
        var root = compositor.CreateContainerVisual();
        root.Offset = new Vector3((float)x, (float)y, 0);
        layer.VisualChildren.InsertAtTop(root);
        var children = root.Children;

        var connector = Sprite(children, ConnectorBrush(port.State), (float)g.ConnectorLeft, (float)g.ConnectorTop, (float)g.ConnectorWidth, (float)g.ConnectorHeight);
        // OPT-B3 · ORC-240: la marca ámbar solo se crea si el puerto está (o pasa a estar) en Down; en el resto de puertos
        // no se crea un sprite oculto. Su rectángulo queda guardado en PortSpriteVisuals.MarkRect.
        var markRect = new Rect(g.ConnectorLeft, g.MarkTop, g.ConnectorWidth, g.MarkHeight);

        if (port.Cable is { } cable)
        {
            // Marca de cable sobre el borde superior del conector (1 px en el panel compacto).
            var markHeight = g.ConnectorHeight >= 8 ? 2f : 1f;
            AddCableMark(children, cable, (float)g.ConnectorLeft, (float)g.ConnectorTop, (float)g.ConnectorWidth, markHeight);
        }

        var label = CreateLabel(layer, port.Number, x + g.Chrome, y + g.Chrome, g.Width - (2 * g.Chrome), g.LabelHeight);
        var visuals = new PortSpriteVisuals(root, Array.Empty<SpriteVisual>(), null, connector, markRect, g.Width, g.Height);
        Register(layer, port, x, y, g.Width, g.Height, visuals, label);
    }

    /// <summary>
    /// Marca del cable conectado al puerto (P2 · ORC-218): color real de <c>ConnectionEntity.Color</c> (o fallback por
    /// tipo/estado, con contraste ajustado al tema por <see cref="ConnectionVisualHelper"/>), continua para latiguillos
    /// y discontinua (segmentos con el patrón <see cref="ConnectionVisualHelper.StructuredDashArray"/>) para cableado
    /// estructurado. Se crea al construir el frontal; el hover no la toca.
    /// </summary>
    private void AddCableMark(VisualCollection children, CableVisualDto cable, float x, float y, float width, float height)
    {
        var style = ConnectionBrushFactory.Get(cable, ConnectionBrushFactory.ThemeOf(Palette.Theme));
        var brush = CableBrush(cable, style);
        var opacity = (float)style.Opacity;
        if (!style.IsDashed)
        {
            Sprite(children, brush, x, y, width, height).Opacity = opacity;
            return;
        }

        var pattern = style.Style.DashArray;
        var dash = (float)(pattern.Count > 0 ? pattern[0] : 4) * height;
        var gap = (float)(pattern.Count > 1 ? pattern[1] : 2) * height;
        for (var offset = 0f; offset < width; offset += dash + gap)
        {
            Sprite(children, brush, x + offset, y, Math.Min(dash, width - offset), height).Opacity = opacity;
        }
    }

    private CompositionColorBrush CableBrush(CableVisualDto cable, ConnectionBrushStyle style)
    {
        if (!cableBrushes.TryGetValue(cable, out var brush))
        {
            brush = compositor.CreateColorBrush(style.Color);
            cableBrushes[cable] = brush;
        }

        return brush;
    }

    /// <summary>
    /// Registra una acción que pinta elementos XAML del chasis con la paleta; se ejecuta ahora y en cada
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
        if (chassis.adoptingDevice)
        {
            // TryAdopt: mismo frontal (y mismo alto); solo cambia la instancia del DTO.
            return;
        }

        chassis.Height = GetHeightForUnits((e.NewValue as RackDeviceDto)?.HeightU ?? 1);
        chassis.Rebuild();
    }

    private CompositionEllipseGeometry PoeGeometry
    {
        get
        {
            if (poeGeometry is null)
            {
                var r = (float)PortVisualFactory.LedSize / 2;
                poeGeometry = compositor.CreateEllipseGeometry();
                poeGeometry.Center = new Vector2(r, r);
                poeGeometry.Radius = new Vector2(r, r);
            }

            return poeGeometry;
        }
    }

    // Un único recorte circular por chasis, compartido por todos sus puntos PoE (como la geometría que lo define).
    private CompositionGeometricClip PoeClip => poeClip ??= compositor.CreateGeometricClip(PoeGeometry);

    private SpriteVisual Sprite(VisualCollection parent, CompositionBrush brush, float x, float y, float width, float height)
    {
        var sprite = compositor.CreateSpriteVisual();
        sprite.Brush = brush;
        sprite.Size = new Vector2(width, height);
        sprite.Offset = new Vector3(x, y, 0);
        parent.InsertAtTop(sprite);
        return sprite;
    }

    private TextBlock CreateLabel(PortLayer layer, int number, double x, double y, double width, double height)
    {
        labelBrush ??= new SolidColorBrush(CompositionPortPalette.ColorOf(Palette.TextSecondary));
        var label = new TextBlock
        {
            Text = number.ToString(CultureInfo.InvariantCulture),
            FontFamily = Palette.MonoFont,
            FontSize = 8,
            Width = width,
            Height = height,
            LineHeight = height,
            LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
            TextAlignment = TextAlignment.Center,
            Foreground = labelBrush,
        };
        Canvas.SetLeft(label, x);
        Canvas.SetTop(label, y);
        layer.LabelChildren.Add(label);
        return label;
    }

    private void Register(PortLayer layer, PortDto port, double x, double y, double width, double height, PortSpriteVisuals visuals, TextBlock label)
    {
        var bounds = new Rect(
            layer.Left + (x * layer.Scale),
            layer.Top + (y * layer.Scale),
            width * layer.Scale,
            height * layer.Scale);

        if (ports.TryGetValue(port.Id, out var existing))
        {
            cells.Remove(existing);
        }

        var cell = new PortHitCell(port, bounds, visuals, label);
        ports[port.Id] = cell;
        cells.Add(cell);
        cellsBounds.Union(bounds);
        ApplyState(cell, initial: true);
    }

    // ORC-271: estado documentado. Incompleto (Down) = marca ámbar (sin LED rojo); Planificado = sin LED (contorno de atención);
    // Averiado = rojo (cable anotado como averiado, no medido).
    private CompositionColorBrush LedBrush(PortLinkState state) => state switch
    {
        PortLinkState.Up => Brushes.LinkUp,
        PortLinkState.Down => Brushes.Poe,
        PortLinkState.Faulty => Brushes.LinkDown,
        _ => Brushes.PortFree,
    };

    // Conector pasivo: ocupado/conectado = texto secundario; planificado = atención; averiado = rojo; resto = puerto libre.
    private CompositionColorBrush ConnectorBrush(PortLinkState state) => state switch
    {
        PortLinkState.Up => Brushes.TextSecondary,
        PortLinkState.Planned => Brushes.Attention,
        PortLinkState.Faulty => Brushes.LinkDown,
        _ => Brushes.PortFree,
    };

    /// <summary>Estado de enlace sobre los sprites (en la creación solo se escribe lo que difiere del valor por defecto).</summary>
    private void ApplyState(PortHitCell cell, bool initial)
    {
        var v = cell.Visuals;
        var state = cell.State;
        var disabled = state == PortLinkState.Disabled;
        if (!initial || disabled)
        {
            var opacity = disabled ? (float)DisabledOpacity : 1f;
            v.Root.Opacity = opacity;
            cell.Label.Opacity = opacity;
        }

        if (v.Led is not null)
        {
            if (!initial)
            {
                v.Led.Brush = LedBrush(state);
            }

            if (!initial || state is PortLinkState.Down or PortLinkState.Planned or PortLinkState.Faulty)
            {
                var outlineOpacity = state == PortLinkState.Down ? (float)DownOutlineOpacity : 1f;
                // Contorno: Planificado = atención, Averiado = rojo, resto = borde del tema.
                var contour = state switch
                {
                    PortLinkState.Planned => Brushes.Attention,
                    PortLinkState.Faulty => Brushes.LinkDown,
                    _ => Brushes.Border,
                };
                foreach (var sprite in v.Outline)
                {
                    sprite.Opacity = outlineOpacity;
                    if (sprite.Brush == Brushes.Border || sprite.Brush == Brushes.Attention || sprite.Brush == Brushes.LinkDown)
                    {
                        sprite.Brush = contour;
                    }
                }
            }
        }

        if (v.Connector is not null)
        {
            // Ocupado = texto secundario; libre, incompleto o deshabilitado = puerto libre.
            if (!initial)
            {
                v.Connector.Brush = ConnectorBrush(state);
            }

            if (v.MarkRect is Rect markRect)
            {
                if (state == PortLinkState.Down && v.Mark is null)
                {
                    v.Mark = Sprite(v.Root.Children, Brushes.Poe, (float)markRect.X, (float)markRect.Y, (float)markRect.Width, (float)markRect.Height);
                }

                if (v.Mark is not null && (state == PortLinkState.Down || !initial))
                {
                    v.Mark.IsVisible = state == PortLinkState.Down;
                }
            }
        }

        if (!initial && cell.Highlighted)
        {
            ApplyHighlight(cell);
        }
    }

    /// <summary>Marco de acento + fondo elevado bajo el puerto; los sprites se crean en el primer resaltado.</summary>
    private void ApplyHighlight(PortHitCell cell)
    {
        var v = cell.Visuals;
        if (cell.Highlighted && v.HighlightFrame is null)
        {
            var w = (float)v.Width;
            var h = (float)v.Height;
            var fill = compositor.CreateSpriteVisual();
            fill.Brush = Brushes.Elevated;
            fill.Size = new Vector2(w - 2, h - 2);
            fill.Offset = new Vector3(1, 1, 0);
            v.Root.Children.InsertAtBottom(fill);

            var frame = compositor.CreateSpriteVisual();
            frame.Brush = Brushes.Accent;
            frame.Size = new Vector2(w, h);
            v.Root.Children.InsertAtBottom(frame);

            v.HighlightFrame = frame;
            v.HighlightFill = fill;
        }

        if (v.HighlightFrame is not null && v.HighlightFill is not null)
        {
            v.HighlightFrame.IsVisible = cell.Highlighted;
            v.HighlightFill.IsVisible = cell.Highlighted;
        }

        if (cell.Highlighted)
        {
            labelHighlightBrush ??= new SolidColorBrush(CompositionPortPalette.ColorOf(Palette.TextPrimary));
            cell.Label.Foreground = labelHighlightBrush;
        }
        else if (labelBrush is not null)
        {
            cell.Label.Foreground = labelBrush;
        }
    }

    private void Rebuild()
    {
        ClearFaceplate();

        var device = Device;
        var height = GetHeightForUnits(device?.HeightU ?? 1);
        Height = height;

        if (device is null)
        {
            needsRebuild = false;
            return;
        }

        // Fondo transparente: el chasis entero recibe PointerMoved (hit-testing matemático de puertos).
        Background ??= Palette.Transparent;

        BuildFaceplate(this, device);

        // Orden de pintado: decoración XAML → sprites de puertos → números (por encima del resaltado).
        Children.Add(portHost);
        foreach (var layer in layers)
        {
            Children.Add(layer.Labels);
        }

        needsRebuild = false;
    }

    private void ClearFaceplate()
    {
        CancelPortDrag();
        if (hoverCell is not null)
        {
            var previous = hoverCell;
            hoverCell = null;
            PortHoverEnded?.Invoke(this, CreateArgs(previous));
        }

        ports.Clear();
        cells.Clear();
        layers.Clear();
        themeAppliers.Clear();
        cellsBounds = Rect.Empty;
        portRoot.Children.RemoveAll();
        Children.Clear();
    }

    private PortHitCell? FindCell(Point p)
    {
        if (cells.Count == 0 || !cellsBounds.Contains(p))
        {
            return null;
        }

        foreach (var cell in cells)
        {
            var r = cell.BoundsInChassis;
            if (p.X >= r.X && p.X < r.X + r.Width && p.Y >= r.Y && p.Y < r.Y + r.Height)
            {
                return cell;
            }
        }

        return null;
    }

    private PortHoverEventArgs CreateArgs(PortHitCell cell) => new(cell.PortId, this, cell.BoundsInChassis);

    private void UpdateHover(PortHitCell? cell)
    {
        if (ReferenceEquals(cell, hoverCell))
        {
            return;
        }

        var previous = hoverCell;
        hoverCell = cell;
        if (previous is not null)
        {
            PortHoverEnded?.Invoke(this, CreateArgs(previous));
        }

        if (cell is not null)
        {
            PortHoverStarted?.Invoke(this, CreateArgs(cell));
        }
    }

    private void OnChassisPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        // ORC-221: solo con AllowPortDragWiring y un puerto pulsado hay arrastre; si no, una comparación con nulo.
        if (dragCandidate is not null && HandlePortDragMoved(e))
        {
            return;
        }

        UpdateHover(FindCell(e.GetCurrentPoint(this).Position));
    }

    private void OnChassisPointerLeft(object sender, PointerRoutedEventArgs e) => UpdateHover(null);

    /// <summary>
    /// Ámbito del que se toma el tema: el lienzo padre si lo hay. Un chasis reutilizado (OPT-B3 · ORC-240) no siempre
    /// recibe su propio <c>ActualThemeChanged</c> al cambiar de tema con el rack abierto; su lienzo sí, y lo propaga con
    /// <see cref="SyncThemeWithParent"/>.
    /// </summary>
    private FrameworkElement ThemeScope => VisualTreeHelper.GetParent(this) as FrameworkElement ?? this;

    /// <summary>Aplica el tema efectivo del lienzo padre si difiere del de la paleta actual (no-op si ya coincide).</summary>
    internal void SyncThemeWithParent()
    {
        if (!needsRebuild && !ReferenceEquals(PortBrushPalette.ResolveShared(ThemeScope), palette))
        {
            RefreshTheme();
        }
    }

    private void OnActualThemeChanged(FrameworkElement sender, object args)
    {
        // Al entrar en el árbol también se lanza (Default → tema real): si la paleta ya es la del tema, no hay nada que hacer.
        if (!ReferenceEquals(PortBrushPalette.ResolveShared(ThemeScope), palette))
        {
            RefreshTheme();
        }
    }

    private void RefreshTheme()
    {
        var probe = PerfProbe.Begin("chassis.theme");
        palette = PortBrushPalette.ResolveShared(ThemeScope);

        // Pinceles compartidos: ≈ 13 escrituras de Color actualizan todos los puertos del chasis.
        compositionPalette?.Update(palette);
        if (labelBrush is not null)
        {
            labelBrush.Color = CompositionPortPalette.ColorOf(palette.TextSecondary);
        }

        if (labelHighlightBrush is not null)
        {
            labelHighlightBrush.Color = CompositionPortPalette.ColorOf(palette.TextPrimary);
        }

        foreach (var apply in themeAppliers)
        {
            apply(palette);
        }

        if (cableBrushes.Count > 0)
        {
            var theme = ConnectionBrushFactory.ThemeOf(palette.Theme);
            foreach (var (cable, brush) in cableBrushes)
            {
                var color = ConnectionBrushFactory.Get(cable, theme).Color;
                if (brush.Color != color)
                {
                    brush.Color = color;
                }
            }
        }

        PerfProbe.End("chassis.theme", probe);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        // Ya en su nuevo lienzo: a partir de ahora una descarga normal vuelve a liberar el frontal.
        keepFaceplateWhenUnloaded = false;
        if (needsRebuild)
        {
            // El tema efectivo solo es fiable dentro del árbol: se resuelve de nuevo al cargar.
            RefreshTheme();
            Rebuild();
        }
        else if (palette is not null && palette.Theme != ThemeScope.ActualTheme)
        {
            RefreshTheme();
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        // Al re-parentar, WinUI puede lanzar Loaded antes que Unloaded: no se limpia un chasis vivo. Tampoco uno aparcado
        // para reutilizarlo (OPT-B3 · ORC-240).
        if (IsLoaded || keepFaceplateWhenUnloaded)
        {
            return;
        }

        ClearFaceplate();
        needsRebuild = true;
    }

    /// <summary>Capa de puertos: contenedor de composición (sprites) y lienzo XAML (números) con la misma escala.</summary>
    protected sealed class PortLayer
    {
        internal PortLayer(double left, double top, double scale, ContainerVisual visual, Canvas labels)
        {
            Left = left;
            Top = top;
            Scale = scale;
            Visual = visual;
            VisualChildren = visual.Children;
            Labels = labels;
            LabelChildren = labels.Children;
        }

        /// <summary>X de la capa en el chasis.</summary>
        public double Left { get; }

        /// <summary>Y de la capa en el chasis.</summary>
        public double Top { get; }

        /// <summary>Escala uniforme de la capa.</summary>
        public double Scale { get; }

        internal ContainerVisual Visual { get; }

        internal VisualCollection VisualChildren { get; }

        internal Canvas Labels { get; }

        internal UIElementCollection LabelChildren { get; }
    }

    /// <summary>Geometría de un puerto pasivo de panel de parcheo, relativa a la esquina de su celda.</summary>
    /// <param name="Width">Ancho de la celda (marco de resaltado incluido).</param>
    /// <param name="Height">Alto de la celda.</param>
    /// <param name="Chrome">Borde + relleno del marco, por lado.</param>
    /// <param name="LabelHeight">Alto del número.</param>
    /// <param name="ConnectorLeft">X del conector.</param>
    /// <param name="ConnectorTop">Y del conector.</param>
    /// <param name="ConnectorWidth">Ancho del conector y de la marca.</param>
    /// <param name="ConnectorHeight">Alto del conector.</param>
    /// <param name="MarkTop">Y de la marca ámbar.</param>
    /// <param name="MarkHeight">Alto de la marca ámbar.</param>
    protected readonly record struct PassivePortGeometry(
        double Width,
        double Height,
        double Chrome,
        double LabelHeight,
        double ConnectorLeft,
        double ConnectorTop,
        double ConnectorWidth,
        double ConnectorHeight,
        double MarkTop,
        double MarkHeight);

    /// <summary>Sprites de composición de un puerto (contenedor + piezas que cambian con estado y resaltado).</summary>
    private sealed class PortSpriteVisuals
    {
        public PortSpriteVisuals(
            ContainerVisual root,
            SpriteVisual[] outline,
            SpriteVisual? led,
            SpriteVisual? connector,
            Rect? markRect,
            double width,
            double height)
        {
            Root = root;
            Outline = outline;
            Led = led;
            Connector = connector;
            MarkRect = markRect;
            Width = width;
            Height = height;
        }

        public ContainerVisual Root { get; }

        public SpriteVisual[] Outline { get; }

        public SpriteVisual? Led { get; }

        public SpriteVisual? Connector { get; }

        /// <summary>Rectángulo de la marca ámbar de un puerto pasivo (nulo en puertos activos).</summary>
        public Rect? MarkRect { get; }

        /// <summary>Marca ámbar de un puerto pasivo; se crea la primera vez que el puerto está en Down.</summary>
        public SpriteVisual? Mark { get; set; }

        public double Width { get; }

        public double Height { get; }

        public SpriteVisual? HighlightFrame { get; set; }

        public SpriteVisual? HighlightFill { get; set; }
    }

    /// <summary>Celda de hit-testing de un puerto: identidad, límites en el chasis, sprites y estado.</summary>
    private sealed class PortHitCell
    {
        public PortHitCell(PortDto port, Rect boundsInChassis, PortSpriteVisuals visuals, TextBlock label)
        {
            Port = port;
            BoundsInChassis = boundsInChassis;
            Visuals = visuals;
            Label = label;
            State = port.State;
        }

        public PortId PortId => Port.Id;

        public PortDto Port { get; }

        public Rect BoundsInChassis { get; }

        public PortSpriteVisuals Visuals { get; }

        public TextBlock Label { get; }

        public PortLinkState State { get; set; }

        public bool Highlighted { get; set; }
    }
}
