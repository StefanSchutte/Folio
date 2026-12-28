using System.Collections.ObjectModel;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Folio.Archive.Core.Models;
using Folio.Archive.Core.Services;
using Folio.Core.Abstractions;
using Folio.UI.Abstractions;

namespace Folio.Archive.UI.ViewModels;

public sealed record BreadcrumbSegment(string Label, string FolderPath);
public sealed record ArchiveFolderTreeNode(string Name, string FolderPath, int Depth, int FileCount, bool IsSelected)
{
    public Avalonia.Thickness IndentPadding => new(8 + Depth * 12, 4, 8, 4);
    public string DisplayLabel => string.Create(CultureInfo.InvariantCulture, $"{Name} ({FileCount})");
}

public sealed partial class ArchiveViewModel : ObservableObject, ISessionCommandContributor, IDisposable
{
    private readonly ArchiveDocumentSession _session;
    private readonly IFileDialogService _fileDialogService;
    private readonly Func<string, Task>? _openFileInShell;
    private readonly List<ArchiveEntryInfo> _selectedEntries = [];

    public static IReadOnlyList<string> CompressionLevelOptions { get; } = ["Optimal", "Smallest", "Fastest", "Store"];
    public static IReadOnlyList<string> ConflictPolicyOptions { get; } = ["Overwrite", "Skip", "AutoSubfolder"];

    [ObservableProperty]
    private string _selectedConflictPolicy = "Overwrite";

    [ObservableProperty]
    private string _contentSearchQuery = string.Empty;

    [ObservableProperty]
    private string _currentFolder = string.Empty;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _sortColumn = "Name";

    [ObservableProperty]
    private bool _sortDescending;

    [ObservableProperty]
    private string _selectedCompressionLevel = "Optimal";

    [ObservableProperty]
    private string _newFolderInput = string.Empty;

    [ObservableProperty]
    private string _renameInput = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFile))]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private ArchiveEntryInfo? _selectedEntry;

    [ObservableProperty]
    private string _telemetryText = string.Empty;

    [ObservableProperty]
    private string _statusNote = "Select any file for quick-preview, drop files to add to ZIP, or double-click to edit in place.";

    [ObservableProperty]
    private bool _isPreviewOpen = true;

    [ObservableProperty]
    private bool _isTreeVisible = true;

    [ObservableProperty]
    private bool _isFlatView;

    [ObservableProperty]
    private bool _isHexPreview;

    [ObservableProperty]
    private string _zipPasswordInput = string.Empty;

    [ObservableProperty]
    private bool _showZipPasswordBanner;

    [ObservableProperty]
    private string _previewTitle = "Quick Preview";

    [ObservableProperty]
    private string _previewText = "Select a text, code, CSV, Markdown, JSON, or image file to preview it inline.";

    [ObservableProperty]
    private string _checksumSummary = string.Empty;

    [ObservableProperty]
    private string _vaultPassword = string.Empty;

    [ObservableProperty]
    private string _zipComment = string.Empty;

    [ObservableProperty]
    private int _splitChunkMb = 10;

    [ObservableProperty]
    private Bitmap? _previewImage;

    [ObservableProperty]
    private bool _hasPreviewImage;

    private CancellationTokenSource? _previewCts;

    public ArchiveViewModel(
        ArchiveDocumentSession session,
        IFileDialogService fileDialogService,
        Func<string, Task>? openFileInShell = null)
    {
        _session = session;
        _fileDialogService = fileDialogService;
        _openFileInShell = openFileInShell;
        _session.EntriesChanged += OnEntriesChanged;
        _session.EntryAutoRepacked += OnEntryAutoRepacked;
        try { _zipComment = ArchiveVaultCrypto.ReadZipComment(_session.FilePath); } catch { }
        if (_session.Kind == ArchiveKind.Vault)
        {
            StatusNote = "Encrypted AES-256-GCM Vault (.fvault) — enter your passphrase in Tools → Decrypt to unlock.";
            PreviewTitle = _session.Title;
            PreviewText = "This archive is encrypted with AES-256-GCM.\nOpen Tools → Enter Vault Passphrase → Click Decrypt to restore and open the archive.";
        }
        else if (_session.IsPasswordProtectedZip)
        {
            ShowZipPasswordBanner = true;
            StatusNote = "Password-protected ZIP (WinZip AES-256 / ZipCrypto) — enter password to unlock previews & extraction.";
        }
        RefreshView();
    }

    public ObservableCollection<ArchiveEntryInfo> VisibleEntries { get; } = [];
    public ObservableCollection<BreadcrumbSegment> Breadcrumbs { get; } = [];
    public ObservableCollection<ArchiveFolderTreeNode> FolderTreeNodes { get; } = [];
    public bool CanModify => _session.CanModify;
    public bool CanGoUp => !string.IsNullOrEmpty(CurrentFolder);
    public bool HasSelection => SelectedEntry is not null || _selectedEntries.Count > 0;
    public bool HasSelectedFile => SelectedEntry is { IsDirectory: false };

    public void UpdateSelectedEntries(IReadOnlyList<ArchiveEntryInfo> entries)
    {
        _selectedEntries.Clear();
        _selectedEntries.AddRange(entries);
        OnPropertyChanged(nameof(HasSelection));
    }

    private CompressionLevel ResolveCompressionLevel() => SelectedCompressionLevel switch
    {
        "Store" => CompressionLevel.NoCompression,
        "Fastest" => CompressionLevel.Fastest,
        "Smallest" => CompressionLevel.SmallestSize,
        _ => CompressionLevel.Optimal
    };

    partial void OnCurrentFolderChanged(string value)
    {
        OnPropertyChanged(nameof(CanGoUp));
        RefreshView();
    }

    partial void OnSearchQueryChanged(string value) => RefreshView();

    partial void OnSelectedEntryChanged(ArchiveEntryInfo? value)
    {
        RenameInput = value?.Name ?? string.Empty;
        ChecksumSummary = string.Empty;
        if (IsPreviewOpen)
            _ = LoadInlinePreviewAsync(value);
    }

    partial void OnIsPreviewOpenChanged(bool value)
    {
        if (value)
            _ = LoadInlinePreviewAsync(SelectedEntry);
    }

    [RelayCommand]
    public void SortBy(string column)
    {
        if (string.Equals(SortColumn, column, StringComparison.OrdinalIgnoreCase))
            SortDescending = !SortDescending;
        else
        {
            SortColumn = column;
            SortDescending = false;
        }
        RefreshView();
    }

    [RelayCommand]
    private void TogglePreview() => IsPreviewOpen = !IsPreviewOpen;

    [RelayCommand]
    private void ToggleTree() => IsTreeVisible = !IsTreeVisible;

    [RelayCommand]
    private void ToggleFlatView()
    {
        IsFlatView = !IsFlatView;
        RefreshView();
    }

    [RelayCommand]
    private void ToggleHexPreview()
    {
        IsHexPreview = !IsHexPreview;
        if (IsPreviewOpen) _ = LoadInlinePreviewAsync(SelectedEntry);
    }

    [RelayCommand]
    public void UnlockEncryptedZip()
    {
        if (string.IsNullOrEmpty(ZipPasswordInput)) return;
        _session.ZipPassword = ZipPasswordInput;
        var firstFile = _session.Entries.FirstOrDefault(e => !e.IsDirectory);
        if (firstFile is not null)
        {
            try
            {
                _ = EncryptedZipCodec.ReadEntryBytes(_session.FilePath, firstFile.FullName, ZipPasswordInput);
                ShowZipPasswordBanner = false;
                StatusNote = "Unlocked password-protected ZIP — ready to preview and extract!";
                if (IsPreviewOpen) _ = LoadInlinePreviewAsync(SelectedEntry);
            }
            catch (Exception ex)
            {
                StatusNote = $"Unlock failed: {ex.Message}";
            }
        }
        else
        {
            ShowZipPasswordBanner = false;
        }
    }

    [RelayCommand]
    public async Task CreateEncryptedAesZipAsync()
    {
        if (string.IsNullOrWhiteSpace(VaultPassword))
        {
            StatusNote = "Enter a passphrase in Tools first to create a WinZip AES-256 encrypted ZIP.";
            return;
        }
        var baseName = Path.GetFileNameWithoutExtension(_session.Title) + "_aes256.zip";
        var dest = await _fileDialogService.ShowSaveFileAsync(baseName, ".zip");
        if (string.IsNullOrWhiteSpace(dest)) return;
        try
        {
            StatusNote = $"Encrypting to WinZip AES-256 ZIP: {Path.GetFileName(dest)}...";
            await Task.Run(() =>
            {
                var tempStage = Path.Combine(Path.GetTempPath(), $"folio_aes_stage_{Guid.NewGuid():N}");
                try
                {
                    Directory.CreateDirectory(tempStage);
                    ArchiveService.ExtractAll(_session.FilePath, tempStage, ExtractConflictPolicy.Overwrite, _session.ZipPassword);
                    EncryptedZipCodec.CreateEncryptedZip(tempStage, dest, VaultPassword, useAes256: true);
                }
                finally
                {
                    if (Directory.Exists(tempStage))
                    {
                        try { Directory.Delete(tempStage, recursive: true); } catch { /* ignore */ }
                    }
                }
            });
            StatusNote = $"Created WinZip AES-256 encrypted ZIP: {Path.GetFileName(dest)}";
            if (_openFileInShell is not null)
                await _openFileInShell(dest);
        }
        catch (Exception ex)
        {
            StatusNote = $"AES ZIP creation failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task ComputeChecksumAsync()
    {
        if (SelectedEntry is not { IsDirectory: false } entry) return;
        ChecksumSummary = "Computing SHA-256 & CRC32…";
        try
        {
            var res = await _session.ComputeChecksumAsync(entry);
            ChecksumSummary = $"CRC32: {res.Crc32Hex}\nSHA-256: {res.Sha256Hex}";
            StatusNote = $"Computed SHA-256 & CRC32 for {entry.Name}";
        }
        catch (Exception ex)
        {
            ChecksumSummary = $"Hash error: {ex.Message}";
        }
    }

    private async Task LoadInlinePreviewAsync(ArchiveEntryInfo? entry)
    {
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        _previewCts = new CancellationTokenSource();
        var ct = _previewCts.Token;

        void ClearImage()
        {
            var old = PreviewImage;
            PreviewImage = null;
            HasPreviewImage = false;
            old?.Dispose();
        }

        if (entry is null)
        {
            ClearImage();
            PreviewTitle = "Quick Preview";
            PreviewText = "Select any file in the archive to inspect its contents inline.";
            return;
        }

        PreviewTitle = entry.Name;
        if (entry.IsDirectory)
        {
            ClearImage();
            var children = _session.Entries.Count(e => !e.IsDirectory && e.FullName.StartsWith(entry.FullName, StringComparison.Ordinal));
            PreviewText = string.Create(CultureInfo.InvariantCulture, $"Folder: {entry.FullName}\nContains {children} file(s).\nDouble-click to open folder.");
            return;
        }

        try
        {
            var ext = entry.Extension;
            var isImage = ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".webp";
            var maxBytes = isImage ? 4 * 1024 * 1024 : 32768;
            var bytes = await _session.ReadEntryPreviewAsync(entry, maxBytes, ct);
            if (ct.IsCancellationRequested) return;

            if (isImage)
            {
                using var ms = new MemoryStream(bytes);
                var bmp = new Bitmap(ms);
                var old = PreviewImage;
                PreviewImage = bmp;
                HasPreviewImage = true;
                PreviewText = string.Create(CultureInfo.InvariantCulture, $"{bmp.PixelSize.Width} × {bmp.PixelSize.Height} px · {entry.SizeLabel}");
                old?.Dispose();
                return;
            }

            ClearImage();
            if (IsHexPreview || Array.IndexOf(bytes, (byte)0) >= 0)
            {
                PreviewText = $"HEX PREVIEW ({entry.TypeLabel}, {entry.SizeLabel})\n\n" + ExtendedArchiveFormats.FormatHexDump(bytes, 4096);
                return;
            }

            var text = Encoding.UTF8.GetString(bytes);
            PreviewText = entry.SizeBytes > maxBytes
                ? text + "\n\n— Preview truncated at 32 KB —"
                : text;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ClearImage();
            PreviewText = $"Preview unavailable: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task VerifyIntegrityAsync()
    {
        StatusNote = "Verifying archive integrity (CRC32 & stream check)...";
        try
        {
            var res = await _session.VerifyIntegrityAsync();
            StatusNote = res.IsValid
                ? string.Create(CultureInfo.InvariantCulture, $"Integrity OK — {res.VerifiedEntries}/{res.TotalEntries} files verified cleanly.")
                : string.Create(CultureInfo.InvariantCulture, $"Integrity WARNING — {res.FailedEntries.Count} corrupted entry(s): {string.Join(", ", res.FailedEntries.Take(3))}");
        }
        catch (Exception ex)
        {
            StatusNote = $"Verification failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task PackFolderAsync()
    {
        var folder = await _fileDialogService.ShowOpenFolderAsync("Select Folder to Compress");
        if (string.IsNullOrWhiteSpace(folder)) return;
        var defaultName = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)) + ".zip";
        var dest = await _fileDialogService.ShowSaveFileAsync(defaultName, ".zip");
        if (string.IsNullOrWhiteSpace(dest)) return;
        try
        {
            StatusNote = $"Packing {Path.GetFileName(dest)} ({SelectedCompressionLevel})...";
            var lvl = ResolveCompressionLevel();
            await Task.Run(() => ArchiveService.CreateArchiveFromFolder(folder, dest, lvl));
            StatusNote = $"Created {Path.GetFileName(dest)}";
            if (_openFileInShell is not null)
                await _openFileInShell(dest);
        }
        catch (Exception ex)
        {
            StatusNote = $"Pack failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task CreateEmptyZipAsync()
    {
        var dest = await _fileDialogService.ShowSaveFileAsync("NewArchive.zip", ".zip");
        if (string.IsNullOrWhiteSpace(dest)) return;
        try
        {
            await Task.Run(() => ArchiveService.CreateEmptyZip(dest));
            StatusNote = $"Created blank archive: {Path.GetFileName(dest)}";
            if (_openFileInShell is not null)
                await _openFileInShell(dest);
        }
        catch (Exception ex)
        {
            StatusNote = $"Create ZIP failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task ConvertArchiveAsync(string targetExt)
    {
        var ext = "." + targetExt.TrimStart('.').ToLowerInvariant();
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        if (baseName.EndsWith(".tar", StringComparison.OrdinalIgnoreCase))
            baseName = baseName[..^4];
        var dest = await _fileDialogService.ShowSaveFileAsync(baseName + ext, ext);
        if (string.IsNullOrWhiteSpace(dest)) return;
        try
        {
            StatusNote = $"Converting to {Path.GetFileName(dest)}...";
            await _session.ConvertFormatAsync(dest, ResolveCompressionLevel());
            StatusNote = $"Converted archive → {Path.GetFileName(dest)}";
            if (_openFileInShell is not null)
                await _openFileInShell(dest);
        }
        catch (Exception ex)
        {
            StatusNote = $"Convert failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task EncryptToVaultAsync()
    {
        if (string.IsNullOrWhiteSpace(VaultPassword))
        {
            StatusNote = "Enter a passphrase in Tools before encrypting to an AES-256-GCM Vault (.fvault).";
            return;
        }
        var baseName = Path.GetFileNameWithoutExtension(_session.Title);
        var dest = await _fileDialogService.ShowSaveFileAsync($"{baseName}.fvault", ".fvault");
        if (string.IsNullOrWhiteSpace(dest)) return;
        try
        {
            var pwd = VaultPassword;
            await Task.Run(() => ArchiveVaultCrypto.EncryptFileToVault(_session.FilePath, dest, pwd));
            StatusNote = $"Encrypted archive with AES-256-GCM → {Path.GetFileName(dest)}";
        }
        catch (Exception ex) { StatusNote = $"Vault encryption failed: {ex.Message}"; }
    }

    [RelayCommand]
    public async Task DecryptVaultAsync()
    {
        if (string.IsNullOrWhiteSpace(VaultPassword))
        {
            StatusNote = "Enter the vault passphrase in Tools before decrypting a .fvault file.";
            return;
        }
        var src = await _fileDialogService.ShowOpenFileAsync([".fvault"]);
        if (string.IsNullOrWhiteSpace(src)) return;
        var dest = await _fileDialogService.ShowSaveFileAsync(Path.GetFileNameWithoutExtension(src) + ".zip", ".zip");
        if (string.IsNullOrWhiteSpace(dest)) return;
        try
        {
            var pwd = VaultPassword;
            await Task.Run(() => ArchiveVaultCrypto.DecryptVaultToFile(src, dest, pwd));
            StatusNote = $"Decrypted vault → {Path.GetFileName(dest)}";
            if (_openFileInShell is not null) await _openFileInShell(dest);
        }
        catch (Exception ex) { StatusNote = $"Vault decryption failed (check password): {ex.Message}"; }
    }

    [RelayCommand]
    public async Task SplitArchiveAsync()
    {
        try
        {
            var chunkBytes = Math.Max(1L, SplitChunkMb) * 1024L * 1024L;
            var parts = await Task.Run(() => ArchiveVaultCrypto.SplitArchive(_session.FilePath, chunkBytes));
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Split into {parts.Count} volume(s): {Path.GetFileName(parts[0])} .. {Path.GetFileName(parts[^1])}");
        }
        catch (Exception ex) { StatusNote = $"Split failed: {ex.Message}"; }
    }

    [RelayCommand]
    public async Task RejoinVolumesAsync()
    {
        var first = await _fileDialogService.ShowOpenFileAsync([".001"]);
        if (string.IsNullOrWhiteSpace(first)) return;
        var dest = await _fileDialogService.ShowSaveFileAsync("rejoined.zip", ".zip");
        if (string.IsNullOrWhiteSpace(dest)) return;
        try
        {
            var count = await Task.Run(() => ArchiveVaultCrypto.RejoinMultiVolume(first, dest));
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Rejoined {count} volume(s) → {Path.GetFileName(dest)}");
            if (_openFileInShell is not null) await _openFileInShell(dest);
        }
        catch (Exception ex) { StatusNote = $"Rejoin failed: {ex.Message}"; }
    }

    [RelayCommand]
    public async Task SaveZipCommentAsync()
    {
        if (!CanModify) return;
        try
        {
            var comment = ZipComment ?? string.Empty;
            await Task.Run(() => ArchiveVaultCrypto.WriteZipComment(_session.FilePath, comment));
            StatusNote = "Saved ZIP archive comment.";
        }
        catch (Exception ex) { StatusNote = $"Save comment failed: {ex.Message}"; }
    }

    [RelayCommand]
    public async Task FindDuplicatesAsync()
    {
        StatusNote = "Scanning archive entries for exact SHA-256 duplicates...";
        try
        {
            var groups = await Task.Run(() => ArchiveVaultCrypto.FindDuplicateEntries(_session.FilePath, _session.ZipPassword));
            if (groups.Count == 0)
            {
                StatusNote = "No duplicate files found — every entry has a unique SHA-256 digest.";
                return;
            }
            var lines = new StringBuilder();
            lines.AppendLine(string.Create(CultureInfo.InvariantCulture, $"Found {groups.Count} duplicate group(s):"));
            foreach (var g in groups.Take(20))
                lines.AppendLine(CultureInfo.InvariantCulture, $"• ({ArchiveEntryInfo.FormatBytes(g.SizeBytes)}) {string.Join(", ", g.EntryPaths)}");
            PreviewTitle = "Duplicate File Report";
            PreviewText = lines.ToString();
            IsPreviewOpen = true;
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Found {groups.Count} duplicate file group(s) — see inspector.");
        }
        catch (Exception ex) { StatusNote = $"Duplicate scan failed: {ex.Message}"; }
    }

    [RelayCommand]
    public async Task CreateFolderAsync()
    {
        if (!CanModify || string.IsNullOrWhiteSpace(NewFolderInput)) return;
        try
        {
            var name = NewFolderInput.Trim();
            await _session.CreateFolderAsync(CurrentFolder, name);
            NewFolderInput = string.Empty;
            StatusNote = $"Created folder '{name}'";
        }
        catch (Exception ex)
        {
            StatusNote = $"Create folder failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task RenameSelectedAsync()
    {
        if (!CanModify || SelectedEntry is null || string.IsNullOrWhiteSpace(RenameInput)) return;
        try
        {
            var target = SelectedEntry;
            var newName = RenameInput.Trim();
            if (string.Equals(target.Name, newName, StringComparison.Ordinal)) return;
            await _session.RenameEntryAsync(target, newName);
            StatusNote = $"Renamed '{target.Name}' → '{newName}'";
        }
        catch (Exception ex)
        {
            StatusNote = $"Rename failed: {ex.Message}";
        }
    }

    private ExtractConflictPolicy ResolveConflictPolicy() => SelectedConflictPolicy switch
    {
        "Skip" => ExtractConflictPolicy.Skip,
        "AutoSubfolder" => ExtractConflictPolicy.AutoSubfolder,
        _ => ExtractConflictPolicy.Overwrite
    };

    [RelayCommand]
    public async Task SearchInsideArchiveAsync()
    {
        var q = ContentSearchQuery?.Trim();
        if (string.IsNullOrWhiteSpace(q)) return;
        StatusNote = $"Searching inside archive entries for \"{q}\"...";
        try
        {
            var matches = await _session.SearchContentAsync(q);
            var sb = new StringBuilder();
            if (matches.Count == 0)
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"No text matches found for \"{q}\".");
                StatusNote = $"Content search: 0 matches for \"{q}\"";
            }
            else
            {
                sb.AppendLine(CultureInfo.InvariantCulture, $"Found {matches.Count} match(es) for \"{q}\":");
                sb.AppendLine();
                foreach (var m in matches)
                    sb.AppendLine(CultureInfo.InvariantCulture, $"{m.EntryFullName}:{m.LineNumber}  {m.LinePreview}");
                StatusNote = string.Create(CultureInfo.InvariantCulture, $"Content search: {matches.Count} match(es) for \"{q}\"");
            }
            PreviewTitle = $"Grep: {q}";
            PreviewText = sb.ToString();
            IsPreviewOpen = true;
        }
        catch (Exception ex) { StatusNote = $"Content search failed: {ex.Message}"; }
    }

    [RelayCommand]
    public async Task DeleteDuplicatesAsync()
    {
        if (!CanModify) return;
        try
        {
            var removed = await _session.DeleteDuplicateEntriesAsync();
            StatusNote = removed == 0
                ? "No duplicate files to remove."
                : string.Create(CultureInfo.InvariantCulture, $"Removed {removed} duplicate file(s) from archive.");
        }
        catch (Exception ex) { StatusNote = $"Delete duplicates failed: {ex.Message}"; }
    }

    public async Task AddDroppedFilesAsync(IReadOnlyList<string> paths)
    {
        if (!CanModify || paths.Count == 0) return;
        var addedFiles = 0;
        var addedFolders = 0;
        var lvl = ResolveCompressionLevel();
        foreach (var p in paths)
        {
            try
            {
                if (Directory.Exists(p))
                {
                    await _session.AddFolderAsync(p, CurrentFolder, lvl);
                    addedFolders++;
                }
                else if (File.Exists(p))
                {
                    await _session.AddFileAsync(p, CurrentFolder, lvl);
                    addedFiles++;
                }
            }
            catch { /* continue */ }
        }
        if (addedFiles > 0 || addedFolders > 0)
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Added {addedFiles} file(s) and {addedFolders} folder(s) to archive");
    }

    private void RefreshView()
    {
        var query = (SearchQuery ?? string.Empty).Trim();
        var prefix = CurrentFolder;

        IEnumerable<ArchiveEntryInfo> items;
        if (!string.IsNullOrEmpty(query))
        {
            items = _session.Entries.Where(e =>
                e.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                e.FullName.Contains(query, StringComparison.OrdinalIgnoreCase));
        }
        else if (IsFlatView)
        {
            items = _session.Entries
                .Where(e => !e.IsDirectory)
                .Select(e => e with { DisplayName = e.FullName });
        }
        else
        {
            items = _session.Entries.Where(e =>
            {
                var trimmed = e.FullName.TrimEnd('/');
                var parentSlash = trimmed.LastIndexOf('/');
                var parent = parentSlash < 0 ? string.Empty : trimmed[..(parentSlash + 1)];
                return string.Equals(parent, prefix, StringComparison.Ordinal);
            });
        }

        // Rebuild Folder Tree Sidebar
        FolderTreeNodes.Clear();
        var totalFiles = _session.Entries.Count(e => !e.IsDirectory);
        FolderTreeNodes.Add(new ArchiveFolderTreeNode(_session.Title, string.Empty, 0, totalFiles, string.IsNullOrEmpty(prefix)));
        foreach (var dirEntry in _session.Entries.Where(e => e.IsDirectory).OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase))
        {
            var depth = dirEntry.FullName.TrimEnd('/').Count(c => c == '/') + 1;
            var count = _session.Entries.Count(e => !e.IsDirectory && e.FullName.StartsWith(dirEntry.FullName, StringComparison.Ordinal));
            FolderTreeNodes.Add(new ArchiveFolderTreeNode(dirEntry.Name, dirEntry.FullName, depth, count, string.Equals(dirEntry.FullName, prefix, StringComparison.Ordinal)));
        }

        IOrderedEnumerable<ArchiveEntryInfo> sorted = SortColumn switch
        {
            "Type" => SortDescending
                ? items.OrderByDescending(e => e.IsDirectory).ThenByDescending(e => e.TypeLabel, StringComparer.OrdinalIgnoreCase)
                : items.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.TypeLabel, StringComparer.OrdinalIgnoreCase),
            "Size" => SortDescending
                ? items.OrderByDescending(e => e.IsDirectory).ThenByDescending(e => e.SizeBytes)
                : items.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.SizeBytes),
            "Packed" => SortDescending
                ? items.OrderByDescending(e => e.IsDirectory).ThenByDescending(e => e.CompressedBytes)
                : items.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.CompressedBytes),
            "Modified" => SortDescending
                ? items.OrderByDescending(e => e.IsDirectory).ThenByDescending(e => e.LastModifiedUtc)
                : items.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.LastModifiedUtc),
            _ => SortDescending
                ? items.OrderByDescending(e => e.IsDirectory).ThenByDescending(e => e.Name, StringComparer.OrdinalIgnoreCase)
                : items.OrderByDescending(e => e.IsDirectory).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
        };

        VisibleEntries.Clear();
        foreach (var e in sorted) VisibleEntries.Add(e);

        Breadcrumbs.Clear();
        Breadcrumbs.Add(new(_session.Title, string.Empty));
        if (!string.IsNullOrEmpty(prefix))
        {
            var parts = prefix.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var acc = string.Empty;
            foreach (var p in parts)
            {
                acc += p + "/";
                Breadcrumbs.Add(new(p, acc));
            }
        }

        var st = _session.Stats;
        TelemetryText = string.Create(CultureInfo.InvariantCulture,
            $"{st.FileCount} files · {ArchiveEntryInfo.FormatBytes(st.TotalCompressedBytes)} / {ArchiveEntryInfo.FormatBytes(st.TotalSizeBytes)} ({st.SavedPercent:0}% saved)");
    }

    [RelayCommand]
    public void NavigateTo(string folderPath)
    {
        SearchQuery = string.Empty;
        CurrentFolder = folderPath ?? string.Empty;
        SelectedEntry = null;
        _selectedEntries.Clear();
    }

    [RelayCommand]
    public void GoUp()
    {
        if (string.IsNullOrEmpty(CurrentFolder)) return;
        var trimmed = CurrentFolder.TrimEnd('/');
        var slash = trimmed.LastIndexOf('/');
        CurrentFolder = slash < 0 ? string.Empty : trimmed[..(slash + 1)];
        SelectedEntry = null;
        _selectedEntries.Clear();
    }

    [RelayCommand]
    public async Task OpenSelectedAsync()
    {
        var entry = SelectedEntry;
        if (entry is null) return;
        if (entry.IsDirectory)
        {
            NavigateTo(entry.FullName);
            return;
        }
        try
        {
            var extracted = await _session.ExtractEntryForPreviewAsync(entry);
            if (_openFileInShell is not null)
                await _openFileInShell(extracted);
            StatusNote = CanModify
                ? $"Opened {entry.Name} (Edit-in-Place active — saving auto-repacks into ZIP!)"
                : $"Opened {entry.Name}";
        }
        catch (Exception ex)
        {
            StatusNote = $"Could not open {entry.Name}: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task ExtractAllAsync()
    {
        var folder = await _fileDialogService.ShowOpenFolderAsync($"Extract {_session.Title}");
        if (string.IsNullOrWhiteSpace(folder)) return;
        try
        {
            var count = await _session.ExtractAllAsync(folder, ResolveConflictPolicy());
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Extracted {count} files ({SelectedConflictPolicy}) to {folder}");
        }
        catch (Exception ex)
        {
            StatusNote = $"Extract failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task ExtractSelectedAsync()
    {
        var targets = _selectedEntries.Count > 1
            ? _selectedEntries.ToList()
            : (SelectedEntry is not null ? [SelectedEntry] : []);
        if (targets.Count == 0) return;

        if (targets.Count == 1 && !targets[0].IsDirectory)
        {
            var entry = targets[0];
            var dest = await _fileDialogService.ShowSaveFileAsync(entry.Name, string.IsNullOrEmpty(entry.Extension) ? ".bin" : entry.Extension);
            if (string.IsNullOrWhiteSpace(dest)) return;
            try
            {
                await _session.ExtractEntryAsync(entry, dest);
                StatusNote = $"Extracted {entry.Name}";
            }
            catch (Exception ex)
            {
                StatusNote = $"Extract failed: {ex.Message}";
            }
            return;
        }

        var folder = await _fileDialogService.ShowOpenFolderAsync($"Extract {targets.Count} Selected Item(s)");
        if (string.IsNullOrWhiteSpace(folder)) return;
        try
        {
            var count = await _session.ExtractEntriesAsync(targets, folder, ResolveConflictPolicy());
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Extracted {count} selected file(s) ({SelectedConflictPolicy}) to {folder}");
        }
        catch (Exception ex)
        {
            StatusNote = $"Extract failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task AddFileAsync()
    {
        if (!CanModify) return;
        var path = await _fileDialogService.ShowOpenFileAsync(["*"]);
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
        try
        {
            await _session.AddFileAsync(path, CurrentFolder, ResolveCompressionLevel());
            StatusNote = $"Added {Path.GetFileName(path)} ({SelectedCompressionLevel})";
        }
        catch (Exception ex)
        {
            StatusNote = $"Add failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public async Task DeleteSelectedAsync()
    {
        if (!CanModify) return;
        var targets = _selectedEntries.Count > 0
            ? _selectedEntries.ToList()
            : (SelectedEntry is not null ? [SelectedEntry] : []);
        if (targets.Count == 0) return;

        SelectedEntry = null;
        _selectedEntries.Clear();
        try
        {
            await _session.DeleteEntriesAsync(targets);
            StatusNote = string.Create(CultureInfo.InvariantCulture, $"Deleted {targets.Count} item(s) from archive");
        }
        catch (Exception ex)
        {
            StatusNote = $"Delete failed: {ex.Message}";
        }
    }

    [RelayCommand]
    public void Refresh()
    {
        try { _session.Reload(); }
        catch (Exception ex) { StatusNote = $"Reload failed: {ex.Message}"; }
    }

    private void OnEntriesChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(RefreshView);

    private void OnEntryAutoRepacked(object? sender, string entryFullName)
        => Dispatcher.UIThread.Post(() => StatusNote = $"Auto-repacked '{entryFullName}' back into {_session.Title}!");

    public IReadOnlyList<SuiteCommand> GetContextualCommands() =>
    [
        new("archive.extractAll", "Archive: Extract All...", "Archive", null, _ => ExtractAllAsync()),
        new("archive.verify", "Archive: Verify Integrity (CRC Check)", "Archive", null, _ => VerifyIntegrityAsync()),
        new("archive.pack", "Archive: Compress Folder to .zip / .tar.gz...", "Archive", null, _ => PackFolderAsync()),
        new("archive.newZip", "Archive: Create Blank .zip...", "Archive", null, _ => CreateEmptyZipAsync()),
        new("archive.toTarGz", "Archive: Convert to .tar.gz...", "Archive", null, _ => ConvertArchiveAsync(".tar.gz")),
        new("archive.encryptVault", "Archive: Encrypt to AES-256-GCM Vault (.fvault)...", "Archive", null, _ => EncryptToVaultAsync()),
        new("archive.decryptVault", "Archive: Decrypt AES-256-GCM Vault (.fvault)...", "Archive", null, _ => DecryptVaultAsync()),
        new("archive.split", "Archive: Split into Multi-Volume Parts (.001)...", "Archive", null, _ => SplitArchiveAsync()),
        new("archive.rejoin", "Archive: Rejoin Multi-Volume Parts (.001)...", "Archive", null, _ => RejoinVolumesAsync()),
        new("archive.dupes", "Archive: Scan for Duplicate Files (SHA-256)", "Archive", null, _ => FindDuplicatesAsync()),
        new("archive.add", "Archive: Add File to ZIP...", "Archive", null, _ => AddFileAsync(), () => CanModify)
    ];

    public void Dispose()
    {
        _session.EntriesChanged -= OnEntriesChanged;
        _session.EntryAutoRepacked -= OnEntryAutoRepacked;
        _previewCts?.Cancel();
        _previewCts?.Dispose();
        var old = PreviewImage;
        PreviewImage = null;
        old?.Dispose();
    }
}
