using Folio.Archive.Core.Models;
using Folio.Core.Abstractions;
using Folio.Core.Services;

namespace Folio.Archive.Core.Services;

public sealed class ArchiveDocumentSession : IDocumentSession
{
    private readonly bool _deleteSourceOnDispose;
    private readonly string _tempPreviewDir;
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
    public bool CanModify => Kind == ArchiveKind.Zip;
    public bool IsDirty => false;
    public bool CanSave => false;
    public bool CanPrint => false;
    public ICommandHistory CommandHistory { get; }
    public IReadOnlyList<ArchiveEntryInfo> Entries => _entries;
    public ArchiveStats Stats { get; private set; } = new(0, 0, 0, 0, 0);

    public event EventHandler? StateChanged;
    public event EventHandler? EntriesChanged;

    public void Reload()
    {
        _entries = ArchiveService.ListEntries(FilePath);
        Stats = ArchiveService.ComputeStats(FilePath, _entries);
        EntriesChanged?.Invoke(this, EventArgs.Empty);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    public Task<int> ExtractAllAsync(string destinationFolder, CancellationToken ct = default)
        => Task.Run(() => ArchiveService.ExtractAll(FilePath, destinationFolder), ct);

    public Task ExtractEntryAsync(ArchiveEntryInfo entry, string destinationFile, CancellationToken ct = default)
        => Task.Run(() => ArchiveService.ExtractEntryToFile(FilePath, entry.FullName, destinationFile), ct);

    public Task<string> ExtractEntryForPreviewAsync(ArchiveEntryInfo entry, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var safeName = Path.GetFileName(entry.Name);
            var subDir = Path.Combine(_tempPreviewDir, Guid.NewGuid().ToString("N")[..8]);
            var dest = Path.Combine(subDir, safeName);
            ArchiveService.ExtractEntryToFile(FilePath, entry.FullName, dest);
            return dest;
        }, ct);
    }

    public async Task AddFileAsync(string sourceFilePath, string folderPrefix, CancellationToken ct = default)
    {
        if (!CanModify) throw new InvalidOperationException("Only .zip archives support adding files.");
        await Task.Run(() => ArchiveService.AddFileToZip(FilePath, sourceFilePath, folderPrefix), ct);
        Reload();
    }

    public async Task DeleteEntryAsync(ArchiveEntryInfo entry, CancellationToken ct = default)
    {
        if (!CanModify) throw new InvalidOperationException("Only .zip archives support deleting entries.");
        await Task.Run(() => ArchiveService.DeleteEntryFromZip(FilePath, entry.FullName, entry.IsDirectory), ct);
        Reload();
    }

    public Task<ArchiveVerifyResult> VerifyIntegrityAsync(CancellationToken ct = default)
        => Task.Run(() => ArchiveService.VerifyIntegrity(FilePath, ct), ct);

    public Task<byte[]> ReadEntryPreviewAsync(ArchiveEntryInfo entry, int maxBytes = 65536, CancellationToken ct = default)
        => Task.Run(() => ArchiveService.ReadEntryPreviewBytes(FilePath, entry.FullName, maxBytes), ct);

    public Task SaveAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    public Task SaveAsAsync(string destinationPath, CancellationToken cancellationToken = default) => Task.CompletedTask;

    public ValueTask DisposeAsync()
    {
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
    private static readonly string[] Extensions = [".zip", ".tar", ".tgz", ".gz"];

    public string ModuleId => Id;
    public string DisplayName => "Folio Archive";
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
