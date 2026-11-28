using System.ComponentModel;
using System.Globalization;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.App.Controls.Ports;
using RackPulse.App.ViewModels.Library;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using Windows.Foundation;

namespace RackPulse.App.Controls.Library;

/// <summary>
/// Rejilla de chasis del editor de plantillas (ORC-190, D23/L23). Dibuja la cara activa de
/// <see cref="DeviceTemplateEditorViewModel"/> como celdas <c>Row × Column</c> (2 filas por U) y permite
/// arrastrar un puerto a otra celda con captura de puntero, vista previa de la celda destino,
/// ajuste a rejilla y bloqueo de celdas ocupadas. Un clic sin arrastre selecciona el puerto.
/// Sin colores hex: todos los pinceles salen de <see cref="PortBrushPalette"/> (tokens <c>Rp*</c>).
/// </summary>
public sealed class DeviceFaceEditorCanvas : Canvas
{
    /// <summary>Ancho de celda en píxeles.</summary>
    public const double CellWidth = 30;

    /// <summary>Alto de celda en píxeles.</summary>
    public const double CellHeight = 36;

    /// <summary>Margen interior del chasis.</summary>
    public const double Inset = 14;

    /// <summary>Alto de la franja de rótulo sobre la rejilla.</summary>
    public const double CaptionHeight = 22;

    private const double PortGap = 3;
    private const double DragThreshold = 4;

    private readonly Dictionary<EditableTemplatePort, Border> _portVisuals = new();
    private readonly Rectangle _dropPreview;
    private DeviceTemplateEditorViewModel? _viewModel;
    private PortBrushPalette _palette;

    private EditableTemplatePort? _pressedPort;
    private Border? _pressedVisual;
    private Point _pressPoint;
    private Point _grabOffset;
    private bool _isDragging;
    private uint _pointerId;
    private (int Row, int Column)? _dropCell;

    public DeviceFaceEditorCanvas()
    {
        _palette = PortBrushPalette.ForApplication();
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        IsTabStop = true;
        _dropPreview = new Rectangle
        {
            Width = CellWidth - 2,
            Height = CellHeight - 2,
            RadiusX = 4,
            RadiusY = 4,
            StrokeThickness = 2,
            StrokeDashArray = new DoubleCollection { 3, 2 },
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };

        PointerMoved += OnCanvasPointerMoved;
        PointerReleased += OnCanvasPointerReleased;
        PointerCaptureLost += OnCanvasPointerCaptureLost;
        PointerPressed += OnCanvasPointerPressed;
        KeyDown += OnCanvasKeyDown;
        Loaded += (_, _) => RefreshTheme();
        ActualThemeChanged += (_, _) => RefreshTheme();
        Unloaded += (_, _) => Attach(null);
    }

    /// <summary>ViewModel del editor cuya cara activa se dibuja.</summary>
    public DeviceTemplateEditorViewModel? ViewModel
    {
        get => _viewModel;
        set => Attach(value);
    }

    /// <summary>Redibuja la rejilla completa (lo llama el modal al cambiar de cara o altura).</summary>
    public void Rebuild()
    {
        CancelDrag(restore: false);
        Children.Clear();
        _portVisuals.Clear();

        var vm = _viewModel;
        if (vm is null)
        {
            Width = Height = 0;
            return;
        }

        var rows = vm.GridRows;
        var columns = vm.GridColumns;
        var gridWidth = columns * CellWidth;
        var gridHeight = rows * CellHeight;
        Width = gridWidth + (Inset * 2);
        Height = gridHeight + (Inset * 2) + CaptionHeight;

        // Chasis.
        var chassis = new Border
        {
            Width = Width,
            Height = Height,
            Background = _palette.Canvas,
            BorderBrush = _palette.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            IsHitTestVisible = false,
        };
        Children.Add(chassis);

        var caption = new TextBlock
        {
            Text = string.Create(CultureInfo.CurrentCulture,
                $"{(string.IsNullOrWhiteSpace(vm.Vendor) ? "Fabricante" : vm.Vendor)} {(string.IsNullOrWhiteSpace(vm.Model) ? "Modelo" : vm.Model)} · {(vm.IsFrontActive ? "Front" : "Back")} · {vm.HeightU}U"),
            FontFamily = _palette.MonoFont,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = _palette.TextSecondary,
            IsHitTestVisible = false,
        };
        SetLeft(caption, Inset);
        SetTop(caption, Inset - 6);
        Children.Add(caption);

        // Celdas vacías: guía de la rejilla. Separador más marcado entre U.
        for (var row = 0; row < rows; row++)
        {
            for (var column = 0; column < columns; column++)
            {
                var cell = new Rectangle
                {
                    Width = CellWidth - 2,
                    Height = CellHeight - 2,
                    RadiusX = 3,
                    RadiusY = 3,
                    Stroke = _palette.Border,
                    StrokeThickness = 1,
                    Opacity = 0.55,
                    IsHitTestVisible = false,
                };
                var origin = CellOrigin(row, column);
                SetLeft(cell, origin.X + 1);
                SetTop(cell, origin.Y + 1);
                Children.Add(cell);
            }

            if (row > 0 && row % DeviceTemplateEditorViewModel.RowsPerUnit == 0)
            {
                var divider = new Rectangle
                {
                    Width = gridWidth,
                    Height = 1,
                    Fill = _palette.Border,
                    IsHitTestVisible = false,
                };
                SetLeft(divider, Inset);
                SetTop(divider, CellOrigin(row, 0).Y);
                Children.Add(divider);
            }
        }

        _dropPreview.Stroke = _palette.Accent;
        _dropPreview.Visibility = Visibility.Collapsed;
        Children.Add(_dropPreview);

        foreach (var port in vm.ActivePorts.OrderBy(p => p.Number))
        {
            var visual = CreatePortVisual(port, ReferenceEquals(port, vm.SelectedPort));
            var origin = CellOrigin(port.Row, port.Column);
            SetLeft(visual, origin.X + (PortGap / 2));
            SetTop(visual, origin.Y + (PortGap / 2));
            if (port.Row >= rows)
            {
                // Fuera del chasis (se redujo la altura): se pinta en la última fila marcado como error.
                SetTop(visual, CellOrigin(rows - 1, port.Column).Y + (PortGap / 2));
                visual.BorderBrush = _palette.LinkDown;
            }

            Children.Add(visual);
            _portVisuals[port] = visual;
        }
    }

    // ------------------------------------------------------------------ enlace con el ViewModel

    private void Attach(DeviceTemplateEditorViewModel? vm)
    {
        if (ReferenceEquals(vm, _viewModel))
        {
            return;
        }

        if (_viewModel is not null)
        {
            _viewModel.LayoutChanged -= OnLayoutChanged;
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = vm;
        if (vm is not null)
        {
            vm.LayoutChanged += OnLayoutChanged;
            vm.PropertyChanged += OnViewModelPropertyChanged;
        }

        Rebuild();
    }

    private void OnLayoutChanged(object? sender, EventArgs e)
    {
        if (!_isDragging)
        {
            Rebuild();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceTemplateEditorViewModel.Vendor) or nameof(DeviceTemplateEditorViewModel.Model)
            && !_isDragging)
        {
            Rebuild();
        }
    }

    private void RefreshTheme()
    {
        _palette = PortBrushPalette.Resolve(this);
        Rebuild();
    }

    // ------------------------------------------------------------------ geometría

    private static Point CellOrigin(int row, int column)
        => new(Inset + (column * CellWidth), Inset + CaptionHeight + (row * CellHeight));

    private (int Row, int Column) CellFromPoint(Point p)
    {
        var column = (int)Math.Floor((p.X - Inset) / CellWidth);
        var row = (int)Math.Floor((p.Y - Inset - CaptionHeight) / CellHeight);
        return (row, column);
    }

    private bool IsInsideGrid(int row, int column)
        => _viewModel is { } vm && row >= 0 && row < vm.GridRows && column >= 0 && column < vm.GridColumns;

    // ------------------------------------------------------------------ visual de puerto

    private Border CreatePortVisual(EditableTemplatePort port, bool selected)
    {
        var isSfp = port.Medium == PortMedium.SfpPlus;
        var stack = new Grid { IsHitTestVisible = false };
        stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        stack.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        stack.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });

        var number = new TextBlock
        {
            Text = port.Number.ToString(CultureInfo.InvariantCulture),
            FontFamily = _palette.MonoFont,
            FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = _palette.TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        stack.Children.Add(number);

        var medium = new TextBlock
        {
            Text = isSfp ? "SFP+" : "RJ45",
            FontFamily = _palette.MonoFont,
            FontSize = 7,
            Foreground = isSfp ? _palette.Accent : _palette.TextSecondary,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, -2, 0, 0),
        };
        Grid.SetRow(medium, 1);
        stack.Children.Add(medium);

        // Indicador PoE: barra inferior en RpPoeBrush (como D23).
        var poe = new Rectangle
        {
            Height = 2,
            Margin = new Thickness(4, 0, 4, 1),
            RadiusX = 1,
            RadiusY = 1,
            Fill = port.PoE ? _palette.Poe : _palette.Transparent,
        };
        Grid.SetRow(poe, 2);
        stack.Children.Add(poe);

        var visual = new Border
        {
            Width = CellWidth - PortGap,
            Height = CellHeight - PortGap,
            CornerRadius = new CornerRadius(3),
            Background = _palette.Elevated,
            BorderBrush = selected ? _palette.Accent : isSfp ? _palette.Accent : _palette.LinkUp,
            BorderThickness = new Thickness(selected ? 2 : 1),
            Child = stack,
            Tag = port,
        };

        var tip = string.Create(CultureInfo.CurrentCulture,
            $"Puerto {port.Number} · {(isSfp ? "SFP+" : "RJ45")}{(port.PoE ? " · PoE" : string.Empty)}{(string.IsNullOrWhiteSpace(port.Label) ? string.Empty : " · " + port.Label)}");
        ToolTipService.SetToolTip(visual, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(visual, tip);

        visual.PointerPressed += OnPortPointerPressed;
        return visual;
    }

    // ------------------------------------------------------------------ arrastre

    private void OnPortPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (sender is not Border { Tag: EditableTemplatePort port } visual || _viewModel is null || _pressedPort is not null)
        {
            return;
        }

        var point = e.GetCurrentPoint(this);
        if (e.Pointer.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        _pressedPort = port;
        _pressedVisual = visual;
        _pressPoint = point.Position;
        _grabOffset = new Point(point.Position.X - GetLeft(visual), point.Position.Y - GetTop(visual));
        _pointerId = e.Pointer.PointerId;
        _isDragging = false;
        CapturePointer(e.Pointer);
        Focus(FocusState.Pointer);
        e.Handled = true;
    }

    private void OnCanvasPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        // Clic en celda vacía: quita la selección.
        if (!e.Handled && _pressedPort is null && _viewModel is { } vm)
        {
            var (row, column) = CellFromPoint(e.GetCurrentPoint(this).Position);
            if (IsInsideGrid(row, column) && vm.PortAt(row, column) is null)
            {
                vm.Select(null);
            }
        }
    }

    private void OnCanvasPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedPort is null || _pressedVisual is null || e.Pointer.PointerId != _pointerId || _viewModel is not { } vm)
        {
            return;
        }

        var p = e.GetCurrentPoint(this).Position;
        if (!_isDragging)
        {
            if (Math.Abs(p.X - _pressPoint.X) < DragThreshold && Math.Abs(p.Y - _pressPoint.Y) < DragThreshold)
            {
                return;
            }

            _isDragging = true;
            _pressedVisual.Opacity = 0.8;
            Canvas.SetZIndex(_pressedVisual, 100);
        }

        // El bloque sigue al puntero; la celda destino se ajusta a la rejilla.
        SetLeft(_pressedVisual, Math.Clamp(p.X - _grabOffset.X, 0, Math.Max(0, Width - _pressedVisual.Width)));
        SetTop(_pressedVisual, Math.Clamp(p.Y - _grabOffset.Y, 0, Math.Max(0, Height - _pressedVisual.Height)));

        var center = new Point(
            GetLeft(_pressedVisual) + (_pressedVisual.Width / 2),
            GetTop(_pressedVisual) + (_pressedVisual.Height / 2));
        var (row, column) = CellFromPoint(center);
        if (!IsInsideGrid(row, column))
        {
            _dropCell = null;
            _dropPreview.Visibility = Visibility.Collapsed;
        }
        else
        {
            var occupied = vm.IsCellOccupied(row, column, _pressedPort);
            _dropCell = occupied ? null : (row, column);
            var origin = CellOrigin(row, column);
            SetLeft(_dropPreview, origin.X + 1);
            SetTop(_dropPreview, origin.Y + 1);
            _dropPreview.Stroke = occupied ? _palette.LinkDown : _palette.Accent;
            _dropPreview.Visibility = Visibility.Visible;
        }

        e.Handled = true;
    }

    private void OnCanvasPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedPort is null || e.Pointer.PointerId != _pointerId || _viewModel is not { } vm)
        {
            return;
        }

        var port = _pressedPort;
        var wasDragging = _isDragging;
        var target = _dropCell;
        ResetPointerState();
        ReleasePointerCapture(e.Pointer);

        if (!wasDragging)
        {
            vm.Select(port);
        }
        else if (target is { } cell && vm.TryMovePort(port, cell.Row, cell.Column))
        {
            // TryMovePort ya lanzó LayoutChanged, pero durante el arrastre se ignoró: se redibuja aquí.
            Rebuild();
        }
        else
        {
            // Celda ocupada o fuera de la rejilla: el puerto vuelve a su sitio.
            Rebuild();
        }

        e.Handled = true;
    }

    private void OnCanvasPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (_pressedPort is not null && e.Pointer.PointerId == _pointerId)
        {
            CancelDrag(restore: true);
        }
    }

    private void OnCanvasKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Escape && _pressedPort is not null)
        {
            ReleasePointerCaptures();
            CancelDrag(restore: true);
            e.Handled = true;
        }
        else if (e.Key == Windows.System.VirtualKey.Delete && _viewModel?.RemoveSelectedCommand.CanExecute(null) == true)
        {
            _viewModel.RemoveSelectedCommand.Execute(null);
            e.Handled = true;
        }
    }

    private void CancelDrag(bool restore)
    {
        var wasDragging = _isDragging;
        ResetPointerState();
        if (restore && wasDragging)
        {
            Rebuild();
        }
    }

    private void ResetPointerState()
    {
        _pressedPort = null;
        _pressedVisual = null;
        _isDragging = false;
        _dropCell = null;
        _dropPreview.Visibility = Visibility.Collapsed;
    }
}

/// <summary>
/// Miniatura esquemática de chasis para la tabla de la librería (D22): caja de <c>HeightU</c> con
/// los puertos de una cara como bloques diminutos (RJ45 en <c>RpLinkUpBrush</c>, SFP+ en <c>RpAccentBrush</c>,
/// PoE marcado con <c>RpPoeBrush</c>). Si la cara frontal no tiene puertos dibuja la trasera.
/// </summary>
public sealed class DeviceFaceThumbnail : Canvas
{
    /// <summary>Plantilla a dibujar.</summary>
    public static readonly DependencyProperty TemplateProperty = DependencyProperty.Register(
        nameof(Template), typeof(object), typeof(DeviceFaceThumbnail),
        new PropertyMetadata(null, (d, _) => ((DeviceFaceThumbnail)d).Redraw()));

    private const double ThumbWidth = 132;
    private const double UnitHeight = 11;

    public DeviceFaceThumbnail()
    {
        IsHitTestVisible = false;
        Width = ThumbWidth;
        Height = UnitHeight + 4;
        Loaded += (_, _) => Redraw();
        ActualThemeChanged += (_, _) => Redraw();
    }

    public DeviceTemplateDto? Template
    {
        get => (DeviceTemplateDto?)GetValue(TemplateProperty);
        set => SetValue(TemplateProperty, value);
    }

    private void Redraw()
    {
        Children.Clear();
        if (Template is not { } template)
        {
            return;
        }

        var palette = PortBrushPalette.Resolve(this);
        var heightU = Math.Clamp(template.HeightU, 1, 4);
        Height = (heightU * UnitHeight) + 4;

        var box = new Border
        {
            Width = ThumbWidth,
            Height = Height,
            Background = palette.Elevated,
            BorderBrush = palette.Border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(2),
        };
        Children.Add(box);

        var face = template.Ports.Any(p => p.Face == RackFace.Front) ? RackFace.Front : RackFace.Back;
        var ports = template.Ports.Where(p => p.Face == face).ToList();
        if (ports.Count == 0)
        {
            // Accesorio sin puertos: dos guías horizontales.
            for (var u = 0; u < heightU; u++)
            {
                var line = new Rectangle { Width = ThumbWidth - 16, Height = 1, Fill = palette.Border };
                SetLeft(line, 8);
                SetTop(line, 2 + (u * UnitHeight) + (UnitHeight / 2));
                Children.Add(line);
            }

            return;
        }

        var columns = ports.Max(p => p.Column) + 1;
        var rows = Math.Max(ports.Max(p => p.Row) + 1, heightU * DeviceTemplateEditorViewModel.RowsPerUnit);
        var innerWidth = ThumbWidth - 10;
        var innerHeight = Height - 6;
        var cellW = Math.Min(innerWidth / columns, 6);
        var cellH = Math.Min(innerHeight / rows, 5.5);
        var startX = 5 + ((innerWidth - (cellW * columns)) / 2);
        var startY = 3 + ((innerHeight - (cellH * rows)) / 2);

        foreach (var port in ports)
        {
            var rect = new Rectangle
            {
                Width = Math.Max(1, cellW - 1),
                Height = Math.Max(1, cellH - 1),
                Fill = port.Medium == PortMedium.SfpPlus ? palette.Accent : port.PoE ? palette.Poe : palette.LinkUp,
            };
            SetLeft(rect, startX + (port.Column * cellW));
            SetTop(rect, startY + (port.Row * cellH));
            Children.Add(rect);
        }

        // Marca de cara: «F» o «B».
        var mark = new TextBlock
        {
            Text = face == RackFace.Front ? "F" : "B",
            FontFamily = palette.MonoFont,
            FontSize = 7,
            Foreground = palette.TextSecondary,
        };
        SetLeft(mark, 1.5);
        SetTop(mark, -1);
        Children.Add(mark);
    }
}
