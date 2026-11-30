using Microsoft.EntityFrameworkCore;
using RackPulse.Contracts;
using RackPulse.Core.Maps;
using RackPulse.Data.Entities;

namespace RackPulse.Data.Persistence;

/// <summary>
/// Ajustes de datos idempotentes de la tanda UX (ORC-235). Se ejecuta en cada arranque tras <see cref="P3DataUpgrade"/>:
/// si la fila única <c>AppSettings</c> conserva intacta la semilla demo antigua (MapLibre GL + estilo
/// <c>demotiles.maplibre.org</c>), la pasa a OpenStreetMap Raster con la plantilla y la atribución de OSM. Cualquier
/// configuración que el usuario haya cambiado se respeta; en una base ya ajustada no cambia nada.
/// </summary>
public static class UxDataUpgrade
{
    /// <summary>URL de estilo de la semilla demo anterior a ORC-235.</summary>
    public const string LegacyDemoStyleUrl = "https://demotiles.maplibre.org/style.json";

    /// <summary>Aplica los ajustes.</summary>
    /// <param name="db">Contexto ya migrado.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Verdadero si se actualizó la configuración del mapa.</returns>
    public static async Task<bool> ApplyAsync(RackPulseDbContext db, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var settings = await db.AppSettings.FirstOrDefaultAsync(s => s.Id == AppSettingsEntity.SingletonId, ct).ConfigureAwait(false);
        if (settings is null
            || settings.MapProvider != MapProvider.MapLibreVector
            || !string.Equals(settings.MapStyleUrl.Trim(), LegacyDemoStyleUrl, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        settings.MapProvider = MapProvider.OsmRaster;
        settings.MapTileUrlTemplate = MapTileTemplateValidator.OsmTileTemplate;
        settings.MapAttribution = MapTileTemplateValidator.OsmAttribution;
        await db.SaveChangesAsync(ct).ConfigureAwait(false);
        db.ChangeTracker.Clear();
        return true;
    }
}
