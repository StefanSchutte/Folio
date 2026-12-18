using Avalonia.Controls;
using Folio.Core.Abstractions;
using Folio.Slides.Core.Services;
using Folio.Slides.UI.ViewModels;
using Folio.Slides.UI.Views;
using Folio.UI.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Slides.UI;

public sealed class SlideDocumentViewFactory(
    IFileDialogService fileDialogService,
    Func<string, Task>? openFileInShell = null) : IDocumentViewFactory
{
    public bool CanCreate(IDocumentSession session) => session is SlideDocumentSession;

    public Control CreateView(IDocumentSession session)
    {
        if (session is not SlideDocumentSession slideSession)
            throw new ArgumentException("Expected a SlideDocumentSession.", nameof(session));

        return new SlidesView
        {
            DataContext = new SlidesViewModel(slideSession, fileDialogService, openFileInShell)
        };
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioSlidesUI(
        this IServiceCollection services,
        Func<IServiceProvider, Func<string, Task>>? openFileResolver = null)
    {
        services.AddSingleton<IDocumentViewFactory>(sp => new SlideDocumentViewFactory(
            sp.GetRequiredService<IFileDialogService>(),
            openFileResolver?.Invoke(sp)));
        return services;
    }
}
