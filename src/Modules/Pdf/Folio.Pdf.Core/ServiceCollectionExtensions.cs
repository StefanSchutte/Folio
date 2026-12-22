using Folio.Core.Abstractions;
using Folio.Pdf.Core.IO;
using Folio.Pdf.Core.Rendering;
using Folio.Pdf.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Pdf.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioPdfCore(this IServiceCollection services)
    {
        services.AddSingleton<IPdfPageRenderer, PdfiumPageRenderer>();
        services.AddSingleton<IPdfRenderScheduler, PdfRenderScheduler>();
        services.AddSingleton<IPdfDocumentLoader, PdfDocumentLoader>();
        services.AddSingleton<IPdfDocumentWriter, PdfDocumentWriter>();
        services.AddSingleton<IPdfSearchService, PdfSearchService>();
        services.AddSingleton<IDocumentConverter, PdfToDocxConverter>();
        services.AddSingleton<IDocumentModule, PdfDocumentModule>();
        return services;
    }
}
