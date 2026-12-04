namespace RackPulse.Core.Snmp;

/// <summary>Resultado de recorrer una tabla.</summary>
/// <param name="Rows">Filas leídas (OID completo y valor).</param>
/// <param name="Truncated">Se alcanzó el límite de filas.</param>
public sealed record SnmpWalkResult(IReadOnlyList<SnmpVarbind> Rows, bool Truncated);

/// <summary>
/// Recorre un subárbol con GETBULK (v2c) o GETNEXT (v1). Termina en el fin del subárbol o en <c>endOfMibView</c>,
/// aborta si un OID no crece estrictamente (anti-bucle) y limita el número de filas.
/// </summary>
public static class SnmpWalker
{
    /// <summary>Máximo de filas por tabla.</summary>
    public const int MaxRowsPerTable = 10_000;

    /// <summary>Filas pedidas por GETBULK.</summary>
    public const int BulkRepetitions = 20;

    /// <summary>Recorre el subárbol <paramref name="root"/>.</summary>
    /// <param name="client">Sesión.</param>
    /// <param name="root">Raíz del subárbol.</param>
    /// <param name="ct">Cancelación (el llamador aplica el tiempo máximo por dispositivo).</param>
    /// <param name="maxRows">Límite de filas.</param>
    /// <returns>Filas y marca de truncado.</returns>
    /// <exception cref="SnmpRequestException">Un OID no es estrictamente creciente o falló la consulta.</exception>
    public static async Task<SnmpWalkResult> WalkAsync(SnmpClient client, SnmpOid root, CancellationToken ct, int maxRows = MaxRowsPerTable)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(root);
        var rows = new List<SnmpVarbind>();
        var cursor = root;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var batch = client.Version == SnmpVersion.V2c
                ? await client.GetBulkAsync(cursor, BulkRepetitions, ct).ConfigureAwait(false)
                : await client.GetNextAsync(cursor, ct).ConfigureAwait(false);
            if (batch.Count == 0) return new SnmpWalkResult(rows, false);
            foreach (var vb in batch)
            {
                if (vb.Value.Kind == SnmpValueKind.EndOfMibView || !vb.Oid.StartsWith(root)) return new SnmpWalkResult(rows, false);
                if (vb.Oid.CompareTo(cursor) <= 0) throw new SnmpRequestException("El dispositivo devolvió un OID no creciente; recorrido abortado.");
                rows.Add(vb);
                cursor = vb.Oid;
                if (rows.Count >= maxRows) return new SnmpWalkResult(rows, true);
            }
        }
    }
}
