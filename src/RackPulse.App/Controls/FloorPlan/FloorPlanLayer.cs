using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using Windows.System;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// ORC-237 · Ajuste a la rejilla compartido por todas las capas del lienzo. <see cref="Enabled"/> = ajuste activo por
/// defecto; <see cref="Step"/> = paso en px de mundo (<c>GridSnap.SnapStep</c>). Mantener <c>Alt</c> lo desactiva
/// temporalmente en cada gesto (<see cref="FloorPlanLayer.EffectiveSnapStep"/>).
/// </summary>
/// <param name="Enabled">Ajuste activo.</param>
/// <param name="Step">Paso (px de mundo); &lt;= 0 equivale a desactivado.</param>
public readonly record struct SnapContext(bool Enabled, double Step)
{
    /// <summary>Sin ajuste.</summary>
    public static SnapContext Off => new(false, 0);

    /// <summary>Paso efectivo (0 si está desactivado o el paso no es válido).</summary>
    public double EffectiveStep => Enabled && double.IsFinite(Step) && Step > 0 ? Step : 0;
}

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

    /// <summary>ORC-237 · Ajuste a la rejilla vigente (lo propaga <see cref="FloorPlanCanvas.SnapContext"/>).</summary>
    public SnapContext SnapContext { get; internal set; }

    /// <summary>Indica si <c>Alt</c> está pulsado en el evento (desactiva temporalmente el ajuste).</summary>
    /// <param name="e">Evento de puntero (nulo = sin modificadores).</param>
    /// <returns>Verdadero con Alt pulsado.</returns>
    protected static bool IsAltDown(PointerRoutedEventArgs? e) =>
        e is not null && e.KeyModifiers.HasFlag(VirtualKeyModifiers.Menu);

    /// <summary>Paso de ajuste efectivo del gesto: 0 si el ajuste está apagado o se mantiene <c>Alt</c>.</summary>
    /// <param name="e">Evento de puntero.</param>
    /// <returns>Paso en px de mundo, o 0.</returns>
    protected double EffectiveSnapStep(PointerRoutedEventArgs? e) => IsAltDown(e) ? 0 : SnapContext.EffectiveStep;

    /// <summary>Ajusta <paramref name="p"/> a la rejilla con el paso efectivo del gesto.</summary>
    /// <param name="p">Punto de mundo.</param>
    /// <param name="e">Evento de puntero.</param>
    /// <returns>Punto ajustado (o el original con Alt / sin ajuste).</returns>
    protected PlanPoint SnapPoint(PlanPoint p, PointerRoutedEventArgs? e)
    {
        var step = EffectiveSnapStep(e);
        return step > 0 ? GridSnap.Snap(p, step) : p;
    }

    /// <summary>Informa del punto acoplado actual al indicador de ajuste del lienzo (nulo = ocultar).</summary>
    /// <param name="snapped">Punto acoplado, o nulo.</param>
    protected void ReportSnap(PlanPoint? snapped) => Owner?.ReportSnapPoint(snapped);
}
