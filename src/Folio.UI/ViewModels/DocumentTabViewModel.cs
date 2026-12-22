using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Folio.Core.Abstractions;

namespace Folio.UI.ViewModels;

public sealed partial class DocumentTabViewModel : ObservableObject, IAsyncDisposable
{
    public DocumentTabViewModel(IDocumentSession session, Control content)
    {
        Session = session;
        Content = content;
        Session.StateChanged += OnSessionStateChanged;
    }

    public IDocumentSession Session { get; }
    public Control Content { get; }
    public string Title => Session.Title;
    public string? FilePath => Session.FilePath;
    public bool IsDirty => Session.IsDirty;
    public bool IsHome => string.Equals(Session.ModuleId, HomeDocumentSession.Id, StringComparison.OrdinalIgnoreCase);
    public bool IsPdf => string.Equals(Session.ModuleId, "folio.pdf", StringComparison.OrdinalIgnoreCase);
    public bool IsSheets => string.Equals(Session.ModuleId, "folio.sheets", StringComparison.OrdinalIgnoreCase);
    public bool IsDocs => string.Equals(Session.ModuleId, "folio.docs", StringComparison.OrdinalIgnoreCase);
    public bool IsWriter => string.Equals(Session.ModuleId, "folio.writer", StringComparison.OrdinalIgnoreCase);
    public bool IsPhoto => string.Equals(Session.ModuleId, "folio.photos", StringComparison.OrdinalIgnoreCase);
    public bool IsSlides => string.Equals(Session.ModuleId, "folio.slides", StringComparison.OrdinalIgnoreCase);
    public bool IsArchive => string.Equals(Session.ModuleId, "folio.archive", StringComparison.OrdinalIgnoreCase);
    public bool IsDiff => string.Equals(Session.ModuleId, "folio.diff", StringComparison.OrdinalIgnoreCase);
    public string DisplayTitle => IsDirty ? $"{Title} •" : Title;

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(DisplayTitle));
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                OnPropertyChanged(nameof(Title));
                OnPropertyChanged(nameof(IsDirty));
                OnPropertyChanged(nameof(DisplayTitle));
            });
        }
    }

    public async ValueTask DisposeAsync()
    {
        Session.StateChanged -= OnSessionStateChanged;
        try
        {
            if (Content.DataContext is IDisposable disposableVm)
                disposableVm.Dispose();
        }
        finally
        {
            await Session.DisposeAsync();
        }
    }
}
