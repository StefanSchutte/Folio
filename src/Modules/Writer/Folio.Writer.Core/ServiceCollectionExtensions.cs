using Folio.Core.Abstractions;
using Folio.Writer.Core.IO;
using Folio.Writer.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Writer.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioWriterCore(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentModule, WriterDocumentModule>();
        services.AddSingleton<IDocumentConverter, WriterToPdfConverter>();
        services.AddSingleton<IDocumentConverter, WriterToMarkdownConverter>();
        return services;
    }
}
