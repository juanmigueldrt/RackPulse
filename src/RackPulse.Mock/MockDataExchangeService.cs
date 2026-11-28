using System.Text.Json;
using System.Text.Json.Serialization;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>
/// Importa y exporta en JSON (<see cref="System.Text.Json"/>) el estado en memoria de <see cref="MockWorkspaceStore"/>.
/// Solo usa el flujo que recibe: no lee ni escribe base de datos ni archivos por su cuenta.
/// </summary>
public sealed class MockDataExchangeService : IDataExchangeService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly MockWorkspaceStore _store;

    /// <summary>Crea el servicio sobre el almacén compartido.</summary>
    /// <param name="store">Estado en memoria compartido.</param>
    public MockDataExchangeService(MockWorkspaceStore store) => _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <inheritdoc />
    public async Task<ExportSummaryDto> ExportAsync(Stream destination, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        Snapshot snapshot;
        ExportSummaryDto summary;
        lock (_store.Gate)
        {
            snapshot = Capture();
            summary = Summarize(snapshot);
            _store.Log(ActivitySeverity.Info, ActivityCategory.Settings,
                $"Exportación JSON: {summary.Sites} locales, {summary.Racks} racks, {summary.Ports} puertos, {summary.CableRuns} cables", "Configuración · Importar y Exportar");
        }
        await JsonSerializer.SerializeAsync(destination, snapshot, JsonOptions, ct).ConfigureAwait(false);
        await destination.FlushAsync(ct).ConfigureAwait(false);
        return summary;
    }

    /// <inheritdoc />
    public async Task<ExportSummaryDto> ImportAsync(Stream source, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        Snapshot? snapshot;
        try
        {
            snapshot = await JsonSerializer.DeserializeAsync<Snapshot>(source, JsonOptions, ct).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("El archivo no es una exportación válida de RackPulse.", ex);
        }
        if (snapshot is null || snapshot.Version != Snapshot.CurrentVersion)
        {
            throw new InvalidDataException("El archivo no es una exportación compatible de RackPulse.");
        }

        lock (_store.Gate)
        {
            Restore(snapshot);
            var summary = Summarize(snapshot);
            _store.Log(ActivitySeverity.Warning, ActivityCategory.Settings,
                $"Importación JSON: {summary.Sites} locales, {summary.Racks} racks, {summary.Ports} puertos, {summary.CableRuns} cables", "Configuración · Importar y Exportar");
            return summary;
        }
    }

    private Snapshot Capture() => new(
        Snapshot.CurrentVersion,
        DateTimeOffset.Now,
        _store.Sites.ToList(),
        _store.Floors.ToList(),
        _store.Rooms.ToList(),
        Buckets(_store.RackPlacements),
        Buckets(_store.OutletPlacements),
        Buckets(_store.CableRuns),
        _store.Racks.Select(r => new RackSnapshot(r.Id, r.Name, r.Location, r.HeightU, r.Front.ToList(), r.Back.ToList())).ToList(),
        _store.Networks.ToList(),
        _store.Wlans.ToList(),
        Buckets(_store.PortAssignments),
        _store.Templates.ToList(),
        _store.Projects.ToList(),
        _store.Users.ToList(),
        _store.MapSettings,
        _store.Customers.ToList(),
        _store.Invoices.ToList(),
        _store.Activity.ToList());

    private void Restore(Snapshot s)
    {
        Replace(_store.Sites, s.Sites);
        Replace(_store.Floors, s.Floors);
        Replace(_store.Rooms, s.Rooms);
        Replace(_store.RackPlacements, s.RackPlacements);
        Replace(_store.OutletPlacements, s.OutletPlacements);
        Replace(_store.CableRuns, s.CableRuns);
        _store.Racks.Clear();
        foreach (var r in s.Racks)
        {
            var rack = new MockWorkspaceStore.RackState(r.Id, r.Name, r.Location, r.HeightU);
            rack.Front.AddRange(r.Front);
            rack.Back.AddRange(r.Back);
            _store.Racks.Add(rack);
        }
        Replace(_store.Networks, s.Networks);
        Replace(_store.Wlans, s.Wlans);
        Replace(_store.PortAssignments, s.PortAssignments);
        Replace(_store.Templates, s.Templates);
        Replace(_store.Projects, s.Projects);
        Replace(_store.Users, s.Users);
        _store.MapSettings = s.MapSettings;
        Replace(_store.Customers, s.Customers);
        Replace(_store.Invoices, s.Invoices);
        Replace(_store.Activity, s.Activity);
    }

    private static ExportSummaryDto Summarize(Snapshot s) => new(
        s.Sites.Count,
        s.Racks.Count,
        s.Racks.Sum(r => r.Front.Sum(d => d.Ports.Count) + r.Back.Sum(d => d.Ports.Count)),
        s.CableRuns.Sum(b => b.Items.Count),
        DateTimeOffset.Now);

    private static List<FloorBucket<T>> Buckets<T>(Dictionary<FloorId, List<T>> map)
        => map.Select(kv => new FloorBucket<T>(kv.Key, kv.Value.ToList())).ToList();

    private static void Replace<T>(List<T> target, IReadOnlyList<T>? source)
    {
        target.Clear();
        if (source is not null) target.AddRange(source);
    }

    private static void Replace<T>(Dictionary<FloorId, List<T>> target, IReadOnlyList<FloorBucket<T>>? source)
    {
        target.Clear();
        if (source is null) return;
        foreach (var b in source) target[b.FloorId] = b.Items.ToList();
    }

    /// <summary>Lista de elementos de una planta (los diccionarios con clave struct no se serializan directamente).</summary>
    internal sealed record FloorBucket<T>(FloorId FloorId, IReadOnlyList<T> Items);

    /// <summary>Rack con sus dos caras.</summary>
    internal sealed record RackSnapshot(RackId Id, string Name, string Location, int HeightU, IReadOnlyList<RackDeviceDto> Front, IReadOnlyList<RackDeviceDto> Back);

    /// <summary>Documento JSON completo de la exportación.</summary>
    internal sealed record Snapshot(
        int Version,
        DateTimeOffset ExportedAt,
        IReadOnlyList<MockWorkspaceStore.SiteState> Sites,
        IReadOnlyList<FloorDto> Floors,
        IReadOnlyList<RoomDto> Rooms,
        IReadOnlyList<FloorBucket<RackPlacementDto>> RackPlacements,
        IReadOnlyList<FloorBucket<OutletPlacementDto>> OutletPlacements,
        IReadOnlyList<FloorBucket<CableRunDto>> CableRuns,
        IReadOnlyList<RackSnapshot> Racks,
        IReadOnlyList<NetworkDto> Networks,
        IReadOnlyList<WlanDto> Wlans,
        IReadOnlyList<FloorBucket<PortAssignmentDto>> PortAssignments,
        IReadOnlyList<DeviceTemplateDto> Templates,
        IReadOnlyList<ProjectDto> Projects,
        IReadOnlyList<UserDto> Users,
        MapSettingsDto MapSettings,
        IReadOnlyList<CustomerDto> Customers,
        IReadOnlyList<InvoiceDto> Invoices,
        IReadOnlyList<ActivityEntryDto> Activity)
    {
        /// <summary>Versión del formato de exportación.</summary>
        public const int CurrentVersion = 1;
    }
}
