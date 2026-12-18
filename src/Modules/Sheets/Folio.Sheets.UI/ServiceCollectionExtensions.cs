using Avalonia.Controls;
using Folio.Core.Abstractions;
using Folio.Sheets.Core.Services;
using Folio.Sheets.UI.ViewModels;
using Folio.Sheets.UI.Views;
using Folio.UI.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Sheets.UI;

public sealed class SheetDocumentViewFactory(
    IFileDialogService fileDialogService,
    Func<string, Task>? openFileInShell = null) : IDocumentViewFactory
{
    public bool CanCreate(IDocumentSession session) => session is SheetDocumentSession;

    public Control CreateView(IDocumentSession session)
    {
        if (session is not SheetDocumentSession sheetSession)
            throw new ArgumentException("Expected a SheetDocumentSession.", nameof(session));

        return new SheetView
        {
            DataContext = new SheetViewModel(sheetSession, fileDialogService, openFileInShell)
        };
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioSheetsUI(
        this IServiceCollection services,
        Func<IServiceProvider, Func<string, Task>>? openFileResolver = null)
    {
        services.AddSingleton<IDocumentViewFactory>(sp => new SheetDocumentViewFactory(
            sp.GetRequiredService<IFileDialogService>(),
            openFileResolver?.Invoke(sp)));
        return services;
    }
}
