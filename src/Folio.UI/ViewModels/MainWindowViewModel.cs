using System.Collections.ObjectModel;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Core.Abstractions;
using Folio.Core.Services;
using Folio.UI.Abstractions;

namespace Folio.UI.ViewModels;

public sealed record ConverterCardViewModel(
    IDocumentConverter Converter,
    string SourceBadge,
    string TargetBadge,
    string DisplayName,
    string Subtitle);

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    public static bool IsMacOSPlatform => OperatingSystem.IsMacOS();
    public static string ModKey => OperatingSystem.IsMacOS() ? "⌘" : "Ctrl+";
    public static string RevealInFileManagerLabel => OperatingSystem.IsMacOS() ? "Reveal in Finder" : "Reveal in File Explorer";
    public static string CommandsShortcutLabel => OperatingSystem.IsMacOS() ? "⌘K" : "Ctrl+K";
    public static string OpenShortcutLabel => OperatingSystem.IsMacOS() ? "⌘O" : "Ctrl+O";
    public static string SettingsShortcutLabel => OperatingSystem.IsMacOS() ? "⌘," : "Ctrl+,";

    private readonly List<string> _tempPrintFiles = [];
    private readonly Stack<string> _closedFileHistory = new();
    private readonly IModuleRegistry _moduleRegistry;
    private readonly IReadOnlyList<IDocumentViewFactory> _viewFactories;
    private readonly IFileDialogService _fileDialogService;
    private readonly IRecentFilesService _recentFilesService;
    private readonly IBackgroundJobService _jobService;
    private readonly IPrintService _printService;
    private readonly IConversionRegistry? _conversionRegistry;
    private readonly IUserSettingsService? _settingsService;

    private DispatcherTimer? _autosaveTimer;
    private CancellationTokenSource? _activeJobCts;
    private bool _suppressSettingsPersist;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOpenTabs))]
    [NotifyPropertyChangedFor(nameof(ShowWelcome))]
    [NotifyPropertyChangedFor(nameof(WindowTitle))]
    [NotifyPropertyChangedFor(nameof(CanPrintActive))]
    [NotifyPropertyChangedFor(nameof(IsSplitViewOpen))]
    [NotifyPropertyChangedFor(nameof(SecondaryContent))]
    [NotifyPropertyChangedFor(nameof(HasExternalFileChange))]
    [NotifyPropertyChangedFor(nameof(ExternalFileChangeBannerText))]
    [NotifyPropertyChangedFor(nameof(CanSaveAsTemplate))]
    private DocumentTabViewModel? _activeTab;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSplitViewOpen))]
    [NotifyPropertyChangedFor(nameof(SecondaryContent))]
    [NotifyPropertyChangedFor(nameof(SecondaryTabTitle))]
    private DocumentTabViewModel? _secondaryTab;

    [ObservableProperty]
    private string _statusMessage = OperatingSystem.IsMacOS()
        ? "Ready — open a file or press ⌘K for commands"
        : "Ready — open a file or press Ctrl+K for commands";

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLightTheme))]
    [NotifyPropertyChangedFor(nameof(ThemeTooltip))]
    [NotifyPropertyChangedFor(nameof(ThemeModeLabel))]
    private bool _isDarkTheme = true;

    [ObservableProperty]
    private bool _isDragOver;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHomeSection))]
    [NotifyPropertyChangedFor(nameof(IsNewSection))]
    [NotifyPropertyChangedFor(nameof(IsConvertSection))]
    private string _activeHomeSection = "Home";

    [ObservableProperty]
    private string _recentSearchQuery = string.Empty;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private bool _restoreSessionOnStartup = true;

    [ObservableProperty]
    private bool _autosaveEnabled = true;

    [ObservableProperty]
    private int _autosaveIntervalSeconds = 60;

    [ObservableProperty]
    private bool _hasActiveJob;

    [ObservableProperty]
    private string _activeJobTitle = string.Empty;

    [ObservableProperty]
    private double _activeJobPercent;

    [ObservableProperty]
    private bool _isActiveJobIndeterminate = true;

    [ObservableProperty]
    private bool _canCancelActiveJob;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRecoveryFiles))]
    private int _recoveryFileCount;

    public MainWindowViewModel(
        IModuleRegistry moduleRegistry,
        IEnumerable<IDocumentViewFactory> viewFactories,
        IFileDialogService fileDialogService,
        IRecentFilesService recentFilesService,
        IBackgroundJobService jobService,
        IPrintService printService,
        IConversionRegistry? conversionRegistry = null,
        IUserSettingsService? settingsService = null)
    {
        _moduleRegistry = moduleRegistry;
        _viewFactories = viewFactories.ToList();
        _fileDialogService = fileDialogService;
        _recentFilesService = recentFilesService;
        _jobService = jobService;
        _printService = printService;
        _conversionRegistry = conversionRegistry;
        _settingsService = settingsService;

        _jobService.ProgressChanged += OnJobProgressChanged;
        CommandPalette.CommandExecuted += OnCommandPaletteExecuted;

        LoadPersistedSettings();
        RefreshRecentFiles();
        RefreshConverters();
        RefreshUserTemplates();
        CheckRecoveryManifest();
        ConfigureAutosaveTimer();
    }

    public ObservableCollection<DocumentTabViewModel> Tabs { get; } = [];
    public ObservableCollection<RecentFileEntry> RecentFiles { get; } = [];
    public ObservableCollection<RecentFileEntry> FilteredRecentFiles { get; } = [];
    public ObservableCollection<ConverterCardViewModel> AvailableConverters { get; } = [];
    public ObservableCollection<UserTemplateEntry> UserTemplates { get; } = [];
    public CommandPaletteViewModel CommandPalette { get; } = new();

    public Func<bool, IDocumentSession>? NewSpreadsheetFactory { get; set; }
    public Func<bool, IDocumentSession>? NewDocumentFactory { get; set; }
    public Func<bool, IDocumentSession>? NewWriterFactory { get; set; }
    public Func<bool, IDocumentSession>? NewBookFactory { get; set; }
    public Func<bool, IDocumentSession>? NewPhotoFactory { get; set; }
    public Func<bool, IDocumentSession>? NewSlidesFactory { get; set; }
    public Func<bool, IDocumentSession>? NewArchiveFactory { get; set; }
    public Func<bool, IDocumentSession>? NewDiffFactory { get; set; }
    public Func<bool, IDocumentSession>? NewDesignFactory { get; set; }

    public bool HasOpenTabs => Tabs.Count > 0 && ActiveTab is { IsHome: false };
    public bool ShowWelcome => Tabs.Count == 0 || ActiveTab is { IsHome: true };
    public bool HasRecentFiles => RecentFiles.Count > 0;
    public bool HasFilteredRecentFiles => FilteredRecentFiles.Count > 0;
    public bool ShowNoRecentPlaceholder => FilteredRecentFiles.Count == 0;
    public bool HasUserTemplates => UserTemplates.Count > 0;
    public bool HasConverters => AvailableConverters.Count > 0;
    public bool IsHomeSection => string.Equals(ActiveHomeSection, "Home", StringComparison.Ordinal);
    public bool IsNewSection => string.Equals(ActiveHomeSection, "New", StringComparison.Ordinal);
    public bool IsConvertSection => string.Equals(ActiveHomeSection, "Convert", StringComparison.Ordinal);
    public string ThemeModeLabel => IsDarkTheme ? "Dark" : "Light";
    public bool CanPrintActive => ActiveTab?.Session.CanPrint == true;
    public bool CanSaveAsTemplate => ActiveTab is { IsHome: false } t && !string.IsNullOrWhiteSpace(t.FilePath);
    public bool IsLightTheme => !IsDarkTheme;
    public string ThemeTooltip => IsDarkTheme ? "Switch to Light Theme" : "Switch to Dark Theme";
    public string WindowTitle => ActiveTab is { IsHome: false } tab ? $"{tab.DisplayTitle} — Folio" : "Folio";

    public bool IsSplitViewOpen =>
        HasOpenTabs && SecondaryTab is { IsHome: false } sec && !ReferenceEquals(sec, ActiveTab);

    public Control? SecondaryContent => IsSplitViewOpen ? SecondaryTab?.Content : null;
    public string SecondaryTabTitle => SecondaryTab?.DisplayTitle ?? string.Empty;

    public bool HasExternalFileChange => ActiveTab is { IsHome: false, HasExternalChange: true };
    public string ExternalFileChangeBannerText => ActiveTab is { } t
        ? $"\"{t.Title}\" was modified outside Folio."
        : string.Empty;

    public bool HasRecoveryFiles => RecoveryFileCount > 0;
    public bool CanReopenClosedTab => _closedFileHistory.Count > 0;
    public string SettingsPathDisplay => _settingsService?.SettingsPath ?? "In-memory";
    public string TemplatesDirDisplay => _settingsService?.TemplatesDirectory ?? "Unavailable";

    partial void OnActiveTabChanged(DocumentTabViewModel? oldValue, DocumentTabViewModel? newValue)
    {
        if (oldValue is not null)
            oldValue.PropertyChanged -= OnActiveTabPropertyChanged;

        // Maintain Avalonia single-visual-parent invariant: SecondaryTab must never equal ActiveTab.
        if (newValue is not null && ReferenceEquals(newValue, SecondaryTab))
        {
            SecondaryTab = oldValue is { IsHome: false } && Tabs.Contains(oldValue) && !ReferenceEquals(oldValue, newValue)
                ? oldValue
                : null;
        }

        if (newValue is not null)
            newValue.PropertyChanged += OnActiveTabPropertyChanged;
        else if (Tabs.Count > 0)
            ActiveTab = Tabs[0];

        CheckActiveTabExternalModification();
    }

    private void OnActiveTabPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DocumentTabViewModel.DisplayTitle) or nameof(DocumentTabViewModel.Title) or nameof(DocumentTabViewModel.FilePath))
        {
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(CanSaveAsTemplate));
        }
        else if (e.PropertyName == nameof(DocumentTabViewModel.HasExternalChange))
        {
            OnPropertyChanged(nameof(HasExternalFileChange));
            OnPropertyChanged(nameof(ExternalFileChangeBannerText));
        }
    }

    partial void OnIsDarkThemeChanged(bool value)
    {
        if (Application.Current is not null)
        {
            Application.Current.RequestedThemeVariant = value ? ThemeVariant.Dark : ThemeVariant.Light;
        }
        PersistSettingsIfEnabled();
    }

    partial void OnRestoreSessionOnStartupChanged(bool value) => PersistSettingsIfEnabled();

    partial void OnAutosaveEnabledChanged(bool value)
    {
        PersistSettingsIfEnabled();
        ConfigureAutosaveTimer();
    }

    partial void OnAutosaveIntervalSecondsChanged(int value)
    {
        PersistSettingsIfEnabled();
        ConfigureAutosaveTimer();
    }

    partial void OnRecentSearchQueryChanged(string value) => ApplyRecentFilter();

    private void LoadPersistedSettings()
    {
        if (_settingsService is null) return;
        _suppressSettingsPersist = true;
        try
        {
            var s = _settingsService.Load();
            IsDarkTheme = s.IsDarkTheme;
            RestoreSessionOnStartup = s.RestoreSessionOnStartup;
            AutosaveEnabled = s.AutosaveEnabled;
            AutosaveIntervalSeconds = s.AutosaveIntervalSeconds;
            CommandPalette.LoadMru(s.RecentCommandIds);
        }
        finally
        {
            _suppressSettingsPersist = false;
        }
    }

    private void PersistSettingsIfEnabled()
    {
        if (_suppressSettingsPersist || _settingsService is null) return;
        _settingsService.Update(s => s with
        {
            IsDarkTheme = IsDarkTheme,
            RestoreSessionOnStartup = RestoreSessionOnStartup,
            AutosaveEnabled = AutosaveEnabled,
            AutosaveIntervalSeconds = AutosaveIntervalSeconds
        });
    }

    private void OnCommandPaletteExecuted(object? sender, string commandId)
    {
        _settingsService?.Update(s => s with
        {
            RecentCommandIds = CommandPalette.RecentCommandIds.ToList()
        });
    }

    private void ConfigureAutosaveTimer()
    {
        if (Application.Current is null)
            return;

        _autosaveTimer?.Stop();
        _autosaveTimer = null;

        if (!AutosaveEnabled)
            return;

        var seconds = Math.Clamp(AutosaveIntervalSeconds, 15, 600);
        _autosaveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(seconds)
        };
        _autosaveTimer.Tick += (_, _) => OnAutosaveTick();
        _autosaveTimer.Start();
    }

    private void OnAutosaveTick()
    {
        if (_settingsService is not null)
        {
            var openFiles = Tabs
                .Where(t => !t.IsHome && !string.IsNullOrWhiteSpace(t.FilePath))
                .Select(t => t.FilePath!)
                .ToList();
            if (openFiles.Count > 0)
                _settingsService.WriteRecoveryManifest(openFiles);

            _ = SnapshotDirtyTabsAsync();
        }

        CheckActiveTabExternalModification();
    }

    private async Task SnapshotDirtyTabsAsync()
    {
        if (_settingsService is null) return;
        try
        {
            var snapshotsDir = Path.Combine(_settingsService.RecoveryDirectory, "snapshots");
            Directory.CreateDirectory(snapshotsDir);
            var entries = new List<RecoverySnapshotEntry>();

            foreach (var tab in Tabs.ToList())
            {
                if (tab.IsHome || !tab.IsDirty || !tab.Session.CanSave)
                    continue;
                var ext = !string.IsNullOrWhiteSpace(tab.FilePath)
                    ? Path.GetExtension(tab.FilePath)
                    : DefaultExtensionForModule(tab.Session.ModuleId, tab);
                var snapPath = Path.Combine(snapshotsDir, $"{tab.Session.SessionId}{ext}");
                if (await tab.Session.TryWriteRecoverySnapshotAsync(snapPath))
                {
                    entries.Add(new RecoverySnapshotEntry(snapPath, tab.FilePath, tab.Title, tab.Session.ModuleId));
                }
            }

            if (entries.Count > 0)
                _settingsService.WriteRecoverySnapshots(entries);
        }
        catch
        {
            // Non-critical background recovery snapshot error
        }
    }

    private static string DefaultExtensionForModule(string moduleId, DocumentTabViewModel tab)
    {
        if (moduleId == "folio.writer" &&
            (tab.Title.EndsWith(".fbook", StringComparison.OrdinalIgnoreCase) ||
             tab.Content.DataContext?.GetType().GetProperty("IsAuthorStudioMode")?.GetValue(tab.Content.DataContext) is true))
            return ".fbook";
        return moduleId switch
        {
            "folio.pdf" => ".pdf",
            "folio.sheets" => ".fsheet",
            "folio.docs" => ".md",
            "folio.writer" => ".docx",
            "folio.photos" => ".png",
            "folio.slides" => ".pptx",
            "folio.design" => ".fdesign",
            "folio.diff" => ".patch",
            _ => ".bin"
        };
    }

    private void CheckRecoveryManifest()
    {
        if (_settingsService is null) return;
        var paths = _settingsService.ReadRecoveryManifest();
        var snaps = _settingsService.ReadRecoverySnapshots();
        RecoveryFileCount = Math.Max(paths.Count, snaps.Count);
    }

    public void SaveSessionState()
    {
        if (_settingsService is null) return;
        var openPaths = Tabs
            .Where(t => !t.IsHome && !string.IsNullOrWhiteSpace(t.FilePath) && File.Exists(t.FilePath))
            .Select(t => t.FilePath!)
            .Distinct(PathComparer)
            .ToList();

        _settingsService.Update(s => s with { OpenFilePaths = openPaths });
        _settingsService.ClearRecoveryManifest();
        RecoveryFileCount = 0;
    }

    public async Task RestoreSavedSessionAsync()
    {
        if (_settingsService is null || !RestoreSessionOnStartup)
            return;

        var paths = _settingsService.Load().OpenFilePaths;
        if (paths is null || paths.Count == 0)
            return;

        var opened = 0;
        foreach (var path in paths)
        {
            if (File.Exists(path))
            {
                await OpenFileAsync(path);
                opened++;
            }
        }

        if (opened > 0)
            StatusMessage = $"Restored {opened} tab{(opened == 1 ? "" : "s")} from previous session";
    }

    [RelayCommand]
    public async Task RecoverPreviousSessionAsync()
    {
        if (_settingsService is null) return;
        var files = _settingsService.ReadRecoveryManifest();
        var snapshots = _settingsService.ReadRecoverySnapshots();

        // Copy snapshot files out before ClearRecoveryManifest deletes the recovery/snapshots directory
        var restoredSnapshots = new List<string>();
        var coveredOriginals = new HashSet<string>(PathComparer);
        if (snapshots.Count > 0)
        {
            var restoreDir = Path.Combine(Path.GetTempPath(), "Folio", "Recovered");
            Directory.CreateDirectory(restoreDir);
            foreach (var snap in snapshots)
            {
                if (!File.Exists(snap.SnapshotPath)) continue;
                var ext = Path.GetExtension(snap.SnapshotPath);
                var baseName = Path.GetFileNameWithoutExtension(snap.DisplayTitle);
                if (string.IsNullOrWhiteSpace(baseName)) baseName = "Recovered";
                var dest = Path.Combine(restoreDir, $"{baseName}_recovered_{Guid.NewGuid().ToString("N")[..6]}{ext}");
                try
                {
                    File.Copy(snap.SnapshotPath, dest, overwrite: true);
                    restoredSnapshots.Add(dest);
                    if (!string.IsNullOrWhiteSpace(snap.OriginalFilePath))
                        coveredOriginals.Add(snap.OriginalFilePath);
                }
                catch { /* ignore individual copy error */ }
            }
        }

        _settingsService.ClearRecoveryManifest();
        RecoveryFileCount = 0;

        var totalOpened = 0;
        foreach (var path in restoredSnapshots)
        {
            await OpenFileAsync(path);
            totalOpened++;
        }
        foreach (var path in files)
        {
            if (coveredOriginals.Contains(path)) continue;
            await OpenFileAsync(path);
            totalOpened++;
        }

        StatusMessage = totalOpened > 0
            ? $"Recovered {totalOpened} document{(totalOpened == 1 ? "" : "s")} ({restoredSnapshots.Count} with unsaved edits)"
            : "No recovery files found";
    }

    [RelayCommand]
    public void DismissRecovery()
    {
        _settingsService?.ClearRecoveryManifest();
        RecoveryFileCount = 0;
    }

    public void CheckActiveTabExternalModification()
    {
        if (ActiveTab is { IsHome: false } tab && tab.CheckExternalModification())
        {
            OnPropertyChanged(nameof(HasExternalFileChange));
            OnPropertyChanged(nameof(ExternalFileChangeBannerText));
        }
    }

    [RelayCommand]
    public async Task ReloadActiveTabAsync()
    {
        if (ActiveTab is not { IsHome: false } tab || string.IsNullOrWhiteSpace(tab.FilePath))
            return;

        var path = tab.FilePath;
        var wasPinned = tab.IsPinned;
        tab.HasExternalChange = false;

        if (ReferenceEquals(SecondaryTab, tab))
            SecondaryTab = null;

        var idx = Tabs.IndexOf(tab);
        if (idx >= 0)
        {
            Tabs.RemoveAt(idx);
            await tab.DisposeAsync();
        }

        await OpenFileAsync(path);
        if (ActiveTab is not null && string.Equals(ActiveTab.FilePath, path, PathComparison))
            ActiveTab.IsPinned = wasPinned;
        StatusMessage = $"Reloaded {Path.GetFileName(path)} from disk";
    }

    [RelayCommand]
    public void DismissExternalChange()
    {
        if (ActiveTab is not null)
        {
            ActiveTab.RefreshFileTimestamp();
            OnPropertyChanged(nameof(HasExternalFileChange));
        }
    }

    [RelayCommand]
    public void SelectHomeSection(string section)
    {
        if (!string.IsNullOrWhiteSpace(section))
        {
            ActiveHomeSection = section;
            if (string.Equals(section, "Convert", StringComparison.Ordinal))
                RefreshConverters();
            else if (string.Equals(section, "New", StringComparison.Ordinal))
                RefreshUserTemplates();
        }
    }

    [RelayCommand]
    public void ToggleSettings() => IsSettingsOpen = !IsSettingsOpen;

    [RelayCommand]
    public void CloseSettings() => IsSettingsOpen = false;

    [RelayCommand]
    public void SetAutosaveInterval(string? secondsText)
    {
        if (int.TryParse(secondsText, out var secs))
            AutosaveIntervalSeconds = Math.Clamp(secs, 15, 600);
    }

    [RelayCommand]
    public void ClearRecentFiles()
    {
        _recentFilesService.Clear();
        RefreshRecentFiles();
        StatusMessage = "Cleared recent files list";
    }

    [RelayCommand]
    public void ToggleSplitView()
    {
        if (IsSplitViewOpen)
        {
            CloseSplitView();
            return;
        }

        if (ActiveTab is null || ActiveTab.IsHome)
        {
            StatusMessage = "Open a document before enabling Split View";
            return;
        }

        var candidate = Tabs.FirstOrDefault(t => !t.IsHome && !ReferenceEquals(t, ActiveTab));
        if (candidate is null)
        {
            StatusMessage = "Open a second document tab to compare side-by-side (Ctrl+\\)";
            return;
        }

        SecondaryTab = candidate;
        StatusMessage = $"Split View: {ActiveTab.Title} | {candidate.Title}";
    }

    [RelayCommand]
    public void SplitTabRight(DocumentTabViewModel? tab)
    {
        if (tab is null || tab.IsHome)
            return;

        if (ReferenceEquals(tab, ActiveTab))
        {
            var other = Tabs.FirstOrDefault(t => !t.IsHome && !ReferenceEquals(t, tab));
            if (other is null)
            {
                StatusMessage = "Open another document tab to split side-by-side";
                return;
            }
            ActiveTab = other;
        }

        SecondaryTab = tab;
        StatusMessage = $"Split Right: {tab.Title}";
    }

    [RelayCommand]
    public void SwapSplitPanes()
    {
        if (!IsSplitViewOpen || ActiveTab is null || SecondaryTab is null)
            return;

        var left = ActiveTab;
        var right = SecondaryTab;
        // Clear SecondaryTab first so its Control detaches before ActiveTab attaches it.
        SecondaryTab = null;
        ActiveTab = right;
        SecondaryTab = left;
        StatusMessage = $"Swapped panes: {ActiveTab.Title} | {SecondaryTab.Title}";
    }

    [RelayCommand]
    public void CloseSplitView()
    {
        SecondaryTab = null;
        StatusMessage = "Closed Split View";
    }

    [RelayCommand]
    public void TogglePinTab(DocumentTabViewModel? tab)
    {
        tab ??= ActiveTab;
        if (tab is null || tab.IsHome)
            return;

        tab.IsPinned = !tab.IsPinned;
        var currentIndex = Tabs.IndexOf(tab);
        if (currentIndex >= 0)
        {
            var pinnedCount = Tabs.Count(t => t.IsPinned && !ReferenceEquals(t, tab));
            var targetIndex = tab.IsPinned ? pinnedCount : Math.Min(Tabs.Count - 1, pinnedCount);
            if (targetIndex != currentIndex)
                Tabs.Move(currentIndex, targetIndex);
        }

        StatusMessage = tab.IsPinned ? $"Pinned {tab.Title}" : $"Unpinned {tab.Title}";
    }

    [RelayCommand]
    public async Task CloseOtherTabsAsync(DocumentTabViewModel? keepTab)
    {
        keepTab ??= ActiveTab;
        if (keepTab is null) return;

        var toClose = Tabs.Where(t => !ReferenceEquals(t, keepTab) && !t.IsPinned).ToList();
        foreach (var tab in toClose)
        {
            if (!await CloseTabAsync(tab))
                break;
        }
    }

    [RelayCommand]
    public async Task CloseTabsToRightAsync(DocumentTabViewModel? anchorTab)
    {
        anchorTab ??= ActiveTab;
        if (anchorTab is null) return;

        var idx = Tabs.IndexOf(anchorTab);
        if (idx < 0 || idx >= Tabs.Count - 1) return;

        var toClose = Tabs.Skip(idx + 1).Where(t => !t.IsPinned).ToList();
        foreach (var tab in toClose)
        {
            if (!await CloseTabAsync(tab))
                break;
        }
    }

    [RelayCommand]
    public async Task ReopenLastClosedTabAsync()
    {
        while (_closedFileHistory.Count > 0)
        {
            var path = _closedFileHistory.Pop();
            OnPropertyChanged(nameof(CanReopenClosedTab));
            if (File.Exists(path))
            {
                await OpenFileAsync(path);
                return;
            }
        }

        StatusMessage = "No recently closed files to reopen";
    }

    [RelayCommand]
    public void SelectNextTab()
    {
        if (Tabs.Count < 2 || ActiveTab is null) return;
        var idx = Tabs.IndexOf(ActiveTab);
        ActiveTab = Tabs[(idx + 1) % Tabs.Count];
    }

    [RelayCommand]
    public void SelectPreviousTab()
    {
        if (Tabs.Count < 2 || ActiveTab is null) return;
        var idx = Tabs.IndexOf(ActiveTab);
        ActiveTab = Tabs[(idx - 1 + Tabs.Count) % Tabs.Count];
    }

    public void SelectTabByIndex(int zeroBasedIndex)
    {
        if (zeroBasedIndex >= 0 && zeroBasedIndex < Tabs.Count)
            ActiveTab = Tabs[zeroBasedIndex];
    }

    [RelayCommand]
    public void RevealInExplorer(DocumentTabViewModel? tab)
    {
        tab ??= ActiveTab;
        var path = tab?.FilePath;
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            StatusMessage = "Save this document first to reveal it on disk";
            return;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else if (OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
                psi.ArgumentList.Add("-R");
                psi.ArgumentList.Add(path);
                Process.Start(psi);
            }
            else
            {
                var dir = Path.GetDirectoryName(path) ?? ".";
                var psi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
                psi.ArgumentList.Add(dir);
                Process.Start(psi);
            }
            StatusMessage = $"Revealed {Path.GetFileName(path)}";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open file manager: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task SaveActiveAsTemplateAsync()
    {
        if (_settingsService is null || ActiveTab is not { IsHome: false } tab)
            return;

        if (string.IsNullOrWhiteSpace(tab.FilePath))
        {
            await SaveActiveAsAsync();
            if (string.IsNullOrWhiteSpace(tab.FilePath))
                return;
        }
        else if (tab.IsDirty && tab.Session.CanSave)
        {
            await SaveActiveAsync();
        }

        try
        {
            var dest = _settingsService.SaveAsTemplate(tab.FilePath!);
            RefreshUserTemplates();
            StatusMessage = $"Saved template \"{Path.GetFileName(dest)}\" — available in New & Templates";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Save template failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void DeleteUserTemplate(string? templatePath)
    {
        if (_settingsService is null || string.IsNullOrWhiteSpace(templatePath))
            return;

        _settingsService.DeleteTemplate(templatePath);
        RefreshUserTemplates();
        StatusMessage = "Removed template";
    }

    /// <summary>
    /// Instantiates a working copy from a saved user template so the master template file is never overwritten.
    /// </summary>
    public async Task OpenFromTemplateAsync(string templatePath)
    {
        if (string.IsNullOrWhiteSpace(templatePath) || !File.Exists(templatePath))
            return;
        try
        {
            var copyDir = Path.Combine(Path.GetTempPath(), "Folio", "FromTemplate");
            Directory.CreateDirectory(copyDir);
            var name = Path.GetFileNameWithoutExtension(templatePath);
            var ext = Path.GetExtension(templatePath);
            var copyPath = Path.Combine(copyDir, $"{name}_{DateTime.Now:yyyyMMdd_HHmmss}{ext}");
            File.Copy(templatePath, copyPath, overwrite: true);
            await OpenFileAsync(copyPath);
            StatusMessage = $"Created new copy from template \"{name}\" — use Save As to save to your folder";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Could not open template: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task ConvertSingleFileAsync(ConverterCardViewModel? card)
    {
        if (card is null) return;
        try
        {
            var source = await _fileDialogService.ShowOpenFileAsync([card.Converter.SourceExtension]);
            if (string.IsNullOrWhiteSpace(source)) return;

            var suggested = Path.ChangeExtension(Path.GetFileName(source), card.Converter.TargetExtension);
            var dest = await _fileDialogService.ShowSaveFileAsync(suggested, card.Converter.TargetExtension);
            if (string.IsNullOrWhiteSpace(dest)) return;

            await RunCancellableJobAsync(
                $"Converting {Path.GetFileName(source)} → {card.TargetBadge}",
                async (progress, ct) =>
                {
                    var req = new ConversionRequest(
                        source,
                        dest,
                        card.Converter.SourceExtension,
                        card.Converter.TargetExtension);
                    var subProgress = new Progress<double>(f => progress.Report(f));
                    await card.Converter.ConvertAsync(req, subProgress, ct);
                });

            StatusMessage = $"Converted to {Path.GetFileName(dest)}";
            if (File.Exists(dest) && _moduleRegistry.FindForFile(dest) is not null)
                await OpenFileAsync(dest);
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Conversion cancelled";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Conversion failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task BatchConvertFolderAsync(ConverterCardViewModel? card)
    {
        if (card is null) return;
        try
        {
            var folder = await _fileDialogService.ShowOpenFolderAsync(
                $"Select Folder of {card.SourceBadge} Files to Convert to {card.TargetBadge}");
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return;

            var srcExt = card.Converter.SourceExtension;
            var files = Directory.EnumerateFiles(folder, $"*{srcExt}", SearchOption.TopDirectoryOnly)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (files.Count == 0)
            {
                StatusMessage = $"No {srcExt} files found in {Path.GetFileName(folder)}";
                return;
            }

            var outDir = Path.Combine(folder, $"converted_{card.TargetBadge.ToLowerInvariant()}");
            Directory.CreateDirectory(outDir);

            var succeeded = 0;
            var failed = 0;
            await RunCancellableJobAsync(
                $"Batch converting {files.Count} {card.SourceBadge} → {card.TargetBadge}",
                async (progress, ct) =>
                {
                    for (var i = 0; i < files.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var src = files[i];
                        var dest = Path.Combine(outDir, Path.ChangeExtension(Path.GetFileName(src), card.Converter.TargetExtension));
                        try
                        {
                            var req = new ConversionRequest(src, dest, srcExt, card.Converter.TargetExtension);
                            await card.Converter.ConvertAsync(req, null, ct);
                            succeeded++;
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch
                        {
                            failed++;
                        }
                        progress.Report((double)(i + 1) / files.Count);
                    }
                });

            StatusMessage = failed == 0
                ? $"Batch converted {succeeded} file{(succeeded == 1 ? "" : "s")} into {Path.GetFileName(outDir)}"
                : $"Batch finished: {succeeded} converted, {failed} failed — output in {Path.GetFileName(outDir)}";
        }
        catch (OperationCanceledException)
        {
            StatusMessage = "Batch conversion cancelled";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Batch conversion failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void CancelActiveJob()
    {
        try
        {
            _activeJobCts?.Cancel();
            StatusMessage = "Cancelling background task…";
        }
        catch
        {
            // ignore
        }
    }

    private async Task RunCancellableJobAsync(string title, Func<IProgress<double?>, CancellationToken, Task> work)
    {
        _activeJobCts?.Dispose();
        _activeJobCts = new CancellationTokenSource();
        CanCancelActiveJob = true;
        IsBusy = true;
        try
        {
            await _jobService.RunAsync(title, work, _activeJobCts.Token);
        }
        finally
        {
            CanCancelActiveJob = false;
            IsBusy = false;
            _activeJobCts.Dispose();
            _activeJobCts = null;
        }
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
            case "author": NewBook(); break;
            case "sheets": NewSpreadsheet(); break;
            case "slides": NewSlides(); break;
            case "markdown": NewDocument(); break;
            case "diff": NewDiff(); break;
            case "design": NewDesign(); break;
            case "pdf":
                await OpenFilteredDialogAsync([".pdf"]);
                break;
            case "photos":
                await OpenFilteredDialogAsync([".png", ".jpg", ".jpeg", ".webp", ".bmp", ".gif"]);
                break;
            case "archive":
                await OpenFilteredDialogAsync([".zip", ".tar", ".tgz", ".gz", ".7z", ".rar", ".zst", ".tzst", ".fvault"]);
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
                    return false;
            }
        }

        index = Tabs.IndexOf(tab);
        if (index < 0)
            return true;

        if (!tab.IsHome && !string.IsNullOrWhiteSpace(tab.FilePath))
        {
            _closedFileHistory.Push(tab.FilePath);
            OnPropertyChanged(nameof(CanReopenClosedTab));
        }

        if (ReferenceEquals(SecondaryTab, tab))
            SecondaryTab = null;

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

        if (Tabs.Count == 0)
            return;

        var homeTab = new DocumentTabViewModel(new HomeDocumentSession(), new Border());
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
    public void NewBook() => OpenCreatedSession(NewBookFactory, false, "Created new Author Studio book project (.fbook)");

    [RelayCommand]
    public void OpenSampleBook() => OpenCreatedSession(NewBookFactory, true, "Opened Author Studio sample novel 'The Glass Meridian'");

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

    [RelayCommand]
    public void NewDesign() => OpenCreatedSession(NewDesignFactory, false, "Created new Design canvas");

    [RelayCommand]
    public void OpenSampleDesign() => OpenCreatedSession(NewDesignFactory, true, "Opened sample System Architecture & UI Kit");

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
        var m = ModKey;
        var commands = new List<SuiteCommand>
        {
            new("file.home", "New Home Tab", "File", $"{m}T", _ => { OpenHomeTab(); return Task.CompletedTask; }),
            new("file.open", "Open File...", "File", $"{m}O", _ => OpenFileDialogAsync()),
            new("file.newWriter", "New Word Document (.docx)", "File", null, _ => { NewWriterDocument(); return Task.CompletedTask; }, () => NewWriterFactory is not null),
            new("file.newBook", "New Author Studio Book Project (.fbook)", "File", null, _ => { NewBook(); return Task.CompletedTask; }, () => NewBookFactory is not null),
            new("file.newSlides", "New Presentation (.pptx)", "File", null, _ => { NewSlides(); return Task.CompletedTask; }, () => NewSlidesFactory is not null),
            new("file.newSheet", "New Spreadsheet", "File", null, _ => { NewSpreadsheet(); return Task.CompletedTask; }, () => NewSpreadsheetFactory is not null),
            new("file.newDoc", "New Markdown Document", "File", null, _ => { NewDocument(); return Task.CompletedTask; }, () => NewDocumentFactory is not null),
            new("file.newDiff", "New File Comparison (Diff)", "File", null, _ => { NewDiff(); return Task.CompletedTask; }, () => NewDiffFactory is not null),
            new("file.newDesign", "New Design & Diagram (.fdesign)", "File", null, _ => { NewDesign(); return Task.CompletedTask; }, () => NewDesignFactory is not null),
            new("file.sampleDesign", "Open Sample Design & Architecture Kit", "File", null, _ => { OpenSampleDesign(); return Task.CompletedTask; }, () => NewDesignFactory is not null),
            new("file.sampleSheet", "Open Sample Budget Spreadsheet", "File", null, _ => { OpenSampleSpreadsheet(); return Task.CompletedTask; }, () => NewSpreadsheetFactory is not null),
            new("file.sampleWriter", "Open Sample Project Proposal", "File", null, _ => { OpenSampleWriterDocument(); return Task.CompletedTask; }, () => NewWriterFactory is not null),
            new("file.sampleBook", "Open Sample Novel in Author Studio (.fbook)", "File", null, _ => { OpenSampleBook(); return Task.CompletedTask; }, () => NewBookFactory is not null),
            new("file.sampleSlides", "Open Sample Pitch Deck", "File", null, _ => { OpenSampleSlides(); return Task.CompletedTask; }, () => NewSlidesFactory is not null),
            new("file.sampleDoc", "Open Sample Markdown Brief", "File", null, _ => { OpenSampleDocument(); return Task.CompletedTask; }, () => NewDocumentFactory is not null),
            new("file.samplePhoto", "Open Sample Photo", "File", null, _ => { OpenSamplePhoto(); return Task.CompletedTask; }, () => NewPhotoFactory is not null),
            new("file.sampleArchive", "Open Sample Release Archive (.zip)", "File", null, _ => { OpenSampleArchive(); return Task.CompletedTask; }, () => NewArchiveFactory is not null),
            new("file.sampleDiff", "Open Sample Code Diff", "File", null, _ => { OpenSampleDiff(); return Task.CompletedTask; }, () => NewDiffFactory is not null),
            new("file.save", "Save", "File", $"{m}S", _ => SaveActiveAsync(), () => ActiveTab?.Session.CanSave == true),
            new("file.saveAs", "Save As...", "File", OperatingSystem.IsMacOS() ? "⇧⌘S" : "Ctrl+Shift+S", _ => SaveActiveAsAsync(), () => ActiveTab?.Session.CanSave == true),
            new("file.saveTemplate", "Save Active Document as Template", "File", null, _ => SaveActiveAsTemplateAsync(), () => ActiveTab is { IsHome: false } && _settingsService is not null),
            new("file.print", "Print...", "File", $"{m}P", _ => PrintActiveAsync(), () => ActiveTab?.Session.CanPrint == true),
            new("file.reveal", RevealInFileManagerLabel, "File", null, _ => { RevealInExplorer(ActiveTab); return Task.CompletedTask; }, () => CanSaveAsTemplate),
            new("file.close", "Close Active Tab", "File", $"{m}W", _ => CloseTabAsync(ActiveTab), () => ActiveTab is not null),
            new("file.reopenClosed", "Reopen Last Closed Tab", "File", OperatingSystem.IsMacOS() ? "⇧⌘T" : "Ctrl+Shift+T", _ => ReopenLastClosedTabAsync(), () => CanReopenClosedTab),
            new("file.convertHub", "Open Universal Convert & Batch Hub", "Tools", null, _ => { OpenHomeTab(); SelectHomeSection("Convert"); return Task.CompletedTask; }),
            new("edit.undo", "Undo", "Edit", $"{m}Z", _ => { Undo(); return Task.CompletedTask; }, () => ActiveTab?.Session.CommandHistory.CanUndo == true),
            new("edit.redo", "Redo", "Edit", OperatingSystem.IsMacOS() ? "⇧⌘Z" : "Ctrl+Y", _ => { Redo(); return Task.CompletedTask; }, () => ActiveTab?.Session.CommandHistory.CanRedo == true),
            new("view.split", IsSplitViewOpen ? "Close Side-by-Side Split View" : "Toggle Side-by-Side Split View", "View", $"{m}\\", _ => { ToggleSplitView(); return Task.CompletedTask; }, () => HasOpenTabs),
            new("view.swapSplit", "Swap Split View Panes", "View", null, _ => { SwapSplitPanes(); return Task.CompletedTask; }, () => IsSplitViewOpen),
            new("view.pinTab", ActiveTab?.IsPinned == true ? "Unpin Active Tab" : "Pin Active Tab", "View", null, _ => { TogglePinTab(ActiveTab); return Task.CompletedTask; }, () => HasOpenTabs),
            new("view.nextTab", "Switch to Next Tab", "View", "Ctrl+Tab", _ => { SelectNextTab(); return Task.CompletedTask; }, () => Tabs.Count > 1),
            new("view.prevTab", "Switch to Previous Tab", "View", "Ctrl+Shift+Tab", _ => { SelectPreviousTab(); return Task.CompletedTask; }, () => Tabs.Count > 1),
            new("view.settings", "Open Folio Settings", "View", $"{m},", _ => { ToggleSettings(); return Task.CompletedTask; }),
            new("view.theme", $"Switch to {(IsDarkTheme ? "Light" : "Dark")} Theme", "View", null, _ => { ToggleTheme(); return Task.CompletedTask; }),
            new("file.clearRecent", "Clear Recent Files", "File", null, _ => { ClearRecentFiles(); return Task.CompletedTask; }, () => RecentFiles.Count > 0)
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
            tab.RefreshFileTimestamp();
            StatusMessage = $"Saved {tab.Title}";
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(HasExternalFileChange));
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
            var titleExt = Path.GetExtension(tab.Title);
            if (!string.IsNullOrEmpty(titleExt) && tab.Session.ModuleId == "folio.writer" &&
                string.Equals(titleExt, ".fbook", StringComparison.OrdinalIgnoreCase))
            {
                ext = ".fbook";
            }
            else if (tab.Session.ModuleId == "folio.writer" &&
                     tab.Content.DataContext?.GetType().GetProperty("IsAuthorStudioMode")?.GetValue(tab.Content.DataContext) is true)
            {
                ext = ".fbook";
            }
            else
            {
                ext = tab.Session.ModuleId switch
                {
                    "folio.sheets" => ".fsheet",
                    "folio.docs" => ".md",
                    "folio.writer" => ".docx",
                    "folio.photos" => ".png",
                    "folio.slides" => ".pptx",
                    "folio.diff" => ".patch",
                    "folio.design" => ".fdesign",
                    _ => ".pdf"
                };
            }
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
            tab.RefreshFileTimestamp();
            _recentFilesService.RecordOpened(dest);
            RefreshRecentFiles();
            StatusMessage = $"Saved {Path.GetFileName(dest)}";
            OnPropertyChanged(nameof(WindowTitle));
            OnPropertyChanged(nameof(CanSaveAsTemplate));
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
        _autosaveTimer?.Stop();
        _autosaveTimer = null;

        SecondaryTab = null;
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

    public void Dispose()
    {
        _autosaveTimer?.Stop();
        _autosaveTimer = null;
        _activeJobCts?.Dispose();
        _activeJobCts = null;
    }

    private void RefreshConverters()
    {
        AvailableConverters.Clear();
        if (_conversionRegistry is null)
            return;

        foreach (var conv in _conversionRegistry.GetAll())
        {
            var src = conv.SourceExtension.TrimStart('.').ToUpperInvariant();
            var dst = conv.TargetExtension.TrimStart('.').ToUpperInvariant();
            AvailableConverters.Add(new ConverterCardViewModel(
                conv,
                src,
                dst,
                conv.DisplayName,
                $"Convert {conv.SourceExtension} files to {conv.TargetExtension} — single file or entire folder"));
        }

        OnPropertyChanged(nameof(HasConverters));
    }

    private void RefreshUserTemplates()
    {
        UserTemplates.Clear();
        if (_settingsService is null)
            return;

        foreach (var entry in _settingsService.GetUserTemplates())
            UserTemplates.Add(entry);

        OnPropertyChanged(nameof(HasUserTemplates));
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
        OnPropertyChanged(nameof(CanSaveAsTemplate));
        OnPropertyChanged(nameof(IsSplitViewOpen));
        OnPropertyChanged(nameof(SecondaryContent));
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(HasExternalFileChange));
    }

    private void OnJobProgressChanged(object? sender, JobProgress progress)
    {
        void Apply()
        {
            if (!progress.IsCompleted)
            {
                HasActiveJob = true;
                ActiveJobTitle = progress.Title;
                IsActiveJobIndeterminate = progress.Fraction is null;
                ActiveJobPercent = progress.Fraction is { } f ? Math.Clamp(f * 100.0, 0, 100) : 0;
                StatusMessage = progress.Fraction is { } frac
                    ? $"{progress.Title} ({frac:P0})"
                    : progress.Title;
            }
            else
            {
                HasActiveJob = false;
                ActiveJobTitle = string.Empty;
                ActiveJobPercent = 0;
                IsActiveJobIndeterminate = true;
                if (progress.ErrorMessage is not null)
                    StatusMessage = $"Error: {progress.ErrorMessage}";
            }
        }

        if (Dispatcher.UIThread.CheckAccess()) Apply();
        else Dispatcher.UIThread.Post(Apply);
    }
}
