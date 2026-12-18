using Avalonia.Controls;
using Folio.Core.Abstractions;
using Folio.Pdf.Core.Services;
using Folio.Pdf.UI.ViewModels;
using Folio.Pdf.UI.Views;
using Folio.UI.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Pdf.UI;

public sealed class PdfDocumentViewFactory(IFileDialogService fileDialogService) : IDocumentViewFactory
{
    public bool CanCreate(IDocumentSession session) => session is PdfDocumentSession;

    public Control CreateView(IDocumentSession session)
    {
        if (session is not PdfDocumentSession pdfSession)
            throw new ArgumentException("Expected a PdfDocumentSession.", nameof(session));

        return new PdfViewerView
        {
            DataContext = new PdfViewerViewModel(pdfSession, fileDialogService)
        };
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioPdfUI(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentViewFactory, PdfDocumentViewFactory>();
        return services;
    }
}
