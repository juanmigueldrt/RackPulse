using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Core.Geometry;

namespace RackPulse.App.Controls.FloorPlan;

/// <summary>
/// Multi-selección de salas del plano (ORC-234), compartida por <see cref="RoomSelectionLayer"/>,
/// <see cref="RoomRotationLayer"/>, el panel de salas y el editor de vértices. Con plano cargado excluye siempre la sala
/// DEFAULT y las salas sin contorno (&lt; 3 vértices). Mantiene un orden estable sin duplicados y recalcula
/// <see cref="SelectedRooms"/>, <see cref="Pivot"/> y <see cref="Bounds"/> en cada cambio.
/// </summary>
public sealed class RoomSelectionModel
{
    private static readonly IReadOnlyList<RoomId> NoIds = Array.Empty<RoomId>();
    private static readonly IReadOnlyList<RoomDto> NoRooms = Array.Empty<RoomDto>();

    private List<RoomId> _ids = new();

    /// <summary>Plano actual, o nulo.</summary>
    public FloorPlanDto? Plan { get; private set; }

    /// <summary>Salas seleccionadas (orden de selección, sin duplicados).</summary>
    public IReadOnlyList<RoomId> Selected { get; private set; } = NoIds;

    /// <summary>Salas seleccionadas presentes en el plano (mismo orden que <see cref="Selected"/>).</summary>
    public IReadOnlyList<RoomDto> SelectedRooms { get; private set; } = NoRooms;

    /// <summary>Hay al menos una sala seleccionada.</summary>
    public bool HasSelection => Selected.Count > 0;

    /// <summary>Pivote común del grupo (<see cref="RoomRotationMath.GroupPivot"/>).</summary>
    public PlanPoint Pivot { get; private set; }

    /// <summary>Caja envolvente del grupo (<see cref="RoomRotationMath.GroupBounds"/>).</summary>
    public RackPulse.Contracts.Dtos.PlanRect Bounds { get; private set; }

    /// <summary>Cambió la selección, o el plano alteró las salas, el pivote o la caja de la selección.</summary>
    public event EventHandler? Changed;

    /// <summary>Cambia el plano: descarta las salas que ya no existen o dejan de ser seleccionables.</summary>
    /// <param name="plan">Plano, o nulo.</param>
    public void SetPlan(FloorPlanDto? plan)
    {
        if (ReferenceEquals(Plan, plan))
        {
            return;
        }

        var oldIds = Selected;
        var oldRooms = SelectedRooms;
        var oldPivot = Pivot;
        var oldBounds = Bounds;
        Plan = plan;
        var filtered = Filter(_ids);
        _ids = filtered;
        Recompute();

        var changed = !oldIds.SequenceEqual(Selected)
            || oldPivot != Pivot
            || oldBounds != Bounds
            || oldRooms.Count != SelectedRooms.Count
            || oldRooms.Zip(SelectedRooms).Any(t => !ReferenceEquals(t.First, t.Second) && !SameOutline(t.First, t.Second));
        if (changed)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Reemplaza la selección.</summary>
    /// <param name="roomIds">Salas.</param>
    public void Set(IEnumerable<RoomId> roomIds)
    {
        ArgumentNullException.ThrowIfNull(roomIds);
        Apply(Filter(roomIds));
    }

    /// <summary>Añade la sala si no estaba seleccionada, o la quita si lo estaba.</summary>
    /// <param name="roomId">Sala.</param>
    public void Toggle(RoomId roomId)
    {
        if (_ids.Contains(roomId))
        {
            Apply(_ids.Where(id => id != roomId).ToList());
        }
        else
        {
            Add(roomId);
        }
    }

    /// <summary>Añade una sala a la selección.</summary>
    /// <param name="roomId">Sala.</param>
    public void Add(RoomId roomId) => AddRange(new[] { roomId });

    /// <summary>Añade varias salas a la selección (al final, sin duplicados).</summary>
    /// <param name="roomIds">Salas.</param>
    public void AddRange(IEnumerable<RoomId> roomIds)
    {
        ArgumentNullException.ThrowIfNull(roomIds);
        Apply(Filter(_ids.Concat(roomIds)));
    }

    /// <summary>Vacía la selección.</summary>
    public void Clear() => Apply(new List<RoomId>());

    /// <summary>Indica si la sala está seleccionada.</summary>
    /// <param name="roomId">Sala.</param>
    /// <returns>Verdadero si está en <see cref="Selected"/>.</returns>
    public bool Contains(RoomId roomId) => _ids.Contains(roomId);

    private void Apply(List<RoomId> ids)
    {
        if (ids.SequenceEqual(_ids))
        {
            return;
        }

        _ids = ids;
        Recompute();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private List<RoomId> Filter(IEnumerable<RoomId> roomIds)
    {
        var seen = new HashSet<RoomId>();
        var result = new List<RoomId>();
        foreach (var id in roomIds)
        {
            if (!seen.Add(id))
            {
                continue;
            }

            if (Plan is not null && !IsSelectable(Plan.Rooms.FirstOrDefault(r => r.Id == id)))
            {
                continue;
            }

            result.Add(id);
        }

        return result;
    }

    private void Recompute()
    {
        Selected = _ids.ToArray();
        if (Plan is null)
        {
            SelectedRooms = NoRooms;
        }
        else
        {
            var byId = new Dictionary<RoomId, RoomDto>();
            foreach (var room in Plan.Rooms)
            {
                byId.TryAdd(room.Id, room);
            }

            SelectedRooms = _ids.Where(byId.ContainsKey).Select(id => byId[id]).ToArray();
        }

        Pivot = RoomRotationMath.GroupPivot(SelectedRooms);
        Bounds = RoomRotationMath.GroupBounds(SelectedRooms);
    }

    internal static bool IsSelectable(RoomDto? room) => room is { IsDefault: false, Outline.Count: >= 3 };

    private static bool SameOutline(RoomDto a, RoomDto b) =>
        a.Id == b.Id && a.Name == b.Name && a.Outline.SequenceEqual(b.Outline);
}
