using Folio.Core.Abstractions;
using Folio.Sheets.Core.IO;
using Folio.Sheets.Core.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Sheets.Core;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioSheetsCore(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentModule, SheetDocumentModule>();
        services.AddSingleton<IDocumentConverter>(_ => new SheetToPdfConverter(".xlsx"));
        services.AddSingleton<IDocumentConverter>(_ => new SheetToPdfConverter(".csv"));
        services.AddSingleton<IDocumentConverter>(_ => new SheetToPdfConverter(".fsheet"));
        return services;
    }
}
