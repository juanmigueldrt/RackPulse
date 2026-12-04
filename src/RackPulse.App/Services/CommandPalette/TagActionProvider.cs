using RackPulse.Contracts.CommandPalette;
using RackPulse.Contracts.Tags;
using RackPulse.Core.CommandPalette;

namespace RackPulse.App.Services.CommandPalette;

/// <summary>
/// Sugerencias de etiqueta de Ctrl+K (ORC-259, ids <c>tag.*</c>): una acción «#etiqueta» por cada etiqueta de la
/// organización activa; elegirla rellena la caja con ese filtro (<c>#etiqueta </c>) y relanza la búsqueda. Al escribir
/// <c>#</c> aparecen todas; con texto, las que contienen ese texto.
/// </summary>
public sealed class TagActionProvider : CommandPaletteProviderBase
{
    private readonly ITagService _tags;
    private readonly Action<string> _applyQuery;

    /// <summary>Crea el proveedor.</summary>
    /// <param name="tags">Catálogo de etiquetas.</param>
    /// <param name="applyQuery">Escribe un texto en la caja de búsqueda global y lo lanza (hilo de UI).</param>
    public TagActionProvider(ITagService tags, Action<string> applyQuery)
    {
        _tags = tags ?? throw new ArgumentNullException(nameof(tags));
        _applyQuery = applyQuery ?? throw new ArgumentNullException(nameof(applyQuery));
    }

    /// <inheritdoc />
    public override string IdPrefix => "tag.";

    /// <inheritdoc />
    protected override async Task<IReadOnlyList<CommandPaletteCommand>> BuildAsync(CancellationToken ct)
    {
        var tags = await _tags.GetTagsAsync(ct).ConfigureAwait(true);
        var section = CommandPaletteStrings.SectionLabel(CommandPaletteSection.Navigation);
        var subtitle = UiText.Get("Tags_PaletteSubtitle", "Tags_PaletteSubtitle");
        return tags.Select(t => CommandPaletteCommand.Sync(
            new CommandPaletteActionDto($"tag.{t.Id.Value:N}", "#" + t.Name, CommandPaletteSection.Navigation, subtitle, "Tag", ["etiqueta", "tag", "filtro", "filter"]),
            () =>
            {
                _applyQuery("#" + t.Name + " ");
                return true;
            })).ToList();
    }
}
