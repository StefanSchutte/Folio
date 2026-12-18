using Avalonia.Controls;
using Folio.Archive.Core.Services;
using Folio.Archive.UI.ViewModels;
using Folio.Archive.UI.Views;
using Folio.Core.Abstractions;
using Folio.UI.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Archive.UI;

public sealed class ArchiveDocumentViewFactory(
    IFileDialogService fileDialogService,
    Func<string, Task>? openFileInShell = null) : IDocumentViewFactory
{
    public bool CanCreate(IDocumentSession session) => session is ArchiveDocumentSession;

    public Control CreateView(IDocumentSession session)
    {
        if (session is not ArchiveDocumentSession archiveSession)
            throw new ArgumentException("Expected an ArchiveDocumentSession.", nameof(session));

        return new ArchiveView
        {
            DataContext = new ArchiveViewModel(archiveSession, fileDialogService, openFileInShell)
        };
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioArchiveUI(
        this IServiceCollection services,
        Func<IServiceProvider, Func<string, Task>>? openFileResolver = null)
    {
        services.AddSingleton<IDocumentViewFactory>(sp => new ArchiveDocumentViewFactory(
            sp.GetRequiredService<IFileDialogService>(),
            openFileResolver?.Invoke(sp)));
        return services;
    }
}
