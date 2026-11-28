using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Edición en memoria del plano de planta (racks y tendidos UTP). Cada cambio queda en Actividad.</summary>
public sealed class MockFloorPlanEditService : IFloorPlanEditService
{
    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockFloorPlanEditService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public Task PlaceRackAsync(FloorId floorId, RackPlacementDto placement, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(placement);
        lock (_store.Gate)
        {
            var floor = RequireFloor(floorId);
            _store.RackOf(placement.RackId);
            foreach (var list in _store.RackPlacements.Values) list.RemoveAll(p => p.RackId == placement.RackId);
            MockWorkspaceStore.ListFor(_store.RackPlacements, floorId).Add(placement);
            _store.Log(ActivitySeverity.Info, ActivityCategory.Rack,
                $"Rack colocado en {floor.Name} ({placement.Position.X:0}, {placement.Position.Y:0})", placement.RackName);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task MoveRackAsync(FloorId floorId, RackId rackId, PlanPoint position, double rotationDeg, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            RequireFloor(floorId);
            var list = MockWorkspaceStore.ListFor(_store.RackPlacements, floorId);
            var index = list.FindIndex(p => p.RackId == rackId);
            if (index < 0) throw new KeyNotFoundException("El rack no está colocado en esta planta.");
            var updated = list[index] with { Position = position, RotationDeg = rotationDeg };
            list[index] = updated;
            _store.Log(ActivitySeverity.Info, ActivityCategory.Rack,
                $"Rack movido a ({position.X:0}, {position.Y:0}) · giro {rotationDeg:0}°", updated.RackName);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task<CableRunDto> AddCableRunAsync(FloorId floorId, CableRunDto run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        lock (_store.Gate)
        {
            RequireFloor(floorId);
            Validate(run);
            var saved = run.Id.Value == Guid.Empty ? run with { Id = new CableRunId(Guid.NewGuid()) } : run;
            var list = MockWorkspaceStore.ListFor(_store.CableRuns, floorId);
            if (list.Any(r => r.Id == saved.Id)) throw new InvalidOperationException("Ya existe un tendido con ese identificador.");
            list.Add(saved);
            _store.Log(ActivitySeverity.Info, ActivityCategory.Cable, $"Cable {saved.Category} trazado ({saved.Vertices.Count} vértices)", saved.Label);
            return Task.FromResult(saved);
        }
    }

    /// <inheritdoc />
    public Task UpdateCableRunAsync(FloorId floorId, CableRunDto run, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(run);
        lock (_store.Gate)
        {
            Validate(run);
            var list = MockWorkspaceStore.ListFor(_store.CableRuns, floorId);
            var index = list.FindIndex(r => r.Id == run.Id);
            if (index < 0) throw new KeyNotFoundException("No existe el tendido.");
            list[index] = run;
            _store.Log(ActivitySeverity.Info, ActivityCategory.Cable, "Trazado de cable modificado", run.Label);
        }
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RemoveCableRunAsync(FloorId floorId, CableRunId runId, CancellationToken ct = default)
    {
        lock (_store.Gate)
        {
            var list = MockWorkspaceStore.ListFor(_store.CableRuns, floorId);
            var run = list.FirstOrDefault(r => r.Id == runId);
            if (run is not null)
            {
                list.Remove(run);
                _store.Log(ActivitySeverity.Warning, ActivityCategory.Cable, "Cable eliminado del plano", run.Label);
            }
        }
        return Task.CompletedTask;
    }

    private FloorDto RequireFloor(FloorId floorId)
        => _store.Floors.FirstOrDefault(f => f.Id == floorId) ?? throw new KeyNotFoundException("No existe la planta.");

    /// <summary>Solo se admiten tramos horizontales o verticales (esquinas de 90°).</summary>
    private static void Validate(CableRunDto run)
    {
        if (run.Vertices.Count < 2) throw new ArgumentException("Un tendido necesita al menos dos vértices.", nameof(run));
        for (var i = 1; i < run.Vertices.Count; i++)
        {
            var a = run.Vertices[i - 1];
            var b = run.Vertices[i];
            if (Math.Abs(a.X - b.X) > 0.01 && Math.Abs(a.Y - b.Y) > 0.01)
            {
                throw new ArgumentException($"El tramo {i} no es horizontal ni vertical.", nameof(run));
            }
        }
    }
}
