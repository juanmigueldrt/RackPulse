namespace RackPulse.Data;

/// <summary>
/// Contador global y ligero de «datos del espacio de trabajo modificados» (OPT-B2 · ORC-240).
/// </summary>
/// <remarks>
/// <para>Los comandos de escritura que crean, editan o borran locales, plantas, salas, racks, equipos, rosetas, equipos
/// finales, conexiones o importaciones llaman a <see cref="Bump"/> <b>después</b> de confirmar la transacción. Las cachés
/// de lectura (p. ej. el snapshot de <c>SqliteGlobalSearchService</c>) capturan <see cref="Current"/> <b>antes</b> de
/// leer y solo reutilizan su copia mientras el valor no cambie: una escritura concurrente con la carga deja la copia
/// marcada con la versión anterior y la siguiente consulta vuelve a leer.</para>
/// <para>Es un contador de proceso (no por base de datos): una subida «de más» solo provoca una recarga; por eso las
/// cachés deben además indexarse por instancia de servicio (cada base de datos de test tiene su propio servicio).</para>
/// <para>No sustituye a <c>ITraceabilityGraphService.Invalidate()</c>: la invalidación selectiva del grafo (B6) puede
/// omitir esa llamada cuando la topología no cambia, pero <see cref="Bump"/> se sigue llamando.</para>
/// </remarks>
public static class WorkspaceDataVersion
{
    private static long _current = 1;

    /// <summary>Versión actual (lectura atómica).</summary>
    public static long Current => Interlocked.Read(ref _current);

    /// <summary>Marca los datos como modificados.</summary>
    /// <returns>La nueva versión.</returns>
    public static long Bump() => Interlocked.Increment(ref _current);
}
