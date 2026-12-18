using Folio.Core.Abstractions;
using Folio.Diff.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Diff.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioDiffCore(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentModule, DiffDocumentModule>();
        return services;
    }
}
