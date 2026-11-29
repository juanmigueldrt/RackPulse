using System.Diagnostics.CodeAnalysis;
using RackPulse.Contracts;
using RackPulse.Contracts.Dtos;

namespace RackPulse.Core.Traceability;

/// <summary>
/// Complemento de <c>IPortTraceTooltipService</c> para las vistas que guardan trazas en una caché propia
/// (el diccionario del rack abierto, el tooltip visible): avisa de cuándo dejan de valer y permite releerlas
/// sin esperas. Lo implementa <see cref="GraphPortTraceTooltipService"/>; el mock de la Fase 1 no lo implementa
/// porque sus trazas nunca cambian.
/// </summary>
/// <remarks>
/// <para><b>Patrón de refresco</b> (M3-06): suscribirse a <see cref="TracesInvalidated"/>; en el manejador, saltar al
/// hilo de UI (<c>DispatcherQueue.TryEnqueue</c>), volver a pedir <c>GetTracesForRackAsync</c> y sustituir el
/// diccionario del lienzo; si hay un tooltip abierto, volver a mostrarlo con la traza nueva del mismo puerto.</para>
/// <para><b>Carreras.</b> Para descartar una respuesta que haya quedado antigua mientras se esperaba, leer
/// <see cref="Version"/> antes de pedir las trazas y compararla al recibirlas: si cambió, llegará (o ya llegó)
/// otro <see cref="TracesInvalidated"/> y hay que volver a pedirlas.</para>
/// </remarks>
public interface IPortTraceInvalidationSource
{
    /// <summary>Versión monotónica de las trazas; cambia con cada invalidación del grafo.</summary>
    long Version { get; }

    /// <summary>Indica si hay trazas al día en memoria (falso en el arranque en frío y justo tras invalidar).</summary>
    bool IsReady { get; }

    /// <summary>
    /// Se lanza cuando cualquier traza entregada antes puede haber cambiado. Se lanza en el hilo que mutó los datos
    /// (puede no ser el de UI) y antes de que el grafo se haya recargado: el manejador no debe bloquear.
    /// </summary>
    event EventHandler? TracesInvalidated;

    /// <summary>
    /// Traza de un puerto sin esperas ni E/S: O(1) sobre el grafo ya cargado y al día. Nunca devuelve una traza
    /// anterior a la última invalidación.
    /// </summary>
    /// <param name="portId">Puerto.</param>
    /// <param name="trace">Traza al día; para un puerto inexistente, la traza libre vacía (igual que el mock).</param>
    /// <returns>Falso si el grafo no está cargado o está invalidado; en ese caso hay que usar la variante asíncrona.</returns>
    bool TryGetTrace(PortId portId, [NotNullWhen(true)] out PortTraceDto? trace);
}
