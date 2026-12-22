using Folio.Core.Abstractions;
using Folio.Photos.Core.IO;
using Folio.Photos.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Photos.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioPhotosCore(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentModule, PhotoDocumentModule>();
        services.AddSingleton<IDocumentConverter>(_ => new PhotoToPdfConverter(".png"));
        services.AddSingleton<IDocumentConverter>(_ => new PhotoToPdfConverter(".jpg"));
        services.AddSingleton<IDocumentConverter>(_ => new PhotoToPdfConverter(".jpeg"));
        services.AddSingleton<IDocumentConverter>(_ => new PhotoToPdfConverter(".webp"));
        services.AddSingleton<IDocumentConverter>(_ => new PhotoToPdfConverter(".bmp"));
        services.AddSingleton<IDocumentConverter>(_ => new PhotoToPdfConverter(".gif"));
        return services;
    }
}
