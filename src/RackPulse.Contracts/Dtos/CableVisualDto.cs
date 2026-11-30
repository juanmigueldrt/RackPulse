using RackPulse.Contracts.Commands;
using RackPulse.Contracts.Validation;

namespace RackPulse.Contracts.Dtos;

/// <summary>
/// Datos mínimos de una conexión física para pintarla (P2 · ORC-218): tipo (estructurado = discontinuo,
/// latiguillo = continuo), color guardado en <c>ConnectionEntity.Color</c> y estado. La UI los resuelve con
/// <c>ConnectionVisualHelper.Resolve</c>; un color nulo o no válido cae al fallback por tipo/estado.
/// </summary>
/// <param name="Kind">Tipo de conexión.</param>
/// <param name="Color">Color tal como se guardó (nombre, <c>#RRGGBB</c> o <c>#AARRGGBB</c>), o nulo.</param>
/// <param name="Status">Estado del cable.</param>
public sealed record CableVisualDto(
    TopologyConnectionKind Kind,
    string? Color,
    CableStatus Status = CableStatus.Active);
