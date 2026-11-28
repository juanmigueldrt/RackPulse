using Microsoft.Extensions.DependencyInjection;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Registro de los datos simulados en el contenedor de inyección de dependencias.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra una única instancia singleton de <see cref="MockNetworkDataService"/>, accesible como
    /// <see cref="IMockNetworkDataService"/>, <see cref="IRackQueryService"/> e <see cref="IPortTraceTooltipService"/>.
    /// </summary>
    /// <param name="services">Colección de servicios donde registrar los datos simulados.</param>
    /// <returns>La misma colección de servicios, para encadenar llamadas.</returns>
    public static IServiceCollection AddMockData(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        var data = new MockNetworkDataService();
        services.AddSingleton<IMockNetworkDataService>(data);
        services.AddSingleton<IRackQueryService>(sp => sp.GetRequiredService<IMockNetworkDataService>());
        services.AddSingleton<IPortTraceTooltipService>(sp => sp.GetRequiredService<IMockNetworkDataService>());
        return services;
    }
}
