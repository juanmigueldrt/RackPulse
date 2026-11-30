using System.Text.Json;
using Microsoft.UI.Xaml.Controls;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Controls.InfiniteCanvas;
using RackPulse.App.Services;
using RackPulse.App.Views.Sites;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Canvas;
using RackPulse.Core.Geometry;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// ORC-237 · Ajuste a la rejilla, dibujo octilineal «estilo Los Sims», asa de giro frontal, rueda del ratón y
/// redimensionado de salas — comprobaciones de AutoVerify. Se invoca desde <c>CaptureTourAsync</c> (tema oscuro) con el
/// parámetro del editor de plano. Todas las comprobaciones son vistas previas: no se persiste nada en la BD demo
/// (el dibujo se cancela, la vista previa de giro / redimensionado se limpia y la selección se vacía al terminar).
/// </summary>
internal sealed partial class AutoVerifyRunner
{
    /// <summary>Tolerancia (px de pantalla) de la posición del asa de giro frontal.</summary>
    private const double Orc237HandleTolerancePx = 1.0;

    /// <summary>Ejecuta los cinco checks UI de ORC-237 sobre el editor de plano.</summary>
    /// <param name="floorPlanEditorParameter">Parámetro de navegación del editor de plano (p. ej. <c>(object?)cpd?.Id</c>).</param>
    /// <returns>Tarea.</returns>
    private async Task RunOrc237ChecksAsync(object? floorPlanEditorParameter)
    {
        await UiCheckAsync("ui-orc237-snap-indicator", "ORC-237 · Ajuste a la rejilla activo por defecto (paso > 0)",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc237SnapAsync);
        await UiCheckAsync("ui-orc237-octilinear-draw", "ORC-237 · Dibujo octilineal: tramo a 45° con HUD de longitud y ángulo",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc237OctilinearAsync);
        await UiCheckAsync("ui-orc237-front-handle-30", "ORC-237 · Asa de giro en el centro del frente (vista previa +30°)",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc237FrontHandleAsync);
        await UiCheckAsync("ui-orc237-wheel", "ORC-237 · Rueda sobre el ángulo: +5°, Shift +15°, Ctrl +1°",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc237WheelAsync);
        await UiCheckAsync("ui-orc237-resize-preview", "ORC-237 · Redimensionar sala: 8 asas y vista previa (sin guardar)",
            PageKeys.FloorPlanEditor, floorPlanEditorParameter, 1500, CheckOrc237ResizeAsync);
    }

    /// <summary>Página del editor lista (plano cargado, lienzo medido) y encuadre cómodo; nulo si no está disponible.</summary>
    private async Task<(FloorPlanEditorPage Page, InfiniteCanvasHost Host, FloorPlanDto Plan)?> PrepareOrc237Async(Dictionary<string, object?> result)
    {
        var page = await CurrentPageAsync<FloorPlanEditorPage>();
        var host = page.FindName("PlanCanvasHost") as InfiniteCanvasHost;
        var canvas = page.FindName("PlanCanvas") as FloorPlanCanvas;
        result["hostFound"] = host is not null;
        result["canvasFound"] = canvas is not null;
        if (host is null || canvas is null)
        {
            return null;
        }

        await WaitUntilAsync(
            () => !page.ViewModel.IsLoading && page.ViewModel.Plan is not null && canvas.CurrentPlan is not null
                && page.RoomSelection.Selection.Plan is not null && host.ActualWidth > 0 && host.ActualHeight > 0,
            8000);
        if (page.ViewModel.Plan is not { } plan)
        {
            return null;
        }

        host.FitToView();
        await PerfSweepButton.NextFrameAsync();
        var vp = host.Viewport;
        const double k = 0.85;
        var cx = host.ActualWidth / 2.0;
        var cy = host.ActualHeight / 2.0;
        host.SetViewport(new CanvasViewport(vp.Zoom * k, cx - ((cx - vp.PanX) * k), cy - ((cy - vp.PanY) * k)), applySoftClamp: false);
        await PerfSweepButton.NextFrameAsync();
        await PerfSweepButton.NextFrameAsync();
        return (page, host, plan);
    }

    private static RoomDto? FirstEditableRoom(FloorPlanDto plan) =>
        plan.Rooms.FirstOrDefault(r => !r.IsDefault && r.Outline.Count >= 3);

    private async Task<Dictionary<string, object?>> CheckOrc237SnapAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            result["pass"] = false;
            return result;
        }

        var snap = ctx.Page.CurrentSnapContext;
        var hud = (ctx.Page.FindName("SnapStepText") as TextBlock)?.Text;
        result["enabled"] = snap.Enabled;
        result["step"] = FiniteOrNull(snap.Step);
        result["hud"] = hud;
        result["pxPerMeter"] = ctx.Plan.PxPerMeter;
        result["pass"] = snap.Enabled && snap.Step > 0 && !string.IsNullOrWhiteSpace(hud);
        Log($"ORC-237 snap: {JsonSerializer.Serialize(result)}");
        return result;
    }

    private async Task<Dictionary<string, object?>> CheckOrc237OctilinearAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx)
        {
            result["pass"] = false;
            return result;
        }

        var drawing = ctx.Page.RoomDrawing;
        try
        {
            // Tramo hacia arriba a la derecha, con un error deliberado: el ajuste octilineal debe dejarlo en 45° exactos.
            var ppm = ctx.Plan.PxPerMeter > 0 ? ctx.Plan.PxPerMeter : 40;
            var center = ctx.Host.ScreenToWorld(new Windows.Foundation.Point(ctx.Host.ActualWidth / 2, ctx.Host.ActualHeight / 2));
            var anchor = new PlanPoint(center.X - (1.5 * ppm), center.Y + (1.5 * ppm));
            var cursor = new PlanPoint(anchor.X + (3.0 * ppm), anchor.Y - (2.8 * ppm));
            var hud = drawing.SimulateOctilinearSegment(anchor, cursor);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(150);

            var angle = drawing.LiveAngleDeg;
            var live = drawing.LivePoint;
            result["hud"] = hud;
            result["angle"] = Math.Round(angle, 6);
            result["lengthMeters"] = Math.Round(drawing.LiveLengthMeters, 3);
            result["mode"] = drawing.Mode.ToString();
            result["snapIndicator"] = ctx.Page.SnapIndicator.IsIndicatorVisible;
            var octilinear = live is { } l && drawing.VertexCount == 1;
            result["vertexCount"] = drawing.VertexCount;
            var pass = drawing.Mode == RoomDrawingMode.Polygon
                && octilinear
                && Math.Abs(angle - 45) < 1e-6
                && hud.Contains("45", StringComparison.Ordinal)
                && drawing.LiveLengthMeters > 0;
            await capture();
            result["pass"] = pass;
            Log($"ORC-237 octilineal: {JsonSerializer.Serialize(result)}");
            return result;
        }
        finally
        {
            drawing.Cancel();
        }
    }

    private async Task<Dictionary<string, object?>> CheckOrc237FrontHandleAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx || FirstEditableRoom(ctx.Plan) is not { } room)
        {
            result["pass"] = false;
            result.TryAdd("reason", "Sin plano o sin sala con contorno.");
            return result;
        }

        var rotation = ctx.Page.RoomRotation;
        var selection = ctx.Page.RoomSelection;
        var wasEnabled = rotation.IsRotationEnabled;
        try
        {
            rotation.IsRotationEnabled = true;
            selection.Select(new[] { room.Id });
            await PerfSweepButton.NextFrameAsync();
            var restHandle = rotation.CurrentHandlePosition;
            rotation.BeginPreview(30);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(200);

            var zoom = rotation.Zoom;
            var anchor = RoomRotationMath.FrontAnchor(new[] { room });
            var stem = RoomRotationLayer.StemPx / zoom;
            var expectedRest = new PlanPoint(anchor.EdgeMid.X + (anchor.OutwardUnit.X * stem), anchor.EdgeMid.Y + (anchor.OutwardUnit.Y * stem));
            var expected = RoomRotationMath.RotatePoint(expectedRest, rotation.PreviewPivot, 30);
            var actual = rotation.CurrentHandlePosition;
            var errorPx = Distance(actual.X, actual.Y, expected.X, expected.Y) * zoom;
            var restErrorPx = Distance(restHandle.X, restHandle.Y, expectedRest.X, expectedRest.Y) * zoom;
            result["room"] = room.Name;
            result["edgeMid"] = $"{anchor.EdgeMid.X:0.###},{anchor.EdgeMid.Y:0.###}";
            result["handle"] = $"{actual.X:0.###},{actual.Y:0.###}";
            result["expected"] = $"{expected.X:0.###},{expected.Y:0.###}";
            result["errorPx"] = FiniteOrNull(errorPx);
            result["restErrorPx"] = FiniteOrNull(restErrorPx);
            result["previewAngle"] = Math.Round(rotation.PreviewAngle, 6);
            result["previewActive"] = rotation.IsPreviewActive;
            var pass = rotation.IsPreviewActive
                && Math.Abs(rotation.PreviewAngle - 30) < 1e-6
                && errorPx < Orc237HandleTolerancePx
                && restErrorPx < Orc237HandleTolerancePx;
            await capture();
            result["pass"] = pass;
            Log($"ORC-237 asa frontal: {JsonSerializer.Serialize(result)}");
            return result;
        }
        finally
        {
            rotation.ClearPreview();
            selection.Clear();
            rotation.IsRotationEnabled = wasEnabled;
        }
    }

    private async Task<Dictionary<string, object?>> CheckOrc237WheelAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx || FirstEditableRoom(ctx.Plan) is not { } room
            || ctx.Page.FindName("RotateAngleBox") is not NumberBox box)
        {
            result["pass"] = false;
            result.TryAdd("reason", "Sin plano, sala o campo de ángulo.");
            return result;
        }

        var rotation = ctx.Page.RoomRotation;
        var selection = ctx.Page.RoomSelection;
        var wasEnabled = rotation.IsRotationEnabled;
        var previousValue = box.Value;
        try
        {
            rotation.IsRotationEnabled = true;
            selection.Select(new[] { room.Id });
            await PerfSweepButton.NextFrameAsync();
            box.Value = 0;
            box.Text = "0";

            var a1 = ctx.Page.ApplyAngleWheelDelta(120, ctrl: false, shift: false);
            var v1 = box.Value;
            var a2 = ctx.Page.ApplyAngleWheelDelta(120, ctrl: false, shift: true);
            var v2 = box.Value;
            var a3 = ctx.Page.ApplyAngleWheelDelta(120, ctrl: true, shift: false);
            var v3 = box.Value;
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(150);

            result["steps"] = new[] { a1, a2, a3 };
            result["values"] = new[] { v1, v2, v3 };
            result["previewAngle"] = Math.Round(rotation.PreviewAngle, 6);
            result["previewActive"] = rotation.IsPreviewActive;
            var pass = Math.Abs(v1 - 5) < 1e-9
                && Math.Abs(v2 - 20) < 1e-9
                && Math.Abs(v3 - 21) < 1e-9
                && rotation.IsPreviewActive
                && Math.Abs(rotation.PreviewAngle - 21) < 1e-6;
            await capture();
            result["pass"] = pass;
            Log($"ORC-237 rueda: {JsonSerializer.Serialize(result)}");
            return result;
        }
        finally
        {
            rotation.ClearPreview();
            selection.Clear();
            rotation.IsRotationEnabled = wasEnabled;
            box.Value = previousValue;
        }
    }

    private async Task<Dictionary<string, object?>> CheckOrc237ResizeAsync(Func<Task> capture)
    {
        var result = new Dictionary<string, object?>();
        if (await PrepareOrc237Async(result) is not { } ctx || FirstEditableRoom(ctx.Plan) is not { } room)
        {
            result["pass"] = false;
            result.TryAdd("reason", "Sin plano o sin sala con contorno.");
            return result;
        }

        var resize = ctx.Page.RoomResize;
        var rotation = ctx.Page.RoomRotation;
        var selection = ctx.Page.RoomSelection;
        var wasEnabled = resize.IsResizeEnabled;
        var rotationWasEnabled = rotation.IsRotationEnabled;
        try
        {
            rotation.ClearPreview();
            rotation.IsRotationEnabled = true;
            resize.IsResizeEnabled = true;
            selection.Select(new[] { room.Id });
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();

            var handles = resize.VisibleHandleCount;
            var visible = resize.IsHandlesVisible;
            var positions = resize.RestHandlePositions();

            // Asa E un metro hacia fuera (en el eje U del marco de la sala).
            var ppm = ctx.Plan.PxPerMeter > 0 ? ctx.Plan.PxPerMeter : 40;
            var frame = RoomResizeMath.ComputeFrame(room.Outline);
            var east = RoomResizeMath.HandlePosition(frame, ResizeHandle.E);
            var cursor = new PlanPoint(east.X + (frame.AxisU.X * ppm), east.Y + (frame.AxisU.Y * ppm));
            var began = resize.BeginPreview(ResizeHandle.E, cursor);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
            await DelayAsync(150);

            var newFrame = resize.PreviewOutline.Count >= 3 ? RoomResizeMath.ComputeFrame(resize.PreviewOutline) : default;
            result["room"] = room.Name;
            result["handles"] = handles;
            result["handlesVisible"] = visible;
            result["handlePositions"] = positions.Count;
            result["previewActive"] = resize.IsPreviewActive;
            result["previewVertices"] = resize.PreviewOutline.Count;
            result["widthBefore"] = Math.Round(frame.Width, 3);
            result["widthAfter"] = Math.Round(newFrame.Width, 3);
            result["hud"] = resize.HudText;
            result["overlaps"] = resize.PreviewOverlaps.Count;
            var pass = handles == 8
                && visible
                && positions.Count == 8
                && began
                && resize.IsPreviewActive
                && resize.PreviewOutline.Count == room.Outline.Count
                && newFrame.Width > frame.Width
                && !string.IsNullOrWhiteSpace(resize.HudText);
            await capture();
            result["pass"] = pass;
            Log($"ORC-237 redimensionado: {JsonSerializer.Serialize(result)}");
            return result;
        }
        finally
        {
            resize.ClearPreview();
            selection.Clear();
            resize.IsResizeEnabled = wasEnabled;
            rotation.IsRotationEnabled = rotationWasEnabled;
        }
    }
}
