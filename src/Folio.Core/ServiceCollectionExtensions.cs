using Folio.Core.Abstractions;
using Folio.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioCore(this IServiceCollection services)
    {
        services.AddSingleton<IModuleRegistry, ModuleRegistry>();
        services.AddSingleton<IConversionRegistry, ConversionRegistry>();
        services.AddSingleton<IBackgroundJobService, BackgroundJobService>();
        services.AddSingleton<IRecentFilesService>(_ => new JsonRecentFilesService());
        services.AddSingleton<IUserSettingsService>(_ => new JsonUserSettingsService());
        return services;
    }
}
