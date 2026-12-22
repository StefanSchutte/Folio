using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.UI.Abstractions;

namespace Folio.UI.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private readonly List<string> _tempPrintFiles = [];
    private readonly IModuleRegistry _moduleRegistry;
    private readonly IReadOnlyList<IDocumentViewFactory> _viewFactories;
    private readonly IFileDialogService _fileDialogService;
    private readonly IRecentFilesService _recentFilesService;
    private readonly IBackgroundJobService _jobService;
    private readonly IPrintService _printService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenTabs))]
    [NotifyPropertyChangedFor(nameof(ShowWelcome))]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(CanPrintActive))]
    private DocumentTabViewModel? _activeTab;

    [ObservableProperty]
    private string _statusMessage = "Ready — open a file or press Ctrl+K for commands";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLightTheme))]
    [NotifyPropertyChangedFor(nameof(ThemeTooltip))]
    private bool _isDarkTheme = true;

    [ObservableProperty]
    private bool _isDragOver;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomeSection))]
    [NotifyPropertyChangedFor(nameof(IsNewSection))]
    private string _activeHomeSection = "Home";

    [ObservableProperty]
    private string _recentSearchQuery = string.Empty;

    public MainWindowViewModel(
        IModuleRegistry moduleRegistry,
        IEnumerable<IDocumentViewFactory> viewFactories,
        IFileDialogService fileDialogService,
        IRecentFilesService recentFilesService,
        IBackgroundJobService jobService,
        IPrintService printService)
    {
        _moduleRegistry = moduleRegistry;
        _viewFactories = viewFactories.ToList();
        _fileDialogService = fileDialogService;
        _recentFilesService = recentFilesService;
        _jobService = jobService;
        _printService = printService;

        _jobService.ProgressChanged += OnJobProgressChanged;
        RefreshRecentFiles();
    }

    public ObservableCollection<DocumentTabViewModel> Tabs { get; } = [];
    public ObservableCollection<RecentFileEntry> RecentFiles { get; } = [];
    public ObservableCollection<RecentFileEntry> FilteredRecentFiles { get; } = [];
    public CommandPaletteViewModel CommandPalette { get; } = new();
    public Func<bool, IDocumentSession>? NewSpreadsheetFactory { get; set; }
    public Func<bool, IDocumentSession>? NewDocumentFactory { get; set; }
    public Func<bool, IDocumentSession>? NewWriterFactory { get; set; }
    public Func<bool, IDocumentSession>? NewPhotoFactory { get; set; }
    public Func<bool, IDocumentSession>? NewSlidesFactory { get; set; }
    public Func<bool, IDocumentSession>? NewArchiveFactory { get; set; }
    public Func<bool, IDocumentSession>? NewDiffFactory { get; set; }

    public bool HasOpenTabs => Tabs.Count > 0 && ActiveTab is { IsHome: false };
    public bool ShowWelcome => Tabs.Count == 0 || ActiveTab is { IsHome: true };
    public bool HasRecentFiles => RecentFiles.Count > 0;
    public bool HasFilteredRecentFiles => FilteredRecentFiles.Count > 0;
    public bool ShowNoRecentPlaceholder => FilteredRecentFiles.Count == 0;
    public bool IsHomeSection => string.Equals(ActiveHomeSection, "Home", StringComparison.Ordinal);
    public bool IsNewSection => string.Equals(ActiveHomeSection, "New", StringComparison.Ordinal);
    public string ThemeModeLabel => IsDarkTheme ? "Dark" : "Light";
    public bool CanPrintActive => ActiveTab?.Session.CanPrint == true;
    public bool IsLightTheme => !IsDarkTheme;
    public string ThemeTooltip => IsDarkTheme ? "Switch to Light Theme" : "Switch to Dark Theme";
    public string WindowTitle => ActiveTab is { IsHome: false } tab ? $"{tab.DisplayTitle} — Folio" : "Folio";

    partial void OnActiveTabChanged(DocumentTabViewModel? oldValue, DocumentTabViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= OnActiveTabPropertyChanged;
        if (newValue is not null)
            newValue.PropertyChanged += OnActiveTabPropertyChanged;
        else if (Tabs.Count > 0)
            ActiveTab = Tabs[0];
    }

    private void OnActiveTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentTabViewModel.DisplayTitle) or nameof(DocumentTabViewModel.Title))
            OnPropertyChanged(nameof(WindowTitle));
    }

    partial void OnIsDarkThemeChanged(bool value)
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = value ? ThemeVariant.Dark : ThemeVariant.Light;
        }
        OnPropertyChanged(nameof(ThemeModeLabel));
    }

    partial void OnRecentSearchQueryChanged(string value) => ApplyRecentFilter();

    [RelayCommand]
    public void SelectHomeSection(string section)
    {
        if (!string.IsNullOrWhiteSpace(section))
            ActiveHomeSection = section;
    }

    [RelayCommand]
    public void TogglePinRecent(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        _recentFilesService.TogglePin(filePath);
        RefreshRecentFiles();
    }

    [RelayCommand]
    public void RemoveRecent(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        _recentFilesService.Remove(filePath);
        RefreshRecentFiles();
    }

    [RelayCommand]
    public async Task OpenAppFromMenuAsync(string? appId)
    {
        switch (appId?.ToLowerInvariant())
        {
            case "writer": NewWriterDocument(); break;
            case "sheets": NewSpreadsheet(); break;
            case "slides": NewSlides(); break;
            case "markdown": NewDocument(); break;
            case "diff": NewDiff(); break;
            case "pdf":
                await OpenFilteredDialogAsync([".pdf"]);
                break;
            case "photos":
                await OpenFilteredDialogAsync([".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"]);
                break;
            case "archive":
                await OpenFilteredDialogAsync([".zip", ".tar", ".tgz", ".gz"]);
                break;
            default:
                await OpenFileDialogAsync();
                break;
        }
    }

    private async Task OpenFilteredDialogAsync(IReadOnlyList<string> extensions)
    {
        try
        {
            var path = await _fileDialogService.ShowOpenFileAsync(extensions);
            if (!string.IsNullOrWhiteSpace(path))
                await OpenFileAsync(path);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open file dialog: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task OpenFileDialogAsync()
    {
        try
        {
            var extensions = _moduleRegistry.GetAllSupportedExtensions();
            var path = await _fileDialogService.ShowOpenFileAsync(extensions);
            if (!string.IsNullOrWhiteSpace(path))
            {
                await OpenFileAsync(path);
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open file dialog: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task OpenFileAsync(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        if (!File.Exists(filePath))
        {
            StatusMessage = $"File not found: {Path.GetFileName(filePath)}";
            _recentFilesService.Remove(filePath);
            RefreshRecentFiles();
            return;
        }

        var fullPath = Path.GetFullPath(filePath);
        var existing = Tabs.FirstOrDefault(t =>
            string.Equals(t.FilePath, fullPath, PathComparison));
        if (existing is not null)
        {
            ActiveTab = existing;
            StatusMessage = $"Switched to {existing.Title}";
            return;
        }

        var module = _moduleRegistry.FindForFile(fullPath);
        if (module is null)
        {
            StatusMessage = $"Unsupported file type: {Path.GetExtension(fullPath)}";
            return;
        }

        try
        {
            IsBusy = true;
            var session = await _jobService.RunAsync(
                $"Opening {Path.GetFileName(fullPath)}...",
                (_, ct) => module.OpenAsync(fullPath, ct));

            try
            {
                var factory = _viewFactories.FirstOrDefault(f => f.CanCreate(session))
                    ?? throw new InvalidOperationException($"No UI view registered for module '{module.ModuleId}'.");

                var view = factory.CreateView(session);
                InsertOrReplaceHomeTab(new DocumentTabViewModel(session, view));
            }
            catch
            {
                await session.DisposeAsync();
                throw;
            }

            _recentFilesService.RecordOpened(fullPath);
            RefreshRecentFiles();
            NotifyTabCollectionState();
            StatusMessage = $"Opened {session.Title}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to open file: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task<bool> CloseTabAsync(DocumentTabViewModel? tab)
    {
        tab ??= ActiveTab;
        if (tab is null)
            return true;

        var index = Tabs.IndexOf(tab);
        if (index < 0)
            return true;

        if (!tab.IsHome && tab.IsDirty && tab.Session.CanSave)
        {
            var choice = await _fileDialogService.ShowConfirmUnsavedAsync(tab.Title);
            if (choice == UnsavedChangesChoice.Cancel)
                return false;
            if (choice == UnsavedChangesChoice.Save)
            {
                ActiveTab = tab;
                await SaveActiveAsync();
                if (tab.IsDirty)
                    return false; // user cancelled Save As or save failed
            }
        }

        // Re-query index after async prompts in case the tab collection changed.
        index = Tabs.IndexOf(tab);
        if (index < 0)
            return true;

        Tabs.RemoveAt(index);
        if (ReferenceEquals(ActiveTab, tab))
        {
            ActiveTab = Tabs.Count == 0 ? null : Tabs[Math.Min(index, Tabs.Count - 1)];
        }

        await tab.DisposeAsync();
        NotifyTabCollectionState();
        StatusMessage = Tabs.Count == 0 ? "Ready" : $"Viewing {ActiveTab?.Title}";
        return true;
    }

    [RelayCommand]
    public void ToggleTheme() => IsDarkTheme = !IsDarkTheme;

    [RelayCommand]
    public void OpenHomeTab()
    {
        var existingHome = Tabs.FirstOrDefault(t => t.IsHome);
        if (existingHome is not null)
        {
            ActiveTab = existingHome;
            NotifyTabCollectionState();
            return;
        }

        // If already on the initial empty welcome screen (0 tabs), stay there.
        if (Tabs.Count == 0)
            return;

        var homeTab = new DocumentTabViewModel(new HomeDocumentSession(), new Avalonia.Controls.Border());
        Tabs.Add(homeTab);
        ActiveTab = homeTab;
        NotifyTabCollectionState();
        StatusMessage = "Home — open another file or create a new document in this tab";
    }

    [RelayCommand]
    public void NewSpreadsheet() => OpenCreatedSession(NewSpreadsheetFactory, false, "Created new spreadsheet");

    [RelayCommand]
    public void OpenSampleSpreadsheet() => OpenCreatedSession(NewSpreadsheetFactory, true, "Opened sample Q1 Budget spreadsheet");

    [RelayCommand]
    public void NewDocument() => OpenCreatedSession(NewDocumentFactory, false, "Created new Markdown document");

    [RelayCommand]
    public void OpenSampleDocument() => OpenCreatedSession(NewDocumentFactory, true, "Opened sample Architecture Brief");

    [RelayCommand]
    public void NewWriterDocument() => OpenCreatedSession(NewWriterFactory, false, "Created new Word document");

    [RelayCommand]
    public void OpenSampleWriterDocument() => OpenCreatedSession(NewWriterFactory, true, "Opened sample Project Proposal");

    [RelayCommand]
    public void OpenSamplePhoto() => OpenCreatedSession(NewPhotoFactory, true, "Opened sample Landscape photo");

    [RelayCommand]
    public void NewSlides() => OpenCreatedSession(NewSlidesFactory, false, "Created new presentation");

    [RelayCommand]
    public void OpenSampleSlides() => OpenCreatedSession(NewSlidesFactory, true, "Opened sample Folio Suite Pitch deck");

    [RelayCommand]
    public void OpenSampleArchive() => OpenCreatedSession(NewArchiveFactory, true, "Opened sample Folio Release Bundle.zip");

    [RelayCommand]
    public void NewDiff() => OpenCreatedSession(NewDiffFactory, false, "Created new file comparison");

    [RelayCommand]
    public void OpenSampleDiff() => OpenCreatedSession(NewDiffFactory, true, "Opened sample RenderCache.diff");

    private void InsertOrReplaceHomeTab(DocumentTabViewModel newTab)
    {
        if (ActiveTab is { IsHome: true } homeTab)
        {
            var idx = Tabs.IndexOf(homeTab);
            if (idx >= 0)
            {
                Tabs[idx] = newTab;
                ActiveTab = newTab;
                _ = homeTab.DisposeAsync().AsTask();
                return;
            }
        }

        Tabs.Add(newTab);
        ActiveTab = newTab;
    }

    private void OpenCreatedSession(Func<bool, IDocumentSession>? factoryFn, bool withSample, string status)
    {
        if (factoryFn is null) return;
        try
        {
            var session = factoryFn(withSample);
            try
            {
                var viewFactory = _viewFactories.FirstOrDefault(f => f.CanCreate(session))
                    ?? throw new InvalidOperationException($"No UI view registered for module '{session.ModuleId}'.");
                InsertOrReplaceHomeTab(new DocumentTabViewModel(session, viewFactory.CreateView(session)));
            }
            catch
            {
                _ = session.DisposeAsync().AsTask();
                throw;
            }
            NotifyTabCollectionState();
            StatusMessage = status;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to create document: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task PrintActiveAsync()
    {
        if (ActiveTab is not { } tab || !tab.Session.CanPrint)
            return;

        PrintableDocument? payload = null;
        try
        {
            IsBusy = true;
            StatusMessage = $"Preparing {tab.Title} for printing...";
            payload = await tab.Session.PrepareForPrintAsync();
            if (payload is null)
            {
                StatusMessage = "Nothing to print.";
                return;
            }

            var result = await _printService.PrintPdfAsync(payload.PdfFilePath, tab.Title);
            StatusMessage = result.Message;

            if (payload.DeleteAfterPrint)
            {
                var pathToDelete = payload.PdfFilePath;
                lock (_tempPrintFiles) _tempPrintFiles.Add(pathToDelete);
                // Delay cleanup so the OS print spooler / viewer finishes reading the temp PDF.
                _ = Task.Run(async () =>
                {
                    await Task.Delay(TimeSpan.FromMinutes(2));
                    try { if (File.Exists(pathToDelete)) File.Delete(pathToDelete); } catch { /* ignore */ }
                    lock (_tempPrintFiles) _tempPrintFiles.Remove(pathToDelete);
                });
            }
        }
        catch (Exception ex)
        {
            StatusMessage = $"Print failed: {ex.Message}";
            if (payload is { DeleteAfterPrint: true })
            {
                try { if (File.Exists(payload.PdfFilePath)) File.Delete(payload.PdfFilePath); } catch { /* ignore */ }
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void OpenCommandPalette()
    {
        var commands = new List<SuiteCommand>
        {
            new("file.home", "New Home Tab", "File", "Ctrl+T", _ => { OpenHomeTab(); return Task.CompletedTask; }),
            new("file.open", "Open File...", "File", "Ctrl+O", _ => OpenFileDialogAsync()),
            new("file.newWriter", "New Word Document (.docx)", "File", null, _ => { NewWriterDocument(); return Task.CompletedTask; }, () => NewWriterFactory is not null),
            new("file.newSlides", "New Presentation (.pptx)", "File", null, _ => { NewSlides(); return Task.CompletedTask; }, () => NewSlidesFactory is not null),
            new("file.newSheet", "New Spreadsheet", "File", null, _ => { NewSpreadsheet(); return Task.CompletedTask; }, () => NewSpreadsheetFactory is not null),
            new("file.newDoc", "New Markdown Document", "File", null, _ => { NewDocument(); return Task.CompletedTask; }, () => NewDocumentFactory is not null),
            new("file.newDiff", "New File Comparison (Diff)", "File", null, _ => { NewDiff(); return Task.CompletedTask; }, () => NewDiffFactory is not null),
            new("file.sampleSheet", "Open Sample Budget Spreadsheet", "File", null, _ => { OpenSampleSpreadsheet(); return Task.CompletedTask; }, () => NewSpreadsheetFactory is not null),
            new("file.sampleWriter", "Open Sample Project Proposal", "File", null, _ => { OpenSampleWriterDocument(); return Task.CompletedTask; }, () => NewWriterFactory is not null),
            new("file.sampleSlides", "Open Sample Pitch Deck", "File", null, _ => { OpenSampleSlides(); return Task.CompletedTask; }, () => NewSlidesFactory is not null),
            new("file.sampleDoc", "Open Sample Markdown Brief", "File", null, _ => { OpenSampleDocument(); return Task.CompletedTask; }, () => NewDocumentFactory is not null),
            new("file.samplePhoto", "Open Sample Photo", "File", null, _ => { OpenSamplePhoto(); return Task.CompletedTask; }, () => NewPhotoFactory is not null),
            new("file.sampleArchive", "Open Sample Release Archive (.zip)", "File", null, _ => { OpenSampleArchive(); return Task.CompletedTask; }, () => NewArchiveFactory is not null),
            new("file.sampleDiff", "Open Sample Code Diff", "File", null, _ => { OpenSampleDiff(); return Task.CompletedTask; }, () => NewDiffFactory is not null),
            new("file.save", "Save", "File", "Ctrl+S", _ => SaveActiveAsync(), () => ActiveTab?.Session.CanSave == true),
            new("file.saveAs", "Save As...", "File", "Ctrl+Shift+S", _ => SaveActiveAsAsync(), () => ActiveTab?.Session.CanSave == true),
            new("file.print", "Print...", "File", "Ctrl+P", _ => PrintActiveAsync(), () => ActiveTab?.Session.CanPrint == true),
            new("file.close", "Close Active Tab", "File", "Ctrl+W", _ => CloseTabAsync(ActiveTab), () => ActiveTab is not null),
            new("edit.undo", "Undo", "Edit", "Ctrl+Z", _ => { Undo(); return Task.CompletedTask; }, () => ActiveTab?.Session.CommandHistory.CanUndo == true),
            new("edit.redo", "Redo", "Edit", "Ctrl+Y", _ => { Redo(); return Task.CompletedTask; }, () => ActiveTab?.Session.CommandHistory.CanRedo == true),
            new("view.theme", $"Switch to {(IsDarkTheme ? "Light" : "Dark")} Theme", "View", null, _ => { ToggleTheme(); return Task.CompletedTask; }),
            new("file.clearRecent", "Clear Recent Files", "File", null, _ => { _recentFilesService.Clear(); RefreshRecentFiles(); return Task.CompletedTask; }, () => RecentFiles.Count > 0)
        };

        if (ActiveTab?.Content.DataContext is ISessionCommandContributor contributor)
        {
            commands.AddRange(contributor.GetContextualCommands());
        }

        commands.AddRange(_moduleRegistry.GetAllModuleCommands());
        CommandPalette.Open(commands);
    }

    [RelayCommand]
    public async Task SaveActiveAsync()
    {
        if (ActiveTab is not { } tab || !tab.Session.CanSave)
            return;

        if (string.IsNullOrWhiteSpace(tab.Session.FilePath))
        {
            await SaveActiveAsAsync();
            return;
        }

        try
        {
            IsBusy = true;
            await _jobService.RunAsync($"Saving {tab.Title}...", (_, ct) => tab.Session.SaveAsync(ct));
            StatusMessage = $"Saved {tab.Title}";
            OnPropertyChanged(nameof(WindowTitle));
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task SaveActiveAsAsync()
    {
        if (ActiveTab is not { } tab || !tab.Session.CanSave)
            return;

        var ext = !string.IsNullOrWhiteSpace(tab.Session.FilePath)
            ? Path.GetExtension(tab.Session.FilePath)
            : string.Empty;
        if (string.IsNullOrEmpty(ext))
        {
            ext = tab.Session.ModuleId switch
            {
                "folio.sheets" => ".fsheet",
                "folio.docs" => ".md",
                "folio.writer" => ".docx",
                "folio.photos" => ".png",
                "folio.slides" => ".pptx",
                "folio.diff" => ".patch",
                _ => ".pdf"
            };
        }

        string? dest;
        try
        {
            var suggested = Path.HasExtension(tab.Title) && !string.IsNullOrWhiteSpace(tab.Session.FilePath)
                ? tab.Title
                : Path.ChangeExtension(tab.Title.Replace(" ↔ ", "_vs_", StringComparison.Ordinal), ext);
            dest = await _fileDialogService.ShowSaveFileAsync(suggested, ext);
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open save dialog: {ex.Message}";
            return;
        }
        if (string.IsNullOrWhiteSpace(dest))
            return;

        try
        {
            IsBusy = true;
            await _jobService.RunAsync($"Saving {Path.GetFileName(dest)}...", (_, ct) => tab.Session.SaveAsAsync(dest, ct));
            _recentFilesService.RecordOpened(dest);
            RefreshRecentFiles();
            StatusMessage = $"Saved {Path.GetFileName(dest)}";
            OnPropertyChanged(nameof(WindowTitle));
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save As failed: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    public void Undo()
    {
        if (ActiveTab?.Session.Undo() == true)
        {
            StatusMessage = "Undid last change";
            OnPropertyChanged(nameof(WindowTitle));
        }
    }

    [RelayCommand]
    public void Redo()
    {
        if (ActiveTab?.Session.Redo() == true)
        {
            StatusMessage = "Redid change";
            OnPropertyChanged(nameof(WindowTitle));
        }
    }

    public async Task CloseAllTabsAsync()
    {
        var snapshot = Tabs.ToList();
        Tabs.Clear();
        ActiveTab = null;
        foreach (var tab in snapshot)
        {
            try { await tab.DisposeAsync(); } catch { /* ensure all remaining tabs dispose */ }
        }

        List<string> printFiles;
        lock (_tempPrintFiles)
        {
            printFiles = [.. _tempPrintFiles];
            _tempPrintFiles.Clear();
        }
        foreach (var path in printFiles)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { /* ignore */ }
        }

        NotifyTabCollectionState();
    }

    private void RefreshRecentFiles()
    {
        RecentFiles.Clear();
        foreach (var entry in _recentFilesService.GetRecentFiles())
        {
            RecentFiles.Add(entry);
        }
        OnPropertyChanged(nameof(HasRecentFiles));
        ApplyRecentFilter();
    }

    private void ApplyRecentFilter()
    {
        FilteredRecentFiles.Clear();
        var q = (RecentSearchQuery ?? string.Empty).Trim();
        foreach (var entry in RecentFiles)
        {
            if (string.IsNullOrEmpty(q) ||
                entry.FileName.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                entry.FolderPath.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                entry.TypeBadge.Contains(q, StringComparison.OrdinalIgnoreCase))
            {
                FilteredRecentFiles.Add(entry);
            }
        }
        OnPropertyChanged(nameof(HasFilteredRecentFiles));
        OnPropertyChanged(nameof(ShowNoRecentPlaceholder));
    }

    private void NotifyTabCollectionState()
    {
        OnPropertyChanged(nameof(HasOpenTabs));
        OnPropertyChanged(nameof(ShowWelcome));
        OnPropertyChanged(nameof(CanPrintActive));
        OnPropertyChanged(nameof(WindowTitle));
    }

    private void OnJobProgressChanged(object? sender, JobProgress progress)
    {
        void Apply()
        {
            if (!progress.IsCompleted)
            {
                StatusMessage = progress.Fraction is { } f
                    ? $"{progress.Title} ({f:P0})"
                    : progress.Title;
            }
            else if (progress.ErrorMessage is not null)
            {
                StatusMessage = $"Error: {progress.ErrorMessage}";
            }
        }

        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }
}
