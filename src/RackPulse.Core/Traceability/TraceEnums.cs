namespace RackPulse.Core.Traceability;

/// <summary>Tipo de nodo del grafo de trazabilidad física.</summary>
public enum TraceNodeKind
{
    /// <summary>Puerto de un equipo activo del rack (switch, router, firewall, servidor...).</summary>
    DevicePort,

    /// <summary>Puerto de un patch panel (cara frontal de latiguillo y trasera de cableado estructurado).</summary>
    PatchPanelPort,

    /// <summary>Roseta de pared o suelo.</summary>
    Outlet,

    /// <summary>Equipo final (PC, AP, impresora, cámara, teléfono IP...).</summary>
    Endpoint
}

/// <summary>Espacio de identificadores de un <see cref="TraceNodeKey"/>.</summary>
/// <remarks>
/// Los puertos de equipo activo y de patch panel comparten el espacio <see cref="Port"/> porque
/// <c>PortId</c> es global: así una clave se puede construir sin saber de antemano si el puerto es de panel.
/// </remarks>
public enum TraceEntityKind
{
    /// <summary>Puerto (de equipo activo o de patch panel).</summary>
    Port,

    /// <summary>Roseta.</summary>
    Outlet,

    /// <summary>Equipo final.</summary>
    Endpoint
}

/// <summary>Tipo de arista (cable físico) del grafo.</summary>
public enum TraceEdgeKind
{
    /// <summary>
    /// Latiguillo frontal: equipo activo ↔ patch panel, equipo ↔ equipo (uplink), panel ↔ panel
    /// por la cara frontal o directo equipo activo ↔ equipo final.
    /// </summary>
    PatchCable,

    /// <summary>Cableado estructurado fijo (trasero): patch panel ↔ roseta o panel ↔ panel (backbone).</summary>
    StructuredCabling,

    /// <summary>Latiguillo de usuario: roseta ↔ equipo final.</summary>
    UserDrop
}

/// <summary>Cara del nodo por la que entra una arista.</summary>
public enum TraceFace
{
    /// <summary>No especificada: se deduce del tipo de arista (ver <see cref="GraphEdge.FaceAt"/>).</summary>
    Unspecified,

    /// <summary>Cara frontal (latiguillo, o lado de usuario de una roseta).</summary>
    Front,

    /// <summary>Cara trasera (cableado estructurado, o lado de pared de una roseta).</summary>
    Back
}

/// <summary>Estado físico de una arista.</summary>
public enum TraceEdgeState
{
    /// <summary>Estado desconocido (no hay telemetría); no penaliza la cadena.</summary>
    Unknown,

    /// <summary>Enlace activo.</summary>
    LinkUp,

    /// <summary>Cable presente sin enlace (o marcado como averiado).</summary>
    LinkDown
}

/// <summary>
/// Estado rico de una cadena resuelta. Amplía <c>TraceCompleteness</c> (contrato de la UI) con estados que el
/// contrato no puede expresar; <see cref="TraceResolutionResult.Completeness"/> conserva siempre el valor estructural.
/// </summary>
public enum TraceChainStatus
{
    /// <summary>Cadena completa y sin incidencias.</summary>
    Complete,

    /// <summary>Nodo aislado: puerto libre, sin cable.</summary>
    Free,

    /// <summary>Hay cadena hacia el usuario pero falta el equipo activo (latiguillo hacia switch).</summary>
    MissingPatchCord,

    /// <summary>La cadena termina en un puerto de patch panel sin roseta.</summary>
    NoWallOutlet,

    /// <summary>La cadena termina en una roseta sin equipo final.</summary>
    NoEndpoint,

    /// <summary>La cadena es estructuralmente válida pero algún enlace o puerto está caído.</summary>
    LinkDown,

    /// <summary>Cadena rota: referencia huérfana (arista hacia un nodo inexistente) o ramificación física imposible.</summary>
    Broken,

    /// <summary>Se ha detectado un ciclo en el cableado.</summary>
    Cycle,

    /// <summary>El nodo consultado no existe en el grafo.</summary>
    NotFound
}

/// <summary>Incidencias detectadas al resolver una cadena (combinables).</summary>
[Flags]
public enum TraceDiagnostics
{
    /// <summary>Sin incidencias.</summary>
    None = 0,

    /// <summary>Alguna arista está en <see cref="TraceEdgeState.LinkDown"/> o algún puerto activo está caído.</summary>
    LinkDown = 1,

    /// <summary>Algún puerto de la cadena está deshabilitado.</summary>
    PortDisabled = 2,

    /// <summary>El recorrido volvió a un nodo ya visitado.</summary>
    Cycle = 4,

    /// <summary>Un nodo tiene más cables de los físicamente posibles en una cara (p. ej. dos latiguillos en un puerto).</summary>
    Branching = 8,

    /// <summary>Una arista apunta a un nodo que no existe en el snapshot.</summary>
    DanglingEdge = 16,

    /// <summary>El equipo final consultado tiene varias conexiones (varias NIC); se resolvió la primera.</summary>
    MultipleEndpointAttachments = 32,

    /// <summary>El nodo consultado no existe.</summary>
    NodeNotFound = 64
}

/// <summary>Tipo de incidencia detectada al construir el índice a partir de un snapshot.</summary>
public enum GraphBuildIssueKind
{
    /// <summary>Dos nodos con la misma clave; prevalece el último.</summary>
    DuplicateNode,

    /// <summary>Dos aristas con el mismo identificador; prevalece la última.</summary>
    DuplicateEdge,

    /// <summary>Arista con algún extremo inexistente.</summary>
    DanglingEdge,

    /// <summary>Arista cuyos dos extremos son el mismo nodo.</summary>
    SelfLoop
}
