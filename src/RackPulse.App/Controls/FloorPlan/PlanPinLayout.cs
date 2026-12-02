using System.Runtime.CompilerServices;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Encuadre de las chinchetas de un plano (<see cref="PinLayoutEngine"/>): giro y posición de etiqueta de cada
/// roseta para que no se pisen entre sí ni con las chinchetas de los racks. Se calcula una vez por plano y lo
/// comparten todas las capas, así una misma roseta se ve igual en el visor, en el editor y en «Rack en plano».
/// </summary>
internal static class PlanPinLayout
{
    /// <summary>Alto de la etiqueta de código (fuente mono de 10 px).</summary>
    public const double LabelHeight = 12;

    private const double LabelCharWidth = 6.2;
    private const double LabelPadding = 2;

    private static readonly ConditionalWeakTable<FloorPlanDto, IReadOnlyDictionary<string, PinPlacement>> Cache = new();

    /// <summary>Encuadre de una roseta del plano (cabeza arriba y etiqueta debajo si el plano no la contiene).</summary>
    public static PinPlacement For(FloorPlanDto plan, OutletPlacementDto outlet)
    {
        var layout = Cache.GetValue(plan, Compute);
        return layout.TryGetValue(Key(outlet), out var placement)
            ? placement
            : new PinPlacement(0, PinLabelSlot.Below, PinLayoutEngine.LabelBox(Item(outlet), 0, PinLabelSlot.Below));
    }

    /// <summary>Hueco donde mostrar la etiqueta de una roseta cuyo encuadre la oculta (al seleccionarla o señalarla).</summary>
    public static PinRect FallbackLabel(OutletPlacementDto outlet, double angleDeg) =>
        PinLayoutEngine.LabelBox(Item(outlet), angleDeg, PinLabelSlot.Below)
        ?? new PinRect(outlet.Position.X, outlet.Position.Y + PinLayoutEngine.LabelGap, 0, LabelHeight);

    /// <summary>Giro de la chincheta de un rack: el del propio rack, en múltiplos de 90°.</summary>
    public static double RackAngle(RackPlacementDto rack) => RackPlacementLayer.NormalizeRotation(rack.RotationDeg);

    private static IReadOnlyDictionary<string, PinPlacement> Compute(FloorPlanDto plan)
    {
        var items = new List<PinLayoutItem>(plan.Racks.Count + plan.Outlets.Count);
        var keys = new HashSet<string>(StringComparer.Ordinal);

        // Los racks van primero y con giro fijo: son las rosetas las que se apartan de ellos.
        foreach (var rack in plan.Racks)
        {
            var key = "r:" + rack.RackId.Value;
            if (keys.Add(key))
            {
                items.Add(new PinLayoutItem(key, rack.Position.X, rack.Position.Y, 0, 0, RackAngle(rack)));
            }
        }

        foreach (var outlet in plan.Outlets)
        {
            if (keys.Add(Key(outlet)))
            {
                items.Add(Item(outlet));
            }
        }

        return PinLayoutEngine.Arrange(items);
    }

    private static string Key(OutletPlacementDto outlet) => "o:" + outlet.OutletId.Value;

    private static PinLayoutItem Item(OutletPlacementDto outlet) =>
        new(
            Key(outlet),
            outlet.Position.X,
            outlet.Position.Y,
            ((outlet.Code?.Length ?? 0) * LabelCharWidth) + LabelPadding,
            LabelHeight,
            // Giro elegido por el usuario: el encuadre lo respeta y son las vecinas las que se apartan.
            outlet.PinAngleDeg is { } angle && double.IsFinite(angle) ? angle : null);
}
