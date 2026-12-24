using Avalonia.Controls;
using Folio.Core.Abstractions;
using Folio.Design.Core.Services;
using Folio.Design.UI.ViewModels;
using Folio.Design.UI.Views;
using Folio.UI.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Design.UI;

public sealed class DesignDocumentViewFactory(
    IFileDialogService fileDialogService,
    Func<string, Task>? openFileInShell = null) : IDocumentViewFactory
{
    public bool CanCreate(IDocumentSession session) => session is DesignDocumentSession;

    public Control CreateView(IDocumentSession session)
    {
        if (session is not DesignDocumentSession designSession)
            throw new ArgumentException("Expected a DesignDocumentSession.", nameof(session));

        return new DesignView
        {
            DataContext = new DesignViewModel(designSession, fileDialogService, openFileInShell)
        };
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioDesignUI(
        this IServiceCollection services,
        Func<IServiceProvider, Func<string, Task>>? openFileFactory = null)
    {
        services.AddSingleton<IDocumentViewFactory>(sp =>
            new DesignDocumentViewFactory(
                sp.GetRequiredService<IFileDialogService>(),
                openFileFactory?.Invoke(sp)));
        return services;
    }
}
