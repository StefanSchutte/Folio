using Folio.Archive.Core.Services;
using Folio.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Archive.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioArchiveCore(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentModule, ArchiveDocumentModule>();
        return services;
    }
}
