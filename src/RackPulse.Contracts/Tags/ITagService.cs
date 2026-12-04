using RackPulse.Contracts.Commands;

namespace RackPulse.Contracts.Tags;

/// <summary>
/// Etiquetas (ORC-259) de equipos, locales y redes. El catálogo pertenece a la organización activa. Las escrituras
/// devuelven <see cref="CommandResult"/> (permiso, ámbito y validación) y suben <c>WorkspaceDataVersion</c>.
/// </summary>
public interface ITagService
{
    /// <summary>Catálogo de etiquetas de la organización activa, con recuento de usos.</summary>
    Task<IReadOnlyList<TagDto>> GetTagsAsync(CancellationToken ct = default);

    /// <summary>Crea (<paramref name="id"/> nulo) o edita una etiqueta.</summary>
    Task<CommandResult<TagDto>> SaveTagAsync(TagId? id, TagDraft draft, CancellationToken ct = default);

    /// <summary>Elimina la etiqueta y sus asignaciones.</summary>
    Task<CommandResult> DeleteTagAsync(TagId id, CancellationToken ct = default);

    /// <summary>Sustituye las etiquetas de un equipo.</summary>
    Task<CommandResult> SetDeviceTagsAsync(DeviceId deviceId, IReadOnlyCollection<TagId> tags, CancellationToken ct = default);

    /// <summary>Sustituye las etiquetas de un local.</summary>
    Task<CommandResult> SetSiteTagsAsync(SiteId siteId, IReadOnlyCollection<TagId> tags, CancellationToken ct = default);

    /// <summary>Sustituye las etiquetas de una red (solo las de la organización activa).</summary>
    Task<CommandResult> SetNetworkTagsAsync(NetworkId networkId, IReadOnlyCollection<TagId> tags, CancellationToken ct = default);

    /// <summary>Etiquetas de una entidad (de la organización activa).</summary>
    Task<CommandResult<IReadOnlyList<TagRefDto>>> GetTagsForAsync(TagTargetKind kind, Guid entityId, CancellationToken ct = default);

    /// <summary>Asigna etiquetas en lote a N equipos. Reemplaza las etiquetas actuales de cada equipo (ORC-270).</summary>
    Task<CommandResult<int>> SetDeviceTagsBatchAsync(IReadOnlyCollection<DeviceId> deviceIds, IReadOnlyCollection<TagId> tags, CancellationToken ct = default);
}
