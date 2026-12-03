namespace RackPulse.Core.Settings;

/// <summary>
/// ORC-254: compara una instantánea del formulario con la última guardada para mostrar
/// «Guardado» / «Cambios pendientes». Sin baseline (aún no cargado) nunca hay cambios pendientes.
/// </summary>
public sealed class PendingChangesTracker
{
    private string? _baseline;

    /// <summary>Fija la instantánea guardada (tras cargar o guardar).</summary>
    public void MarkSaved(string snapshot) => _baseline = snapshot;

    /// <summary>Indica si <paramref name="current"/> difiere de lo guardado.</summary>
    public bool IsPending(string current) => _baseline is not null && !string.Equals(_baseline, current, StringComparison.Ordinal);
}
