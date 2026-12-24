using Folio.Core.Abstractions;
using Folio.Design.Core.IO;
using Folio.Design.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Design.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioDesignCore(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentModule, DesignDocumentModule>();
        services.AddSingleton<IDocumentConverter, DesignToPdfConverter>();
        services.AddSingleton<IDocumentConverter, DesignToSvgConverter>();
        return services;
    }
}
