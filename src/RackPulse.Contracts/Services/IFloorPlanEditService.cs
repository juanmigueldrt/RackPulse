using RackPulse.Contracts.Dtos;

namespace RackPulse.Contracts.Services;

/// <summary>Edición del plano de planta: racks y tendidos de cable.</summary>
public interface IFloorPlanEditService
{
    /// <summary>Coloca (o recoloca) un rack en una planta.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="placement">Colocación del rack.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task PlaceRackAsync(FloorId floorId, RackPlacementDto placement, CancellationToken ct = default);

    /// <summary>Mueve y gira un rack ya colocado.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="rackId">Rack.</param>
    /// <param name="position">Nuevo centro.</param>
    /// <param name="rotationDeg">Nuevo giro en grados.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task MoveRackAsync(FloorId floorId, RackId rackId, PlanPoint position, double rotationDeg, CancellationToken ct = default);

    /// <summary>Añade un tendido de cable. Si el identificador está vacío se asigna uno nuevo.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="run">Tendido.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>El tendido guardado.</returns>
    Task<CableRunDto> AddCableRunAsync(FloorId floorId, CableRunDto run, CancellationToken ct = default);

    /// <summary>Sustituye un tendido existente.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="run">Tendido actualizado.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task UpdateCableRunAsync(FloorId floorId, CableRunDto run, CancellationToken ct = default);

    /// <summary>Elimina un tendido.</summary>
    /// <param name="floorId">Planta.</param>
    /// <param name="runId">Tendido.</param>
    /// <param name="ct">Token de cancelación.</param>
    /// <returns>Tarea de la operación.</returns>
    Task RemoveCableRunAsync(FloorId floorId, CableRunId runId, CancellationToken ct = default);
}
