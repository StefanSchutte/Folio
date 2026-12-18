using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.UI.Abstractions;

namespace Folio.UI.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IModuleRegistry _moduleRegistry;
    private readonly IReadOnlyList<IDocumentViewFactory> _viewFactories;
    private readonly IFileDialogService _fileDialogService;
    private readonly IRecentFilesService _recentFilesService;
    private readonly IBackgroundJobService _jobService;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenTabs))]
    [NotifyPropertyChangedFor(nameof(ShowWelcome))]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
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

    public MainWindowViewModel(
        IModuleRegistry moduleRegistry,
        IEnumerable<IDocumentViewFactory> viewFactories,
        IFileDialogService fileDialogService,
        IRecentFilesService recentFilesService,
        IBackgroundJobService jobService)
    {
        _moduleRegistry = moduleRegistry;
        _viewFactories = viewFactories.ToList();
        _fileDialogService = fileDialogService;
        _recentFilesService = recentFilesService;
        _jobService = jobService;

        _jobService.ProgressChanged += OnJobProgressChanged;
        RefreshRecentFiles();
    }

    public ObservableCollection<DocumentTabViewModel> Tabs { get; } = [];
    public ObservableCollection<RecentFileEntry> RecentFiles { get; } = [];
    public CommandPaletteViewModel CommandPalette { get; } = new();
    public Func<bool, IDocumentSession>? NewSpreadsheetFactory { get; set; }
    public Func<bool, IDocumentSession>? NewDocumentFactory { get; set; }

    public bool HasOpenTabs => Tabs.Count > 0;
    public bool ShowWelcome => Tabs.Count == 0;
    public bool HasRecentFiles => RecentFiles.Count > 0;
    public bool IsLightTheme => !IsDarkTheme;
    public string ThemeTooltip => IsDarkTheme ? "Switch to Light Theme" : "Switch to Dark Theme";
    public string WindowTitle => ActiveTab is { } tab ? $"{tab.DisplayTitle} — Folio" : "Folio";

    partial void OnActiveTabChanged(DocumentTabViewModel? oldValue, DocumentTabViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= OnActiveTabPropertyChanged;
        if (newValue is not null)
            newValue.PropertyChanged += OnActiveTabPropertyChanged;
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
    }

    [RelayCommand]
    public async Task OpenFileDialogAsync()
    {
        var extensions = _moduleRegistry.GetAllSupportedExtensions();
        var path = await _fileDialogService.ShowOpenFileAsync(extensions);
        if (!string.IsNullOrWhiteSpace(path))
        {
            await OpenFileAsync(path);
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
            string.Equals(t.FilePath, fullPath, StringComparison.OrdinalIgnoreCase));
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

            var factory = _viewFactories.FirstOrDefault(f => f.CanCreate(session))
                ?? throw new InvalidOperationException($"No UI view registered for module '{module.ModuleId}'.");

            var view = factory.CreateView(session);
            var tab = new DocumentTabViewModel(session, view);
            Tabs.Add(tab);
            ActiveTab = tab;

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
    public async Task CloseTabAsync(DocumentTabViewModel? tab)
    {
        tab ??= ActiveTab;
        if (tab is null)
            return;

        var index = Tabs.IndexOf(tab);
        if (index < 0)
            return;

        Tabs.RemoveAt(index);
        if (ReferenceEquals(ActiveTab, tab))
        {
            ActiveTab = Tabs.Count == 0 ? null : Tabs[Math.Min(index, Tabs.Count - 1)];
        }

        await tab.DisposeAsync();
        NotifyTabCollectionState();
        StatusMessage = Tabs.Count == 0 ? "Ready" : $"Viewing {ActiveTab?.Title}";
    }

    [RelayCommand]
    public void ToggleTheme() => IsDarkTheme = !IsDarkTheme;

    [RelayCommand]
    public void NewSpreadsheet() => OpenCreatedSession(NewSpreadsheetFactory, false, "Created new spreadsheet");

    [RelayCommand]
    public void OpenSampleSpreadsheet() => OpenCreatedSession(NewSpreadsheetFactory, true, "Opened sample Q1 Budget spreadsheet");

    [RelayCommand]
    public void NewDocument() => OpenCreatedSession(NewDocumentFactory, false, "Created new Markdown document");

    [RelayCommand]
    public void OpenSampleDocument() => OpenCreatedSession(NewDocumentFactory, true, "Opened sample Architecture Brief");

    private void OpenCreatedSession(Func<bool, IDocumentSession>? factoryFn, bool withSample, string status)
    {
        if (factoryFn is null) return;
        try
        {
            var session = factoryFn(withSample);
            var viewFactory = _viewFactories.FirstOrDefault(f => f.CanCreate(session))
                ?? throw new InvalidOperationException($"No UI view registered for module '{session.ModuleId}'.");
            var tab = new DocumentTabViewModel(session, viewFactory.CreateView(session));
            Tabs.Add(tab);
            ActiveTab = tab;
            NotifyTabCollectionState();
            StatusMessage = status;
        }
        catch (Exception ex)
        {
            StatusMessage = $"Failed to create document: {ex.Message}";
        }
    }

    [RelayCommand]
    public void OpenCommandPalette()
    {
        var commands = new List<SuiteCommand>
        {
            new("file.open", "Open File...", "File", "Ctrl+O", _ => OpenFileDialogAsync()),
            new("file.newSheet", "New Spreadsheet", "File", null, _ => { NewSpreadsheet(); return Task.CompletedTask; }, () => NewSpreadsheetFactory is not null),
            new("file.sampleSheet", "Open Sample Budget Spreadsheet", "File", null, _ => { OpenSampleSpreadsheet(); return Task.CompletedTask; }, () => NewSpreadsheetFactory is not null),
            new("file.newDoc", "New Markdown Document", "File", null, _ => { NewDocument(); return Task.CompletedTask; }, () => NewDocumentFactory is not null),
            new("file.sampleDoc", "Open Sample Architecture Brief", "File", null, _ => { OpenSampleDocument(); return Task.CompletedTask; }, () => NewDocumentFactory is not null),
            new("file.save", "Save", "File", "Ctrl+S", _ => SaveActiveAsync(), () => ActiveTab?.Session.CanSave == true),
            new("file.saveAs", "Save As...", "File", "Ctrl+Shift+S", _ => SaveActiveAsAsync(), () => ActiveTab?.Session.CanSave == true),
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

        var ext = Path.GetExtension(tab.Session.FilePath ?? tab.Title);
        if (string.IsNullOrEmpty(ext))
        {
            ext = tab.Session.ModuleId switch
            {
                "folio.sheets" => ".fsheet",
                "folio.docs" => ".md",
                _ => ".pdf"
            };
        }
        var dest = await _fileDialogService.ShowSaveFileAsync(tab.Title, ext);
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
            await tab.DisposeAsync();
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
    }

    private void NotifyTabCollectionState()
    {
        OnPropertyChanged(nameof(HasOpenTabs));
        OnPropertyChanged(nameof(ShowWelcome));
    }

    private void OnJobProgressChanged(object? sender, JobProgress progress)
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
}
