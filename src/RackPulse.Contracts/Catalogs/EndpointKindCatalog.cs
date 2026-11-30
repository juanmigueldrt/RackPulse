namespace RackPulse.Contracts.Catalogs;

// ORC-236 — Catálogo único de tipos de equipo final. Sustituye los «switch» duplicados de etiquetas (WiringCatalog,
// EndpointsViewModel, PortTraceDtoBuilder, PdfReportDataLoader, SqliteGlobalSearchService, NamingSchemeDefaults,
// EndpointEditDialog, DevicePalettePanel, EndpointsPage). El orden de All es el de presentación (= orden del enum).

/// <summary>Descripción de un tipo de equipo final.</summary>
/// <param name="Kind">Tipo.</param>
/// <param name="LabelEs">Etiqueta en español.</param>
/// <param name="LabelEn">Etiqueta en inglés.</param>
/// <param name="Prefix">Prefijo de nombres por defecto («TPV»).</param>
/// <param name="ZeroPadding">Dígitos mínimos del contador del nombre por defecto.</param>
/// <param name="DefaultPoe">Si el equipo suele alimentarse por PoE (valor por defecto del diálogo).</param>
/// <param name="IconKey">Geometría de <c>Themes/Icons.xaml</c> («RpIconEndpointPos»).</param>
/// <param name="ResourceKey">Clave del <c>.resw</c> con la etiqueta («EndpointKind_PosTerminal»).</param>
/// <param name="Keywords">Palabras clave de búsqueda (es/en, sin acentos).</param>
/// <param name="IsHospitality">Pertenece al grupo «Hostelería y oficina» de la paleta.</param>
public sealed record EndpointKindInfo(
    EndpointKind Kind,
    string LabelEs,
    string LabelEn,
    string Prefix,
    int ZeroPadding,
    bool DefaultPoe,
    string IconKey,
    string ResourceKey,
    IReadOnlyList<string> Keywords,
    bool IsHospitality = false)
{
    /// <summary>Clave de <c>ReportTextProvider</c> para PDF («Pdf_EndpointKind_PosTerminal»).</summary>
    public string PdfTextKey => "Pdf_EndpointKind_" + Kind;

    /// <summary>Clave de <c>ReportTextProvider</c> para CSV («Csv_EndpointKind_PosTerminal»).</summary>
    public string CsvTextKey => "Csv_EndpointKind_" + Kind;

    /// <summary>Etiqueta en el idioma indicado (nulo o desconocido = español).</summary>
    /// <param name="language">Código de idioma.</param>
    /// <returns>Etiqueta.</returns>
    public string Label(string? language) => CatalogText.IsEnglish(language) ? LabelEn : LabelEs;
}

/// <summary>Catálogo de tipos de equipo final (<see cref="EndpointKind"/>).</summary>
public static class EndpointKindCatalog
{
    /// <summary>Prefijo de las claves <c>.resw</c> de etiquetas.</summary>
    public const string ResourceKeyPrefix = "EndpointKind_";

    private static readonly IReadOnlyList<EndpointKindInfo> Entries = new[]
    {
        Info(EndpointKind.Pc, "PC / Ordenador", "PC / Computer", "PC", 3, false, "RpIconEndpointPc", "pc ordenador computer puesto equipo desktop portatil laptop"),
        Info(EndpointKind.AccessPoint, "Punto de acceso Wi-Fi", "Wi-Fi access point", "AP", 2, true, "RpIconEndpointAp", "ap wifi wlan acceso access"),
        Info(EndpointKind.IpCamera, "Cámara CCTV / NVR", "CCTV camera / NVR", "CAM", 2, true, "RpIconEndpointCamera", "cam camara camera cctv nvr videovigilancia seguridad ip"),
        Info(EndpointKind.Printer, "Impresora", "Printer", "PRN", 2, false, "RpIconEndpointPrinter", "prn impresora printer"),
        Info(EndpointKind.Other, "Otro equipo", "Other device", "EQ", 2, false, "RpIconDevices", "eq otro other generico generic"),
        Info(EndpointKind.PosTerminal, "TPV / Caja", "POS / Cash register", "TPV", 2, false, "RpIconEndpointPos", "tpv pos caja cash register cobro venta", true),
        Info(EndpointKind.KitchenPrinter, "Impresora de comandas", "Kitchen order printer", "IMC", 2, false, "RpIconEndpointKitchenPrinter", "imc comandas comanda cocina kitchen ticket impresora printer", true),
        Info(EndpointKind.OrderHandheld, "Comandero / PDA Wi-Fi", "Wi-Fi order handheld", "PDA", 2, false, "RpIconEndpointHandheld", "pda comandero handheld tablet camarero waiter wifi", true),
        Info(EndpointKind.PaymentTerminal, "Datáfono / Pinpad", "Card payment terminal", "DAT", 2, false, "RpIconEndpointPayment", "dat datafono pinpad tarjeta card payment pago terminal", true),
        Info(EndpointKind.KitchenDisplay, "Pantalla KDS", "KDS kitchen display", "KDS", 2, false, "RpIconEndpointKds", "kds pantalla cocina kitchen display screen", true),
        Info(EndpointKind.IpSpeaker, "Hilo musical / Altavoz IP", "Background audio / IP speaker", "ALT", 2, true, "RpIconEndpointSpeaker", "alt altavoz speaker hilo musical audio musica music megafonia", true),
        Info(EndpointKind.DigitalSignage, "TV / Cartelería digital", "TV / Digital signage", "TV", 2, false, "RpIconEndpointSignage", "tv television cartel carteleria signage pantalla menu", true),
        Info(EndpointKind.VoipPhone, "Teléfono VoIP", "VoIP desk phone", "TEL", 2, true, "RpIconEndpointVoip", "tel telefono phone voip sip centralita pbx", true),
    };

    private static readonly Dictionary<EndpointKind, EndpointKindInfo> ByKind = Entries.ToDictionary(e => e.Kind);

    /// <summary>Todos los tipos, en orden de presentación.</summary>
    public static IReadOnlyList<EndpointKindInfo> All => Entries;

    /// <summary>Tipos del grupo «Hostelería y oficina».</summary>
    public static IReadOnlyList<EndpointKindInfo> Hospitality { get; } = Entries.Where(e => e.IsHospitality).ToArray();

    /// <summary>Descripción de un tipo (o la de <see cref="EndpointKind.Other"/> si el valor no está catalogado).</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Descripción.</returns>
    public static EndpointKindInfo Get(EndpointKind kind)
        => ByKind.TryGetValue(kind, out var info) ? info : ByKind[EndpointKind.Other];

    /// <summary>Etiqueta localizada de un tipo (nulo o desconocido = español).</summary>
    /// <param name="kind">Tipo.</param>
    /// <param name="language">Código de idioma.</param>
    /// <returns>Etiqueta.</returns>
    public static string Label(EndpointKind kind, string? language = null) => Get(kind).Label(language);

    /// <summary>Indica si un tipo coincide con la consulta por etiqueta es/en, clave o palabras clave (sin acentos).</summary>
    /// <param name="kind">Tipo.</param>
    /// <param name="query">Consulta.</param>
    /// <returns>Verdadero si coincide.</returns>
    public static bool MatchesQuery(EndpointKind kind, string? query)
    {
        var info = Get(kind);
        return CatalogText.Matches(query, info.Keywords.Prepend(info.Kind.ToString()).Prepend(info.LabelEn).Prepend(info.LabelEs));
    }

    /// <summary>Tipos que coinciden con una consulta.</summary>
    /// <param name="query">Consulta.</param>
    /// <returns>Tipos.</returns>
    public static IReadOnlyList<EndpointKind> KindsMatching(string? query)
        => Entries.Where(e => MatchesQuery(e.Kind, query)).Select(e => e.Kind).ToArray();

    /// <summary>Busca un tipo por su etiqueta (es o en, sin mayúsculas ni acentos).</summary>
    /// <param name="label">Etiqueta.</param>
    /// <returns>Tipo, o nulo si no hay coincidencia exacta.</returns>
    public static EndpointKind? FromLabel(string? label)
    {
        var n = CatalogText.Normalize(label);
        if (n.Length == 0) return null;
        foreach (var e in Entries)
        {
            if (CatalogText.Normalize(e.LabelEs) == n || CatalogText.Normalize(e.LabelEn) == n || CatalogText.Normalize(e.Kind.ToString()) == n)
                return e.Kind;
        }
        return null;
    }

    private static EndpointKindInfo Info(EndpointKind kind, string es, string en, string prefix, int pad, bool poe, string icon, string keywords, bool hospitality = false)
        => new(kind, es, en, prefix, pad, poe, icon, ResourceKeyPrefix + kind,
            keywords.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), hospitality);
}
