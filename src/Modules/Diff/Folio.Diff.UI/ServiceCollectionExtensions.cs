using Avalonia.Controls;
using Folio.Core.Abstractions;
using Folio.Diff.Core.Services;
using Folio.Diff.UI.ViewModels;
using Folio.Diff.UI.Views;
using Folio.UI.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Folio.Diff.UI;

public sealed class DiffDocumentViewFactory(IFileDialogService fileDialogService) : IDocumentViewFactory
{
    public bool CanCreate(IDocumentSession session) => session is DiffDocumentSession;

    public Control CreateView(IDocumentSession session)
    {
        if (session is not DiffDocumentSession diffSession)
            throw new ArgumentException("Expected a DiffDocumentSession.", nameof(session));

        return new DiffView
        {
            DataContext = new DiffViewModel(diffSession, fileDialogService)
        };
    }
}

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddFolioDiffUI(this IServiceCollection services)
    {
        services.AddSingleton<IDocumentViewFactory, DiffDocumentViewFactory>();
        return services;
    }
}
