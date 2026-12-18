using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Folio.Archive.Core.Models;

namespace Folio.Archive.Core.Services;

/// <summary>
/// Zero-dependency archive inspector & mutator supporting .zip, .tar, .tgz, and .tar.gz.
/// Enforces Zip-Slip path traversal validation on all extractions.
/// </summary>
public static class ArchiveService
{
    public static ArchiveKind DetectKind(string filePath)
    {
        var lower = filePath.ToLowerInvariant();
        if (lower.EndsWith(".tar.gz", StringComparison.Ordinal) || lower.EndsWith(".tgz", StringComparison.Ordinal))
            return ArchiveKind.TarGz;
        if (lower.EndsWith(".tar", StringComparison.Ordinal))
            return ArchiveKind.Tar;
        if (lower.EndsWith(".gz", StringComparison.Ordinal))
            throw new NotSupportedException("Plain .gz streams are not multi-file archives; open a .tar.gz or .tgz archive instead.");
        return ArchiveKind.Zip;
    }

    public static IReadOnlyList<ArchiveEntryInfo> ListEntries(string archivePath)
    {
        var kind = DetectKind(archivePath);
        var entries = new Dictionary<string, ArchiveEntryInfo>(StringComparer.OrdinalIgnoreCase);

        void EnsureParentFolders(string normalizedPath)
        {
            var slash = normalizedPath.LastIndexOf('/');
            while (slash > 0)
            {
                var folder = normalizedPath[..(slash + 1)];
                if (!entries.ContainsKey(folder))
                {
                    var trimmed = folder.TrimEnd('/');
                    var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
                    entries[folder] = new ArchiveEntryInfo(folder, name, true, 0, 0, default);
                }
                slash = normalizedPath.LastIndexOf('/', slash - 1);
            }
        }

        if (kind == ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var e in zip.Entries)
            {
                var norm = e.FullName.Replace('\\', '/');
                var isDir = norm.EndsWith('/');
                if (isDir)
                {
                    var trimmed = norm.TrimEnd('/');
                    if (string.IsNullOrEmpty(trimmed)) continue;
                    var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
                    entries[norm] = new ArchiveEntryInfo(norm, name, true, 0, 0, e.LastWriteTime);
                    EnsureParentFolders(trimmed);
                }
                else
                {
                    var name = norm[(norm.LastIndexOf('/') + 1)..];
                    entries[norm] = new ArchiveEntryInfo(norm, name, false, e.Length, e.CompressedLength, e.LastWriteTime);
                    EnsureParentFolders(norm);
                }
            }
        }
        else
        {
            using var fs = File.OpenRead(archivePath);
            using Stream stream = kind == ArchiveKind.TarGz ? new GZipStream(fs, CompressionMode.Decompress) : fs;
            using var reader = new TarReader(stream);
            while (reader.GetNextEntry() is { } entry)
            {
                var norm = entry.Name.Replace('\\', '/').TrimStart('/');
                if (string.IsNullOrEmpty(norm)) continue;
                var isDir = entry.EntryType == TarEntryType.Directory || norm.EndsWith('/');
                if (isDir)
                {
                    if (!norm.EndsWith('/')) norm += "/";
                    var trimmed = norm.TrimEnd('/');
                    var name = trimmed[(trimmed.LastIndexOf('/') + 1)..];
                    entries[norm] = new ArchiveEntryInfo(norm, name, true, 0, 0, entry.ModificationTime);
                    EnsureParentFolders(trimmed);
                }
                else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                {
                    var name = norm[(norm.LastIndexOf('/') + 1)..];
                    entries[norm] = new ArchiveEntryInfo(norm, name, false, entry.Length, entry.Length, entry.ModificationTime);
                    EnsureParentFolders(norm);
                }
            }
        }

        return entries.Values
            .OrderByDescending(e => e.IsDirectory)
            .ThenBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static ArchiveStats ComputeStats(string archivePath, IReadOnlyList<ArchiveEntryInfo> entries)
    {
        var files = entries.Where(e => !e.IsDirectory).ToList();
        var folders = entries.Count(e => e.IsDirectory);
        var totalSize = files.Sum(e => e.SizeBytes);
        var fileLen = File.Exists(archivePath) ? new FileInfo(archivePath).Length : 0;
        var totalComp = DetectKind(archivePath) == ArchiveKind.Zip ? files.Sum(e => e.CompressedBytes) : fileLen;
        var saved = totalSize > 0 ? Math.Clamp((1.0 - totalComp / (double)totalSize) * 100.0, 0, 99.9) : 0;
        return new ArchiveStats(files.Count, folders, totalSize, totalComp, saved);
    }

    public static int ExtractAll(string archivePath, string destinationFolder)
    {
        var fullRoot = Path.GetFullPath(destinationFolder);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar)) fullRoot += Path.DirectorySeparatorChar;
        Directory.CreateDirectory(fullRoot);

        var count = 0;
        var kind = DetectKind(archivePath);

        if (kind == ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var e in zip.Entries)
            {
                var target = ResolveSafePath(fullRoot, e.FullName);
                if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\'))
                {
                    Directory.CreateDirectory(target);
                }
                else
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    e.ExtractToFile(target, overwrite: true);
                    count++;
                }
            }
        }
        else
        {
            using var fs = File.OpenRead(archivePath);
            using Stream stream = kind == ArchiveKind.TarGz ? new GZipStream(fs, CompressionMode.Decompress) : fs;
            using var reader = new TarReader(stream);
            while (reader.GetNextEntry() is { } entry)
            {
                var norm = entry.Name.TrimStart('/', '\\');
                if (string.IsNullOrEmpty(norm)) continue;
                var target = ResolveSafePath(fullRoot, norm);
                if (entry.EntryType == TarEntryType.Directory || norm.EndsWith('/'))
                {
                    Directory.CreateDirectory(target);
                }
                else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && entry.DataStream is not null)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var outFs = File.Create(target);
                    entry.DataStream.CopyTo(outFs);
                    count++;
                }
            }
        }

        return count;
    }

    public static void ExtractEntryToFile(string archivePath, string entryFullName, string destinationFile)
    {
        var targetNorm = entryFullName.Replace('\\', '/');
        var fullDest = Path.GetFullPath(destinationFile);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest)!);
        var kind = DetectKind(archivePath);

        if (kind == ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            var match = zip.Entries.FirstOrDefault(e => string.Equals(e.FullName.Replace('\\', '/'), targetNorm, StringComparison.OrdinalIgnoreCase))
                ?? throw new FileNotFoundException($"Entry '{entryFullName}' not found in archive.");
            match.ExtractToFile(fullDest, overwrite: true);
        }
        else
        {
            using var fs = File.OpenRead(archivePath);
            using Stream stream = kind == ArchiveKind.TarGz ? new GZipStream(fs, CompressionMode.Decompress) : fs;
            using var reader = new TarReader(stream);
            while (reader.GetNextEntry() is { } entry)
            {
                var norm = entry.Name.Replace('\\', '/').TrimStart('/');
                if (string.Equals(norm, targetNorm, StringComparison.OrdinalIgnoreCase) && entry.DataStream is not null)
                {
                    using var outFs = File.Create(fullDest);
                    entry.DataStream.CopyTo(outFs);
                    return;
                }
            }
            throw new FileNotFoundException($"Entry '{entryFullName}' not found in archive.");
        }
    }

    public static void AddFileToZip(string zipPath, string sourceFilePath, string targetFolderPrefix)
    {
        var fullZip = Path.GetFullPath(zipPath);
        var dir = Path.GetDirectoryName(fullZip) ?? ".";
        var tempZip = Path.Combine(dir, $".{Path.GetFileName(fullZip)}.{Guid.NewGuid():N}.folio.tmp");
        try
        {
            File.Copy(fullZip, tempZip, overwrite: true);
            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Update))
            {
                var prefix = string.IsNullOrEmpty(targetFolderPrefix) ? string.Empty : targetFolderPrefix.Trim('/') + "/";
                var entryName = prefix + Path.GetFileName(sourceFilePath);
                zip.GetEntry(entryName)?.Delete();
                zip.CreateEntryFromFile(sourceFilePath, entryName, CompressionLevel.Optimal);
            }
            File.Move(tempZip, fullZip, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempZip)) { try { File.Delete(tempZip); } catch { /* ignore */ } }
            throw;
        }
    }

    public static void DeleteEntryFromZip(string zipPath, string entryFullName, bool isDirectory)
    {
        var fullZip = Path.GetFullPath(zipPath);
        var dir = Path.GetDirectoryName(fullZip) ?? ".";
        var tempZip = Path.Combine(dir, $".{Path.GetFileName(fullZip)}.{Guid.NewGuid():N}.folio.tmp");
        var normTarget = entryFullName.Replace('\\', '/');
        if (isDirectory && !normTarget.EndsWith('/')) normTarget += "/";

        try
        {
            using (var src = ZipFile.OpenRead(fullZip))
            using (var dst = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                foreach (var e in src.Entries)
                {
                    var norm = e.FullName.Replace('\\', '/');
                    var skip = isDirectory
                        ? norm.StartsWith(normTarget, StringComparison.OrdinalIgnoreCase)
                        : string.Equals(norm, normTarget, StringComparison.OrdinalIgnoreCase);
                    if (skip) continue;

                    var copy = dst.CreateEntry(e.FullName, CompressionLevel.Optimal);
                    copy.LastWriteTime = e.LastWriteTime;
                    if (!norm.EndsWith('/'))
                    {
                        using var s = e.Open();
                        using var d = copy.Open();
                        s.CopyTo(d);
                    }
                }
            }
            File.Move(tempZip, fullZip, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempZip)) { try { File.Delete(tempZip); } catch { /* ignore */ } }
            throw;
        }
    }

    public static string CreateSampleZip(string destinationPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destinationPath)!);
        if (File.Exists(destinationPath)) File.Delete(destinationPath);
        using var zip = ZipFile.Open(destinationPath, ZipArchiveMode.Create);

        void WriteText(string name, string content)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
            sw.Write(content);
        }

        WriteText("README.md", "# Folio Release Bundle\n\nDouble-click any file inside **Folio Archive** to open it directly in the matching Folio tab!\n\n- `docs/release-notes.md` — Markdown\n- `data/benchmarks.csv` — Folio Sheets\n- `config/appsettings.json` — JSON config\n");
        WriteText("docs/release-notes.md", "# Folio v4.0 Release Notes\n\n## Highlights\n\n- **Folio Archive** — `.zip`, `.tar`, `.tar.gz` browser with Zip-Slip protection.\n- **Folio Diff** — Myers diff algorithm with side-by-side & unified views.\n- **Folio Slides** — `.pptx` studio with `F5` fullscreen presenter.\n");
        WriteText("docs/license-summary.txt", "Folio Document Suite — MIT License\nAll dependencies are strictly MIT, Apache 2.0, or BSD licensed.\n");
        WriteText("data/benchmarks.csv", "Operation,AvgMs,MemoryMB\nPDF Render (150 DPI),14.2,28.4\nSheet DAG Recalc (1000 cells),1.8,4.1\nMyers Diff (2000 lines),3.6,6.2\nSkiaSharp Color Matrix (4K),11.5,32.0\n");
        WriteText("config/appsettings.json", "{\n  \"suite\": \"Folio\",\n  \"version\": \"4.0.0\",\n  \"theme\": \"Dark\",\n  \"pdfCacheMb\": 192\n}\n");
        return destinationPath;
    }

    private static string ResolveSafePath(string fullRootWithSep, string entryName)
    {
        var relative = entryName.Replace('\\', '/').TrimStart('/');
        var combined = Path.GetFullPath(Path.Combine(fullRootWithSep, relative));
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!combined.StartsWith(fullRootWithSep, comparison) &&
            !string.Equals(combined + Path.DirectorySeparatorChar, fullRootWithSep, comparison))
        {
            throw new InvalidDataException($"Blocked unsafe archive path (Zip-Slip): {entryName}");
        }
        return combined;
    }
}
