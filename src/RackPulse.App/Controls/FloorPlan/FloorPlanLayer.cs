using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RackPulse.Contracts.Dtos;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Capa de un <see cref="FloorPlanCanvas"/> (ADR-002 §11.3). Cada módulo aporta las suyas
/// (habitaciones, rosetas, racks, cables, asignación de puertos) sin tocar el lienzo.
/// La capa ocupa todo el plano en coordenadas del plano (1 unidad = 1 px del plano);
/// el zoom lo pone el <c>ScrollViewer</c> que envuelve al lienzo.
/// Los manejadores devuelven <c>true</c> si consumen el evento; entonces las capas inferiores no lo reciben.
/// <para>
/// ORC-233 (lienzo infinito): <c>Width</c>/<c>Height</c> de la capa (= tamaño del plano) NO representan un límite de
/// mundo. Un <see cref="Canvas"/> de WinUI no recorta a sus hijos fuera de sus bounds, así que el contenido puede
/// dibujarse en coordenadas negativas o más allá del marco; el puntero llega enrutado desde el
/// <c>InfiniteCanvasHost</c> vía <see cref="FloorPlanCanvas.RouteHostPointer"/> con coordenadas arbitrarias.
/// </para>
/// </summary>
public abstract partial class FloorPlanLayer : Canvas
{
    /// <summary>Lienzo al que pertenece la capa, o nulo si no está añadida.</summary>
    public FloorPlanCanvas? Owner { get; internal set; }

    /// <summary>Se llama tras <see cref="FloorPlanCanvas.Load"/> y al añadir la capa a un lienzo con plano.</summary>
    public virtual void OnPlanLoaded(FloorPlanDto plan) { }

    public virtual bool HandlePointerPressed(PlanPoint p, PointerRoutedEventArgs e) => false;

    public virtual bool HandlePointerMoved(PlanPoint p, PointerRoutedEventArgs e) => false;

    public virtual bool HandlePointerReleased(PlanPoint p, PointerRoutedEventArgs e) => false;

    public virtual bool HandleKeyDown(Windows.System.VirtualKey key) => false;

    /// <summary>Se llama cuando cambia el tema real del lienzo: la capa vuelve a resolver sus pinceles.</summary>
    public virtual void OnThemeChanged() { }
}
