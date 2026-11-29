using System.Collections.Concurrent;
using QRCoder;
using RackPulse.Contracts.Reports;

namespace RackPulse.Data.Reports;

/// <summary>Códigos QR reales en PNG (QRCoder <see cref="PngByteQRCode"/>, sin System.Drawing) para los recursos del informe.</summary>
internal sealed class QrCodePngHelper
{
    private readonly ConcurrentDictionary<string, byte[]> _cache = new(StringComparer.Ordinal);

    /// <summary>URI estable de un recurso: <c>rackpulse://&lt;tipo&gt;/&lt;id&gt;</c>.</summary>
    /// <param name="kind">Tipo («site», «floor», «room», «rack», «device»).</param>
    /// <param name="id">Identificador.</param>
    /// <returns>La URI.</returns>
    public static string ResourceUri(string kind, Guid id) => $"rackpulse://{kind}/{id:D}";

    /// <summary>URI del recurso principal de un alcance.</summary>
    /// <param name="scope">Alcance.</param>
    /// <param name="id">Identificador.</param>
    /// <returns>La URI.</returns>
    public static string ScopeUri(PdfReportScopeKind scope, Guid id) => ResourceUri(ScopeSlug(scope), id);

    /// <summary>Segmento de URI de un alcance.</summary>
    /// <param name="scope">Alcance.</param>
    /// <returns>«site», «floor», «room» o «rack».</returns>
    public static string ScopeSlug(PdfReportScopeKind scope) => scope switch
    {
        PdfReportScopeKind.Site => "site",
        PdfReportScopeKind.Floor => "floor",
        PdfReportScopeKind.Room => "room",
        _ => "rack",
    };

    /// <summary>PNG del QR de un texto (memorizado por texto).</summary>
    /// <param name="payload">Contenido del QR.</param>
    /// <param name="pixelsPerModule">Píxeles por módulo.</param>
    /// <returns>Bytes PNG.</returns>
    public byte[] GetPng(string payload, int pixelsPerModule = 8)
        => _cache.GetOrAdd($"{pixelsPerModule}|{payload}", _ => Render(payload, pixelsPerModule));

    private static byte[] Render(string payload, int pixelsPerModule)
    {
        using var data = QRCodeGenerator.GenerateQrCode(payload, QRCodeGenerator.ECCLevel.M);
        using var png = new PngByteQRCode(data);
        return png.GetGraphic(Math.Max(1, pixelsPerModule), drawQuietZones: true);
    }
}
