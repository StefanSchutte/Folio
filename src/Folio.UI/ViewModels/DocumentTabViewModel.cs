using Avalonia.Controls;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using Folio.Core.Abstractions;

namespace Folio.UI.ViewModels;

public sealed partial class DocumentTabViewModel : ObservableObject, IAsyncDisposable
{
    private DateTime _lastKnownWriteUtc;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanCloseButtonVisible))]
    private bool _isPinned;

    [ObservableProperty]
    private bool _hasExternalChange;

    public DocumentTabViewModel(IDocumentSession session, Control content)
    {
        Session = session;
        Content = content;
        Session.StateChanged += OnSessionStateChanged;
        RefreshFileTimestamp();
    }

    public IDocumentSession Session { get; }
    public Control Content { get; }
    public string Title => Session.Title;
    public string? FilePath => Session.FilePath;
    public bool IsDirty => Session.IsDirty;
    public bool CanCloseButtonVisible => !IsPinned;
    public bool IsHome => string.Equals(Session.ModuleId, HomeDocumentSession.Id, StringComparison.OrdinalIgnoreCase);
    public bool IsPdf => string.Equals(Session.ModuleId, "folio.pdf", StringComparison.OrdinalIgnoreCase);
    public bool IsSheets => string.Equals(Session.ModuleId, "folio.sheets", StringComparison.OrdinalIgnoreCase);
    public bool IsDocs => string.Equals(Session.ModuleId, "folio.docs", StringComparison.OrdinalIgnoreCase);
    public bool IsWriter => string.Equals(Session.ModuleId, "folio.writer", StringComparison.OrdinalIgnoreCase);
    public bool IsPhoto => string.Equals(Session.ModuleId, "folio.photos", StringComparison.OrdinalIgnoreCase);
    public bool IsSlides => string.Equals(Session.ModuleId, "folio.slides", StringComparison.OrdinalIgnoreCase);
    public bool IsArchive => string.Equals(Session.ModuleId, "folio.archive", StringComparison.OrdinalIgnoreCase);
    public bool IsDiff => string.Equals(Session.ModuleId, "folio.diff", StringComparison.OrdinalIgnoreCase);
    public bool IsDesign => string.Equals(Session.ModuleId, "folio.design", StringComparison.OrdinalIgnoreCase);
    public string DisplayTitle => IsDirty ? $"{Title} •" : Title;

    public void RefreshFileTimestamp()
    {
        HasExternalChange = false;
        if (!string.IsNullOrWhiteSpace(FilePath) && File.Exists(FilePath))
        {
            try
            {
                _lastKnownWriteUtc = File.GetLastWriteTimeUtc(FilePath);
            }
            catch
            {
                _lastKnownWriteUtc = DateTime.MinValue;
            }
        }
        else
        {
            _lastKnownWriteUtc = DateTime.MinValue;
        }
    }

    public bool CheckExternalModification()
    {
        if (IsHome || string.IsNullOrWhiteSpace(FilePath) || _lastKnownWriteUtc == DateTime.MinValue)
            return false;

        try
        {
            if (!File.Exists(FilePath))
                return false;

            var currentWrite = File.GetLastWriteTimeUtc(FilePath);
            if (currentWrite > _lastKnownWriteUtc.AddSeconds(1))
            {
                HasExternalChange = true;
                return true;
            }
        }
        catch
        {
            // ignore transient IO error
        }

        return false;
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(FilePath));
            OnPropertyChanged(nameof(IsDirty));
            OnPropertyChanged(nameof(DisplayTitle));
        }
        else
        {
            Dispatcher.UIThread.Post(() =>
            {
                OnPropertyChanged(nameof(Title));
                OnPropertyChanged(nameof(FilePath));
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
