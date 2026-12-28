using System.Text.Json;
using Folio.Core.Abstractions;

namespace Folio.Core.Services;

public sealed class JsonUserSettingsService : IUserSettingsService
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    private readonly object _gate = new();
    private UserSettings? _cached;

    public JsonUserSettingsService(string? baseDirectory = null)
    {
        var root = baseDirectory;
        if (string.IsNullOrWhiteSpace(root))
        {
            var appData = OperatingSystem.IsWindows()
                ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
                : Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(appData))
                appData = Path.GetTempPath();
            root = Path.Combine(appData, "Folio");
        }

        SettingsPath = Path.Combine(root, "settings.json");
        TemplatesDirectory = Path.Combine(root, "templates");
        RecoveryDirectory = Path.Combine(root, "recovery");
    }

    public string SettingsPath { get; }
    public string TemplatesDirectory { get; }
    public string RecoveryDirectory { get; }

    public UserSettings Load()
    {
        lock (_gate)
        {
            if (_cached is not null)
                return _cached;

            try
            {
                if (File.Exists(SettingsPath))
                {
                    var json = File.ReadAllText(SettingsPath);
                    var parsed = JsonSerializer.Deserialize<UserSettings>(json, SerializerOptions);
                    if (parsed is not null)
                    {
                        _cached = Normalize(parsed);
                        return _cached;
                    }
                }
            }
            catch
            {
                // Fall back to defaults on corrupt settings file.
            }

            _cached = Normalize(new UserSettings());
            return _cached;
        }
    }

    public void Save(UserSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = Normalize(settings);

        lock (_gate)
        {
            _cached = normalized;
            try
            {
                var dir = Path.GetDirectoryName(SettingsPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                File.WriteAllText(SettingsPath, JsonSerializer.Serialize(normalized, SerializerOptions));
            }
            catch
            {
                // Non-critical persistence error.
            }
        }
    }

    public UserSettings Update(Func<UserSettings, UserSettings> updater)
    {
        ArgumentNullException.ThrowIfNull(updater);
        lock (_gate)
        {
            var current = Load();
            var updated = Normalize(updater(current));
            Save(updated);
            return updated;
        }
    }

    public IReadOnlyList<UserTemplateEntry> GetUserTemplates()
    {
        try
        {
            if (!Directory.Exists(TemplatesDirectory))
                return [];

            return Directory.EnumerateFiles(TemplatesDirectory)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Select(path => new UserTemplateEntry(
                    path,
                    Path.GetFileNameWithoutExtension(path),
                    Path.GetExtension(path)))
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    public string SaveAsTemplate(string sourceFilePath, string? templateName = null)
    {
        if (string.IsNullOrWhiteSpace(sourceFilePath) || !File.Exists(sourceFilePath))
            throw new FileNotFoundException("Source file does not exist.", sourceFilePath);

        Directory.CreateDirectory(TemplatesDirectory);
        var ext = Path.GetExtension(sourceFilePath);
        var rawName = string.IsNullOrWhiteSpace(templateName)
            ? Path.GetFileNameWithoutExtension(sourceFilePath)
            : Path.GetFileNameWithoutExtension(templateName.Trim());

        var invalid = Path.GetInvalidFileNameChars();
        var cleanName = new string(rawName.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(cleanName))
            cleanName = "Template";

        var destPath = Path.Combine(TemplatesDirectory, cleanName + ext);
        File.Copy(sourceFilePath, destPath, overwrite: true);
        return destPath;
    }

    public void DeleteTemplate(string templatePath)
    {
        if (string.IsNullOrWhiteSpace(templatePath))
            return;

        try
        {
            var full = Path.GetFullPath(templatePath);
            var templatesRoot = Path.GetFullPath(TemplatesDirectory);
            if (full.StartsWith(templatesRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                File.Delete(full);
        }
        catch
        {
            // ignore
        }
    }

    public void WriteRecoveryManifest(IReadOnlyList<string> openFiles)
    {
        try
        {
            Directory.CreateDirectory(RecoveryDirectory);
            var manifestPath = Path.Combine(RecoveryDirectory, "session.json");
            var payload = openFiles.Where(p => !string.IsNullOrWhiteSpace(p) && File.Exists(p)).Distinct().ToList();
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(payload, SerializerOptions));
        }
        catch
        {
            // ignore
        }
    }

    public IReadOnlyList<string> ReadRecoveryManifest()
    {
        try
        {
            var manifestPath = Path.Combine(RecoveryDirectory, "session.json");
            if (!File.Exists(manifestPath))
                return [];

            var json = File.ReadAllText(manifestPath);
            var list = JsonSerializer.Deserialize<List<string>>(json, SerializerOptions);
            return list?.Where(File.Exists).ToList() ?? [];
        }
        catch
        {
            return [];
        }
    }

    public void WriteRecoverySnapshots(IReadOnlyList<RecoverySnapshotEntry> snapshots)
    {
        try
        {
            Directory.CreateDirectory(RecoveryDirectory);
            var snapManifestPath = Path.Combine(RecoveryDirectory, "snapshots.json");
            var valid = snapshots
                .Where(s => !string.IsNullOrWhiteSpace(s.SnapshotPath) && File.Exists(s.SnapshotPath))
                .ToList();
            File.WriteAllText(snapManifestPath, JsonSerializer.Serialize(valid, SerializerOptions));
        }
        catch
        {
            // ignore
        }
    }

    public IReadOnlyList<RecoverySnapshotEntry> ReadRecoverySnapshots()
    {
        try
        {
            var snapManifestPath = Path.Combine(RecoveryDirectory, "snapshots.json");
            if (!File.Exists(snapManifestPath))
                return [];

            var json = File.ReadAllText(snapManifestPath);
            var list = JsonSerializer.Deserialize<List<RecoverySnapshotEntry>>(json, SerializerOptions);
            return list?.Where(s => !string.IsNullOrWhiteSpace(s.SnapshotPath) && File.Exists(s.SnapshotPath)).ToList() ?? [];
        }
        catch
        {
            return [];
        }
    }

    public void ClearRecoveryManifest()
    {
        try
        {
            var manifestPath = Path.Combine(RecoveryDirectory, "session.json");
            if (File.Exists(manifestPath))
                File.Delete(manifestPath);

            var snapManifestPath = Path.Combine(RecoveryDirectory, "snapshots.json");
            if (File.Exists(snapManifestPath))
                File.Delete(snapManifestPath);

            var snapshotsDir = Path.Combine(RecoveryDirectory, "snapshots");
            if (Directory.Exists(snapshotsDir))
                Directory.Delete(snapshotsDir, recursive: true);
        }
        catch
        {
            // ignore
        }
    }

    private static UserSettings Normalize(UserSettings s)
    {
        var interval = Math.Clamp(s.AutosaveIntervalSeconds, 15, 600);
        var maxRecent = Math.Clamp(s.MaxRecentFiles, 5, 50);
        return s with
        {
            AutosaveIntervalSeconds = interval,
            MaxRecentFiles = maxRecent,
            OpenFilePaths = s.OpenFilePaths ?? [],
            RecentCommandIds = s.RecentCommandIds ?? []
        };
    }
}
