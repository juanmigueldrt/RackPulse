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
    private static string ReportTitle => T("Pdf_ReportTitle");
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

        _sections.Add((SummarySection, T("Pdf_Section_Summary")));
        _sections.Add((RacksSection, model.Request.IncludeFrontBackViews ? T("Pdf_Section_RacksViews") : T("Pdf_Section_Racks")));
        if (model.Request.IncludeQrCodes) _sections.Add((QrSection, T("Pdf_Section_Qr")));
        if (model.Request.IncludePhysicalTraces) _sections.Add((TracesSection, T("Pdf_Section_Traces")));
        if (model.Request.IncludeVlanWlanSummary) _sections.Add((NetworksSection, T("Pdf_Section_Networks")));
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
                Keywords = T("Pdf_Keywords"),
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
                row.RelativeItem().Text(TF("Pdf_Footer_Generated", LocalTime().ToString(T("Pdf_DateTimeFormat"), Culture), _m.GeneratedBy)).FontSize(7).FontColor(Muted).ClampLines(1);
                row.AutoItem().Text(t =>
                {
                    t.DefaultTextStyle(s => s.FontSize(7.5f).FontColor(Muted));
                    t.Span(T("Pdf_Page"));
                    t.CurrentPageNumber().SemiBold().FontColor(Ink);
                    t.Span(T("Pdf_PageOf"));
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
                    c.Item().Text(T("Pdf_Cover_Subtitle")).FontSize(9).FontColor(Line);
                });
                row.AutoItem().AlignMiddle().Element(c => Badge(c, T("Pdf_Cover_Badge"), White, Accent, 8));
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

                        Meta(T("Pdf_Meta_DateUtc"), _m.GeneratedAtUtc.UtcDateTime.ToString(T("Pdf_DateTimeFormat"), Culture) + " UTC");
                        var local = LocalTime();
                        Meta(T("Pdf_Meta_DateLocal"), local.ToString(T("Pdf_DateTimeFormat"), Culture) + " (UTC" + local.ToString("zzz", CultureInfo.InvariantCulture) + ")");
                        Meta(T("Pdf_Meta_GeneratedBy"), _m.GeneratedBy);
                        Meta(T("Pdf_Meta_Scope"), ScopeLabel(_m.Scope));
                        if (_m.Site is { } site)
                        {
                            Meta(T("Pdf_Site"), site.Name);
                            var address = string.Join(", ", new[] { site.Address, site.City }.Where(x => x != "—"));
                            if (address.Length > 0) Meta(T("Pdf_Address"), address);
                            // ORC-236: categoría del local (Restaurante, Oficina…) en el idioma del informe.
                            if (!string.IsNullOrWhiteSpace(site.Category))
                            {
                                var category = RackPulse.Contracts.Catalogs.SiteCategoryCatalog.Get(site.Category);
                                Meta(T("Pdf_SiteCategoryLabel"), category is null ? site.Category : T(category.PdfTextKey));
                            }
                        }

                        Meta(T("Pdf_Identifier"), _m.ResourceId.ToString("D"));
                    });
                });

                row.ConstantItem(24);
                row.ConstantItem(140).Column(c =>
                {
                    var uri = QrCodePngHelper.ScopeUri(_m.Scope, _m.ResourceId);
                    c.Item().Border(0.75f).BorderColor(Line).CornerRadius(6).Padding(8).Column(q =>
                    {
                        q.Item().Height(120).AlignCenter().Image(_qr.GetPng(uri, 10)).FitArea();
                        q.Item().PaddingTop(4).AlignCenter().Text(T("Pdf_Cover_Scan")).FontSize(6.5f).FontColor(Muted);
                    });
                    c.Item().PaddingTop(4).AlignCenter().Text(t => t.Span(uri).FontSize(5.5f).FontColor(Muted).WrapAnywhere());
                });
            });

            col.Item().PaddingHorizontal(40).PaddingTop(30).Text(T("Pdf_Cover_ScopeSummary")).FontSize(11).Bold().FontColor(Ink);
            col.Item().PaddingHorizontal(36).PaddingTop(6).Element(ComposeKpis);

            col.Item().PaddingHorizontal(40).PaddingTop(22).Column(c =>
            {
                c.Item().Text(T("Pdf_Cover_Contents")).FontSize(9).Bold().FontColor(Ink);
                foreach (var section in _sections)
                {
                    c.Item().PaddingTop(2).Text("•  " + section.Title).FontSize(8.5f).FontColor(Muted);
                }
            });
        });

        page.Footer().PaddingHorizontal(40).PaddingBottom(22).Column(c =>
        {
            c.Item().LineHorizontal(0.5f).LineColor(Line);
            c.Item().PaddingTop(5).Text(T("Pdf_Cover_Disclaimer"))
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
            (Number(_m.Floors.Count), T("Pdf_Floors"), _m.Site is null ? "—" : _m.Site.Name),
            (Number(_m.Rooms.Count(r => !r.IsDefault)), T("Pdf_Rooms"), T("Pdf_Kpi_RoomsHint")),
            (Number(_m.Racks.Count), "Racks", TF("Pdf_Kpi_TotalU", Number(_m.Racks.Sum(r => r.HeightU)))),
            (Number(_m.DeviceCount), T("Pdf_Devices"), T("Pdf_Kpi_DevicesHint")),
            (Number(used), T("Pdf_Kpi_UsedPorts"), TF("Pdf_Kpi_Occupancy", occupancy.ToString(CultureInfo.InvariantCulture))),
            (Number(free), T("Pdf_Kpi_FreePorts"), TF("Pdf_Kpi_OfPorts", Number(total))),
            (_m.Request.IncludePhysicalTraces ? Number(_m.Traces.Count) : "—", T("Pdf_Kpi_Traces"), T("Pdf_Kpi_TracesHint")),
            (_m.Request.IncludeVlanWlanSummary ? Number(_m.Vlans.Count) + " / " + Number(_m.Wlans.Count) : "—", "VLAN / WLAN", T("Pdf_Kpi_NetworksHint")),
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
                c.Item().Text(T("Pdf_Toc")).FontSize(18).Bold().FontColor(Ink);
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
            col.Item().PaddingTop(18).Text(T("Pdf_Toc_Resources")).FontSize(12).Bold().FontColor(Ink);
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
                    t.Span(T("Pdf_Tag_Site")).FontSize(7.5f).FontColor(Accent).SemiBold();
                    t.Span(site.Name).FontSize(9).SemiBold();
                });
            }

            foreach (var floor in _m.Floors)
            {
                col.Item().PaddingLeft(12).Text(t =>
                {
                    t.Span(T("Pdf_Tag_Floor")).FontSize(7.5f).FontColor(Accent).SemiBold();
                    t.Span(floor.Name).FontSize(8.5f).SemiBold();
                    t.Span(TF("Pdf_LevelSuffix", floor.Level.ToString(CultureInfo.InvariantCulture))).FontSize(7.5f).FontColor(Muted);
                });

                foreach (var room in _m.Rooms.Where(r => r.FloorId == floor.Id))
                {
                    var racks = _m.Racks.Where(r => r.RoomId == room.Id).ToList();
                    col.Item().PaddingLeft(24).Text(t =>
                    {
                        t.Span(T("Pdf_Tag_Room")).FontSize(7.5f).FontColor(Accent).SemiBold();
                        t.Span(room.IsDefault ? room.Name + T("Pdf_NoRoomAssigned") : room.Name).FontSize(8.5f);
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
                col.Item().Text(T("Pdf_Toc_Empty")).FontSize(8.5f).Italic().FontColor(Muted);
            }
        });
    }

    private static void RackLine(ColumnDescriptor col, ReportRack rack, float indent)
        => col.Item().PaddingLeft(indent).SectionLink(RackAnchor(rack.Id)).Text(t =>
        {
            t.Span("Rack  ").FontSize(7.5f).FontColor(Accent).SemiBold();
            t.Span(rack.Name).FontSize(8.5f).SemiBold();
            t.Span(TF("Pdf_RackTocSuffix", rack.HeightU.ToString(CultureInfo.InvariantCulture), rack.Devices.Count.ToString(CultureInfo.InvariantCulture))).FontSize(7.5f).FontColor(Muted);
        });

    private static string RackAnchor(Guid id) => "rack-" + id.ToString("N");

    // ───────────────────────────── 3. Resumen jerárquico ─────────────────────────────

    private void ComposeSummary(IContainer container, int number)
    {
        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, SummarySection, number, T("Pdf_Section_Summary"),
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
                    Field(T("Pdf_Site"), site.Name);
                    Field(T("Pdf_Address"), site.Address);
                    Field(T("Pdf_City"), site.City);
                    Field(T("Pdf_Status"), site.Status);
                });
            }

            // Plantas y salas.
            col.Item().PaddingTop(4).PaddingBottom(4).Text(T("Pdf_FloorsAndRooms")).FontSize(11).Bold();
            if (_m.Floors.Count == 0)
            {
                col.Item().Element(c => Empty(c, T("Pdf_NotPlaced")));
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
                        h.Cell().Element(HeaderCell).Text(T("Pdf_Floor"));
                        h.Cell().Element(HeaderCell).Text(T("Pdf_Level"));
                        h.Cell().Element(HeaderCell).Text(T("Pdf_Rooms"));
                        h.Cell().Element(HeaderCell).AlignRight().Text("Racks");
                        h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_Devices"));
                    });
                    foreach (var floor in _m.Floors)
                    {
                        var rooms = _m.Rooms.Where(r => r.FloorId == floor.Id).ToList();
                        var racks = _m.Racks.Where(r => r.FloorId == floor.Id).ToList();
                        table.Cell().Element(BodyCell).Text(floor.Name).SemiBold();
                        table.Cell().Element(BodyCell).Text(floor.Level.ToString(CultureInfo.InvariantCulture));
                        table.Cell().Element(BodyCell).Text(rooms.Count == 0 ? "—" : string.Join(", ", rooms.Select(r => r.IsDefault ? r.Name + T("Pdf_DefaultSuffix") : r.Name)));
                        table.Cell().Element(BodyCell).AlignRight().Text(Number(racks.Count));
                        table.Cell().Element(BodyCell).AlignRight().Text(Number(racks.Sum(r => r.Devices.Count)));
                    }
                });
            }

            // Mobiliario por planta (ORC-268): solo si hay muebles.
            if (_m.Furniture.Count > 0)
            {
                col.Item().PaddingTop(10).PaddingBottom(4).Text(T("Pdf_Furniture")).FontSize(11).Bold();
                col.Item().Table(table =>
                {
                    table.ColumnsDefinition(cd =>
                    {
                        cd.RelativeColumn(2);
                        cd.RelativeColumn(2.4f);
                        cd.RelativeColumn(2.4f);
                        cd.RelativeColumn(2);
                        cd.ConstantColumn(70);
                    });
                    table.Header(h =>
                    {
                        h.Cell().Element(HeaderCell).Text(T("Pdf_Floor"));
                        h.Cell().Element(HeaderCell).Text(T("Pdf_FurnitureKind"));
                        h.Cell().Element(HeaderCell).Text(T("Pdf_FurnitureLabel"));
                        h.Cell().Element(HeaderCell).Text(T("Pdf_Room"));
                        h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_FurnitureSize"));
                    });
                    foreach (var floor in _m.Floors)
                    {
                        foreach (var item in _m.Furniture.Where(f => f.FloorId == floor.Id))
                        {
                            var room = item.RoomId is { } rid ? _m.Rooms.FirstOrDefault(r => r.Id == rid) : null;
                            table.Cell().Element(BodyCell).Text(floor.Name);
                            table.Cell().Element(BodyCell).Text(T("Pdf_Furn_" + item.Kind));
                            table.Cell().Element(BodyCell).Text(string.IsNullOrWhiteSpace(item.Label) ? "—" : item.Label);
                            table.Cell().Element(BodyCell).Text(room is null ? "—" : room.Name);
                            table.Cell().Element(BodyCell).AlignRight().Text(string.Create(CultureInfo.InvariantCulture, $"{item.WidthM:0.##} × {item.DepthM:0.##}"));
                        }
                    }
                });
            }

            // Racks.
            col.Item().PaddingTop(14).PaddingBottom(4).Text(T("Pdf_IncludedRacks")).FontSize(11).Bold();
            if (_m.Racks.Count == 0)
            {
                col.Item().Element(c => Empty(c, T("Pdf_NoRacks")));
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
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Location"));
                    h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_Height"));
                    h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_UsedU"));
                    h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_Devices"));
                    h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_UsedPortsShort"));
                    h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_FreePortsShort"));
                    h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_PageShort"));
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
                _m.Request.IncludeFrontBackViews ? T("Pdf_Section_RacksViews") : T("Pdf_Section_Racks"),
                TF("Pdf_RacksSubtitle", Number(_m.Racks.Count), Number(_m.DeviceCount))));

            if (_m.Racks.Count == 0)
            {
                col.Item().Element(c => Empty(c, T("Pdf_NoRacks")));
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
                    if (rack.Location != "—") c.Item().Text(T("Pdf_LocationPrefix") + rack.Location).FontSize(8).FontColor(Muted);
                    c.Item().PaddingTop(4).Text(t =>
                    {
                        t.DefaultTextStyle(s => s.FontSize(8));
                        t.Span($"{rack.HeightU}U").SemiBold();
                        t.Span(TF("Pdf_RackStats", RackElevationPdfComponent.OccupiedUnits(rack), Number(rack.Devices.Count)));
                        t.Span(TF("Pdf_RackUsedPorts", Number(rack.Devices.Sum(d => d.UsedPorts)))).FontColor(Ok).SemiBold();
                        t.Span(" / ");
                        t.Span(TF("Pdf_RackFreePorts", Number(rack.Devices.Sum(d => d.FreePorts)))).FontColor(Muted);
                    });
                });

                if (_m.Request.IncludeQrCodes)
                {
                    row.ConstantItem(10);
                    row.ConstantItem(62).Column(q =>
                    {
                        q.Item().Height(56).AlignCenter().Image(_qr.GetPng(QrCodePngHelper.ResourceUri("rack", rack.Id), 6)).FitArea();
                        q.Item().AlignCenter().Text(T("Pdf_RackQr")).FontSize(6).FontColor(Muted);
                    });
                }
            });

            col.Item().PaddingTop(6).LineHorizontal(0.5f).LineColor(Line);

            if (_m.Request.IncludeFrontBackViews)
            {
                col.Item().PaddingTop(10).Element(c => RackElevationPdfComponent.ComposeFrontBack(c, rack));
            }

            col.Item().PaddingTop(12).PaddingBottom(4).Text(T("Pdf_DeviceInventory")).FontSize(10).Bold();
            if (rack.Devices.Count == 0)
            {
                col.Item().Element(c => Empty(c, T("Pdf_RackEmpty")));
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
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Device"));
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Type"));
                    h.Cell().Element(HeaderCell).Text(T("Pdf_VendorModel"));
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Serial"));
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Purchase"));
                    h.Cell().Element(HeaderCell).Text(T("Pdf_InService"));
                    h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_Ports"));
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

            col.Item().PaddingTop(3).Text(T("Pdf_InventoryNote"))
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
            items.Add((T("Pdf_Scope_Site"), site.Name, site.City, QrCodePngHelper.ResourceUri("site", site.Id)));
        }

        if (_m.Scope is PdfReportScopeKind.Site or PdfReportScopeKind.Floor)
        {
            items.AddRange(_m.Floors.Select(f => (T("Pdf_Floor"), f.Name, TF("Pdf_LevelFormat", f.Level), QrCodePngHelper.ResourceUri("floor", f.Id))));
        }

        if (_m.Scope != PdfReportScopeKind.Rack)
        {
            items.AddRange(_m.Rooms.Where(r => !r.IsDefault).Select(r => (T("Pdf_Room"), r.Name, r.Category, QrCodePngHelper.ResourceUri("room", r.Id))));
        }

        foreach (var rack in _m.Racks)
        {
            items.Add(("Rack", rack.Name, TF("Pdf_RackQrHint", rack.HeightU, rack.Devices.Count), QrCodePngHelper.ResourceUri("rack", rack.Id)));
            items.AddRange(rack.Devices.Select(d => (T("Pdf_Device"), d.Name, $"{rack.Name} · U{d.PositionU}", QrCodePngHelper.ResourceUri("device", d.Id))));
        }

        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, QrSection, number, T("Pdf_Section_Qr"),
                T("Pdf_Qr_Intro")));

            if (items.Count == 0)
            {
                col.Item().Element(c => Empty(c, T("Pdf_Qr_Empty")));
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
            col.Item().Element(c => SectionTitle(c, TracesSection, number, T("Pdf_Section_Traces"),
                T("Pdf_Traces_Intro")));

            if (_m.Traces.Count == 0)
            {
                col.Item().Element(c => Empty(c, T("Pdf_Traces_Empty")));
                return;
            }

            var up = _m.Traces.Count(t => t.State == PortLinkState.Up);
            var incomplete = _m.Traces.Count(t => t.State == PortLinkState.Down);
            var planned = _m.Traces.Count(t => t.State == PortLinkState.Planned);
            var faulty = _m.Traces.Count(t => t.State == PortLinkState.Faulty);
            col.Item().PaddingBottom(8).Row(row =>
            {
                row.AutoItem().Element(c => Badge(c, TF("Pdf_TracesBadge", Number(_m.Traces.Count)), Accent, AccentSoft, 8));
                row.ConstantItem(6);
                row.AutoItem().Element(c => Badge(c, TF("Pdf_ConnectedBadge", Number(up)), Ok, OkSoft, 8));
                row.ConstantItem(6);
                row.AutoItem().Element(c => Badge(c, TF("Pdf_IncompleteBadge", Number(incomplete)), Warn, WarnSoft, 8));
                if (planned > 0)
                {
                    row.ConstantItem(6);
                    row.AutoItem().Element(c => Badge(c, TF("Pdf_PlannedBadge", Number(planned)), Accent, AccentSoft, 8));
                }

                row.ConstantItem(6);
                row.AutoItem().Element(c => Badge(c, TF("Pdf_FaultyBadge", Number(faulty)), Error, ErrorSoft, 8));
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
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Traces_Origin"));
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Traces_Route"));
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Traces_Destination"));
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Traces_Cable"));
                    h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_Length"));
                    h.Cell().Element(HeaderCell).Text("VLAN");
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Status"));
                });

                foreach (var tr in _m.Traces)
                {
                    table.Cell().Element(BodyCell).Column(c =>
                    {
                        c.Item().Text(tr.OriginDevice + " · " + tr.OriginPort).SemiBold();
                        c.Item().Text(tr.OriginRack).FontSize(6.5f).FontColor(Muted);
                    });
                    table.Cell().Element(BodyCell).Text(tr.Route == "Directo" ? T("Pdf_Direct") : tr.Route).FontColor(tr.Route == "Directo" ? Muted : Ink);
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
            Badge(container, T("Pdf_Fault"), Error, ErrorSoft, 6.5f);
            return;
        }

        switch (trace.State)
        {
            case PortLinkState.Up:
                Badge(container, T("Pdf_State_Connected"), Ok, OkSoft, 6.5f);
                break;
            case PortLinkState.Down:
                Badge(container, T("Pdf_State_Incomplete"), Warn, WarnSoft, 6.5f);
                break;
            case PortLinkState.Planned:
                Badge(container, T("Pdf_State_Planned"), Accent, AccentSoft, 6.5f);
                break;
            case PortLinkState.Faulty:
                Badge(container, T("Pdf_State_Faulty"), Error, ErrorSoft, 6.5f);
                break;
            case PortLinkState.Disabled:
                Badge(container, T("Pdf_Disabled"), Muted, Surface, 6.5f);
                break;
            default:
                Badge(container, T("Pdf_Free"), Muted, Surface, 6.5f);
                break;
        }
    }

    private static string CompletenessLabel(TraceCompleteness completeness) => completeness switch
    {
        TraceCompleteness.MissingPatchCord => T("Pdf_Incomplete_PatchCord"),
        TraceCompleteness.NoWallOutlet => T("Pdf_Incomplete_Outlet"),
        TraceCompleteness.NoEndpoint => T("Pdf_Incomplete_Endpoint"),
        TraceCompleteness.Free => T("Pdf_FreePort"),
        _ => T("Pdf_Complete"),
    };

    // ───────────────────────────── 7. VLAN / WLAN ─────────────────────────────

    private void ComposeNetworks(IContainer container, int number)
    {
        container.Column(col =>
        {
            col.Item().Element(c => SectionTitle(c, NetworksSection, number, T("Pdf_Section_Networks"),
                T("Pdf_Networks_Intro")));

            col.Item().PaddingBottom(4).Text(T("Pdf_Networks_Wired")).FontSize(11).Bold();
            if (_m.Vlans.Count == 0)
            {
                col.Item().Element(c => Empty(c, T("Pdf_Networks_NoVlan")));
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
                        h.Cell().Element(HeaderCell).Text(T("Pdf_Name"));
                        h.Cell().Element(HeaderCell).Text(T("Pdf_Subnet"));
                        h.Cell().Element(HeaderCell).Text("Gateway");
                        h.Cell().Element(HeaderCell).Text(T("Pdf_Usage"));
                        h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_Ports"));
                        h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_Devices"));
                        h.Cell().Element(HeaderCell).AlignRight().Text(T("Pdf_PlanAssign"));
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

            col.Item().PaddingTop(16).PaddingBottom(4).Text(T("Pdf_Networks_Wireless")).FontSize(11).Bold();
            if (_m.Wlans.Count == 0)
            {
                col.Item().Element(c => Empty(c, T("Pdf_Networks_NoWlan")));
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
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Band"));
                    h.Cell().Element(HeaderCell).Text(T("Pdf_Security"));
                    h.Cell().Element(HeaderCell).Text("VLAN");
                    h.Cell().Element(HeaderCell).Text(T("Pdf_StatusCoverage"));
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
                        (w.Hidden ? T("Pdf_SsidHidden") : T("Pdf_SsidVisible")) + " · " +
                        (w.WirelessAssignments == 0 ? T("Pdf_NoApRadios") : TF("Pdf_ApRadios", w.WirelessAssignments)));
                }
            });
        });
    }
}
