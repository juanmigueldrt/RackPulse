using System.Globalization;
using QuestPDF.Fluent;
using QuestPDF.Infrastructure;
using RackPulse.Contracts;
using RackPulse.Contracts.Localization;
using RackPulse.Contracts.Reports;
using RackPulse.Data.Localization;

namespace RackPulse.Data.Reports;

/// <summary>Paleta sobria UniFi/RackPulse y utilidades de formato compartidas por las secciones del informe.</summary>
internal static class PdfReportTheme
{
    /// <summary>Idioma del informe que se está componiendo en este hilo (P3 · ORC-222); nulo = «es-ES».</summary>
    [ThreadStatic]
    private static string? t_language;

    /// <summary>Idioma de presentación actual («es-ES» o «en-US»).</summary>
    public static string Language => t_language ?? SupportedLanguages.Default;

    /// <summary>Cultura de presentación (la del idioma actual del informe).</summary>
    public static CultureInfo Culture => SupportedLanguages.CultureOf(Language);

    /// <summary>Texto localizado de una clave (<see cref="ReportTextProvider"/>) en el idioma actual.</summary>
    /// <param name="key">Clave.</param>
    /// <returns>Texto.</returns>
    public static string T(string key) => ReportTextProvider.Default.Get(key, Language);

    /// <summary>Texto localizado con formato en la cultura actual.</summary>
    /// <param name="key">Clave.</param>
    /// <param name="args">Argumentos.</param>
    /// <returns>Texto.</returns>
    public static string TF(string key, params object?[] args) => string.Format(Culture, T(key), args);

    /// <summary>Fija el idioma del informe en el hilo actual mientras dura el ámbito (QuestPDF compone de forma síncrona).</summary>
    /// <param name="language">Código de idioma (se normaliza).</param>
    /// <returns>Ámbito que restaura el idioma anterior.</returns>
    public static IDisposable UseLanguage(string? language)
    {
        var previous = t_language;
        t_language = SupportedLanguages.Normalize(language);
        return new LanguageScope(previous);
    }

    private sealed class LanguageScope(string? previous) : IDisposable
    {
        public void Dispose() => t_language = previous;
    }

    /// <summary>Acento azul.</summary>
    public static readonly Color Accent = Color.FromHex("#006FFF");

    /// <summary>Acento suave (fondos de badge).</summary>
    public static readonly Color AccentSoft = Color.FromHex("#E6F0FF");

    /// <summary>Gris técnico oscuro (títulos).</summary>
    public static readonly Color Ink = Color.FromHex("#1E2430");

    /// <summary>Gris medio (texto secundario).</summary>
    public static readonly Color Muted = Color.FromHex("#5B6472");

    /// <summary>Gris claro (bordes y rejillas).</summary>
    public static readonly Color Line = Color.FromHex("#E5E8EC");

    /// <summary>Fondo de tarjeta.</summary>
    public static readonly Color Surface = Color.FromHex("#F6F7F9");

    /// <summary>Blanco.</summary>
    public static readonly Color White = Color.FromHex("#FFFFFF");

    /// <summary>Estado correcto.</summary>
    public static readonly Color Ok = Color.FromHex("#1F9D55");

    /// <summary>Fondo de estado correcto.</summary>
    public static readonly Color OkSoft = Color.FromHex("#E5F5EC");

    /// <summary>Estado de error.</summary>
    public static readonly Color Error = Color.FromHex("#D92D20");

    /// <summary>Fondo de estado de error.</summary>
    public static readonly Color ErrorSoft = Color.FromHex("#FDECEA");

    /// <summary>Aviso.</summary>
    public static readonly Color Warn = Color.FromHex("#B7791F");

    /// <summary>Fondo de aviso.</summary>
    public static readonly Color WarnSoft = Color.FromHex("#FFF6E0");

    /// <summary>Etiqueta en español de un alcance.</summary>
    /// <param name="scope">Alcance.</param>
    /// <returns>«Sitio», «Planta», «Sala» o «Rack».</returns>
    public static string ScopeLabel(PdfReportScopeKind scope) => scope switch
    {
        PdfReportScopeKind.Site => T("Pdf_Scope_Site"),
        PdfReportScopeKind.Floor => T("Pdf_Floor"),
        PdfReportScopeKind.Room => T("Pdf_Room"),
        _ => "Rack",
    };

    /// <summary>Etiqueta en español de un tipo de equipo.</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Etiqueta.</returns>
    public static string KindLabel(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => "Switch",
        DeviceKind.PatchPanel => "Patch panel",
        DeviceKind.Router => "Router",
        DeviceKind.Server => T("Pdf_Kind_Server"),
        DeviceKind.Ups => T("Pdf_Kind_Ups"),
        DeviceKind.Firewall => "Firewall",
        _ => T("Pdf_Kind_Accessory"),
    };

    /// <summary>Color de categoría de un tipo de equipo (relleno del bloque en el alzado).</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Color de acento.</returns>
    public static Color KindColor(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => Color.FromHex("#006FFF"),
        DeviceKind.PatchPanel => Color.FromHex("#5B6472"),
        DeviceKind.Router => Color.FromHex("#7C3AED"),
        DeviceKind.Server => Color.FromHex("#0E9384"),
        DeviceKind.Ups => Color.FromHex("#B7791F"),
        DeviceKind.Firewall => Color.FromHex("#D92D20"),
        _ => Color.FromHex("#98A2B3"),
    };

    /// <summary>Fondo suave de categoría.</summary>
    /// <param name="kind">Tipo.</param>
    /// <returns>Color de fondo.</returns>
    public static Color KindSoft(DeviceKind kind) => kind switch
    {
        DeviceKind.Switch => Color.FromHex("#E6F0FF"),
        DeviceKind.PatchPanel => Color.FromHex("#EEF0F3"),
        DeviceKind.Router => Color.FromHex("#F1EAFE"),
        DeviceKind.Server => Color.FromHex("#E3F6F4"),
        DeviceKind.Ups => Color.FromHex("#FFF6E0"),
        DeviceKind.Firewall => Color.FromHex("#FDECEA"),
        _ => Color.FromHex("#F2F4F7"),
    };

    /// <summary>Etiqueta de banda WLAN.</summary>
    /// <param name="band">Banda.</param>
    /// <returns>Etiqueta.</returns>
    public static string BandLabel(WlanBand band) => band switch
    {
        WlanBand.Ghz24 => "2,4 GHz",
        WlanBand.Ghz5 => "5 GHz",
        WlanBand.Ghz6 => "6 GHz",
        _ => T("Pdf_Band_Dual"),
    };

    /// <summary>Etiqueta de seguridad WLAN.</summary>
    /// <param name="security">Seguridad.</param>
    /// <returns>Etiqueta.</returns>
    public static string SecurityLabel(WlanSecurity security) => security switch
    {
        WlanSecurity.Open => T("Pdf_Security_Open"),
        WlanSecurity.Wpa2Personal => "WPA2-Personal",
        WlanSecurity.Wpa3Personal => "WPA3-Personal",
        _ => "WPA2-Enterprise",
    };

    /// <summary>Fecha corta o «—».</summary>
    /// <param name="date">Fecha.</param>
    /// <returns>Texto.</returns>
    public static string Date(DateOnly? date) => date?.ToString(T("Pdf_DateFormat"), Culture) ?? "—";

    /// <summary>Número entero con separador de miles.</summary>
    /// <param name="value">Valor.</param>
    /// <returns>Texto.</returns>
    public static string Number(int value) => value.ToString("N0", Culture);

    /// <summary>Badge de texto con fondo redondeado.</summary>
    /// <param name="container">Contenedor.</param>
    /// <param name="text">Texto.</param>
    /// <param name="foreground">Color del texto.</param>
    /// <param name="background">Color del fondo.</param>
    /// <param name="size">Tamaño de fuente.</param>
    public static void Badge(IContainer container, string text, Color foreground, Color background, float size = 7.5f)
        => container
            .Background(background)
            .CornerRadius(3)
            .PaddingHorizontal(5)
            .PaddingVertical(1.5f)
            .Text(text)
            .FontSize(size)
            .SemiBold()
            .FontColor(foreground);

    /// <summary>Celda de cabecera de tabla.</summary>
    /// <param name="container">Contenedor.</param>
    /// <returns>Contenedor con estilo.</returns>
    public static IContainer HeaderCell(IContainer container)
        => container
            .Background(Ink)
            .PaddingVertical(4)
            .PaddingHorizontal(4)
            .DefaultTextStyle(s => s.FontSize(7.5f).SemiBold().FontColor(White));

    /// <summary>Celda de cuerpo de tabla.</summary>
    /// <param name="container">Contenedor.</param>
    /// <returns>Contenedor con estilo.</returns>
    public static IContainer BodyCell(IContainer container)
        => container
            .BorderBottom(0.5f)
            .BorderColor(Line)
            .PaddingVertical(3)
            .PaddingHorizontal(4)
            .DefaultTextStyle(s => s.FontSize(7.5f).FontColor(Ink));

    /// <summary>Título de sección (con ancla para el índice).</summary>
    /// <param name="container">Contenedor.</param>
    /// <param name="sectionId">Ancla.</param>
    /// <param name="number">Número de sección.</param>
    /// <param name="title">Título.</param>
    /// <param name="subtitle">Subtítulo, o nulo.</param>
    public static void SectionTitle(IContainer container, string sectionId, int number, string title, string? subtitle = null)
        => container.Section(sectionId).PaddingBottom(10).Column(col =>
        {
            col.Item().Row(row =>
            {
                row.AutoItem().Background(Accent).CornerRadius(3).PaddingHorizontal(6).PaddingVertical(2)
                    .Text(number.ToString(CultureInfo.InvariantCulture)).FontSize(11).Bold().FontColor(White);
                row.ConstantItem(8);
                row.RelativeItem().AlignMiddle().Text(title).FontSize(16).Bold().FontColor(Ink);
            });
            if (!string.IsNullOrWhiteSpace(subtitle))
            {
                col.Item().PaddingTop(3).Text(subtitle).FontSize(8.5f).FontColor(Muted);
            }

            col.Item().PaddingTop(6).LineHorizontal(1).LineColor(Line);
        });

    /// <summary>Mensaje de estado vacío.</summary>
    /// <param name="container">Contenedor.</param>
    /// <param name="text">Texto.</param>
    public static void Empty(IContainer container, string text)
        => container.Background(Surface).Border(0.5f).BorderColor(Line).CornerRadius(4).Padding(10)
            .Text(text).FontSize(8.5f).Italic().FontColor(Muted);
}
