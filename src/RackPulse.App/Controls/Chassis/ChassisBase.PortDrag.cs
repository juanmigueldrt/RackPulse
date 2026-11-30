using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using RackPulse.Contracts;
using Windows.Foundation;

namespace RackPulse.App.Controls.Chassis;

/// <summary>
/// P2 · ORC-221: cableado arrastrando de puerto a puerto. Desactivado por defecto (<see cref="AllowPortDragWiring"/> =
/// falso): sin suscripciones extra ni cambios de interacción en <c>RackDetailPage</c>; el hover solo paga una comparación
/// con nulo. Con él activo: <c>PointerPressed</c> sobre un puerto deja un candidato; al superar
/// <see cref="PortDragThreshold"/> px se captura el puntero y se lanza <see cref="PortDragStarted"/>; cada movimiento lanza
/// <see cref="PortDragMoved"/> con el puerto bajo el puntero (en este chasis o en otro del mismo árbol); al soltar,
/// <see cref="PortDropped"/> si hay un puerto destino distinto o <see cref="PortDragCanceled"/> si no. Un clic sin
/// arrastre no lanza nada (sigue llegando como <c>Tapped</c>).
/// </summary>
public abstract partial class ChassisBase
{
    /// <summary>Distancia mínima (px, coordenadas del chasis) para distinguir un arrastre de cable de un clic.</summary>
    public const double PortDragThreshold = 6;

    private bool allowPortDragWiring;
    private PortHitCell? dragCandidate;
    private Point dragOrigin;
    private Pointer? dragPointer;
    private bool dragging;
    private bool releasingCapture;
    private ChassisBase? lastTargetChassis;

    /// <summary>Se lanza al empezar a arrastrar un cable desde un puerto (superado el umbral).</summary>
    public event EventHandler<PortDragEventArgs>? PortDragStarted;

    /// <summary>Se lanza en cada movimiento del puntero durante el arrastre.</summary>
    public event EventHandler<PortDragEventArgs>? PortDragMoved;

    /// <summary>Se lanza al soltar sobre un puerto distinto del origen (<see cref="PortDragEventArgs.TargetPortId"/> no nulo).</summary>
    public event EventHandler<PortDragEventArgs>? PortDropped;

    /// <summary>Se lanza si el arrastre se cancela: suelta fuera de un puerto válido, Escape, pérdida de captura…</summary>
    public event EventHandler<PortDragEventArgs>? PortDragCanceled;

    /// <summary>
    /// Habilita el arrastre de cable desde los puertos (solo el editor de rack). Falso por defecto: no se suscribe nada.
    /// </summary>
    public bool AllowPortDragWiring
    {
        get => allowPortDragWiring;
        set
        {
            if (allowPortDragWiring == value)
            {
                return;
            }

            allowPortDragWiring = value;
            if (value)
            {
                PointerPressed += OnDragPointerPressed;
                PointerReleased += OnDragPointerReleased;
                PointerCanceled += OnDragPointerLost;
                PointerCaptureLost += OnDragPointerLost;
            }
            else
            {
                CancelPortDrag();
                PointerPressed -= OnDragPointerPressed;
                PointerReleased -= OnDragPointerReleased;
                PointerCanceled -= OnDragPointerLost;
                PointerCaptureLost -= OnDragPointerLost;
            }
        }
    }

    /// <summary>Verdadero mientras se arrastra un cable desde este chasis.</summary>
    public bool IsPortDragging => dragging;

    /// <summary>Cancela el arrastre en curso (p. ej. con Escape). Devuelve verdadero si había uno.</summary>
    /// <returns>Verdadero si se canceló un arrastre activo.</returns>
    public bool CancelPortDrag()
    {
        var cell = dragCandidate;
        var wasDragging = dragging;
        ResetDrag(releaseCapture: true);
        if (wasDragging && cell is not null)
        {
            PortDragCanceled?.Invoke(this, new PortDragEventArgs(this, cell.PortId, cell.BoundsInChassis, default, null, null));
        }

        return wasDragging;
    }

    /// <summary>Traduce un punto de coordenadas de ventana a coordenadas de <paramref name="element"/>.</summary>
    /// <param name="element">Elemento de referencia.</param>
    /// <param name="rootPoint">Punto en coordenadas de ventana.</param>
    /// <returns>El punto relativo al elemento.</returns>
    internal static Point FromRoot(UIElement element, Point rootPoint)
    {
        try
        {
            return element.TransformToVisual(null).Inverse?.TransformPoint(rootPoint) ?? rootPoint;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Runtime.InteropServices.COMException)
        {
            return rootPoint;
        }
    }

    /// <summary>
    /// Puerto bajo un punto de ventana: primero este chasis (caso más frecuente, sin búsqueda en el árbol); si no, el
    /// <see cref="ChassisBase"/> superior bajo el punto dentro del contenedor padre (otro equipo del mismo bastidor).
    /// </summary>
    private (ChassisBase? Chassis, PortId? Port) ResolvePortAt(Point rootPoint)
    {
        var local = FromRoot(this, rootPoint);
        if (local.X >= 0 && local.Y >= 0 && local.X < ActualWidth && local.Y < ActualHeight)
        {
            return (this, HitTestPort(local));
        }

        var subtree = VisualTreeHelper.GetParent(this) as UIElement ?? XamlRoot?.Content;
        if (subtree is null)
        {
            return (null, null);
        }

        foreach (var element in VisualTreeHelper.FindElementsInHostCoordinates(rootPoint, subtree, includeAllElements: false))
        {
            DependencyObject? current = element;
            while (current is not null && !ReferenceEquals(current, subtree))
            {
                if (current is ChassisBase chassis)
                {
                    return (chassis, chassis.HitTestPort(FromRoot(chassis, rootPoint)));
                }

                current = VisualTreeHelper.GetParent(current);
            }
        }

        return (null, null);
    }

    private void OnDragPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (point.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)
        {
            return;
        }

        ResetDrag(releaseCapture: true);
        dragCandidate = FindCell(point.Position);
        if (dragCandidate is not null)
        {
            dragOrigin = point.Position;
            dragPointer = e.Pointer;
        }
    }

    /// <summary>Movimiento con candidato: verdadero si lo consume el arrastre (sin hover).</summary>
    private bool HandlePortDragMoved(PointerRoutedEventArgs e)
    {
        var cell = dragCandidate!;
        if (dragPointer is not null && e.Pointer.PointerId != dragPointer.PointerId)
        {
            return dragging;
        }

        var point = e.GetCurrentPoint(this);
        if (!dragging)
        {
            if (point.PointerDeviceType == PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)
            {
                // Se soltó fuera sin que llegara PointerReleased: no hay arrastre.
                ResetDrag(releaseCapture: false);
                return false;
            }

            var dx = point.Position.X - dragOrigin.X;
            var dy = point.Position.Y - dragOrigin.Y;
            if ((dx * dx) + (dy * dy) < PortDragThreshold * PortDragThreshold)
            {
                return false;
            }

            dragging = CapturePointer(e.Pointer);
            if (!dragging)
            {
                ResetDrag(releaseCapture: false);
                return false;
            }

            UpdateHover(null);
            PortDragStarted?.Invoke(this, CreateDragArgs(cell, e.GetCurrentPoint(null).Position, this, cell.PortId));
        }

        var root = e.GetCurrentPoint(null).Position;
        var (chassis, port) = ResolvePortAt(root);
        lastTargetChassis = chassis;
        PortDragMoved?.Invoke(this, CreateDragArgs(cell, root, chassis, port));
        e.Handled = true;
        return true;
    }

    private void OnDragPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        var cell = dragCandidate;
        if (cell is null || !dragging)
        {
            // Clic normal sobre el puerto: no se toca (llega como Tapped).
            ResetDrag(releaseCapture: false);
            return;
        }

        var root = e.GetCurrentPoint(null).Position;
        var (chassis, port) = ResolvePortAt(root);
        ResetDrag(releaseCapture: true);
        var args = CreateDragArgs(cell, root, chassis, port);
        if (args.HasValidTarget)
        {
            PortDropped?.Invoke(this, args);
        }
        else
        {
            PortDragCanceled?.Invoke(this, args);
        }

        e.Handled = true;
    }

    private void OnDragPointerLost(object sender, PointerRoutedEventArgs e)
    {
        if (releasingCapture || dragCandidate is not { } cell)
        {
            return;
        }

        var wasDragging = dragging;
        var root = wasDragging ? e.GetCurrentPoint(null).Position : default;
        ResetDrag(releaseCapture: false);
        if (wasDragging)
        {
            PortDragCanceled?.Invoke(this, CreateDragArgs(cell, root, lastTargetChassis, null));
        }
    }

    private PortDragEventArgs CreateDragArgs(PortHitCell cell, Point root, ChassisBase? chassis, PortId? port)
        => new(this, cell.PortId, cell.BoundsInChassis, root, chassis, port);

    private void ResetDrag(bool releaseCapture)
    {
        if (releaseCapture && dragging && dragPointer is not null)
        {
            releasingCapture = true;
            try
            {
                ReleasePointerCapture(dragPointer);
            }
            finally
            {
                releasingCapture = false;
            }
        }

        dragCandidate = null;
        dragPointer = null;
        dragging = false;
        lastTargetChassis = null;
    }
}
