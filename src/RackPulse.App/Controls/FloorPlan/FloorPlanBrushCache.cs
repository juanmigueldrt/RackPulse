using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using RackPulse.Contracts.Dtos;
using Windows.UI;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// OPT-B1 (ORC-240) · Caché de pinceles translúcidos de las capas del plano: un único <see cref="SolidColorBrush"/> por
/// <c>(color, opacidad)</c> en lugar de uno nuevo por forma y por <c>PointerMoved</c>. Los pinceles son recursos
/// compartibles entre elementos; nunca se modifican tras crearlos. Solo se usa desde el hilo de UI.
/// </summary>
internal static class FloorPlanBrushCache
{
    private const int MaxEntries = 256;

    [ThreadStatic]
    private static Dictionary<(Color Color, double Opacity), SolidColorBrush>? t_cache;

    /// <summary>
    /// Equivalente a <c>new SolidColorBrush(solid.Color) { Opacity = opacity }</c> (cacheado) si <paramref name="brush"/> es
    /// un <see cref="SolidColorBrush"/>; cualquier otro pincel se devuelve tal cual.
    /// </summary>
    /// <param name="brush">Pincel base.</param>
    /// <param name="opacity">Opacidad.</param>
    /// <returns>Pincel translúcido compartido.</returns>
    public static Brush Translucent(Brush brush, double opacity)
    {
        if (brush is not SolidColorBrush solid)
        {
            return brush;
        }

        var cache = t_cache ??= new Dictionary<(Color, double), SolidColorBrush>();
        var key = (solid.Color, opacity);
        if (!cache.TryGetValue(key, out var cached))
        {
            if (cache.Count >= MaxEntries)
            {
                cache.Clear(); // los colores salen de la paleta: en la práctica nunca se llega aquí.
            }

            cached = new SolidColorBrush(solid.Color) { Opacity = opacity };
            cache[key] = cached;
        }

        return cached;
    }

    /// <summary>Patrón de discontinuidad nuevo (cada forma tiene el suyo: se asigna una sola vez, al crear la forma).</summary>
    /// <param name="dash">Trazo.</param>
    /// <param name="gap">Hueco.</param>
    /// <returns>Colección nueva.</returns>
    public static DoubleCollection Dash(double dash, double gap) => new() { dash, gap };
}

/// <summary>
/// OPT-B1 (ORC-240) · Pool de elementos visuales reutilizables por índice dentro de un <see cref="Panel"/> propio: cada
/// fotograma llama a <see cref="Begin"/>, pide <see cref="Next"/> por cada forma visible (que se reutiliza si ya existía) y
/// cierra con <see cref="End"/>, que oculta las sobrantes. El orden Z dentro del panel es el del índice, como antes.
/// </summary>
/// <typeparam name="T">Tipo de elemento.</typeparam>
internal sealed class FloorPlanVisualPool<T>
    where T : FrameworkElement
{
    private readonly Panel _host;
    private readonly Func<T> _factory;
    private readonly List<T> _items = new();
    private int _used;

    /// <summary>Crea el pool.</summary>
    /// <param name="host">Panel (exclusivo del pool) que contiene los elementos.</param>
    /// <param name="factory">Crea un elemento nuevo (con sus propiedades fijas: no se llama en cada fotograma).</param>
    public FloorPlanVisualPool(Panel host, Func<T> factory)
    {
        _host = host;
        _factory = factory;
    }

    /// <summary>Elementos visibles del fotograma actual.</summary>
    public int Count => _used;

    /// <summary>Empieza un fotograma.</summary>
    public void Begin() => _used = 0;

    /// <summary>Siguiente elemento (reutilizado o nuevo), visible.</summary>
    /// <returns>Elemento.</returns>
    public T Next()
    {
        T item;
        if (_used < _items.Count)
        {
            item = _items[_used];
        }
        else
        {
            item = _factory();
            _items.Add(item);
            _host.Children.Add(item);
        }

        _used++;
        if (item.Visibility != Visibility.Visible)
        {
            item.Visibility = Visibility.Visible;
        }

        return item;
    }

    /// <summary>Termina el fotograma ocultando los elementos sobrantes.</summary>
    public void End()
    {
        for (var i = _used; i < _items.Count; i++)
        {
            if (_items[i].Visibility != Visibility.Collapsed)
            {
                _items[i].Visibility = Visibility.Collapsed;
            }
        }
    }

    /// <summary>Oculta todos los elementos (sin destruirlos).</summary>
    public void HideAll()
    {
        _used = 0;
        End();
    }
}

/// <summary>OPT-B1 (ORC-240) · Utilidades de actualización in situ de formas (sin recrear colecciones si no cambian).</summary>
internal static class FloorPlanShapes
{
    /// <summary>
    /// Asigna los puntos a la forma solo si cambian. Se asigna una <see cref="PointCollection"/> nueva (las formas de WinUI
    /// no siempre repintan al modificar su colección in situ); si los puntos son los mismos no se toca nada.
    /// </summary>
    /// <param name="shape">Polígono.</param>
    /// <param name="points">Puntos deseados.</param>
    public static void SetPoints(Polygon shape, IReadOnlyList<PlanPoint> points)
    {
        if (!SamePoints(shape.Points, points))
        {
            shape.Points = ToCollection(points);
        }
    }

    /// <summary>Como <see cref="SetPoints(Polygon, IReadOnlyList{PlanPoint})"/> para una polilínea.</summary>
    /// <param name="shape">Polilínea.</param>
    /// <param name="points">Puntos deseados.</param>
    public static void SetPoints(Polyline shape, IReadOnlyList<PlanPoint> points)
    {
        if (!SamePoints(shape.Points, points))
        {
            shape.Points = ToCollection(points);
        }
    }

    private static bool SamePoints(PointCollection? current, IReadOnlyList<PlanPoint> points)
    {
        if (current is null || current.Count != points.Count)
        {
            return false;
        }

        for (var i = 0; i < points.Count; i++)
        {
            var c = current[i];
            if (c.X != points[i].X || c.Y != points[i].Y)
            {
                return false;
            }
        }

        return true;
    }

    private static PointCollection ToCollection(IReadOnlyList<PlanPoint> points)
    {
        var collection = new PointCollection();
        for (var i = 0; i < points.Count; i++)
        {
            collection.Add(new Windows.Foundation.Point(points[i].X, points[i].Y));
        }

        return collection;
    }

    /// <summary>Fija <c>Canvas.Left/Top</c> solo si cambian.</summary>
    /// <param name="element">Elemento.</param>
    /// <param name="left">Izquierda.</param>
    /// <param name="top">Arriba.</param>
    public static void Place(UIElement element, double left, double top)
    {
        if (Canvas.GetLeft(element) != left)
        {
            Canvas.SetLeft(element, left);
        }

        if (Canvas.GetTop(element) != top)
        {
            Canvas.SetTop(element, top);
        }
    }
}
