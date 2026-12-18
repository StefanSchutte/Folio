using Avalonia.Controls;
using Folio.Core.Abstractions;
using Folio.Photos.Core.Services;
using Folio.Photos.UI.ViewModels;
using Folio.Photos.UI.Views;
using Folio.UI.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Photos.UI;

public sealed class PhotoDocumentViewFactory(
    IFileDialogService fileDialogService,
    Func<string, Task>? openFileInShell = null) : IDocumentViewFactory
{
    public bool CanCreate(IDocumentSession session) => session is PhotoDocumentSession;

    public Control CreateView(IDocumentSession session)
    {
        if (session is not PhotoDocumentSession photoSession)
            throw new ArgumentException("Expected a PhotoDocumentSession.", nameof(session));

        return new PhotoView
        {
            DataContext = new PhotoViewModel(photoSession, fileDialogService, openFileInShell)
        };
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioPhotosUI(
        this IServiceCollection services,
        Func<IServiceProvider, Func<string, Task>>? openFileResolver = null)
    {
        services.AddSingleton<IDocumentViewFactory>(sp => new PhotoDocumentViewFactory(
            sp.GetRequiredService<IFileDialogService>(),
            openFileResolver?.Invoke(sp)));
        return services;
    }
}
