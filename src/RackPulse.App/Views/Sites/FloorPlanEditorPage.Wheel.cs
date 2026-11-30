using System.ComponentModel;
using System.Globalization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Navigation;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Services;
using RackPulse.App.ViewModels.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Security;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace RackPulse.App.Views.Sites;

// ORC-237 · Rueda del ratón sobre el ángulo de giro.
public sealed partial class FloorPlanEditorPage
{
    // ===================== ORC-237: rueda del ratón sobre el ángulo de giro =====================

    /// <summary>La rueda sobre <c>RotateAngleBox</c> ajusta el ángulo y NUNCA desplaza el inspector.</summary>
    private void RotateAngleBox_PointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        var delta = e.GetCurrentPoint(RotateAngleBox).Properties.MouseWheelDelta;
        var ctrl = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift);
        ApplyAngleWheelDelta(delta, ctrl, shift);
        e.Handled = true;
    }

    /// <summary>
    /// Aplica una muesca de rueda (±5°, Shift ±15°, Ctrl ±1°; <c>RoomRotationMath.WheelStep</c>) al campo de ángulo y
    /// muestra la vista previa del giro si hay salas seleccionadas. No persiste nada (se aplica con Enter / «Aplicar giro»).
    /// </summary>
    /// <param name="delta">Delta de la rueda (solo cuenta el signo).</param>
    /// <param name="ctrl">Ctrl pulsado.</param>
    /// <param name="shift">Shift pulsado.</param>
    /// <returns>Nuevo ángulo.</returns>
    internal double ApplyAngleWheelDelta(int delta, bool ctrl, bool shift)
    {
        var current = ReadRotateAngle();
        if (!double.IsFinite(current))
        {
            current = 0;
        }

        var next = RoomRotationMath.WheelStep(delta, ctrl, shift, current);
        RotateAngleBox.Value = next;
        RotateAngleBox.Text = next.ToString("0.###", CultureInfo.CurrentCulture);
        if (_roomSelectionModel.HasSelection && ViewModel.Plan is not null)
        {
            _roomRotation.BeginPreview(next);
        }

        return next;
    }
}
