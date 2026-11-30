using Microsoft.Extensions.DependencyInjection;
using RackPulse.Contracts.Export;
using RackPulse.Contracts.Geocoding;
using RackPulse.Contracts.Reports;
using RackPulse.Contracts.Services;

namespace RackPulse.Mock;

/// <summary>Registro de los datos simulados en el contenedor de inyección de dependencias.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registra una única instancia singleton de <see cref="MockNetworkDataService"/>, accesible como
    /// <see cref="IMockNetworkDataService"/>, <see cref="IRackQueryService"/> e <see cref="IPortTraceTooltipService"/>,
    /// y el estado compartido <see cref="MockWorkspaceStore"/> (sembrado a partir de ese mismo servicio) con los
    /// 12 servicios de los módulos ORC-186–191, todos singleton y 100 % en memoria.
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

        services.AddSingleton(_ => new MockWorkspaceStore(data));
        services.AddSingleton<ISiteQueryService, MockSiteService>();
        services.AddSingleton<IFloorPlanEditService, MockFloorPlanEditService>();
        services.AddSingleton<IRackLayoutEditService, MockRackLayoutEditService>();
        services.AddSingleton<INetworkService, MockNetworkService>();
        services.AddSingleton<IResourceQueryService, MockResourceQueryService>();
        services.AddSingleton<IActivityLogService, MockActivityLogService>();
        services.AddSingleton<IDeviceLibraryService, MockDeviceLibraryService>();
        services.AddSingleton<IProjectService, MockProjectService>();
        services.AddSingleton<IUserDirectoryService, MockUserDirectoryService>();
        services.AddSingleton<IAppSettingsService, MockAppSettingsService>();
        services.AddSingleton<IDataExchangeService, MockDataExchangeService>();
        services.AddSingleton<IBillingService, MockBillingService>();
        services.AddSingleton<ICsvExportService, MockCsvExportService>();   // P2 · ORC-213
        services.AddSingleton<IRackBomService, MockRackBomService>();       // P2 · ORC-214
        services.AddSingleton<IGeocodingService, MockGeocodingService>();   // P2 · ORC-217
        return services;
    }
}
