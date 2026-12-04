namespace RackPulse.Core.Selection;

/// <summary>
/// Modelo de selección múltiple con soporte Shift+clic (rango desde ancla) y Ctrl+clic (toggle).
/// T debe ser un struct comparable por valor (readonly record struct).
/// </summary>
public sealed class SelectionModel<T> where T : struct, IEquatable<T>
{
    private readonly HashSet<T> _selected = new();

    /// <summary>Se dispara cuando cambia la selección.</summary>
    public event EventHandler? SelectionChanged;

    /// <summary>IDs actualmente seleccionados.</summary>
    public IReadOnlyCollection<T> SelectedIds => _selected;

    /// <summary>Número de elementos seleccionados.</summary>
    public int Count => _selected.Count;

    /// <summary>Verdadero si hay al menos un elemento seleccionado.</summary>
    public bool HasSelection => _selected.Count > 0;

    /// <summary>Ancla para SelectRange (última selección simple o Toggle).</summary>
    public T? AnchorId { get; private set; }

    /// <summary>Verdadero si <paramref name="id"/> está seleccionado.</summary>
    public bool IsSelected(T id) => _selected.Contains(id);

    /// <summary>Alterna la selección de <paramref name="id"/> y actualiza el ancla.</summary>
    public void Toggle(T id)
    {
        if (!_selected.Remove(id))
        {
            _selected.Add(id);
            AnchorId = id;
        }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Selección de rango desde <see cref="AnchorId"/> hasta <paramref name="targetId"/>
    /// en el orden de <paramref name="orderedVisibleIds"/>. Funciona hacia delante y hacia atrás.
    /// </summary>
    public void SelectRange(IReadOnlyList<T> orderedVisibleIds, T targetId)
    {
        if (AnchorId is null || orderedVisibleIds.Count == 0)
        {
            SelectSingle(targetId);
            return;
        }

        int anchorIdx = IndexOf(orderedVisibleIds, AnchorId.Value);
        int targetIdx = IndexOf(orderedVisibleIds, targetId);

        if (anchorIdx < 0 || targetIdx < 0)
        {
            SelectSingle(targetId);
            return;
        }

        int start = Math.Min(anchorIdx, targetIdx);
        int end = Math.Max(anchorIdx, targetIdx);
        for (int i = start; i <= end; i++)
            _selected.Add(orderedVisibleIds[i]);

        // No mueve el ancla en un rango.
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Selecciona únicamente <paramref name="id"/>, limpiando el resto.</summary>
    public void SelectSingle(T id)
    {
        _selected.Clear();
        _selected.Add(id);
        AnchorId = id;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Selecciona todos los elementos visibles.</summary>
    public void SelectAll(IReadOnlyList<T> orderedVisibleIds)
    {
        if (orderedVisibleIds.Count == 0) return;
        foreach (var id in orderedVisibleIds)
            _selected.Add(id);
        AnchorId ??= orderedVisibleIds[0];
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Limpia la selección y el ancla.</summary>
    public void Clear()
    {
        if (_selected.Count == 0) return;
        _selected.Clear();
        AnchorId = null;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Elimina de la selección los IDs que ya no están en <paramref name="validIds"/>.</summary>
    public void Prune(IReadOnlyCollection<T> validIds)
    {
        int before = _selected.Count;
        _selected.IntersectWith(validIds);
        if (AnchorId is { } anchor && !validIds.Contains(anchor))
            AnchorId = null;
        if (_selected.Count != before)
            SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static int IndexOf(IReadOnlyList<T> list, T item)
    {
        for (int i = 0; i < list.Count; i++)
            if (list[i].Equals(item)) return i;
        return -1;
    }
}
