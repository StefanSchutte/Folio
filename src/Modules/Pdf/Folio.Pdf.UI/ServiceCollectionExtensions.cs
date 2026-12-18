using Avalonia.Controls;
using Folio.Core.Abstractions;
using Folio.Pdf.Core.Services;
using Folio.Pdf.UI.ViewModels;
using Folio.Pdf.UI.Views;
using Folio.UI.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Pdf.UI;

public sealed class PdfDocumentViewFactory(
    IFileDialogService fileDialogService,
    Func<string, Task>? openFileInShell = null) : IDocumentViewFactory
{
    public bool CanCreate(IDocumentSession session) => session is PdfDocumentSession;

    public Control CreateView(IDocumentSession session)
    {
        if (session is not PdfDocumentSession pdfSession)
            throw new ArgumentException("Expected a PdfDocumentSession.", nameof(session));

        return new PdfViewerView
        {
            DataContext = new PdfViewerViewModel(pdfSession, fileDialogService, openFileInShell)
        };
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioPdfUI(
        this IServiceCollection services,
        Func<IServiceProvider, Func<string, Task>>? openFileResolver = null)
    {
        services.AddSingleton<IDocumentViewFactory>(sp => new PdfDocumentViewFactory(
            sp.GetRequiredService<IFileDialogService>(),
            openFileResolver?.Invoke(sp)));
        return services;
    }
}
