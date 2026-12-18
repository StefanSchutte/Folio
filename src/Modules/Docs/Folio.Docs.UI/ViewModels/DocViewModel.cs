using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Docs.Core.Parsing;
using Folio.Docs.Core.Services;
using Folio.UI.Abstractions;

namespace Folio.Docs.UI.ViewModels;

public enum DocViewMode
{
    Editor,
    Split,
    Preview
}

public sealed partial class DocViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly DocDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;

    [ObservableProperty]
    private string _content;

    [ObservableProperty]
    private string _previewMarkdown;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsEditorOnly))]
    [NotifyPropertyChangedFor(nameof(IsSplitMode))]
    [NotifyPropertyChangedFor(nameof(IsPreviewOnly))]
    [NotifyPropertyChangedFor(nameof(ShowEditor))]
    [NotifyPropertyChangedFor(nameof(ShowPreview))]
    private DocViewMode _viewMode = DocViewMode.Split;

    [ObservableProperty]
    private string _telemetryText = string.Empty;

    public DocViewModel(
        DocDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;
        _content = session.Content;
        _previewMarkdown = session.Content;

        _session.StateChanged += OnSessionStateChanged;
        UpdateTelemetry();
    }

    public bool IsDirty => _session.IsDirty;
    public bool IsEditorOnly => ViewMode == DocViewMode.Editor;
    public bool IsSplitMode => ViewMode == DocViewMode.Split;
    public bool IsPreviewOnly => ViewMode == DocViewMode.Preview;
    public bool ShowEditor => ViewMode is DocViewMode.Editor or DocViewMode.Split;
    public bool ShowPreview => ViewMode is DocViewMode.Split or DocViewMode.Preview;

    partial void OnContentChanged(string value)
    {
        var safe = value ?? string.Empty;
        _session.UpdateContent(safe);
        PreviewMarkdown = safe;
        UpdateTelemetry();
    }

    [RelayCommand]
    public void SetViewMode(string mode)
    {
        if (Enum.TryParse<DocViewMode>(mode, ignoreCase: true, out var parsed))
            ViewMode = parsed;
    }

    [RelayCommand]
    public async Task SaveAsync()
    {
        if (string.IsNullOrWhiteSpace(_session.FilePath))
        {
            await SaveAsAsync();
            return;
        }
        await _session.SaveAsync();
    }

    [RelayCommand]
    public async Task SaveAsAsync()
    {
        var dest = await _fileDialogService.ShowSaveFileAsync(_session.Title, ".md");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.SaveAsAsync(dest);
    }

    [RelayCommand]
    public async Task ExportPdfAsync()
    {
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.pdf", ".pdf");
        if (string.IsNullOrWhiteSpace(dest)) return;
        await _session.ExportPdfAsync(dest);
        if (_openFileInShell is not null)
            await _openFileInShell(dest);
    }

    [RelayCommand]
    public void LoadSample()
    {
        Content = SampleDocFactory.SampleMarkdown;
    }

    private void OnSessionStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(IsDirty)));
    }

    private void UpdateTelemetry()
    {
        var stats = MarkdownParser.ComputeStats(Content ?? string.Empty);
        var minLabel = stats.ReadingMinutes <= 1 ? "1 min read" : string.Create(CultureInfo.InvariantCulture, $"{stats.ReadingMinutes} min read");
        TelemetryText = string.Create(CultureInfo.InvariantCulture, $"{stats.Words} words · {minLabel}");
    }

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("docs.split", "Docs: Split View", "Docs", null, _ => { ViewMode = DocViewMode.Split; return Task.CompletedTask; }),
        new("docs.editor", "Docs: Editor Only", "Docs", null, _ => { ViewMode = DocViewMode.Editor; return Task.CompletedTask; }),
        new("docs.preview", "Docs: Preview Only", "Docs", null, _ => { ViewMode = DocViewMode.Preview; return Task.CompletedTask; }),
        new("docs.exportPdf", "Export Document to PDF...", "Docs", null, _ => ExportPdfAsync())
    ];

    public void Dispose()
    {
        _session.StateChanged -= OnSessionStateChanged;
    }
}
