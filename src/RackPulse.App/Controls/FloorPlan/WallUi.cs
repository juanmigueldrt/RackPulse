using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using RackPulse.App.Controls.Ports;
using RackPulse.App.Services;
using RackPulse.Contracts;
using RackPulse.Contracts.Catalogs;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.FloorPlan;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>Utilidades compartidas por <see cref="WallLayer"/> y <see cref="WallDrawingLayer"/>: cotas, acople y textos.</summary>
internal static class WallUi
{
    /// <summary>Radio de captura del acople (px de pantalla).</summary>
    public const double SnapRadiusScreenPx = 10;

    /// <summary>Escala saneada del plano (px por metro).</summary>
    public static double Scale(FloorPlanDto? plan) => plan is { PxPerMeter: > 0 } p ? p.PxPerMeter : FurnitureCatalog.FallbackPxPerMeter;

    /// <summary>Texto de metros con dos decimales.</summary>
    public static string Meters(double px, double pxPerMeter)
        => string.Create(CultureInfo.CurrentCulture, $"{WallGeometry.PxToM(px, pxPerMeter):0.00}");

    /// <summary>Texto de grados enteros.</summary>
    public static string Degrees(double deg) => string.Create(CultureInfo.CurrentCulture, $"{Math.Abs(Math.Round(deg)):0}°");

    /// <summary>Texto localizado con un argumento.</summary>
    public static string Format(string key, string fallback, params object[] args)
        => string.Format(CultureInfo.CurrentCulture, UiText.Get(key, fallback), args);

    /// <summary>Extremos de las demás paredes y vértices de sala (candidatos de acople por vértice).</summary>
    public static List<PlanPoint> SnapVertices(FloorPlanDto? plan, FloorPlanWallId? except)
    {
        var list = new List<PlanPoint>();
        if (plan is null)
        {
            return list;
        }

        foreach (var w in plan.Walls ?? Array.Empty<FloorPlanWallDto>())
        {
            if (w.Id != except)
            {
                list.Add(w.P1);
                list.Add(w.P2);
            }
        }

        foreach (var r in plan.Rooms)
        {
            if (!r.IsDefault)
            {
                list.AddRange(r.Outline);
            }
        }

        return list;
    }

    /// <summary>Paredes candidatas de acople (todas menos <paramref name="except"/>).</summary>
    public static List<WallSegment> SnapWalls(FloorPlanDto? plan, FloorPlanWallId? except)
        => (plan?.Walls ?? Array.Empty<FloorPlanWallDto>())
            .Where(w => w.Id != except)
            .Select(w => new WallSegment(w.P1, w.P2, w.SweepDeg))
            .ToList();

    /// <summary>Etiqueta localizada del tipo de acople, o nulo.</summary>
    public static string? SnapText(WallSnapKind kind) => kind switch
    {
        WallSnapKind.Vertex => UiText.Get("FloorPlanEditor_WallSnapVertex", "Snap · vértice"),
        WallSnapKind.Wall => UiText.Get("FloorPlanEditor_WallSnapWall", "Snap · pared"),
        _ => null,
    };

    /// <summary>Píldora de cota con tamaño constante en pantalla, anclada en un punto del plano.</summary>
    public static Border Pill(string text, PortBrushPalette palette, double zoom, double x, double y, bool accent = false)
    {
        var pill = new Border
        {
            Padding = new Thickness(6, 2, 6, 2),
            CornerRadius = new CornerRadius(4),
            BorderThickness = new Thickness(1),
            Background = palette.Elevated,
            BorderBrush = accent ? palette.Accent : palette.Border,
            IsHitTestVisible = false,
            RenderTransform = new ScaleTransform { ScaleX = 1 / zoom, ScaleY = 1 / zoom },
            Child = new TextBlock
            {
                Text = text,
                Foreground = palette.TextPrimary,
                FontFamily = palette.MonoFont,
                FontSize = 11,
                FontWeight = FontWeights.SemiBold,
            },
        };
        Canvas.SetLeft(pill, x);
        Canvas.SetTop(pill, y);
        return pill;
    }
}
