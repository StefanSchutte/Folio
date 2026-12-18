using Avalonia.Controls;
using Folio.Core.Abstractions;
using Folio.UI.Abstractions;
using Folio.Writer.Core.Services;
using Folio.Writer.UI.ViewModels;
using Folio.Writer.UI.Views;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Writer.UI;

public sealed class WriterDocumentViewFactory(
    IFileDialogService fileDialogService,
    Func<string, Task>? openFileInShell = null) : IDocumentViewFactory
{
    public bool CanCreate(IDocumentSession session) => session is WriterDocumentSession;

    public Control CreateView(IDocumentSession session)
    {
        if (session is not WriterDocumentSession writerSession)
            throw new ArgumentException("Expected a WriterDocumentSession.", nameof(session));

        return new WriterView
        {
            DataContext = new WriterViewModel(writerSession, fileDialogService, openFileInShell)
        };
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioWriterUI(
        this IServiceCollection services,
        Func<IServiceProvider, Func<string, Task>>? openFileResolver = null)
    {
        services.AddSingleton<IDocumentViewFactory>(sp => new WriterDocumentViewFactory(
            sp.GetRequiredService<IFileDialogService>(),
            openFileResolver?.Invoke(sp)));
        return services;
    }
}
