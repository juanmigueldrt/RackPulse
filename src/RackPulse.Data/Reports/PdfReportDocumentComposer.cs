using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;
using RackPulse.Contracts;
using RackPulse.Contracts.Reports;
using static RackPulse.Data.Reports.PdfReportTheme;

namespace RackPulse.Data.Reports;

/// <summary>
/// Construye el documento QuestPDF a partir de un <see cref="PdfReportModel"/>: portada, índice con números de página
/// reales (<c>Section</c>/<c>SectionLink</c>/<c>BeginPageNumberOfSection</c>), resumen jerárquico, fichas de rack con
/// alzados, inventario QR, trazas físicas y resumen VLAN/WLAN. Las páginas interiores llevan cabecera y «Página X de Y».
/// </summary>
internal sealed class PdfReportDocumentComposer
{
    private const string ReportTitle = "Informe de infraestructura";
    private const string TocSection = "indice";
    private const string SummarySection = "resumen";
    private const string RacksSection = "racks";
    private const string QrSection = "codigos-qr";
    private const string TracesSection = "trazas";
    private const string NetworksSection = "redes";

    private readonly PdfReportModel _m;
    private readonly QrCodePngHelper _qr;
    private readonly List<(string Id, string Title)> _sections = new();

    /// <summary>Crea el compositor.</summary>
    /// <param name="model">Modelo.</param>
    /// <param name="qr">Generador de QR.</param>
    public PdfReportDocumentComposer(PdfReportModel model, QrCodePngHelper qr)
    {
        _m = model;
        _qr = qr;

        _sections.Add((SummarySection, "Resumen e inventario jerárquico"));
        _sections.Add((RacksSection, model.Request.IncludeFrontBackViews ? "Racks: alzados frontal/trasero e inventario" : "Racks e inventario de equipos"));
        if (model.Request.IncludeQrCodes) _sections.Add((QrSection, "Códigos QR por recurso"));
        if (model.Request.IncludePhysicalTraces) _sections.Add((TracesSection, "Trazas físicas extremo a extremo"));
        if (model.Request.IncludeVlanWlanSummary) _sections.Add((NetworksSection, "Resumen de redes VLAN y WLAN"));
    }

    /// <summary>Crea el documento listo para generar.</summary>
    /// <returns>Documento.</returns>
    public Document Build()
    {
        var landscapeSections = _sections.Where(s => s.Id is TracesSection or NetworksSection).ToList();

        return Document.Create(doc =>
            {
                doc.Page(ComposeCover);

                doc.Page(page =>
                {
                    Chrome(page, PageSizes.A4);
                    page.Content().Column(col =>
                    {
                        col.Item().Element(ComposeToc);
                        col.Item().PageBreak();
                        col.Item().Element(c => ComposeSummary(c, SectionNumber(SummarySection)));
                        col.Item().PageBreak();
                        col.Item().Element(c => ComposeRacks(c, SectionNumber(RacksSection)));
                        if (_m.Request.IncludeQrCodes)
                        {
                            col.Item().PageBreak();
                            col.Item().Element(c => ComposeQrInventory(c, SectionNumber(QrSection)));
                        }
                    });
                });

                if (landscapeSections.Count > 0)
                {
                    doc.Page(page =>
                    {
                        Chrome(page, PageSizes.A4.Landscape());
                        page.Content().Column(col =>
                        {
                            var first = true;
                            if (_m.Request.IncludePhysicalTraces)
                            {
                                col.Item().Element(c => ComposeTraces(c, SectionNumber(TracesSection)));
                                first = false;
                            }

                            if (_m.Request.IncludeVlanWlanSummary)
                            {
                                if (!first) col.Item().PageBreak();
                                col.Item().Element(c => ComposeNetworks(c, SectionNumber(NetworksSection)));
                            }
                        });
                    });
                }
            })
            .WithMetadata(new DocumentMetadata
            {
                Title = $"{ReportTitle} · {ScopeLabel(_m.Scope)} {_m.ResourceName}",
                Author = _m.GeneratedBy,
                Subject = _m.HierarchyPath,
                Creator = "RackPulse",
                Keywords = "RackPulse, infraestructura, rack, trazas, VLAN, WLAN",
            });
    }

    private int SectionNumber(string sectionId) => _sections.FindIndex(s => s.Id == sectionId) + 1;

    // ───────────────────────────── Marco de página ─────────────────────────────

    private void Chrome(PageDescriptor page, PageSize size)
    {
        page.Size(size);
        page.MarginHorizontal(36);
        page.MarginVertical(28);
        page.PageColor(White);
        page.DefaultTextStyle(s => s.FontSize(8.5f).FontColor(Ink));

        page.Header().PaddingBottom(10).Column(col =>
        {
            col.Item().Row(row =>
            {
                row.AutoItem().AlignMiddle().Element(c => Logo(c, 16, 7));
                row.ConstantItem(6);
                row.RelativeItem().AlignMiddle().Text(t =>
                {
                    t.Span("RackPulse").FontSize(9).Bold().FontColor(Ink);
                    t.Span("  ·  " + ReportTitle).FontSize(8.5f).FontColor(Muted);
                });
                row.AutoItem().AlignMiddle().Text($"{ScopeLabel(_m.Scope)}: {_m.ResourceName}").FontSize(8).SemiBold().FontColor(Accent).ClampLines(1);
            });
            col.Item().PaddingTop(5).LineHorizontal(0.75f).LineColor(Line);
        });

        page.Footer().PaddingTop(6).Column(col =>
        {
            col.Item().LineHorizontal(0.5f).LineColor(Line);
            col.Item().PaddingTop(4).Row(row =>
            {
                row.RelativeItem().Text("Generado el " + LocalTime().ToString("dd/MM/yyyy HH:mm", Culture) + " por " + _m.GeneratedBy).FontSize(7).FontColor(Muted).ClampLines(1);
                row.AutoItem().Text(t =>
                {
                    t.DefaultTextStyle(s => s.FontSize(7.5f).FontColor(Muted));
                    t.Span("Página ");
                    t.CurrentPageNumber().SemiBold().FontColor(Ink);
                    t.Span(" de ");
                    t.TotalPages().SemiBold().FontColor(Ink);
                });
            });
        });
    }

    private static void Logo(IContainer container, float size, float fontSize)
        => container.Width(size).Height(size).Background(Accent).CornerRadius(size / 4).AlignCenter().AlignMiddle()
            .Text("RP").FontSize(fontSize).Bold().FontColor(White);

    private DateTimeOffset LocalTime() => TimeZoneInfo.ConvertTime(_m.GeneratedAtUtc, TimeZoneInfo.Local);

    // ───────────────────────────── 1. Portada ─────────────────────────────

    private void ComposeCover(PageDescriptor page)
    {
        page.Size(PageSizes.A4);
        page.Margin(0);
        page.PageColor(White);
        page.DefaultTextStyle(s => s.FontSize(9).FontColor(Ink));

        page.Content().Column(col =>
        {
            col.Item().Background(Ink).PaddingHorizontal(40).PaddingVertical(26).Row(row =>
            {
                row.AutoItem().AlignMiddle().Element(c => Logo(c, 34, 13));
                row.ConstantItem(12);
                row.RelativeItem().AlignMiddle().Column(c =>
                {
                    c.Item().Text("RackPulse").FontSize(22).Bold().FontColor(White);
                    c.Item().Text("Documentación de infraestructura de red").FontSize(9).FontColor(Line);
                });
                row.AutoItem().AlignMiddle().Element(c => Badge(c, "INFORME PDF", White, Accent, 8));
            });
            col.Item().Height(4).Background(Accent);

            col.Item().PaddingHorizontal(40).PaddingTop(34).Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Row(r => r.AutoItem().Element(x => Badge(x, ScopeLabel(_m.Scope).ToUpper(Culture), Accent, AccentSoft, 9)));
                    c.Item().PaddingTop(12).Text(ReportTitle).FontSize(12).FontColor(Muted);
                    c.Item().PaddingTop(2).Text(_m.ResourceName).FontSize(26).Bold().FontColor(Ink);
                    c.Item().PaddingTop(4).Text(_m.HierarchyPath).FontSize(10).FontColor(Muted);

                    c.Item().PaddingTop(20).Table(table =>
                    {
                        table.ColumnsDefinition(cd =>
                        {
                            cd.ConstantColumn(120);
                            cd.RelativeColumn();
                        });

                        void Meta(string key, string value)
                        {
                            table.Cell().BorderBottom(0.5f).BorderColor(Line).PaddingVertical(4).Text(key).FontSize(8.5f).FontColor(Muted);
                            table.Cell().BorderBottom(0.5f).BorderColor(Line).PaddingVertical(4).Text(value).FontSize(8.5f).SemiBold().FontColor(Ink);
                        }

                        Meta("Fecha (UTC)", _m.GeneratedAtUtc.UtcDateTime.ToString("dd/MM/yyyy HH:mm 'UTC'", Culture));
                        var local = LocalTime();
                        Meta("Fecha (hora local)", local.ToString("dd/MM/yyyy HH:mm", Culture) + " (UTC" + local.ToString("zzz", CultureInfo.InvariantCulture) + ")");
                        Meta("Generado por", _m.GeneratedBy);
                        Meta("Alcance", ScopeLabel(_m.Scope));
                        if (_m.Site is { } site)
                        {
                            Meta("Local", site.Name);
                            var address = string.Join(", ", new[] { site.Address, site.City }.Where(x => x != "—"));
                            if (address.Length > 0) Meta("Dirección", address);
                        }

                        Meta("Identificador", _m.ResourceId.ToString("D"));
                    });
                });

                row.ConstantItem(24);
                row.ConstantItem(140).Column(c =>
                {
                    var uri = QrCodePngHelper.ScopeUri(_m.Scope, _m.ResourceId);
                    c.Item().Border(0.75f).BorderColor(Line).CornerRadius(6).Padding(8).Column(q =>
                    {
                        q.Item().Height(120).AlignCenter().Image(_qr.GetPng(uri, 10)).FitArea();
                        q.Item().PaddingTop(4).AlignCenter().Text("Escanear para abrir en RackPulse").FontSize(6.5f).FontColor(Muted);
                    });
                    c.Item().PaddingTop(4).AlignCenter().Text(t => t.Span(uri).FontSize(5.5f).FontColor(Muted).WrapAnywhere());
                });
            });

            col.Item().PaddingHorizontal(40).PaddingTop(30).Text("Resumen del alcance").FontSize(11).Bold().FontColor(Ink);
            col.Item().PaddingHorizontal(36).PaddingTop(6).Element(ComposeKpis);

            col.Item().PaddingHorizontal(40).PaddingTop(22).Column(c =>
            {
                c.Item().Text("Contenido del informe").FontSize(9).Bold().FontColor(Ink);
                foreach (var section in _sections)
                {
                    c.Item().PaddingTop(2).Text("•  " + section.Title).FontSize(8.5f).FontColor(Muted);
                }
            });
        });

        page.Footer().PaddingHorizontal(40).PaddingBottom(22).Column(c =>
        {
            c.Item().LineHorizontal(0.5f).LineColor(Line);
            c.Item().PaddingTop(5).Text("Documento generado automáticamente por RackPulse a partir de la base de datos local. Uso interno.")
                .FontSize(7).FontColor(Muted);
        });
    }

    private void ComposeKpis(IContainer container)
    {
        var used = _m.UsedPorts;
        var free = _m.FreePorts;
        var total = used + free;
        var occupancy = total == 0 ? 0 : (int)Math.Round(100.0 * used / total);
        var kpis = new (string Value, string Label, string Hint)[]
        {
            (Number(_m.Floors.Count), "Plantas", _m.Site is null ? "—" : _m.Site.Name),
            (Number(_m.Rooms.Count(r => !r.IsDefault)), "Salas", "Habitaciones con contorno"),
            (Number(_m.Racks.Count), "Racks", Number(_m.Racks.Sum(r => r.HeightU)) + " U totales"),
            (Number(_m.DeviceCount), "Equipos", "Montados en rack"),
            (Number(used), "Puertos usados", occupancy.ToString(CultureInfo.InvariantCulture) + " % de ocupación"),
            (Number(free), "Puertos libres", "De " + Number(total) + " puertos"),
            (_m.Request.IncludePhysicalTraces ? Number(_m.Traces.Count) : "—", "Enlaces / trazas", "Extremo a extremo"),
            (_m.Request.IncludeVlanWlanSummary ? Number(_m.Vlans.Count) + " / " + Number(_m.Wlans.Count) : "—", "VLAN / WLAN", "Redes asociadas"),
        };

        container.Table(table =>
        {
            table.ColumnsDefinition(cd =>
            {
                for (var i = 0; i < 4; i++) cd.RelativeColumn();
            });

            foreach (var k in kpis)
            {
                table.Cell().Padding(4).Background(Surface).Border(0.5f).BorderColor(Line).CornerRadius(5).Padding(10).Column(c =>
                {
                    c.Item().Text(k.Value).FontSize(18).Bold().FontColor(Accent).ClampLines(1);
                    c.Item().Text(k.Label).FontSize(8.5f).SemiBold().FontColor(Ink);
                    c.Item().Text(k.Hint).FontSize(7).FontColor(Muted).ClampLines(1);
                });
            }
        });
    }

    // ───────────────────────────── 2. Índice ─────────────────────────────

    private void ComposeToc(IContainer container)
    {
        container.Section(TocSection).Column(col =>
        {
            col.Item().PaddingBottom(10).Column(c =>
            {
                c.Item().Text("Índice").FontSize(18).Bold().FontColor(Ink);
                c.Item().PaddingTop(6).LineHorizontal(1).LineColor(Line);
            });

            for (var i = 0; i < _sections.Count; i++)
            {
                var (id, title) = _sections[i];
                col.Item().SectionLink(id).PaddingVertical(4).Row(row =>
                {
                    row.ConstantItem(22).Text((i + 1).ToString(CultureInfo.InvariantCulture) + ".").FontSize(10).Bold().FontColor(Accent);
                    row.RelativeItem().Text(title).FontSize(10).SemiBold().FontColor(Ink);
                    row.AutoItem().Text(t => t.BeginPageNumberOfSection(id).FontSize(10).SemiBold().FontColor(Ink));
                });

                if (id == RacksSection)
                {
                    foreach (var rack in _m.Racks)
                    {
                        col.Item().SectionLink(RackAnchor(rack.Id)).PaddingLeft(22).PaddingVertical(1.5f).Row(row =>
                        {
                            row.RelativeItem().Text(t =>
                            {
                                t.ClampLines(1);
                                t.Span(rack.Name).FontSize(8.5f).FontColor(Ink);
                                t.Span("   " + rack.Path).FontSize(7.5f).FontColor(Muted);
                            });
                            row.AutoItem().Text(t => t.BeginPageNumberOfSection(RackAnchor(rack.Id)).FontSize(8.5f).FontColor(Muted));
                        });
                    }
                }
            }

            // Recursos incluidos (árbol local → plantas → salas → racks).
            col.Item().PaddingTop(18).Text("Recursos incluidos").FontSize(12).Bold().FontColor(Ink);
            col.Item().PaddingTop(6).Element(ComposeResourceTree);
        });
    }

    private void ComposeResourceTree(IContainer container)
    {
        container.Background(Surface).Border(0.5f).BorderColor(Line).CornerRadius(4).Padding(10).Column(col =>
        {
            col.Spacing(2);
            if (_m.Site is { } site)
            {
                col.Item().Text(t =>
                {
                    t.Span("Local  ").FontSize(7.5f).FontColor(Accent).SemiBold();
                    t.Span(site.Name).FontSize(9).SemiBold();
                });
            }

            foreach (var floor in _m.Floors)
            {
                col.Item().PaddingLeft(12).Text(t =>
                {
                    t.Span("Planta  ").FontSize(7.5f).FontColor(Accent).SemiBold();
                    t.Span(floor.Name).FontSize(8.5f).SemiBold();
                    t.Span($"  (nivel {floor.Level.ToString(CultureInfo.InvariantCulture)})").FontSize(7.5f).FontColor(Muted);
                });

                foreach (var room in _m.Rooms.Where(r => r.FloorId == floor.Id))
                {
                    var racks = _m.Racks.Where(r => r.RoomId == room.Id).ToList();
                    col.Item().PaddingLeft(24).Text(t =>
                    {
                        t.Span("Sala  ").FontSize(7.5f).FontColor(Accent).SemiBold();
                        t.Span(room.IsDefault ? room.Name + " (sin sala asignada)" : room.Name).FontSize(8.5f);
                        t.Span($"  · {room.Category} · {racks.Count.ToString(CultureInfo.InvariantCulture)} rack(s)").FontSize(7.5f).FontColor(Muted);
                    });
                    foreach (var rack in racks) RackLine(col, rack, 36);
                }

                var roomIds = _m.Rooms.Select(r => r.Id).ToHashSet();
                foreach (var rack in _m.Racks.Where(r => r.FloorId == floor.Id && (r.RoomId is null || !roomIds.Contains(r.RoomId.Value))))
                {
                    RackLine(col, rack, 24);
                }
            }

            var floorIds = _m.Floors.Select(f => f.Id).ToHashSet();
            foreach (var rack in _m.Racks.Where(r => r.FloorId is null || !floorIds.Contains(r.FloorId.Value)))
            {
                RackLine(col, rack, 12);
            }

            if (_m.Site is null && _m.Floors.Count == 0 && _m.Racks.Count == 0)
            {
                col.Item().Text("Sin recursos contenidos en el alcance.").FontSize(8.5f).Italic().FontColor(Muted);
            }
        });
    }

    private static void RackLine(ColumnDescriptor col, ReportRack rack, float indent)
        => col.Item().PaddingLeft(indent).SectionLink(RackAnchor(rack.Id)).Text(t =>
        {
            t.Span("Rack  ").FontSize(7.5f).FontColor(Accent).SemiBold();
            t.Span(rack.Name).FontSize(8.5f).SemiBold();
            t.Span($"  · {rack.HeightU.ToString(CultureInfo.InvariantCulture)}U · {rack.Devices.Count.ToString(CultureInfo.InvariantCulture)} equipo(s)").FontSize(7.5f).FontColor(Muted);
        });

    private static string RackAnchor(Guid id) => "rack-" + id.ToString("N");

    // ───────────────────────────── 3. Resumen jerárquico ─────────────────────────────

    private void ComposeSummary(IContainer container, int number)
    {
        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, SummarySection, number, "Resumen e inventario jerárquico",
                $"{ScopeLabel(_m.Scope)} «{_m.ResourceName}» · {_m.HierarchyPath}"));

            if (_m.Site is { } site)
            {
                col.Item().PaddingBottom(10).Background(Surface).Border(0.5f).BorderColor(Line).CornerRadius(4).Padding(10).Row(row =>
                {
                    void Field(string key, string value) => row.RelativeItem().Column(c =>
                    {
                        c.Item().Text(key).FontSize(7).FontColor(Muted);
                        c.Item().Text(value).FontSize(9).SemiBold();
                    });
                    Field("Local", site.Name);
                    Field("Dirección", site.Address);
                    Field("Ciudad", site.City);
                    Field("Estado", site.Status);
                });
            }

            // Plantas y salas.
            col.Item().PaddingTop(4).PaddingBottom(4).Text("Plantas y salas").FontSize(11).Bold();
            if (_m.Floors.Count == 0)
            {
                col.Item().Element(c => Empty(c, "El recurso no está colocado en ninguna planta."));
            }
            else
            {
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(cd =>
                    {
                        cd.RelativeColumn(2.2f);
                        cd.ConstantColumn(40);
                        cd.RelativeColumn(4);
                        cd.ConstantColumn(45);
                        cd.ConstantColumn(50);
                    });
                    table.Header(h =>
                    {
                        h.Cell().Element(HeaderCell).Text("Planta");
                        h.Cell().Element(HeaderCell).Text("Nivel");
                        h.Cell().Element(HeaderCell).Text("Salas");
                        h.Cell().Element(HeaderCell).AlignRight().Text("Racks");
                        h.Cell().Element(HeaderCell).AlignRight().Text("Equipos");
                    });
                    foreach (var floor in _m.Floors)
                    {
                        var rooms = _m.Rooms.Where(r => r.FloorId == floor.Id).ToList();
                        var racks = _m.Racks.Where(r => r.FloorId == floor.Id).ToList();
                        table.Cell().Element(BodyCell).Text(floor.Name).SemiBold();
                        table.Cell().Element(BodyCell).Text(floor.Level.ToString(CultureInfo.InvariantCulture));
                        table.Cell().Element(BodyCell).Text(rooms.Count == 0 ? "—" : string.Join(", ", rooms.Select(r => r.IsDefault ? r.Name + " (por defecto)" : r.Name)));
                        table.Cell().Element(BodyCell).AlignRight().Text(Number(racks.Count));
                        table.Cell().Element(BodyCell).AlignRight().Text(Number(racks.Sum(r => r.Devices.Count)));
                    }
                });
            }

            // Racks.
            col.Item().PaddingTop(14).PaddingBottom(4).Text("Racks incluidos").FontSize(11).Bold();
            if (_m.Racks.Count == 0)
            {
                col.Item().Element(c => Empty(c, "No hay racks dentro de este alcance."));
                return;
            }

            col.Item().Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    cd.RelativeColumn(2);
                    cd.RelativeColumn(3.4f);
                    cd.ConstantColumn(38);
                    cd.ConstantColumn(52);
                    cd.ConstantColumn(44);
                    cd.ConstantColumn(44);
                    cd.ConstantColumn(44);
                    cd.ConstantColumn(28);
                });
                table.Header(h =>
                {
                    h.Cell().Element(HeaderCell).Text("Rack");
                    h.Cell().Element(HeaderCell).Text("Ubicación");
                    h.Cell().Element(HeaderCell).AlignRight().Text("Altura");
                    h.Cell().Element(HeaderCell).AlignRight().Text("U ocupadas");
                    h.Cell().Element(HeaderCell).AlignRight().Text("Equipos");
                    h.Cell().Element(HeaderCell).AlignRight().Text("P. usados");
                    h.Cell().Element(HeaderCell).AlignRight().Text("P. libres");
                    h.Cell().Element(HeaderCell).AlignRight().Text("Pág.");
                });
                foreach (var rack in _m.Racks)
                {
                    table.Cell().Element(BodyCell).SectionLink(RackAnchor(rack.Id)).Text(rack.Name).SemiBold().FontColor(Accent);
                    table.Cell().Element(BodyCell).Text(rack.Path).FontColor(Muted);
                    table.Cell().Element(BodyCell).AlignRight().Text($"{rack.HeightU}U");
                    table.Cell().Element(BodyCell).AlignRight().Text($"{RackElevationPdfComponent.OccupiedUnits(rack)}/{rack.HeightU}");
                    table.Cell().Element(BodyCell).AlignRight().Text(Number(rack.Devices.Count));
                    table.Cell().Element(BodyCell).AlignRight().Text(Number(rack.Devices.Sum(d => d.UsedPorts)));
                    table.Cell().Element(BodyCell).AlignRight().Text(Number(rack.Devices.Sum(d => d.FreePorts)));
                    table.Cell().Element(BodyCell).AlignRight().Text(t => t.BeginPageNumberOfSection(RackAnchor(rack.Id)));
                }
            });
        });
    }

    // ───────────────────────────── 4. Racks ─────────────────────────────

    private void ComposeRacks(IContainer container, int number)
    {
        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, RacksSection, number,
                _m.Request.IncludeFrontBackViews ? "Racks: alzados frontal/trasero e inventario" : "Racks e inventario de equipos",
                $"{Number(_m.Racks.Count)} rack(s) · {Number(_m.DeviceCount)} equipo(s)"));

            if (_m.Racks.Count == 0)
            {
                col.Item().Element(c => Empty(c, "No hay racks dentro de este alcance."));
                return;
            }

            for (var i = 0; i < _m.Racks.Count; i++)
            {
                var rack = _m.Racks[i];
                if (i > 0) col.Item().PageBreak();
                col.Item().Section(RackAnchor(rack.Id)).Element(c => ComposeRackSheet(c, rack));
            }
        });
    }

    private void ComposeRackSheet(IContainer container, ReportRack rack)
    {
        container.Column(col =>
        {
            col.Item().Row(row =>
            {
                row.RelativeItem().Column(c =>
                {
                    c.Item().Row(r =>
                    {
                        r.AutoItem().Element(x => Badge(x, "RACK", Accent, AccentSoft));
                        r.ConstantItem(6);
                        r.RelativeItem().Text(rack.Name).FontSize(14).Bold();
                    });
                    c.Item().PaddingTop(3).Text(rack.Path).FontSize(8).FontColor(Muted);
                    if (rack.Location != "—") c.Item().Text("Ubicación: " + rack.Location).FontSize(8).FontColor(Muted);
                    c.Item().PaddingTop(4).Text(t =>
                    {
                        t.DefaultTextStyle(s => s.FontSize(8));
                        t.Span($"{rack.HeightU}U").SemiBold();
                        t.Span($"  ·  {RackElevationPdfComponent.OccupiedUnits(rack)} U ocupadas  ·  {Number(rack.Devices.Count)} equipo(s)  ·  ");
                        t.Span($"{Number(rack.Devices.Sum(d => d.UsedPorts))} puertos usados").FontColor(Ok).SemiBold();
                        t.Span(" / ");
                        t.Span($"{Number(rack.Devices.Sum(d => d.FreePorts))} libres").FontColor(Muted);
                    });
                });

                if (_m.Request.IncludeQrCodes)
                {
                    row.ConstantItem(10);
                    row.ConstantItem(62).Column(q =>
                    {
                        q.Item().Height(56).AlignCenter().Image(_qr.GetPng(QrCodePngHelper.ResourceUri("rack", rack.Id), 6)).FitArea();
                        q.Item().AlignCenter().Text("QR del rack").FontSize(6).FontColor(Muted);
                    });
                }
            });

            col.Item().PaddingTop(6).LineHorizontal(0.5f).LineColor(Line);

            if (_m.Request.IncludeFrontBackViews)
            {
                col.Item().PaddingTop(10).Element(c => RackElevationPdfComponent.ComposeFrontBack(c, rack));
            }

            col.Item().PaddingTop(12).PaddingBottom(4).Text("Inventario de equipos").FontSize(10).Bold();
            if (rack.Devices.Count == 0)
            {
                col.Item().Element(c => Empty(c, "Rack sin equipos montados."));
                return;
            }

            col.Item().Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    cd.ConstantColumn(38);
                    cd.RelativeColumn(2.2f);
                    cd.ConstantColumn(50);
                    cd.RelativeColumn(2.4f);
                    cd.RelativeColumn(1.5f);
                    cd.ConstantColumn(46);
                    cd.ConstantColumn(46);
                    cd.ConstantColumn(40);
                    cd.ConstantColumn(40);
                });
                table.Header(h =>
                {
                    h.Cell().Element(HeaderCell).Text("U");
                    h.Cell().Element(HeaderCell).Text("Equipo");
                    h.Cell().Element(HeaderCell).Text("Tipo");
                    h.Cell().Element(HeaderCell).Text("Fabricante / modelo");
                    h.Cell().Element(HeaderCell).Text("Nº serie");
                    h.Cell().Element(HeaderCell).Text("Compra");
                    h.Cell().Element(HeaderCell).Text("En servicio");
                    h.Cell().Element(HeaderCell).AlignRight().Text("Puertos");
                    h.Cell().Element(HeaderCell).AlignRight().Text("PoE");
                });

                foreach (var d in rack.Devices)
                {
                    var range = d.HeightU <= 1 ? $"U{d.PositionU}" : $"U{d.PositionU}-{d.TopU}";
                    var outOfRack = d.TopU > rack.HeightU;
                    table.Cell().Element(BodyCell).Text(range).FontColor(outOfRack ? Error : Ink);
                    table.Cell().Element(BodyCell).Text(d.Name).SemiBold();
                    table.Cell().Element(BodyCell).Element(c => Badge(c, KindLabel(d.Kind), KindColor(d.Kind), KindSoft(d.Kind), 6.5f));
                    table.Cell().Element(BodyCell).Text(JoinNonEmpty(d.Manufacturer, d.Model));
                    table.Cell().Element(BodyCell).Text(d.SerialNumber ?? "—");
                    table.Cell().Element(BodyCell).Text(Date(d.PurchaseDate));
                    table.Cell().Element(BodyCell).Text(Date(d.CommissionDate));
                    table.Cell().Element(BodyCell).AlignRight().Text($"{d.FrontActivePorts + d.BackActivePorts}/{d.FrontPorts + d.BackPorts}");
                    table.Cell().Element(BodyCell).AlignRight().Text(d.PoePorts == 0
                            ? "—"
                            : d.PoeBudgetWatts is { } w ? $"{d.PoeActivePorts}/{d.PoePorts} · {w} W" : $"{d.PoeActivePorts}/{d.PoePorts}")
                        .FontColor(d.PoeActivePorts > 0 ? Ok : Muted);
                }
            });

            col.Item().PaddingTop(3).Text("Puertos: activos (Up) / totales en ambas caras. PoE: puertos PoE activos / con PoE y presupuesto del equipo.")
                .FontSize(6.5f).FontColor(Muted);
        });
    }

    private static string JoinNonEmpty(params string[] parts)
    {
        var list = parts.Where(p => !string.IsNullOrWhiteSpace(p) && p != "—").ToList();
        return list.Count == 0 ? "—" : string.Join(" · ", list);
    }

    // ───────────────────────────── 5. Códigos QR ─────────────────────────────

    private void ComposeQrInventory(IContainer container, int number)
    {
        var items = new List<(string Kind, string Name, string Context, string Uri)>();
        if (_m.Site is { } site && _m.Scope == PdfReportScopeKind.Site)
        {
            items.Add(("Sitio", site.Name, site.City, QrCodePngHelper.ResourceUri("site", site.Id)));
        }

        if (_m.Scope is PdfReportScopeKind.Site or PdfReportScopeKind.Floor)
        {
            items.AddRange(_m.Floors.Select(f => ("Planta", f.Name, $"Nivel {f.Level}", QrCodePngHelper.ResourceUri("floor", f.Id))));
        }

        if (_m.Scope != PdfReportScopeKind.Rack)
        {
            items.AddRange(_m.Rooms.Where(r => !r.IsDefault).Select(r => ("Sala", r.Name, r.Category, QrCodePngHelper.ResourceUri("room", r.Id))));
        }

        foreach (var rack in _m.Racks)
        {
            items.Add(("Rack", rack.Name, $"{rack.HeightU}U · {rack.Devices.Count} equipo(s)", QrCodePngHelper.ResourceUri("rack", rack.Id)));
            items.AddRange(rack.Devices.Select(d => ("Equipo", d.Name, $"{rack.Name} · U{d.PositionU}", QrCodePngHelper.ResourceUri("device", d.Id))));
        }

        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, QrSection, number, "Códigos QR por recurso",
                "Etiquetas QR imprimibles. Cada código abre el recurso en RackPulse mediante su URI rackpulse://<tipo>/<id>."));

            if (items.Count == 0)
            {
                col.Item().Element(c => Empty(c, "No hay recursos para etiquetar en este alcance."));
                return;
            }

            col.Item().Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    for (var i = 0; i < 4; i++) cd.RelativeColumn();
                });

                foreach (var item in items)
                {
                    table.Cell().Padding(3).ShowEntire().Border(0.5f).BorderColor(Line).CornerRadius(4).Padding(6).Column(c =>
                    {
                        c.Item().Height(78).AlignCenter().Image(_qr.GetPng(item.Uri, 6)).FitArea();
                        c.Item().PaddingTop(3).Row(r => r.AutoItem().Element(x => Badge(x, item.Kind, Accent, AccentSoft, 6.5f)));
                        c.Item().PaddingTop(2).Text(item.Name).FontSize(8).SemiBold().ClampLines(2);
                        c.Item().Text(item.Context).FontSize(6.5f).FontColor(Muted).ClampLines(1);
                        c.Item().PaddingTop(1).Text(t => t.Span(item.Uri).FontSize(5).FontColor(Muted).WrapAnywhere());
                    });
                }
            });
        });
    }

    // ───────────────────────────── 6. Trazas ─────────────────────────────

    private void ComposeTraces(IContainer container, int number)
    {
        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, TracesSection, number, "Trazas físicas extremo a extremo",
                "Puerto de origen → latiguillo → patch panel → cableado estructurado → roseta → equipo final (motor de trazabilidad + enlaces de la base de datos)."));

            if (_m.Traces.Count == 0)
            {
                col.Item().Element(c => Empty(c, "No hay trazas físicas documentadas en este alcance."));
                return;
            }

            var up = _m.Traces.Count(t => t.State == PortLinkState.Up);
            var down = _m.Traces.Count(t => t.State == PortLinkState.Down);
            var incomplete = _m.Traces.Count(t => t.Completeness is { } c && c != TraceCompleteness.Complete);
            col.Item().PaddingBottom(8).Row(row =>
            {
                row.AutoItem().Element(c => Badge(c, $"{Number(_m.Traces.Count)} trazas", Accent, AccentSoft, 8));
                row.ConstantItem(6);
                row.AutoItem().Element(c => Badge(c, $"{Number(up)} Up", Ok, OkSoft, 8));
                row.ConstantItem(6);
                row.AutoItem().Element(c => Badge(c, $"{Number(down)} Down", Error, ErrorSoft, 8));
                if (incomplete > 0)
                {
                    row.ConstantItem(6);
                    row.AutoItem().Element(c => Badge(c, $"{Number(incomplete)} incompletas", Warn, WarnSoft, 8));
                }
            });

            col.Item().Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    cd.RelativeColumn(2.6f);
                    cd.RelativeColumn(3.4f);
                    cd.RelativeColumn(2.6f);
                    cd.ConstantColumn(56);
                    cd.ConstantColumn(40);
                    cd.ConstantColumn(56);
                    cd.ConstantColumn(48);
                });
                table.Header(h =>
                {
                    h.Cell().Element(HeaderCell).Text("Origen (rack / equipo / puerto)");
                    h.Cell().Element(HeaderCell).Text("Ruta / patch panels intermedios");
                    h.Cell().Element(HeaderCell).Text("Destino (puerto / roseta / equipo final)");
                    h.Cell().Element(HeaderCell).Text("Cable / medio");
                    h.Cell().Element(HeaderCell).AlignRight().Text("Longitud");
                    h.Cell().Element(HeaderCell).Text("VLAN");
                    h.Cell().Element(HeaderCell).Text("Estado");
                });

                foreach (var tr in _m.Traces)
                {
                    table.Cell().Element(BodyCell).Column(c =>
                    {
                        c.Item().Text(tr.OriginDevice + " · " + tr.OriginPort).SemiBold();
                        c.Item().Text(tr.OriginRack).FontSize(6.5f).FontColor(Muted);
                    });
                    table.Cell().Element(BodyCell).Text(tr.Route).FontColor(tr.Route == "Directo" ? Muted : Ink);
                    table.Cell().Element(BodyCell).Column(c =>
                    {
                        c.Item().Text(tr.Destination);
                        if (tr.Completeness is { } comp && comp != TraceCompleteness.Complete)
                        {
                            c.Item().Text(CompletenessLabel(comp)).FontSize(6.5f).SemiBold().FontColor(Warn);
                        }
                    });
                    table.Cell().Element(BodyCell).Text(tr.Medium);
                    table.Cell().Element(BodyCell).AlignRight().Text(tr.LengthM is { } l ? l.ToString("0.#", Culture) + " m" : "—");
                    table.Cell().Element(BodyCell).Text(tr.Vlan);
                    table.Cell().Element(BodyCell).Element(c => StateBadge(c, tr));
                }
            });
        });
    }

    private static void StateBadge(IContainer container, ReportTrace trace)
    {
        if (trace.Faulty)
        {
            Badge(container, "Avería", Error, ErrorSoft, 6.5f);
            return;
        }

        switch (trace.State)
        {
            case PortLinkState.Up:
                Badge(container, "Up", Ok, OkSoft, 6.5f);
                break;
            case PortLinkState.Down:
                Badge(container, "Down", Error, ErrorSoft, 6.5f);
                break;
            case PortLinkState.Disabled:
                Badge(container, "Deshabilitado", Muted, Surface, 6.5f);
                break;
            default:
                Badge(container, "Libre", Muted, Surface, 6.5f);
                break;
        }
    }

    private static string CompletenessLabel(TraceCompleteness completeness) => completeness switch
    {
        TraceCompleteness.MissingPatchCord => "Incompleta: falta latiguillo",
        TraceCompleteness.NoWallOutlet => "Incompleta: sin roseta",
        TraceCompleteness.NoEndpoint => "Incompleta: sin equipo final",
        TraceCompleteness.Free => "Puerto libre",
        _ => "Completa",
    };

    // ───────────────────────────── 7. VLAN / WLAN ─────────────────────────────

    private void ComposeNetworks(IContainer container, int number)
    {
        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, NetworksSection, number, "Resumen de redes VLAN y WLAN",
                "Redes cableadas e inalámbricas con puertos, rosetas o radios asignados dentro del alcance."));

            col.Item().PaddingBottom(4).Text("Redes cableadas (LAN / VLAN)").FontSize(11).Bold();
            if (_m.Vlans.Count == 0)
            {
                col.Item().Element(c => Empty(c, "No hay VLAN asociadas a los puertos o planos de este alcance."));
            }
            else
            {
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(cd =>
                    {
                        cd.ConstantColumn(50);
                        cd.RelativeColumn(2);
                        cd.RelativeColumn(1.5f);
                        cd.RelativeColumn(1.3f);
                        cd.RelativeColumn(3);
                        cd.ConstantColumn(46);
                        cd.ConstantColumn(46);
                        cd.ConstantColumn(56);
                    });
                    table.Header(h =>
                    {
                        h.Cell().Element(HeaderCell).Text("VLAN ID");
                        h.Cell().Element(HeaderCell).Text("Nombre");
                        h.Cell().Element(HeaderCell).Text("Subred / CIDR");
                        h.Cell().Element(HeaderCell).Text("Gateway");
                        h.Cell().Element(HeaderCell).Text("Uso / descripción");
                        h.Cell().Element(HeaderCell).AlignRight().Text("Puertos");
                        h.Cell().Element(HeaderCell).AlignRight().Text("Equipos");
                        h.Cell().Element(HeaderCell).AlignRight().Text("Asig. plano");
                    });
                    foreach (var v in _m.Vlans)
                    {
                        table.Cell().Element(BodyCell).Element(c => Badge(c,
                            v.VlanTag is { } tag ? tag.ToString(CultureInfo.InvariantCulture) : "LAN",
                            Accent, AccentSoft, 7));
                        table.Cell().Element(BodyCell).Text(v.Name).SemiBold();
                        table.Cell().Element(BodyCell).Text(v.Cidr);
                        table.Cell().Element(BodyCell).Text(v.Gateway ?? "—");
                        table.Cell().Element(BodyCell).Text(v.Description ?? "—").FontColor(Muted);
                        table.Cell().Element(BodyCell).AlignRight().Text(Number(v.PortCount));
                        table.Cell().Element(BodyCell).AlignRight().Text(Number(v.DeviceCount));
                        table.Cell().Element(BodyCell).AlignRight().Text(Number(v.AssignmentCount));
                    }
                });
            }

            col.Item().PaddingTop(16).PaddingBottom(4).Text("Redes inalámbricas (WLAN)").FontSize(11).Bold();
            if (_m.Wlans.Count == 0)
            {
                col.Item().Element(c => Empty(c, "No hay redes WLAN vinculadas a las VLAN de este alcance."));
                return;
            }

            col.Item().Table(table =>
            {
                table.ColumnsDefinition(cd =>
                {
                    cd.RelativeColumn(2);
                    cd.ConstantColumn(70);
                    cd.ConstantColumn(90);
                    cd.RelativeColumn(2);
                    cd.RelativeColumn(2);
                });
                table.Header(h =>
                {
                    h.Cell().Element(HeaderCell).Text("SSID");
                    h.Cell().Element(HeaderCell).Text("Banda");
                    h.Cell().Element(HeaderCell).Text("Seguridad");
                    h.Cell().Element(HeaderCell).Text("VLAN");
                    h.Cell().Element(HeaderCell).Text("Estado / cobertura");
                });
                foreach (var w in _m.Wlans)
                {
                    table.Cell().Element(BodyCell).Text(w.Ssid).SemiBold();
                    table.Cell().Element(BodyCell).Text(BandLabel(w.Band));
                    table.Cell().Element(BodyCell).Element(c => Badge(c, SecurityLabel(w.Security),
                        w.Security == WlanSecurity.Open ? Error : Ok,
                        w.Security == WlanSecurity.Open ? ErrorSoft : OkSoft, 6.5f));
                    table.Cell().Element(BodyCell).Text(w.VlanTag is { } tag ? $"{w.NetworkName} (VLAN {tag})" : w.NetworkName);
                    table.Cell().Element(BodyCell).Text(
                        (w.Hidden ? "SSID oculto" : "SSID visible") + " · " +
                        (w.WirelessAssignments == 0 ? "sin radios AP asignadas en el alcance" : $"{w.WirelessAssignments} radio(s) AP en el alcance"));
                }
            });
        });
    }
}
