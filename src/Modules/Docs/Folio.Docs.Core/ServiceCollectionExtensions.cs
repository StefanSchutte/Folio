using Folio.Core.Abstractions;
using Folio.Docs.Core.IO;
using Folio.Docs.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Docs.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioDocsCore(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentModule, DocDocumentModule>();
        services.AddSingleton<IDocumentConverter>(_ => new DocToPdfConverter(".md"));
        services.AddSingleton<IDocumentConverter>(_ => new DocToPdfConverter(".txt"));
        services.AddSingleton<IDocumentConverter, DocToDocxConverter>();
        return services;
    }
}
