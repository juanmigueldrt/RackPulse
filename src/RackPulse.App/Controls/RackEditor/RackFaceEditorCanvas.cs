using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Chassis;
using RackPulse.App.Controls.Ports;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;

namespace RackPulse.App.Controls.RackEditor;

/// <summary>Clic en un hueco U del editor.</summary>
public sealed class USlotActivatedEventArgs : EventArgs
{
    public USlotActivatedEventArgs(int unit, bool isValid)
    {
        Unit = unit;
        IsValid = isValid;
    }

    /// <summary>U pulsada (será la U más baja del equipo colocado).</summary>
    public int Unit { get; }

    /// <summary>Verdadero si la colocación previsualizada cabe sin colisión.</summary>
    public bool IsValid { get; }
}

/// <summary>Cable soltado de un puerto a otro en el editor (P2 · ORC-221).</summary>
public sealed class PortWireDroppedEventArgs : EventArgs
{
    public PortWireDroppedEventArgs(PortId sourcePortId, PortId targetPortId)
    {
        SourcePortId = sourcePortId;
        TargetPortId = targetPortId;
    }

    /// <summary>Puerto donde empezó el arrastre.</summary>
    public PortId SourcePortId { get; }

    /// <summary>Puerto donde se soltó (distinto del origen; puede ser de otro equipo del bastidor).</summary>
    public PortId TargetPortId { get; }
}

/// <summary>
/// Lienzo del editor de rack por caras (D04 Frontal / D05 Trasera). Regla de U a la izquierda, un
/// <see cref="USlotDropTarget"/> por U, equipos montados (frontal con <see cref="ChassisFactory"/>; trasera con
/// fuentes PSU A/B, ventilación, consola y regletas IDC, más tiras PDU-A / PDU-B), selección con borde de acento y
/// previsualización de colocación en verde (<c>RpLinkUpBrush</c>) o rojo (<c>RpLinkDownBrush</c>).
/// </summary>
/// <remarks>
/// Interacción sin arrastre para mover: clic en un equipo lo selecciona; clic en un hueco lo mueve allí (la U
/// pulsada es su U más baja). Las plantillas se montan con clic en hueco o soltándolas desde la paleta.
/// ORC-221: con <see cref="AllowPortWiring"/>, arrastrar desde un puerto del frontal dibuja una línea guía (no
/// hit-testable) hasta el puntero, resalta origen y destino y, al soltar sobre otro puerto, lanza
/// <see cref="PortWireDropped"/>. Pulsar fuera de un puerto no cambia nada (selección / plantillas como siempre).
/// </remarks>
public sealed partial class RackFaceEditorCanvas : Canvas
{
    /// <summary>Ancho de la regla de U.</summary>
    public const double RulerWidth = 36;

    /// <summary>Ancho de cada carril de montaje.</summary>
    public const double RailWidth = 12;

    /// <summary>Ancho de cada tira PDU (solo en la cara trasera).</summary>
    public const double PduWidth = 22;

    /// <summary>Margen superior e inferior.</summary>
    public const double FramePadding = 8;

    private const double FooterHeight = 22;

    private readonly List<USlotDropTarget> _slots = new();
    private readonly Dictionary<DeviceId, FrameworkElement> _deviceElements = new();
    private readonly Rectangle _selection = new()
    {
        StrokeThickness = 2,
        RadiusX = 3,
        RadiusY = 3,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private readonly Rectangle _preview = new()
    {
        StrokeThickness = 2,
        StrokeDashArray = new DoubleCollection { 4, 2 },
        RadiusX = 3,
        RadiusY = 3,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private readonly TextBlock _previewLabel = new() { FontSize = 11, IsHitTestVisible = false, Visibility = Visibility.Collapsed };

    // ORC-221: línea guía del cable en curso y su extremo; por encima de todo y sin hit-testing.
    private readonly Line _wireGuide = new()
    {
        StrokeThickness = 2,
        StrokeDashArray = new DoubleCollection { 3, 2 },
        StrokeStartLineCap = PenLineCap.Round,
        StrokeEndLineCap = PenLineCap.Round,
        IsHitTestVisible = false,
        Visibility = Visibility.Collapsed,
    };

    private readonly Ellipse _wireTip = new() { Width = 10, Height = 10, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly List<ChassisBase> _chassis = new();
    private bool _allowPortWiring;
    private ChassisBase? _wireSourceChassis;
    private PortId? _wireSourcePort;
    private ChassisBase? _wireTargetChassis;
    private PortId? _wireTargetPort;
    private UIElement? _wireKeyRoot;
    private long _suppressTapUntil;

    private PortBrushPalette? _palette;
    private RackFaceDto? _face;
    private DeviceId? _selectedDeviceId;
    private int _pendingTemplateHeightU;
    private int? _previewUnit;

    public RackFaceEditorCanvas()
    {
        UseLayoutRounding = true;
        Tapped += OnTapped;
        PointerMoved += OnPointerMoved;
        PointerExited += (_, _) => ClearPreview();
        ActualThemeChanged += (_, _) =>
        {
            _palette = null;
            Rebuild();
        };
    }

    /// <summary>Se lanza al seleccionar (o deseleccionar, nulo) un equipo.</summary>
    public event EventHandler<DeviceId?>? DeviceSelected;

    /// <summary>Se lanza al pulsar un hueco U con algo que colocar (equipo seleccionado o plantilla pendiente).</summary>
    public event EventHandler<USlotActivatedEventArgs>? SlotActivated;

    /// <summary>Se lanza al soltar una plantilla de la paleta sobre un hueco.</summary>
    public event EventHandler<(int Unit, DeviceTemplateId TemplateId)>? TemplateDropped;

    /// <summary>Se lanza al soltar un cable sobre otro puerto (ORC-221).</summary>
    public event EventHandler<PortWireDroppedEventArgs>? PortWireDropped;

    /// <summary>Se lanza al cancelar un arrastre de cable (Escape o soltar fuera de un puerto válido).</summary>
    public event EventHandler? PortWireCanceled;

    /// <summary>Cara mostrada, o nula.</summary>
    public RackFaceDto? Face => _face;

    /// <summary>
    /// Habilita el cableado arrastrando de puerto a puerto en los chasis del frontal (ORC-221). El permiso se comprueba
    /// al soltar (con aviso claro si falta); sin esta propiedad los chasis no añaden ninguna interacción.
    /// </summary>
    public bool AllowPortWiring
    {
        get => _allowPortWiring;
        set
        {
            if (_allowPortWiring == value)
            {
                return;
            }

            _allowPortWiring = value;
            foreach (var chassis in _chassis)
            {
                chassis.AllowPortDragWiring = value;
            }
        }
    }

    /// <summary>Verdadero mientras se arrastra un cable.</summary>
    public bool IsPortWiring => _wireSourceChassis is not null;

    /// <summary>Cancela el arrastre de cable en curso. Verdadero si había uno.</summary>
    /// <returns>Verdadero si se canceló.</returns>
    public bool CancelPortWire() => _wireSourceChassis?.CancelPortDrag() == true;

    /// <summary>Equipo seleccionado, o nulo.</summary>
    public DeviceId? SelectedDeviceId
    {
        get => _selectedDeviceId;
        set
        {
            if (_selectedDeviceId == value)
            {
                return;
            }

            _selectedDeviceId = value;
            UpdateSelection();
            RefreshPreview();
        }
    }

    /// <summary>Altura en U de la plantilla pendiente de montar (0 = ninguna).</summary>
    public int PendingTemplateHeightU
    {
        get => _pendingTemplateHeightU;
        set
        {
            _pendingTemplateHeightU = Math.Max(0, value);
            RefreshPreview();
        }
    }

    /// <summary>Altura en U de lo que se está colocando: el equipo seleccionado o la plantilla pendiente.</summary>
    public int PlacementHeightU => SelectedDevice?.HeightU ?? _pendingTemplateHeightU;

    /// <summary>Equipo seleccionado, o nulo.</summary>
    public RackDeviceDto? SelectedDevice =>
        _selectedDeviceId is DeviceId id ? _face?.Devices.FirstOrDefault(d => d.Id == id) : null;

    /// <summary>Ancho total del lienzo para una cara.</summary>
    public static double GetTotalWidth(RackFace face)
    {
        var pdu = face == RackFace.Back ? PduWidth : 0;
        return RulerWidth + (2 * pdu) + (2 * RailWidth) + ChassisBase.ChassisWidth;
    }

    /// <summary>Carga una cara del rack y la dibuja.</summary>
    public void Load(RackFaceDto face)
    {
        ArgumentNullException.ThrowIfNull(face);
        _face = face;
        if (_selectedDeviceId is DeviceId id && !face.Devices.Any(d => d.Id == id))
        {
            _selectedDeviceId = null;
        }

        Rebuild();
    }

    /// <summary>
    /// Verdadero si el rango [<paramref name="bottomU"/>, <paramref name="bottomU"/> + <paramref name="heightU"/> − 1]
    /// cabe en el rack y no choca con ningún equipo (salvo <paramref name="ignore"/>).
    /// </summary>
    public bool IsRangeFree(int bottomU, int heightU, DeviceId? ignore = null)
    {
        if (_face is null || heightU < 1 || bottomU < 1 || bottomU + heightU - 1 > _face.HeightU)
        {
            return false;
        }

        var top = bottomU + heightU - 1;
        foreach (var device in _face.Devices)
        {
            if (ignore is DeviceId skip && device.Id == skip)
            {
                continue;
            }

            var deviceTop = device.PositionU + Math.Max(1, device.HeightU) - 1;
            if (bottomU <= deviceTop && device.PositionU <= top)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Muestra la previsualización con la U más baja en <paramref name="unit"/>.</summary>
    public void ShowPreview(int unit)
    {
        _previewUnit = unit;
        RefreshPreview();
    }

    /// <summary>Quita la previsualización.</summary>
    public void ClearPreview()
    {
        _previewUnit = null;
        RefreshPreview();
    }

    // ===================================================================== Geometría

    private double PduSpace => _face?.Face == RackFace.Back ? PduWidth : 0;

    private double DeviceLeft => RulerWidth + PduSpace + RailWidth;

    /// <summary>Borde superior de la U <paramref name="unit"/>.</summary>
    private double TopOfUnit(int unit) => FramePadding + ((_face!.HeightU - unit) * ChassisBase.RackUnitHeight);

    private int? UnitAt(double y)
    {
        if (_face is null)
        {
            return null;
        }

        var index = (int)Math.Floor((y - FramePadding) / ChassisBase.RackUnitHeight);
        if (index < 0 || index >= _face.HeightU)
        {
            return null;
        }

        return _face.HeightU - index;
    }

    // ===================================================================== Pintado

    private PortBrushPalette Palette => _palette ??= PortBrushPalette.Resolve(this);

    private void Rebuild()
    {
        foreach (var slot in _slots)
        {
            slot.TemplateDragOver -= Slot_TemplateDragOver;
            slot.TemplateDragLeave -= Slot_TemplateDragLeave;
            slot.TemplateDropped -= Slot_TemplateDropped;
        }

        CancelPortWire();
        EndWireVisuals();
        foreach (var chassis in _chassis)
        {
            chassis.PortDragStarted -= Chassis_PortDragStarted;
            chassis.PortDragMoved -= Chassis_PortDragMoved;
            chassis.PortDropped -= Chassis_PortDropped;
            chassis.PortDragCanceled -= Chassis_PortDragCanceled;
            chassis.AllowPortDragWiring = false;
        }

        Children.Clear();
        _slots.Clear();
        _deviceElements.Clear();
        _chassis.Clear();

        if (_face is null)
        {
            Width = 0;
            Height = 0;
            return;
        }

        var palette = Palette;
        var heightU = Math.Max(1, _face.HeightU);
        var rackHeight = heightU * ChassisBase.RackUnitHeight;
        var back = _face.Face == RackFace.Back;
        Width = GetTotalWidth(_face.Face);
        Height = rackHeight + (2 * FramePadding) + (back ? FooterHeight : 0);

        // Interior del rack y carriles de montaje.
        var interior = new Rectangle { Width = ChassisBase.ChassisWidth + (2 * RailWidth), Height = rackHeight, Fill = palette.Canvas };
        SetLeft(interior, RulerWidth + PduSpace);
        SetTop(interior, FramePadding);
        Children.Add(interior);

        foreach (var railLeft in new[] { RulerWidth + PduSpace, DeviceLeft + ChassisBase.ChassisWidth })
        {
            var rail = new Rectangle { Width = RailWidth, Height = rackHeight, Fill = palette.Elevated, Stroke = palette.Border, StrokeThickness = 1 };
            SetLeft(rail, railLeft);
            SetTop(rail, FramePadding);
            Children.Add(rail);
        }

        if (back)
        {
            AddPduStrip("PDU-A", RulerWidth, rackHeight, palette);
            AddPduStrip("PDU-B", DeviceLeft + ChassisBase.ChassisWidth + RailWidth, rackHeight, palette);
        }

        // Regla y huecos U.
        for (var u = heightU; u >= 1; u--)
        {
            var top = TopOfUnit(u);
            var number = new TextBlock
            {
                Text = u.ToString(CultureInfo.InvariantCulture),
                FontFamily = palette.MonoFont,
                FontSize = 10,
                Foreground = palette.TextSecondary,
                Width = RulerWidth - 8,
                TextAlignment = TextAlignment.Right,
                IsHitTestVisible = false,
            };
            SetLeft(number, 0);
            SetTop(number, top + 15);
            Children.Add(number);

            var slot = new USlotDropTarget(u) { Width = ChassisBase.ChassisWidth, Height = ChassisBase.RackUnitHeight };
            slot.TemplateDragOver += Slot_TemplateDragOver;
            slot.TemplateDragLeave += Slot_TemplateDragLeave;
            slot.TemplateDropped += Slot_TemplateDropped;
            SetLeft(slot, DeviceLeft);
            SetTop(slot, top);
            Children.Add(slot);
            _slots.Add(slot);
        }

        // Equipos.
        foreach (var device in _face.Devices)
        {
            var units = Math.Max(1, device.HeightU);
            var deviceTopU = device.PositionU + units - 1;
            if (device.PositionU < 1 || deviceTopU > heightU)
            {
                System.Diagnostics.Debug.WriteLine($"RackFaceEditorCanvas: '{device.Name}' (U{device.PositionU}, {units}U) no cabe; se omite.");
                continue;
            }

            FrameworkElement element = back
                ? BuildBackPanel(device, palette)
                : CreateChassis(device);
            element.Height = ChassisBase.GetHeightForUnits(units);
            element.Width = ChassisBase.ChassisWidth;
            SetLeft(element, DeviceLeft);
            SetTop(element, TopOfUnit(deviceTopU));
            Children.Add(element);
            _deviceElements[device.Id] = element;
        }

        _selection.Stroke = palette.Accent;
        _previewLabel.FontFamily = palette.MonoFont;
        Children.Add(_selection);
        Children.Add(_preview);
        Children.Add(_previewLabel);
        _wireGuide.Stroke = palette.Accent;
        _wireTip.Fill = palette.Accent;
        Children.Add(_wireGuide);
        Children.Add(_wireTip);
        UpdateSelection();
        RefreshPreview();
    }

    private ChassisBase CreateChassis(RackDeviceDto device)
    {
        var chassis = ChassisFactory.Create(device);
        chassis.AllowPortDragWiring = _allowPortWiring;
        chassis.PortDragStarted += Chassis_PortDragStarted;
        chassis.PortDragMoved += Chassis_PortDragMoved;
        chassis.PortDropped += Chassis_PortDropped;
        chassis.PortDragCanceled += Chassis_PortDragCanceled;
        _chassis.Add(chassis);
        return chassis;
    }

    private void AddPduStrip(string label, double left, double rackHeight, PortBrushPalette palette)
    {
        var strip = new Rectangle
        {
            Width = PduWidth - 6,
            Height = rackHeight,
            RadiusX = 3,
            RadiusY = 3,
            Fill = palette.Elevated,
            Stroke = palette.Border,
            StrokeThickness = 1,
            IsHitTestVisible = false,
        };
        SetLeft(strip, left + 3);
        SetTop(strip, FramePadding);
        Children.Add(strip);

        // Tomas C13: una por U.
        for (var y = FramePadding + 16; y < FramePadding + rackHeight - 8; y += ChassisBase.RackUnitHeight)
        {
            var socket = new Rectangle { Width = 8, Height = 8, Fill = palette.Socket, Stroke = palette.PortFree, StrokeThickness = 1, IsHitTestVisible = false };
            SetLeft(socket, left + 7);
            SetTop(socket, y);
            Children.Add(socket);
        }

        var text = new TextBlock
        {
            Text = label,
            FontFamily = palette.MonoFont,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = palette.TextSecondary,
            IsHitTestVisible = false,
        };
        SetLeft(text, left - 4);
        SetTop(text, FramePadding + rackHeight + 4);
        Children.Add(text);
    }

    /// <summary>
    /// Cara trasera de un equipo: estética distinta del frontal. Paneles → regleta IDC 110 (punch-down) con el
    /// estado de cada par; resto → PSU 1 · A / PSU 2 · B, ventiladores, CONSOLE · MGMT y puertos traseros.
    /// </summary>
    private FrameworkElement BuildBackPanel(RackDeviceDto device, PortBrushPalette palette)
    {
        var width = ChassisBase.ChassisWidth;
        var height = ChassisBase.GetHeightForUnits(device.HeightU);
        var midY = height / 2;
        var panel = new Canvas { Width = width, Height = height, Background = palette.Transparent };

        panel.Children.Add(new Rectangle
        {
            Width = width,
            Height = height,
            RadiusX = 3,
            RadiusY = 3,
            Fill = palette.Surface,
            Stroke = palette.Border,
            StrokeThickness = 1,
        });

        if (device.Kind == DeviceKind.PatchPanel)
        {
            AddText(panel, $"Regleta IDC 110 · cableado horizontal → {device.Ports.Count} pares", 16, midY - 8, palette.TextSecondary, palette.UiFont, 11);

            var ports = device.Ports.OrderBy(p => p.Number).Take(48).ToArray();
            var barHeight = Math.Max(12, height - 20);
            var x = 360.0;
            foreach (var port in ports)
            {
                var bar = new Rectangle
                {
                    Width = 5,
                    Height = barHeight,
                    RadiusX = 1,
                    RadiusY = 1,
                    Fill = port.State switch
                    {
                        PortLinkState.Up => palette.LinkUp,
                        PortLinkState.Planned => palette.Attention,
                        PortLinkState.Faulty => palette.LinkDown,
                        _ => palette.Accent,
                    },
                    Opacity = port.State is PortLinkState.Up or PortLinkState.Planned or PortLinkState.Faulty ? 1 : 0.45,
                };
                Canvas.SetLeft(bar, x);
                Canvas.SetTop(bar, (height - barHeight) / 2);
                panel.Children.Add(bar);
                x += 8;
            }

            // Bandeja de salida del cableado horizontal.
            var tray = new Rectangle { Width = 4, Height = Math.Max(12, height - 12), Fill = palette.Poe, RadiusX = 1, RadiusY = 1 };
            Canvas.SetLeft(tray, width - 20);
            Canvas.SetTop(tray, 6);
            panel.Children.Add(tray);
        }
        else
        {
            var psuY = midY - 11;
            AddPsu(panel, "PSU 1 · A", 16, psuY, palette);
            AddPsu(panel, "PSU 2 · B", 112, psuY, palette);

            // Latiguillos de alimentación (RpPoeBrush): PSU 1 → PDU-A, PSU 2 → PDU-B.
            AddPowerLine(panel, -(RailWidth + (PduWidth / 2)), 16, midY, palette);
            AddPowerLine(panel, 112 + 86, width + RailWidth + (PduWidth / 2), height - 5, palette);
            var drop = new Rectangle { Width = 1.5, Height = Math.Max(0, height - 5 - (psuY + 22)), Fill = palette.Poe };
            Canvas.SetLeft(drop, 112 + 43);
            Canvas.SetTop(drop, psuY + 22);
            panel.Children.Add(drop);

            for (var i = 0; i < 4; i++)
            {
                var fan = new Ellipse { Width = 22, Height = 22, Stroke = palette.TextSecondary, StrokeThickness = 1.2 };
                Canvas.SetLeft(fan, 230 + (i * 28));
                Canvas.SetTop(fan, midY - 11);
                panel.Children.Add(fan);
            }

            var console = new Rectangle { Width = 18, Height = 10, Stroke = palette.TextSecondary, StrokeThickness = 1 };
            Canvas.SetLeft(console, 360);
            Canvas.SetTop(console, midY - 5);
            panel.Children.Add(console);
            AddText(panel, "CONSOLE · MGMT", 384, midY - 7, palette.TextSecondary, palette.MonoFont, 9);

            var x = 490.0;
            foreach (var port in device.Ports.OrderBy(p => p.Number).Take(20))
            {
                var square = new Rectangle
                {
                    Width = 12,
                    Height = 10,
                    Fill = palette.Socket,
                    Stroke = port.State switch
                    {
                        PortLinkState.Up => palette.LinkUp,
                        PortLinkState.Down => palette.Poe,
                        PortLinkState.Planned => palette.Attention,
                        PortLinkState.Faulty => palette.LinkDown,
                        _ => palette.PortFree,
                    },
                    StrokeThickness = 1.5,
                };
                Canvas.SetLeft(square, x);
                Canvas.SetTop(square, midY - 5);
                panel.Children.Add(square);
                x += 16;
            }
        }

        AddText(panel, device.Name, width - 190, midY - 8, palette.TextPrimary, palette.MonoFont, 11, FontWeights.SemiBold);
        return panel;
    }

    private static void AddPsu(Canvas panel, string text, double left, double top, PortBrushPalette palette)
    {
        var box = new Border
        {
            Width = 86,
            Height = 22,
            BorderBrush = palette.Border,
            BorderThickness = new Thickness(1),
            Background = palette.Socket,
            CornerRadius = new CornerRadius(2),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = palette.MonoFont,
                FontSize = 9,
                Foreground = palette.LinkUp,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 0, 0, 0),
            },
        };
        Canvas.SetLeft(box, left);
        Canvas.SetTop(box, top);
        panel.Children.Add(box);
    }

    private static void AddPowerLine(Canvas panel, double x1, double x2, double y, PortBrushPalette palette)
    {
        var line = new Rectangle { Width = Math.Abs(x2 - x1), Height = 1.5, Fill = palette.Poe, IsHitTestVisible = false };
        Canvas.SetLeft(line, Math.Min(x1, x2));
        Canvas.SetTop(line, y - 0.75);
        panel.Children.Add(line);
    }

    private static void AddText(Canvas panel, string text, double left, double top, Brush foreground, FontFamily font, double size, Windows.UI.Text.FontWeight? weight = null)
    {
        var block = new TextBlock
        {
            Text = text,
            FontFamily = font,
            FontSize = size,
            Foreground = foreground,
            IsHitTestVisible = false,
        };
        if (weight is { } w)
        {
            block.FontWeight = w;
        }

        Canvas.SetLeft(block, left);
        Canvas.SetTop(block, top);
        panel.Children.Add(block);
    }

    private void UpdateSelection()
    {
        if (_face is null || SelectedDevice is not RackDeviceDto device || !_deviceElements.ContainsKey(device.Id))
        {
            _selection.Visibility = Visibility.Collapsed;
            return;
        }

        var units = Math.Max(1, device.HeightU);
        _selection.Width = ChassisBase.ChassisWidth + 4;
        _selection.Height = ChassisBase.GetHeightForUnits(units) + 4;
        SetLeft(_selection, DeviceLeft - 2);
        SetTop(_selection, TopOfUnit(device.PositionU + units - 1) - 2);
        _selection.Visibility = Visibility.Visible;
    }

    private void RefreshPreview()
    {
        foreach (var slot in _slots)
        {
            slot.State = USlotState.Free;
        }

        var height = PlacementHeightU;
        if (_face is null || _previewUnit is not int unit || height < 1)
        {
            _preview.Visibility = Visibility.Collapsed;
            _previewLabel.Visibility = Visibility.Collapsed;
            return;
        }

        var palette = Palette;
        var valid = IsRangeFree(unit, height, _selectedDeviceId);
        var state = valid ? USlotState.PreviewValid : USlotState.PreviewInvalid;
        var top = Math.Min(_face.HeightU, unit + height - 1);
        foreach (var slot in _slots)
        {
            if (slot.Unit >= unit && slot.Unit <= top)
            {
                slot.State = state;
            }
        }

        var brush = valid ? palette.LinkUp : palette.LinkDown;
        _preview.Stroke = brush;
        _preview.Width = ChassisBase.ChassisWidth;
        _preview.Height = Math.Max(1, top - unit + 1) * ChassisBase.RackUnitHeight;
        SetLeft(_preview, DeviceLeft);
        SetTop(_preview, TopOfUnit(top));
        _preview.Visibility = Visibility.Visible;

        _previewLabel.Text = valid
            ? string.Create(CultureInfo.CurrentCulture, $"U{unit} · {height}U libre")
            : string.Create(CultureInfo.CurrentCulture, $"U{unit} · colisión");
        _previewLabel.Foreground = brush;
        SetLeft(_previewLabel, DeviceLeft + ChassisBase.ChassisWidth - 120);
        SetTop(_previewLabel, TopOfUnit(top) - 16);
        _previewLabel.Visibility = Visibility.Visible;
    }

    // ===================================================================== Entrada

    private void OnPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (PlacementHeightU < 1 || _wireSourceChassis is not null)
        {
            return;
        }

        var unit = UnitAt(e.GetCurrentPoint(this).Position.Y);
        if (unit != _previewUnit)
        {
            _previewUnit = unit;
            RefreshPreview();
        }
    }

    private void OnTapped(object sender, TappedRoutedEventArgs e)
    {
        if (_face is null)
        {
            return;
        }

        // Un arrastre de cable recién terminado no es un clic (ni selección ni colocación).
        if (_wireSourceChassis is not null || Environment.TickCount64 < _suppressTapUntil)
        {
            e.Handled = true;
            return;
        }

        var deviceId = FindDevice(e.OriginalSource as DependencyObject);
        if (deviceId is DeviceId id)
        {
            var next = _selectedDeviceId == id ? (DeviceId?)null : id;
            SelectedDeviceId = next;
            DeviceSelected?.Invoke(this, next);
            e.Handled = true;
            return;
        }

        var unit = UnitAt(e.GetPosition(this).Y);
        if (unit is not int u)
        {
            return;
        }

        var height = PlacementHeightU;
        if (height < 1)
        {
            return;
        }

        SlotActivated?.Invoke(this, new USlotActivatedEventArgs(u, IsRangeFree(u, height, _selectedDeviceId)));
        e.Handled = true;
    }

    private DeviceId? FindDevice(DependencyObject? source)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, this))
        {
            if (current is FrameworkElement element)
            {
                foreach (var (id, candidate) in _deviceElements)
                {
                    if (ReferenceEquals(candidate, element))
                    {
                        return id;
                    }
                }
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void Slot_TemplateDragOver(object? sender, int unit)
    {
        if (_previewUnit != unit)
        {
            ShowPreview(unit);
        }
    }

    private void Slot_TemplateDragLeave(object? sender, int unit)
    {
        if (_previewUnit == unit)
        {
            ClearPreview();
        }
    }

    private void Slot_TemplateDropped(object? sender, (int Unit, DeviceTemplateId TemplateId) e)
    {
        ClearPreview();
        TemplateDropped?.Invoke(this, e);
    }

    // ===================================================================== Cableado por arrastre (ORC-221)

    private void Chassis_PortDragStarted(object? sender, PortDragEventArgs e)
    {
        EndWireVisuals();
        ClearPreview();
        _wireSourceChassis = e.Source;
        _wireSourcePort = e.SourcePortId;
        e.Source.SetPortHighlight(e.SourcePortId, true);

        // Escape cancela aunque el foco no esté en la página (el lienzo no es enfocable).
        if (XamlRoot?.Content is UIElement root)
        {
            _wireKeyRoot = root;
            root.PreviewKeyDown += WireRoot_PreviewKeyDown;
        }

        var bounds = e.SourceBounds;
        var start = SafeTransform(e.Source, new Point(bounds.X + (bounds.Width / 2), bounds.Y + (bounds.Height / 2)));
        _wireGuide.X1 = start.X;
        _wireGuide.Y1 = start.Y;
        MoveWireEnd(e.GetPosition(this), valid: false);
        _wireGuide.Visibility = Visibility.Visible;
        _wireTip.Visibility = Visibility.Visible;
    }

    private void Chassis_PortDragMoved(object? sender, PortDragEventArgs e)
    {
        if (_wireSourceChassis is null)
        {
            return;
        }

        var target = e.HasValidTarget ? e.TargetPortId : null;
        var targetChassis = target is null ? null : e.TargetChassis;
        if (_wireTargetPort != target || !ReferenceEquals(_wireTargetChassis, targetChassis))
        {
            ClearTargetHighlight();
            _wireTargetChassis = targetChassis;
            _wireTargetPort = target;
            if (targetChassis is not null && target is PortId t)
            {
                targetChassis.SetPortHighlight(t, true);
            }
        }

        MoveWireEnd(e.GetPosition(this), target is not null);
    }

    private void Chassis_PortDropped(object? sender, PortDragEventArgs e)
    {
        EndWireVisuals();
        if (e.TargetPortId is PortId target && target != e.SourcePortId)
        {
            PortWireDropped?.Invoke(this, new PortWireDroppedEventArgs(e.SourcePortId, target));
        }
    }

    private void Chassis_PortDragCanceled(object? sender, PortDragEventArgs e)
    {
        var hadWire = _wireSourceChassis is not null;
        EndWireVisuals();
        if (hadWire)
        {
            PortWireCanceled?.Invoke(this, EventArgs.Empty);
        }
    }

    private void WireRoot_PreviewKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && CancelPortWire())
        {
            e.Handled = true;
        }
    }

    private void MoveWireEnd(Point end, bool valid)
    {
        var palette = Palette;
        var brush = valid ? palette.LinkUp : palette.Accent;
        _wireGuide.X2 = end.X;
        _wireGuide.Y2 = end.Y;
        if (!ReferenceEquals(_wireGuide.Stroke, brush))
        {
            _wireGuide.Stroke = brush;
            _wireTip.Fill = brush;
        }

        SetLeft(_wireTip, end.X - (_wireTip.Width / 2));
        SetTop(_wireTip, end.Y - (_wireTip.Height / 2));
    }

    private void ClearTargetHighlight()
    {
        if (_wireTargetChassis is not null && _wireTargetPort is PortId target
            && !(ReferenceEquals(_wireTargetChassis, _wireSourceChassis) && _wireSourcePort == target))
        {
            _wireTargetChassis.SetPortHighlight(target, false);
        }

        _wireTargetChassis = null;
        _wireTargetPort = null;
    }

    private void EndWireVisuals()
    {
        var hadWire = _wireSourceChassis is not null;
        ClearTargetHighlight();
        if (_wireSourceChassis is not null && _wireSourcePort is PortId source)
        {
            _wireSourceChassis.SetPortHighlight(source, false);
        }

        if (_wireKeyRoot is not null)
        {
            _wireKeyRoot.PreviewKeyDown -= WireRoot_PreviewKeyDown;
            _wireKeyRoot = null;
        }

        _wireSourceChassis = null;
        _wireSourcePort = null;
        _wireGuide.Visibility = Visibility.Collapsed;
        _wireTip.Visibility = Visibility.Collapsed;
        if (hadWire)
        {
            _suppressTapUntil = Environment.TickCount64 + 400;
        }
    }

    private Point SafeTransform(UIElement from, Point point)
    {
        try
        {
            return from.TransformToVisual(this).TransformPoint(point);
        }
        catch (ArgumentException)
        {
            return point;
        }
    }
}
