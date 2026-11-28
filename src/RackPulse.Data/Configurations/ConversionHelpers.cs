using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace RackPulse.Data.Configurations;

/// <summary>Conversores compartidos por las configuraciones Fluent API.</summary>
internal static class ConversionHelpers
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Guarda una lista auxiliar (waypoints, contornos, prestaciones) como JSON en una columna TEXT,
    /// con comparador por valor para que el seguimiento de cambios detecte ediciones dentro de la lista.
    /// </summary>
    public static PropertyBuilder<List<T>> HasJsonListConversion<T>(this PropertyBuilder<List<T>> builder)
    {
        var converter = new ValueConverter<List<T>, string>(
            v => JsonSerializer.Serialize(v, Json),
            v => JsonSerializer.Deserialize<List<T>>(v, Json) ?? new List<T>());
        var comparer = new ValueComparer<List<T>>(
            (a, b) => (a == null && b == null) || (a != null && b != null && a.SequenceEqual(b)),
            v => v.Aggregate(0, (h, item) => HashCode.Combine(h, item == null ? 0 : item.GetHashCode())),
            v => v.ToList());
        builder.HasConversion(converter, comparer).HasColumnType("TEXT").IsRequired();
        return builder;
    }

    /// <summary>
    /// SQLite no ordena ni compara <see cref="DateTimeOffset"/> en servidor: se guarda como INTEGER
    /// (<see cref="DateTimeOffsetToBinaryConverter"/>, conserva el desfase y el orden cronológico).
    /// </summary>
    public static PropertyBuilder<DateTimeOffset> HasSortableConversion(this PropertyBuilder<DateTimeOffset> builder)
        => builder.HasConversion(new DateTimeOffsetToBinaryConverter());

    /// <inheritdoc cref="HasSortableConversion(PropertyBuilder{DateTimeOffset})"/>
    public static PropertyBuilder<DateTimeOffset?> HasSortableConversion(this PropertyBuilder<DateTimeOffset?> builder)
        => builder.HasConversion(new DateTimeOffsetToBinaryConverter());

    /// <summary>
    /// Importe en euros guardado como INTEGER de céntimos: exacto, sin la escala «1250.0» del TEXT por defecto
    /// del proveedor SQLite y ordenable/sumable en SQL.
    /// </summary>
    public static PropertyBuilder<decimal> HasCentsConversion(this PropertyBuilder<decimal> builder)
        => builder.HasConversion(new ValueConverter<decimal, long>(
            v => (long)decimal.Round(v * 100m, 0, MidpointRounding.AwayFromZero),
            v => v / 100m));
}
