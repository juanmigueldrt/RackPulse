namespace RackPulse.Contracts.Services;

/// <summary>Servicio de datos simulados de la Fase 1; combina las dos interfaces que consume la UI.</summary>
public interface IMockNetworkDataService : IRackQueryService, IPortTraceTooltipService
{
}
