using Avalonia.Controls;
using Folio.Core.Abstractions;
using Folio.Docs.Core.Services;
using Folio.Docs.UI.ViewModels;
using Folio.Docs.UI.Views;
using Folio.UI.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Docs.UI;

public sealed class DocDocumentViewFactory(
    IFileDialogService fileDialogService,
    Func<string, Task>? openFileInShell = null) : IDocumentViewFactory
{
    public bool CanCreate(IDocumentSession session) => session is DocDocumentSession;

    public Control CreateView(IDocumentSession session)
    {
        if (session is not DocDocumentSession docSession)
            throw new ArgumentException("Expected a DocDocumentSession.", nameof(session));

        return new DocView
        {
            DataContext = new DocViewModel(docSession, fileDialogService, openFileInShell)
        };
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioDocsUI(
        this IServiceCollection services,
        Func<IServiceProvider, Func<string, Task>>? openFileResolver = null)
    {
        services.AddSingleton<IDocumentViewFactory>(sp => new DocDocumentViewFactory(
            sp.GetRequiredService<IFileDialogService>(),
            openFileResolver?.Invoke(sp)));
        return services;
    }
}
