namespace RackPulse.Core.Canvas;

/// <summary>Entrada del historial Deshacer/Rehacer del editor de planos (ORC-238).</summary>
/// <typeparam name="TSnapshot">Tipo de la instantánea.</typeparam>
/// <param name="DescriptionKey">Clave de recurso de la descripción («FloorPlanEditor_UndoAction_Rotate»).</param>
/// <param name="DescriptionArg">Argumento de la descripción (p. ej. número de salas).</param>
/// <param name="Before">Estado anterior a la operación.</param>
/// <param name="After">Estado posterior a la operación.</param>
public sealed record PlanUndoEntry<TSnapshot>(string DescriptionKey, string DescriptionArg, TSnapshot Before, TSnapshot After);

/// <summary>
/// Pila Deshacer/Rehacer acotada (ORC-238). <see cref="Push"/> vacía Rehacer y descarta la entrada más antigua al
/// superar la capacidad. No es segura entre hilos: se usa desde el hilo de interfaz.
/// </summary>
/// <typeparam name="TSnapshot">Tipo de la instantánea.</typeparam>
public sealed class PlanUndoRedoStack<TSnapshot>
{
    private readonly LinkedList<PlanUndoEntry<TSnapshot>> _undo = new();
    private readonly Stack<PlanUndoEntry<TSnapshot>> _redo = new();

    /// <summary>Crea la pila.</summary>
    /// <param name="capacity">Número máximo de entradas Deshacer (≥ 1).</param>
    public PlanUndoRedoStack(int capacity = 50)
    {
        if (capacity < 1) throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "La capacidad debe ser al menos 1.");
        Capacity = capacity;
    }

    /// <summary>Se produce tras cualquier cambio de la pila.</summary>
    public event EventHandler? Changed;

    /// <summary>Capacidad máxima de Deshacer.</summary>
    public int Capacity { get; }

    /// <summary>Hay algo que deshacer.</summary>
    public bool CanUndo => _undo.Count > 0;

    /// <summary>Hay algo que rehacer.</summary>
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Entradas Deshacer.</summary>
    public int UndoCount => _undo.Count;

    /// <summary>Entradas Rehacer.</summary>
    public int RedoCount => _redo.Count;

    /// <summary>Siguiente entrada a deshacer, o nulo.</summary>
    /// <returns>La entrada, o nulo.</returns>
    public PlanUndoEntry<TSnapshot>? PeekUndo() => _undo.Last?.Value;

    /// <summary>Siguiente entrada a rehacer, o nulo.</summary>
    /// <returns>La entrada, o nulo.</returns>
    public PlanUndoEntry<TSnapshot>? PeekRedo() => _redo.Count > 0 ? _redo.Peek() : null;

    /// <summary>Apila una operación nueva (vacía Rehacer y recorta a la capacidad).</summary>
    /// <param name="entry">Entrada.</param>
    public void Push(PlanUndoEntry<TSnapshot> entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        _undo.AddLast(entry);
        while (_undo.Count > Capacity) _undo.RemoveFirst();
        _redo.Clear();
        OnChanged();
    }

    /// <summary>Pasa la última entrada de Deshacer a Rehacer.</summary>
    /// <returns>La entrada deshecha, o nulo si no había.</returns>
    public PlanUndoEntry<TSnapshot>? Undo()
    {
        if (_undo.Last is not { } node) return null;
        _undo.RemoveLast();
        _redo.Push(node.Value);
        OnChanged();
        return node.Value;
    }

    /// <summary>Pasa la última entrada de Rehacer a Deshacer.</summary>
    /// <returns>La entrada rehecha, o nulo si no había.</returns>
    public PlanUndoEntry<TSnapshot>? Redo()
    {
        if (_redo.Count == 0) return null;
        var entry = _redo.Pop();
        _undo.AddLast(entry);
        while (_undo.Count > Capacity) _undo.RemoveFirst();
        OnChanged();
        return entry;
    }

    /// <summary>Vacía el historial.</summary>
    public void Clear()
    {
        if (_undo.Count == 0 && _redo.Count == 0) return;
        _undo.Clear();
        _redo.Clear();
        OnChanged();
    }

    private void OnChanged() => Changed?.Invoke(this, EventArgs.Empty);
}
