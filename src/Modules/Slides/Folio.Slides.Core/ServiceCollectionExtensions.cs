using Folio.Core.Abstractions;
using Folio.Slides.Core.IO;
using Folio.Slides.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Slides.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioSlidesCore(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentModule, SlideDocumentModule>();
        services.AddSingleton<IDocumentConverter, SlidesToPdfConverter>();
        return services;
    }
}
