using System.IO.Compression;
using Folio.Archive.Core.Models;
using Folio.Core.Abstractions;
using Folio.Core.Services;

namespace Folio.Archive.Core.Services;

public sealed class ArchiveDocumentSession : IDocumentSession
{
    private readonly bool _deleteSourceOnDispose;
    private readonly string _tempPreviewDir;
    private readonly List<FileSystemWatcher> _repackWatchers = [];
    private readonly object _repackLock = new();
    private IReadOnlyList<ArchiveEntryInfo> _entries = [];

    public ArchiveDocumentSession(string filePath, bool deleteSourceOnDispose = false, string? displayTitle = null)
    {
        FilePath = Path.GetFullPath(filePath);
        _deleteSourceOnDispose = deleteSourceOnDispose;
        Title = displayTitle ?? Path.GetFileName(FilePath);
        Kind = ArchiveService.DetectKind(FilePath);
        _tempPreviewDir = Path.Combine(Path.GetTempPath(), $"folio_arc_{Guid.NewGuid():N}");
        SessionId = Guid.NewGuid().ToString("N");
        CommandHistory = new CommandHistory();
        Reload();
    }

    public string SessionId { get; }
    public string ModuleId => ArchiveDocumentModule.Id;
    public string FilePath { get; }
    string? IDocumentSession.FilePath => _deleteSourceOnDispose ? null : FilePath;
    public string Title { get; }
    public ArchiveKind Kind { get; }
    public bool IsPasswordProtectedZip => Kind == ArchiveKind.Zip && EncryptedZipCodec.IsEncryptedZip(FilePath);
    public string? ZipPassword { get; set; }
    public bool CanModify => Kind == ArchiveKind.Zip && !IsPasswordProtectedZip;
    public bool IsDirty => false;
    public bool CanSave => false;
    public bool CanPrint => false;
    public ICommandHistory CommandHistory { get; }
    public IReadOnlyList<ArchiveEntryInfo> Entries => _entries;
    public ArchiveStats Stats { get; private set; } = new(0, 0, 0, 0, 0);

    public event EventHandler? StateChanged;
    public event EventHandler? EntriesChanged;
    public event EventHandler<string>? EntryAutoRepacked;

    public void Reload()
    {
        _entries = ArchiveService.ListEntries(FilePath);
        Stats = ArchiveService.ComputeStats(FilePath, _entries);
        EntriesChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<int> ExtractAllAsync(string destinationFolder, ExtractConflictPolicy policy = ExtractConflictPolicy.Overwrite, CancellationToken ct = default)
        => Task.Run(() => ArchiveService.ExtractAll(FilePath, destinationFolder, policy, ZipPassword), ct);

    public Task ExtractEntryAsync(ArchiveEntryInfo entry, string destinationFile, CancellationToken ct = default)
        => Task.Run(() => ArchiveService.ExtractEntryToFile(FilePath, entry.FullName, destinationFile, ZipPassword), ct);

    public Task<int> ExtractEntriesAsync(IReadOnlyList<ArchiveEntryInfo> entries, string destinationFolder, ExtractConflictPolicy policy = ExtractConflictPolicy.Overwrite, CancellationToken ct = default)
        => Task.Run(() => ArchiveService.ExtractEntries(FilePath, entries, destinationFolder, policy, ZipPassword), ct);

    public Task<IReadOnlyList<ArchiveContentMatch>> SearchContentAsync(string query, CancellationToken ct = default)
        => Task.Run(() => ArchiveService.SearchTextInArchive(FilePath, query, password: ZipPassword), ct);

    public Task<string> ExtractEntryForPreviewAsync(ArchiveEntryInfo entry, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var safeName = Path.GetFileName(entry.Name);
            var subDir = Path.Combine(_tempPreviewDir, Guid.NewGuid().ToString("N")[..8]);
            var dest = Path.Combine(subDir, safeName);
            ArchiveService.ExtractEntryToFile(FilePath, entry.FullName, dest, ZipPassword);
            if (CanModify)
                WatchForAutoRepack(subDir, safeName, entry.FullName);
            return dest;
        }, ct);
    }

    private void WatchForAutoRepack(string dir, string fileName, string entryFullName)
    {
        try
        {
            var watcher = new FileSystemWatcher(dir, fileName)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };
            var lastRepackUtc = DateTime.MinValue;
            void OnChanged(object sender, FileSystemEventArgs e)
            {
                var now = DateTime.UtcNow;
                if ((now - lastRepackUtc).TotalMilliseconds < 350) return;
                lastRepackUtc = now;
                var fullExtracted = Path.Combine(dir, fileName);
                _ = Task.Run(async () =>
                {
                    await Task.Delay(180);
                    if (!File.Exists(fullExtracted)) return;
                    lock (_repackLock)
                    {
                        try
                        {
                            ArchiveService.ReplaceEntryInZip(FilePath, entryFullName, fullExtracted);
                        }
                        catch { return; }
                    }
                    Reload();
                    EntryAutoRepacked?.Invoke(this, entryFullName);
                });
            }
            watcher.Changed += OnChanged;
            watcher.Created += OnChanged;
            watcher.Renamed += (s, e) => OnChanged(s, e);
            lock (_repackLock) _repackWatchers.Add(watcher);
        }
        catch { /* best-effort watcher */ }
    }

    public async Task AddFileAsync(string sourceFilePath, string folderPrefix, CompressionLevel level = CompressionLevel.Optimal, CancellationToken ct = default)
    {
        if (!CanModify) throw new InvalidOperationException("Only .zip archives support adding files.");
        await Task.Run(() => ArchiveService.AddFileToZip(FilePath, sourceFilePath, folderPrefix, level), ct);
        Reload();
    }

    public async Task AddFolderAsync(string sourceFolderPath, string folderPrefix, CompressionLevel level = CompressionLevel.Optimal, CancellationToken ct = default)
    {
        if (!CanModify) throw new InvalidOperationException("Only .zip archives support adding folders.");
        await Task.Run(() => ArchiveService.AddFolderToZip(FilePath, sourceFolderPath, folderPrefix, level), ct);
        Reload();
    }

    public async Task<int> DeleteDuplicateEntriesAsync(CancellationToken ct = default)
    {
        if (!CanModify) throw new InvalidOperationException("Only .zip archives support deleting duplicates.");
        var groups = await Task.Run(() => ArchiveVaultCrypto.FindDuplicateEntries(FilePath), ct);
        var toDelete = groups.SelectMany(g => g.EntryPaths.Skip(1)).Select(p => (p, false)).ToList();
        if (toDelete.Count == 0) return 0;
        await Task.Run(() => ArchiveService.DeleteEntriesFromZip(FilePath, toDelete), ct);
        Reload();
        return toDelete.Count;
    }

    public async Task CreateFolderAsync(string parentPrefix, string folderName, CancellationToken ct = default)
    {
        if (!CanModify) throw new InvalidOperationException("Only .zip archives support creating folders.");
        await Task.Run(() => ArchiveService.CreateFolderInZip(FilePath, parentPrefix, folderName), ct);
        Reload();
    }

    public async Task RenameEntryAsync(ArchiveEntryInfo entry, string newName, CancellationToken ct = default)
    {
        if (!CanModify) throw new InvalidOperationException("Only .zip archives support renaming entries.");
        await Task.Run(() => ArchiveService.RenameEntryInZip(FilePath, entry.FullName, newName, entry.IsDirectory), ct);
        Reload();
    }

    public async Task DeleteEntryAsync(ArchiveEntryInfo entry, CancellationToken ct = default)
    {
        if (!CanModify) throw new InvalidOperationException("Only .zip archives support deleting entries.");
        await Task.Run(() => ArchiveService.DeleteEntryFromZip(FilePath, entry.FullName, entry.IsDirectory), ct);
        Reload();
    }

    public async Task DeleteEntriesAsync(IReadOnlyList<ArchiveEntryInfo> entries, CancellationToken ct = default)
    {
        if (!CanModify) throw new InvalidOperationException("Only .zip archives support deleting entries.");
        var pairs = entries.Select(e => (e.FullName, e.IsDirectory)).ToList();
        await Task.Run(() => ArchiveService.DeleteEntriesFromZip(FilePath, pairs), ct);
        Reload();
    }

    public Task<ArchiveEntryChecksum> ComputeChecksumAsync(ArchiveEntryInfo entry, CancellationToken ct = default)
        => Task.Run(() => ArchiveService.ComputeEntryChecksum(FilePath, entry.FullName, ZipPassword), ct);

    public Task ConvertFormatAsync(string destinationPath, CompressionLevel level = CompressionLevel.Optimal, CancellationToken ct = default)
        => Task.Run(() => ArchiveService.ConvertArchiveFormat(FilePath, destinationPath, level, ZipPassword), ct);

    public Task<ArchiveVerifyResult> VerifyIntegrityAsync(CancellationToken ct = default)
        => Task.Run(() => ArchiveService.VerifyIntegrity(FilePath, ZipPassword, ct), ct);

    public Task<byte[]> ReadEntryPreviewAsync(ArchiveEntryInfo entry, int maxBytes = 65536, CancellationToken ct = default)
        => Task.Run(() => ArchiveService.ReadEntryPreviewBytes(FilePath, entry.FullName, maxBytes, ZipPassword), ct);

    public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public ValueTask DisposeAsync()
    {
        lock (_repackLock)
        {
            foreach (var w in _repackWatchers)
            {
                try { w.EnableRaisingEvents = false; w.Dispose(); } catch { /* ignore */ }
            }
            _repackWatchers.Clear();
        }
        if (Directory.Exists(_tempPreviewDir))
        {
            try { Directory.Delete(_tempPreviewDir, recursive: true); } catch { /* ignore */ }
        }
        if (_deleteSourceOnDispose && File.Exists(FilePath))
        {
            try { File.Delete(FilePath); } catch { /* ignore */ }
        }
        return ValueTask.CompletedTask;
    }
}

public sealed class ArchiveDocumentModule : IDocumentModule
{
    public const string Id = "folio.archive";
    private static readonly string[] Extensions = [".zip", ".tar", ".tgz", ".gz", ".fvault", ".7z", ".rar", ".zst", ".tzst"];

    public string ModuleId => Id;
    public string DisplayName => "Archive";
    public string Description => "Inspect, extract, and modify .zip, .tar, and .tar.gz archives with Zip-Slip protection and one-click file opening.";
    public IReadOnlyList<string> SupportedExtensions => Extensions;

    public Task<IDocumentSession> OpenAsync(string filePath, CancellationToken cancellationToken = default)
        => Task.Run<IDocumentSession>(() => new ArchiveDocumentSession(filePath), cancellationToken);

    public static ArchiveDocumentSession CreateSample()
    {
        var tempZip = Path.Combine(Path.GetTempPath(), $"folio_sample_bundle_{Guid.NewGuid():N}.zip");
        ArchiveService.CreateSampleZip(tempZip);
        return new ArchiveDocumentSession(tempZip, deleteSourceOnDispose: true, displayTitle: "Folio Release Bundle.zip");
    }
}
