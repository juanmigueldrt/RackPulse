using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using RackPulse.App.Controls.FloorPlan;
using RackPulse.App.Services;
using RackPulse.App.Views.Sites;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Organizations;
using RackPulse.Core.Geometry;

namespace RackPulse.App.Diagnostics;

/// <summary>
/// OPT-B0 (ORC-240) · Mediciones de línea base de la ola OPT-B: además de las sondas pasivas (<c>app.start</c>,
/// <c>db.ready</c>, <c>nav.*</c>, <c>editor.reload</c>), ejecuta consultas reales de búsqueda global, un ciclo de recarga
/// del contexto de organización, recargas de solo lectura del editor y un barrido sintético de
/// <see cref="OptBPointerMoves"/> movimientos por capa del editor. Nada se persiste: no añade páginas ni checks UI
/// (los 28/20 de AutoVerify no cambian) y deja la organización, la selección y las vistas previas como estaban.
/// </summary>
/// <remarks>Escribe la sección <c>optbProbes</c> de <c>M2-11-resultados.json</c> y el archivo hermano <c>optb-probes.json</c>.</remarks>
internal sealed partial class AutoVerifyRunner
{
    /// <summary>Movimientos sintéticos por capa del editor.</summary>
    private const int OptBPointerMoves = 200;

    /// <summary>Consultas de búsqueda global medidas (la primera es la fría).</summary>
    private const int OptBSearchRuns = 10;

    /// <summary>Ciclos de recarga del contexto de organización.</summary>
    private const int OptBOrgRuns = 10;

    /// <summary>Recargas de solo lectura del editor de plano.</summary>
    private const int OptBEditorReloads = 5;

    /// <summary>Consulta real de la búsqueda global (misma que el benchmark xUnit Bench02).</summary>
    private const string OptBSearchQuery = "sw core";

    private readonly Dictionary<string, object?> _optb = new(StringComparer.Ordinal);

    /// <summary>Ejecuta las mediciones activas de OPT-B y vuelca todas las métricas OPT-B al informe.</summary>
    /// <param name="floorPlanEditorParameter">Parámetro de navegación del editor de plano.</param>
    /// <returns>Tarea.</returns>
    private async Task RunOptBProbesAsync(object? floorPlanEditorParameter)
    {
        try
        {
            await MeasureOptBSearchAsync();
            await MeasureOptBOrganizationAsync();
            await MeasureOptBEditorAsync(floorPlanEditorParameter);
        }
        catch (Exception ex)
        {
            _optb["error"] = ex.ToString();
            Error($"OPT-B0: {ex}");
        }
        finally
        {
            WriteOptBReport();
        }
    }

    private async Task MeasureOptBSearchAsync()
    {
        var counts = new List<int>();
        for (var i = 0; i < OptBSearchRuns; i++)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var rows = await MainWindow.RunSearchAsync(OptBSearchQuery, cts.Token);
            counts.Add(rows.Count);
            await PerfSweepButton.NextFrameAsync();
        }

        _optb["search"] = new Dictionary<string, object?>
        {
            ["query"] = OptBSearchQuery,
            ["runs"] = OptBSearchRuns,
            ["path"] = "MainWindow.RunSearchAsync (Ctrl+K, sin abrir el desplegable)",
            ["rows"] = counts,
        };
    }

    private async Task MeasureOptBOrganizationAsync()
    {
        var active = App.Services.GetService<IActiveOrganizationContext>();
        var organizations = App.Services.GetService<IOrganizationService>();
        if (active is null)
        {
            _optb["org"] = new Dictionary<string, object?> { ["skipped"] = "Sin IActiveOrganizationContext." };
            return;
        }

        var initial = active.CurrentId;
        var orgCount = organizations is null ? -1 : (await organizations.GetOrganizationsAsync()).Count;

        // Cambiar de verdad a otra organización persiste AppSettings.ActiveOrganizationId y escribe en Actividad: la BD
        // demo no quedaría intacta. Se mide el ciclo de recarga del contexto (consulta de la organización activa en
        // SQLite + aviso Changed si hubiera cambios), que es la parte de lectura común a todo cambio de organización.
        var refreshable = active as RackPulse.Data.Organizations.ActiveOrganizationContext;
        for (var i = 0; i < OptBOrgRuns; i++)
        {
            var start = PerfProbe.Begin("org.switch");
            if (refreshable is not null)
            {
                await refreshable.RefreshAsync();
            }
            else
            {
                await active.SwitchAsync(active.CurrentId);
            }

            PerfProbe.EndOnNextFrame("org.switch", start);
            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
        }

        _optb["org"] = new Dictionary<string, object?>
        {
            ["mode"] = refreshable is not null ? "context-refresh-roundtrip" : "switch-to-current",
            ["organizations"] = orgCount,
            ["runs"] = OptBOrgRuns,
            ["initialOrganizationId"] = initial.Value.ToString(),
            ["finalOrganizationId"] = active.CurrentId.Value.ToString(),
            ["organizationIntact"] = active.CurrentId == initial,
        };
    }

    private async Task MeasureOptBEditorAsync(object? floorPlanEditorParameter)
    {
        if (!_navigation.NavigateTo(PageKeys.FloorPlanEditor, floorPlanEditorParameter))
        {
            _optb["editor"] = new Dictionary<string, object?> { ["skipped"] = "NavigateTo(FloorPlanEditor) devolvió false." };
            return;
        }

        await WaitUntilAsync(() => _frame?.Content is FloorPlanEditorPage { IsLoaded: true }, 10000);
        await DelayAsync(1500);
        var editor = new Dictionary<string, object?>();
        _optb["editor"] = editor;
        if (await PrepareOrc237Async(editor) is not { } ctx || FirstEditableRoom(ctx.Plan) is not { } room)
        {
            editor["skipped"] = "Sin plano o sin sala con contorno.";
            return;
        }

        var page = ctx.Page;
        editor["room"] = room.Name;

        // editor.reload: recargas de solo lectura (mismo camino que tras editar una sala).
        var reloads = 0;
        for (var i = 0; i < OptBEditorReloads; i++)
        {
            if (await page.PerfReloadAsync())
            {
                reloads++;
            }

            await PerfSweepButton.NextFrameAsync();
            await PerfSweepButton.NextFrameAsync();
        }

        editor["reloads"] = reloads;
        await WaitUntilAsync(() => !page.ViewModel.IsLoading && page.ViewModel.Plan is not null, 8000);
        var plan = page.ViewModel.Plan ?? ctx.Plan;
        room = plan.Rooms.FirstOrDefault(r => r.Id == room.Id) ?? room;
        var ppm = plan.PxPerMeter > 0 ? plan.PxPerMeter : 40;

        var sweeps = new Dictionary<string, object?>();
        editor["sweeps"] = sweeps;
        sweeps["rotation"] = await SweepRotationAsync(page, room);
        sweeps["drawing"] = await SweepDrawingAsync(page, ctx.Host, ppm);
        sweeps["resize"] = await SweepResizeAsync(page, room, ppm);
        sweeps["vertex"] = await SweepVertexAsync(page, room, ppm);
        await PerfSweepButton.NextFrameAsync();
        var clean = new Dictionary<string, object?>
        {
            ["rotationPreview"] = page.RoomRotation.IsPreviewActive,
            ["resizePreview"] = page.RoomResize.IsPreviewActive,
            ["drawingInProgress"] = page.RoomDrawing.IsDrawingInProgress,
            ["vertexEditActive"] = page.RoomEdit.IsActive,
            ["vertexEditPending"] = page.RoomEdit.IsPending,
            ["selection"] = page.RoomSelection.Selection.HasSelection,
        };
        editor["cleanDetail"] = clean;
        editor["cleanState"] = clean.Values.All(v => v is false);
    }

    private async Task<Dictionary<string, object?>> SweepRotationAsync(FloorPlanEditorPage page, RoomDto room)
    {
        var rotation = page.RoomRotation;
        var selection = page.RoomSelection;
        var moved = 0;
        try
        {
            rotation.ClearPreview();
            selection.Select(new[] { room.Id });
            await PerfSweepButton.NextFrameAsync();
            var pivot = selection.Selection.Pivot;
            var radius = Math.Max(40, RoomGeometryHelper.Distance(pivot, room.Outline[0]));
            var start = new PlanPoint(pivot.X + radius, pivot.Y);
            if (!rotation.BeginPerfDrag(start))
            {
                return new Dictionary<string, object?> { ["skipped"] = "Sin selección para girar." };
            }

            for (var i = 1; i <= OptBPointerMoves; i++)
            {
                // Vaivén de ±60° alrededor del pivote.
                var theta = Math.PI / 3 * Math.Sin(2 * Math.PI * i / OptBPointerMoves);
                var p = new PlanPoint(pivot.X + (radius * Math.Cos(theta)), pivot.Y + (radius * Math.Sin(theta)));
                if (rotation.HandlePointerMoved(p, null!))
                {
                    moved++;
                }

                await PerfSweepButton.NextFrameAsync();
            }
        }
        finally
        {
            rotation.EndPerfDrag();
            selection.Clear();
        }

        return new Dictionary<string, object?> { ["moves"] = moved, ["metric"] = RoomRotationLayer.PerfPointerMoveMetric };
    }

    private async Task<Dictionary<string, object?>> SweepDrawingAsync(FloorPlanEditorPage page, Controls.InfiniteCanvas.InfiniteCanvasHost host, double ppm)
    {
        var drawing = page.RoomDrawing;
        var moved = 0;
        try
        {
            var center = host.ScreenToWorld(new Windows.Foundation.Point(host.ActualWidth / 2, host.ActualHeight / 2));
            var anchor = new PlanPoint(center.X, center.Y);
            drawing.SimulateOctilinearSegment(anchor, new PlanPoint(anchor.X + (3 * ppm), anchor.Y));
            for (var i = 1; i <= OptBPointerMoves; i++)
            {
                var theta = 2 * Math.PI * i / OptBPointerMoves;
                var p = new PlanPoint(anchor.X + (3 * ppm * Math.Cos(theta)), anchor.Y + (3 * ppm * Math.Sin(theta)));
                if (drawing.HandlePointerMoved(p, null!))
                {
                    moved++;
                }

                await PerfSweepButton.NextFrameAsync();
            }
        }
        finally
        {
            drawing.Cancel();
        }

        return new Dictionary<string, object?> { ["moves"] = moved, ["metric"] = RoomDrawingLayer.PerfPointerMoveMetric };
    }

    private async Task<Dictionary<string, object?>> SweepResizeAsync(FloorPlanEditorPage page, RoomDto room, double ppm)
    {
        var resize = page.RoomResize;
        var rotation = page.RoomRotation;
        var selection = page.RoomSelection;
        var wasEnabled = resize.IsResizeEnabled;
        var rotationWasEnabled = rotation.IsRotationEnabled;
        var moved = 0;
        try
        {
            rotation.ClearPreview();
            rotation.IsRotationEnabled = true;
            resize.IsResizeEnabled = true;
            selection.Select(new[] { room.Id });
            await PerfSweepButton.NextFrameAsync();
            var frame = RoomResizeMath.ComputeFrame(room.Outline);
            var east = RoomResizeMath.HandlePosition(frame, ResizeHandle.E);
            if (!resize.BeginPerfDrag(ResizeHandle.E, east))
            {
                return new Dictionary<string, object?> { ["skipped"] = "Sin sala redimensionable." };
            }

            for (var i = 1; i <= OptBPointerMoves; i++)
            {
                // Asa E entre −0,5 m y +1,5 m en el eje U del marco.
                var d = ppm * (0.5 + Math.Sin(2 * Math.PI * i / OptBPointerMoves));
                var p = new PlanPoint(east.X + (frame.AxisU.X * d), east.Y + (frame.AxisU.Y * d));
                if (resize.HandlePointerMoved(p, null!))
                {
                    moved++;
                }

                await PerfSweepButton.NextFrameAsync();
            }
        }
        finally
        {
            resize.EndPerfDrag();
            selection.Clear();
            resize.IsResizeEnabled = wasEnabled;
            rotation.IsRotationEnabled = rotationWasEnabled;
        }

        return new Dictionary<string, object?> { ["moves"] = moved, ["metric"] = RoomResizeLayer.PerfPointerMoveMetric };
    }

    private async Task<Dictionary<string, object?>> SweepVertexAsync(FloorPlanEditorPage page, RoomDto room, double ppm)
    {
        var edit = page.RoomEdit;
        var wasActive = edit.IsActive;
        var moved = 0;
        try
        {
            if (!wasActive)
            {
                edit.Start();
            }

            edit.SelectRoom(room.Id);
            await PerfSweepButton.NextFrameAsync();
            if (!edit.BeginPerfDrag(0))
            {
                return new Dictionary<string, object?> { ["skipped"] = "Sin sala seleccionable." };
            }

            var origin = room.Outline[0];
            for (var i = 1; i <= OptBPointerMoves; i++)
            {
                var theta = 2 * Math.PI * i / OptBPointerMoves;
                var p = new PlanPoint(origin.X + (0.8 * ppm * Math.Cos(theta)), origin.Y + (0.8 * ppm * Math.Sin(theta)));
                if (edit.HandlePointerMoved(p, null!))
                {
                    moved++;
                }

                await PerfSweepButton.NextFrameAsync();
            }
        }
        finally
        {
            edit.EndPerfDrag();
            if (!wasActive)
            {
                edit.Stop();
            }

            // Seleccionar en el modo de edición sincroniza la selección del lienzo: se deja vacía como al empezar.
            page.RoomSelection.Clear();
        }

        return new Dictionary<string, object?> { ["moves"] = moved, ["metric"] = RoomVertexEditLayer.PerfPointerMoveMetric };
    }

    private void WriteOptBReport()
    {
        var samples = PerfProbe.SnapshotOptBSamples();
        var metrics = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var s in PerfReport.Summarize(samples))
        {
            metrics[s.Metric] = new Dictionary<string, object?>
            {
                ["count"] = s.Count,
                ["first"] = Math.Round(samples[s.Metric][0], 4),
                ["min"] = Math.Round(s.Min, 4),
                ["p50"] = Math.Round(s.P50, 4),
                ["p95"] = Math.Round(s.P95, 4),
                ["max"] = Math.Round(s.Max, 4),
                ["mean"] = Math.Round(s.Mean, 4),
            };
        }

        _optb["metrics"] = metrics;
        _results["optbProbes"] = _optb;
        Log("OPT-B0:\n" + PerfReport.Format(PerfReport.Summarize(samples)));
        try
        {
            var report = new Dictionary<string, object?>
            {
                ["generatedAt"] = DateTime.Now.ToString("O", CultureInfo.InvariantCulture),
                ["environment"] = _results.GetValueOrDefault("environment"),
                ["optbProbes"] = _optb,
            };
            var json = JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(Path.Combine(_reportDir, "optb-probes.json"), json, new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            Error($"OPT-B0 optb-probes.json: {ex.Message}");
        }
    }
}
