using System.Text.Json;
using Folio.Core.Abstractions;

namespace Folio.Core.Services;

public sealed class JsonRecentFilesService : IRecentFilesService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true
    };

    private readonly string _storagePath;
    private readonly int _maxEntries;
    private readonly object _gate = new();
    private List<RecentFileEntry> _entries;

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public JsonRecentFilesService(string? storagePath = null, int maxEntries = 10)
    {
        _maxEntries = maxEntries;
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
            appData = Path.GetTempPath();
        _storagePath = storagePath ?? Path.Combine(appData, "Folio", "recent.json");

        _entries = Load();
    }

    public IReadOnlyList<RecentFileEntry> GetRecentFiles()
    {
        lock (_gate)
        {
            return _entries.ToList();
        }
    }

    public void RecordOpened(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        var fullPath = Path.GetFullPath(filePath);
        lock (_gate)
        {
            _entries.RemoveAll(e => string.Equals(e.FilePath, fullPath, PathComparison));
            _entries.Insert(0, new RecentFileEntry(fullPath, Path.GetFileName(fullPath), DateTimeOffset.UtcNow));

            if (_entries.Count > _maxEntries)
                _entries.RemoveRange(_maxEntries, _entries.Count - _maxEntries);

            Save();
        }
    }

    public void Remove(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return;

        var fullPath = Path.GetFullPath(filePath);
        lock (_gate)
        {
            if (_entries.RemoveAll(e => string.Equals(e.FilePath, fullPath, PathComparison)) > 0)
                Save();
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            _entries.Clear();
            Save();
        }
    }

    private List<RecentFileEntry> Load()
    {
        try
        {
            if (!File.Exists(_storagePath))
                return [];

            var json = File.ReadAllText(_storagePath);
            return JsonSerializer.Deserialize<List<RecentFileEntry>>(json, SerializerOptions) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private void Save()
    {
        try
        {
            var dir = Path.GetDirectoryName(_storagePath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            File.WriteAllText(_storagePath, JsonSerializer.Serialize(_entries, SerializerOptions));
        }
        catch
        {
            // Non-critical persistence error; do not crash the user's open workflow.
        }
    }
}
