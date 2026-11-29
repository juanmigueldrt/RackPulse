using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using RackPulse.Contracts;
using static RackPulse.Data.Reports.PdfReportTheme;

namespace RackPulse.Data.Reports;

/// <summary>
/// Alzados frontal y trasero de un rack lado a lado, de <c>HeightU</c> (arriba) a U1 (abajo): cada equipo ocupa sus
/// unidades <c>PositionU</c>..<c>PositionU + HeightU − 1</c> con color/badge por categoría, nombre, fabricante/modelo,
/// nº de serie, puertos activos y estado PoE.
/// </summary>
internal static class RackElevationPdfComponent
{
    /// <summary>Altura máxima del dibujo (pt) para que el alzado quepa siempre en una página A4 vertical.</summary>
    private const float MaxDrawingHeight = 500f;

    /// <summary>Altura máxima de una U (pt).</summary>
    private const float MaxUnitHeight = 14f;

    /// <summary>Compone los dos alzados y la leyenda de categorías.</summary>
    /// <param name="container">Contenedor.</param>
    /// <param name="rack">Rack.</param>
    public static void ComposeFrontBack(IContainer container, ReportRack rack)
    {
        var heightU = Math.Max(1, rack.HeightU);
        var unit = Math.Min(MaxUnitHeight, MaxDrawingHeight / heightU);
        var slots = BuildSlots(rack);

        container.ShowEntire().Column(col =>
        {
            col.Item().Row(row =>
            {
                row.RelativeItem().Element(c => ComposeFace(c, rack, slots, RackFace.Front, unit));
                row.ConstantItem(14);
                row.RelativeItem().Element(c => ComposeFace(c, rack, slots, RackFace.Back, unit));
            });

            var kinds = rack.Devices.Select(d => d.Kind).Distinct().OrderBy(k => k).ToList();
            if (kinds.Count > 0)
            {
                col.Item().PaddingTop(6).Inlined(inl =>
                {
                    inl.Spacing(8);
                    foreach (var kind in kinds)
                    {
                        inl.Item().Row(r =>
                        {
                            r.ConstantItem(8).Height(8).Background(KindColor(kind)).CornerRadius(2);
                            r.ConstantItem(3);
                            r.AutoItem().Text(KindLabel(kind)).FontSize(7).FontColor(Muted);
                        });
                    }
                });
            }
        });
    }

    /// <summary>Unidades ocupadas (sin contar solapes ni lo que queda fuera del rack).</summary>
    /// <param name="rack">Rack.</param>
    /// <returns>U ocupadas.</returns>
    public static int OccupiedUnits(ReportRack rack) => BuildSlots(rack).Where(s => s.Device is not null).Sum(s => s.Span);

    private static void ComposeFace(IContainer container, ReportRack rack, IReadOnlyList<Slot> slots, RackFace face, float unit)
    {
        container.Column(col =>
        {
            col.Item().PaddingBottom(4).Row(r =>
            {
                r.RelativeItem().Text(face == RackFace.Front ? "Vista frontal" : "Vista trasera").FontSize(9).Bold().FontColor(Ink);
                r.AutoItem().Text($"{rack.HeightU}U").FontSize(8).FontColor(Muted);
            });

            col.Item().Border(1.5f).BorderColor(Ink).Background(Surface).Padding(2).Column(units =>
            {
                foreach (var slot in slots)
                {
                    var height = slot.Span * unit;
                    units.Item().Height(height).Row(r =>
                    {
                        r.ConstantItem(28).BorderRight(0.5f).BorderColor(Line).Element(c => ULabel(c, slot, unit));
                        r.RelativeItem().Element(c =>
                        {
                            if (slot.Device is null)
                            {
                                c.BorderBottom(0.25f).BorderColor(Line);
                            }
                            else
                            {
                                DeviceBlock(c, slot.Device, face, height);
                            }
                        });
                    });
                }
            });
        });
    }

    private static void ULabel(IContainer container, Slot slot, float unit)
    {
        if (unit < 5f) return;
        var label = slot.Span == 1 ? $"U{slot.TopU}" : $"U{slot.TopU - slot.Span + 1}-{slot.TopU}";
        container.AlignMiddle().AlignCenter().ScaleToFit()
            .Text(label).FontSize(Math.Min(6f, unit * 0.55f)).FontColor(Muted);
    }

    private static void DeviceBlock(IContainer container, ReportDevice device, RackFace face, float height)
    {
        container.Padding(0.6f).Background(KindSoft(device.Kind)).Border(0.5f).BorderColor(KindColor(device.Kind)).Row(row =>
        {
            row.ConstantItem(3).Background(KindColor(device.Kind));
            if (height < 5f) return;

            row.RelativeItem().PaddingHorizontal(3).AlignMiddle().ScaleToFit().Column(col =>
            {
                var fontSize = Math.Min(7f, Math.Max(3f, height * 0.5f));
                var multiline = height >= 22f;

                col.Item().Text(t =>
                {
                    t.ClampLines(1);
                    t.Span(device.Name).FontSize(fontSize).SemiBold().FontColor(Ink);
                    t.Span("  " + KindLabel(device.Kind)).FontSize(fontSize - 1).FontColor(KindColor(device.Kind));
                    if (!multiline)
                    {
                        t.Span("  · " + PortSummary(device, face)).FontSize(fontSize - 1).FontColor(Muted);
                        if (face == RackFace.Front && device.PoePorts > 0)
                        {
                            t.Span("  · PoE " + device.PoeActivePorts.ToString(CultureInfo.InvariantCulture) + "/" + device.PoePorts.ToString(CultureInfo.InvariantCulture))
                                .FontSize(fontSize - 1).SemiBold().FontColor(device.PoeActivePorts > 0 ? Ok : Muted);
                        }
                    }
                });

                if (!multiline) return;

                col.Item().Text(t =>
                {
                    t.ClampLines(1);
                    if (face == RackFace.Front)
                    {
                        t.Span(ManufacturerModel(device)).FontSize(fontSize - 1).FontColor(Muted);
                    }
                    else
                    {
                        t.Span("S/N " + (device.SerialNumber ?? "—")).FontSize(fontSize - 1).FontColor(Muted);
                    }
                });

                col.Item().Text(t =>
                {
                    t.ClampLines(1);
                    t.Span(PortSummary(device, face)).FontSize(fontSize - 1).FontColor(Ink);
                    if (face == RackFace.Front && device.PoePorts > 0)
                    {
                        t.Span("  PoE " + device.PoeActivePorts.ToString(CultureInfo.InvariantCulture) + "/" + device.PoePorts.ToString(CultureInfo.InvariantCulture))
                            .FontSize(fontSize - 1).SemiBold().FontColor(device.PoeActivePorts > 0 ? Ok : Muted);
                        if (device.PoeBudgetWatts is { } w)
                        {
                            t.Span(" · " + w.ToString(CultureInfo.InvariantCulture) + " W").FontSize(fontSize - 1).FontColor(Muted);
                        }
                    }
                });
            });
        });
    }

    /// <summary>«Fabricante · Modelo · S/N».</summary>
    /// <param name="device">Equipo.</param>
    /// <returns>Texto.</returns>
    public static string ManufacturerModel(ReportDevice device)
    {
        var parts = new List<string>();
        if (device.Manufacturer != "—") parts.Add(device.Manufacturer);
        if (device.Model != "—") parts.Add(device.Model);
        if (device.SerialNumber is not null) parts.Add("S/N " + device.SerialNumber);
        return parts.Count == 0 ? "Sin datos de fabricante" : string.Join(" · ", parts);
    }

    private static string PortSummary(ReportDevice device, RackFace face)
    {
        var total = face == RackFace.Front ? device.FrontPorts : device.BackPorts;
        var active = face == RackFace.Front ? device.FrontActivePorts : device.BackActivePorts;
        return total == 0
            ? "Sin puertos en esta cara"
            : $"{active.ToString(CultureInfo.InvariantCulture)}/{total.ToString(CultureInfo.InvariantCulture)} puertos activos";
    }

    private static List<Slot> BuildSlots(ReportRack rack)
    {
        var heightU = Math.Max(1, rack.HeightU);
        var owner = new ReportDevice?[heightU + 1];

        // Si dos equipos se solapan (datos inconsistentes) gana el de U más baja; lo que cae fuera del rack se recorta.
        foreach (var device in rack.Devices.OrderBy(d => d.PositionU).ThenBy(d => d.Name, StringComparer.Ordinal))
        {
            var from = Math.Max(1, device.PositionU);
            var to = Math.Min(heightU, device.TopU);
            for (var u = from; u <= to; u++)
            {
                owner[u] ??= device;
            }
        }

        var slots = new List<Slot>();
        var current = heightU;
        while (current >= 1)
        {
            var device = owner[current];
            if (device is null)
            {
                slots.Add(new Slot(current, 1, null));
                current--;
                continue;
            }

            var span = 0;
            while (current - span >= 1 && ReferenceEquals(owner[current - span], device)) span++;
            slots.Add(new Slot(current, span, device));
            current -= span;
        }

        return slots;
    }

    private sealed record Slot(int TopU, int Span, ReportDevice? Device);
}
