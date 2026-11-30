using System.Collections.ObjectModel;

namespace RackPulse.Core.Collections;

/// <summary>
/// Sincronización incremental de una <see cref="ObservableCollection{T}"/> con una lista deseada.
/// </summary>
/// <remarks>
/// Pensado para tablas filtradas: en lugar de <c>Clear()</c> + re-inserción (que provoca parpadeo y
/// pérdida de selección/scroll en la UI), aplica el mínimo de operaciones <c>RemoveAt</c>/<c>Insert</c>/<c>Move</c>
/// necesarias para que <c>target</c> contenga exactamente <c>desired</c> en el mismo orden.
/// La identidad de los elementos se compara por referencia. Es puro (sin dependencias de WinUI) y no
/// asume nada del hilo: el llamador debe invocarlo desde el hilo que posee la colección.
/// El caso habitual (ambas listas son subsecuencias ordenadas de la misma lista origen) se resuelve en O(n).
/// </remarks>
public static class ObservableCollectionSync
{
    /// <summary>
    /// Ajusta <paramref name="target"/> para que contenga exactamente <paramref name="desired"/> en orden.
    /// </summary>
    /// <typeparam name="T">Tipo referencia de los elementos (comparados por referencia).</typeparam>
    /// <param name="target">Colección observable a modificar en sitio.</param>
    /// <param name="desired">Contenido final deseado, en orden.</param>
    public static void Sync<T>(ObservableCollection<T> target, IReadOnlyList<T> desired)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(desired);

        RemoveUnwanted(target, desired);
        InsertOrMoveDesired(target, desired);
        TrimExcess(target, desired.Count);
    }

    /// <summary>Elimina (de atrás hacia delante) los elementos que no están en <paramref name="desired"/>.</summary>
    private static void RemoveUnwanted<T>(ObservableCollection<T> target, IReadOnlyList<T> desired)
        where T : class
    {
        var keep = new HashSet<T>(desired, ReferenceEqualityComparer.Instance);
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!keep.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }
    }

    /// <summary>
    /// Recorre <paramref name="desired"/> colocando cada elemento en su posición: si ya está, no hace nada;
    /// si existe más adelante en <paramref name="target"/>, lo mueve; si no existe, lo inserta.
    /// </summary>
    private static void InsertOrMoveDesired<T>(ObservableCollection<T> target, IReadOnlyList<T> desired)
        where T : class
    {
        var present = new HashSet<T>(target, ReferenceEqualityComparer.Instance);
        for (var i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            if (i < target.Count && ReferenceEquals(target[i], item))
            {
                continue;
            }

            var existing = present.Contains(item) ? IndexOfReference(target, item, i + 1) : -1;
            if (existing > i)
            {
                target.Move(existing, i);
            }
            else
            {
                target.Insert(i, item);
            }
        }
    }

    /// <summary>Quita restos (p. ej. duplicados previos en <paramref name="target"/>) más allá de <paramref name="count"/>.</summary>
    private static void TrimExcess<T>(ObservableCollection<T> target, int count)
    {
        for (var i = target.Count - 1; i >= count; i--)
        {
            target.RemoveAt(i);
        }
    }

    private static int IndexOfReference<T>(ObservableCollection<T> target, T item, int start)
        where T : class
    {
        for (var i = start; i < target.Count; i++)
        {
            if (ReferenceEquals(target[i], item))
            {
                return i;
            }
        }

        return -1;
    }
}
