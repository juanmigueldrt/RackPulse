namespace RackPulse.Contracts.Validation;

/// <summary>Gravedad de una incidencia de validación topológica.</summary>
public enum TopologyIssueSeverity
{
    /// <summary>Aviso no bloqueante: se puede guardar, pero la UI debe mostrarlo.</summary>
    Warning,

    /// <summary>Error bloqueante: impide guardar el cambio.</summary>
    Error
}

/// <summary>Códigos estables de las reglas de validación topológica (pensados para pruebas e i18n).</summary>
public static class TopologyRuleCode
{
    /// <summary>El puerto ya tiene una conexión en esa cara (Front/Back).</summary>
    public const string PortSideAlreadyOccupied = nameof(PortSideAlreadyOccupied);

    /// <summary>Medios físicos incompatibles (RJ45 con SFP+).</summary>
    public const string IncompatiblePortTypes = nameof(IncompatiblePortTypes);

    /// <summary>La conexión forma un bucle entre patch panels.</summary>
    public const string PatchPanelLoop = nameof(PatchPanelLoop);

    /// <summary>La roseta ya tiene su cableado estructurado hacia un puerto de patch panel.</summary>
    public const string OutletAlreadyWired = nameof(OutletAlreadyWired);

    /// <summary>La roseta ya tiene un equipo final conectado.</summary>
    public const string OutletEndpointOccupied = nameof(OutletEndpointOccupied);

    /// <summary>El equipo final ya está conectado a otra roseta.</summary>
    public const string EndpointAlreadyConnected = nameof(EndpointAlreadyConnected);

    /// <summary>El rango de U solapa con otro equipo del mismo rack.</summary>
    public const string RackUOverlap = nameof(RackUOverlap);

    /// <summary>El rango de U se sale del rack o la altura no es válida.</summary>
    public const string RackUOutOfBounds = nameof(RackUOutOfBounds);

    /// <summary>Origen y destino de la conexión son el mismo nodo.</summary>
    public const string SelfConnection = nameof(SelfConnection);

    /// <summary>Un nodo, rack o equipo referenciado no existe.</summary>
    public const string NodeNotFound = nameof(NodeNotFound);

    /// <summary>Los tipos de nodo no encajan con el tipo de conexión.</summary>
    public const string InvalidConnectionShape = nameof(InvalidConnectionShape);

    /// <summary>Ya existe un equipo con ese nombre en el rack.</summary>
    public const string DuplicateDeviceName = nameof(DuplicateDeviceName);

    /// <summary>Ya existe un equipo final con ese nombre.</summary>
    public const string DuplicateEndpointName = nameof(DuplicateEndpointName);

    /// <summary>Falta un dato obligatorio (p. ej. el nombre).</summary>
    public const string RequiredFieldMissing = nameof(RequiredFieldMissing);

    /// <summary>Aviso: equipo que requiere PoE alimentado desde un puerto sin PoE.</summary>
    public const string PoeUnsupported = nameof(PoeUnsupported);

    /// <summary>Aviso: el consumo PoE supera el presupuesto del equipo que lo suministra.</summary>
    public const string PoeBudgetExceeded = nameof(PoeBudgetExceeded);

    /// <summary>Aviso: IP duplicada con otro equipo.</summary>
    public const string DuplicateIpAddress = nameof(DuplicateIpAddress);

    /// <summary>Aviso: MAC duplicada con otro equipo.</summary>
    public const string DuplicateMacAddress = nameof(DuplicateMacAddress);
}

/// <summary>Incidencia de validación topológica.</summary>
/// <param name="Code">Código estable (ver <see cref="TopologyRuleCode"/>).</param>
/// <param name="Severity">Gravedad.</param>
/// <param name="Message">Mensaje legible en español.</param>
/// <param name="PrimaryEntityId">Entidad principal afectada, o nulo.</param>
/// <param name="SecondaryEntityId">Entidad con la que colisiona, o nulo.</param>
public sealed record TopologyIssue(
    string Code,
    TopologyIssueSeverity Severity,
    string Message,
    Guid? PrimaryEntityId = null,
    Guid? SecondaryEntityId = null)
{
    /// <summary>Crea un error bloqueante.</summary>
    /// <param name="code">Código.</param>
    /// <param name="message">Mensaje.</param>
    /// <param name="primary">Entidad principal.</param>
    /// <param name="secondary">Entidad secundaria.</param>
    /// <returns>La incidencia.</returns>
    public static TopologyIssue Error(string code, string message, Guid? primary = null, Guid? secondary = null)
        => new(code, TopologyIssueSeverity.Error, message, primary, secondary);

    /// <summary>Crea un aviso no bloqueante.</summary>
    /// <param name="code">Código.</param>
    /// <param name="message">Mensaje.</param>
    /// <param name="primary">Entidad principal.</param>
    /// <param name="secondary">Entidad secundaria.</param>
    /// <returns>La incidencia.</returns>
    public static TopologyIssue Warning(string code, string message, Guid? primary = null, Guid? secondary = null)
        => new(code, TopologyIssueSeverity.Warning, message, primary, secondary);
}

/// <summary>Resultado inmutable de una validación topológica.</summary>
public sealed class TopologyValidationResult
{
    /// <summary>Resultado sin incidencias.</summary>
    public static TopologyValidationResult Valid { get; } = new(Array.Empty<TopologyIssue>());

    /// <summary>Crea un resultado a partir de sus incidencias (se eliminan duplicados exactos conservando el orden).</summary>
    /// <param name="issues">Incidencias.</param>
    public TopologyValidationResult(IEnumerable<TopologyIssue> issues)
    {
        ArgumentNullException.ThrowIfNull(issues);
        Issues = issues.Distinct().ToArray();
        Errors = Issues.Where(i => i.Severity == TopologyIssueSeverity.Error).ToArray();
        Warnings = Issues.Where(i => i.Severity == TopologyIssueSeverity.Warning).ToArray();
    }

    /// <summary>Todas las incidencias, en orden determinista.</summary>
    public IReadOnlyList<TopologyIssue> Issues { get; }

    /// <summary>Errores bloqueantes.</summary>
    public IReadOnlyList<TopologyIssue> Errors { get; }

    /// <summary>Avisos no bloqueantes.</summary>
    public IReadOnlyList<TopologyIssue> Warnings { get; }

    /// <summary>Verdadero si no hay errores bloqueantes (puede haber avisos).</summary>
    public bool IsValid => Errors.Count == 0;

    /// <summary>Verdadero si hay avisos.</summary>
    public bool HasWarnings => Warnings.Count > 0;

    /// <summary>Indica si hay alguna incidencia con ese código.</summary>
    /// <param name="code">Código.</param>
    /// <returns>Verdadero si existe.</returns>
    public bool Contains(string code) => Issues.Any(i => i.Code == code);

    /// <summary>Combina este resultado con otros.</summary>
    /// <param name="others">Resultados a añadir.</param>
    /// <returns>Resultado combinado.</returns>
    public TopologyValidationResult Merge(params TopologyValidationResult[] others)
        => Merge(new[] { this }.Concat(others ?? Array.Empty<TopologyValidationResult>()));

    /// <summary>Combina varios resultados.</summary>
    /// <param name="results">Resultados.</param>
    /// <returns>Resultado combinado.</returns>
    public static TopologyValidationResult Merge(IEnumerable<TopologyValidationResult> results)
    {
        ArgumentNullException.ThrowIfNull(results);
        var issues = results.Where(r => r is not null).SelectMany(r => r.Issues).ToArray();
        return issues.Length == 0 ? Valid : new TopologyValidationResult(issues);
    }
}
