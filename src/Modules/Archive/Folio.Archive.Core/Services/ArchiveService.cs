using System.Formats.Tar;
using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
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
        if (lower.EndsWith(".fvault", StringComparison.Ordinal))
            return ArchiveKind.Vault;
        if (lower.EndsWith(".tar.gz", StringComparison.Ordinal) || lower.EndsWith(".tgz", StringComparison.Ordinal))
            return ArchiveKind.TarGz;
        if (lower.EndsWith(".tar.zst", StringComparison.Ordinal) || lower.EndsWith(".tzst", StringComparison.Ordinal))
            return ArchiveKind.TarZstd;
        if (lower.EndsWith(".tar", StringComparison.Ordinal))
            return ArchiveKind.Tar;
        if (lower.EndsWith(".gz", StringComparison.Ordinal))
            return ArchiveKind.Gzip;
        if (lower.EndsWith(".zst", StringComparison.Ordinal))
            return ArchiveKind.Zstd;
        if (lower.EndsWith(".7z", StringComparison.Ordinal))
            return ArchiveKind.SevenZip;
        if (lower.EndsWith(".rar", StringComparison.Ordinal))
            return ArchiveKind.Rar;
        return ArchiveKind.Zip;
    }

    private static string GetGzipInnerName(string gzPath)
    {
        var name = Path.GetFileName(gzPath);
        return name.EndsWith(".gz", StringComparison.OrdinalIgnoreCase) && name.Length > 3
            ? name[..^3]
            : name + ".bin";
    }

    private static string NormalizeArchivePath(string raw)
    {
        var norm = raw.Replace('\\', '/');
        while (norm.StartsWith("./", StringComparison.Ordinal))
            norm = norm[2..];
        norm = norm.TrimStart('/');
        return norm;
    }

    public static IReadOnlyList<ArchiveEntryInfo> ListEntries(string archivePath)
    {
        var kind = DetectKind(archivePath);
        var entries = new Dictionary<string, ArchiveEntryInfo>(StringComparer.Ordinal);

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

        if (kind == ArchiveKind.Vault)
            return [];

        if (kind == ArchiveKind.SevenZip)
            return ExtendedArchiveFormats.List7zEntries(archivePath);

        if (kind == ArchiveKind.Rar)
            return ExtendedArchiveFormats.ListRarEntries(archivePath);

        if (kind is ArchiveKind.Zstd or ArchiveKind.TarZstd)
            return ExtendedArchiveFormats.ListZstdEntries(archivePath, kind == ArchiveKind.TarZstd);

        if (kind == ArchiveKind.Gzip)
        {
            var inner = GetGzipInnerName(archivePath);
            var fi = new FileInfo(archivePath);
            long uncompressed = 0;
            using (var fs = File.OpenRead(archivePath))
            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
            {
                var buf = new byte[16384];
                int n;
                while ((n = gz.Read(buf, 0, buf.Length)) > 0) uncompressed += n;
            }
            return [new ArchiveEntryInfo(inner, inner, false, uncompressed, fi.Length, fi.LastWriteTimeUtc)];
        }

        if (kind == ArchiveKind.Zip && EncryptedZipCodec.IsEncryptedZip(archivePath))
            return EncryptedZipCodec.ListEntries(archivePath);

        if (kind == ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var e in zip.Entries)
            {
                var norm = NormalizeArchivePath(e.FullName);
                if (string.IsNullOrEmpty(norm) || norm == ".") continue;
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
                var norm = NormalizeArchivePath(entry.Name);
                if (string.IsNullOrEmpty(norm) || norm == ".") continue;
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

    public static int ExtractAll(string archivePath, string destinationFolder, ExtractConflictPolicy policy = ExtractConflictPolicy.Overwrite, string? password = null)
    {
        var effectiveDest = policy == ExtractConflictPolicy.AutoSubfolder
            ? Path.Combine(Path.GetFullPath(destinationFolder), Path.GetFileNameWithoutExtension(archivePath))
            : Path.GetFullPath(destinationFolder);
        var fullRoot = Path.GetFullPath(effectiveDest);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar)) fullRoot += Path.DirectorySeparatorChar;
        Directory.CreateDirectory(fullRoot);

        var count = 0;
        var kind = DetectKind(archivePath);
        var overwrite = policy != ExtractConflictPolicy.Skip;

        if (kind == ArchiveKind.Vault)
            throw new InvalidOperationException("Encrypted .fvault archives must be decrypted with your passphrase before extraction.");

        if (kind == ArchiveKind.Zip && EncryptedZipCodec.IsEncryptedZip(archivePath))
            return EncryptedZipCodec.ExtractAll(archivePath, destinationFolder, password ?? string.Empty, policy);

        if (kind is ArchiveKind.SevenZip or ArchiveKind.Rar or ArchiveKind.Zstd or ArchiveKind.TarZstd)
        {
            ExtendedArchiveFormats.ForEachEntry(archivePath, kind, (norm, isDir, readBytes) =>
            {
                var target = ResolveSafePath(fullRoot, norm, isDirectory: isDir);
                if (isDir) { Directory.CreateDirectory(target); return; }
                if (!overwrite && File.Exists(target)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, readBytes());
                count++;
            });
            return count;
        }

        if (kind == ArchiveKind.Gzip)
        {
            var inner = GetGzipInnerName(archivePath);
            var target = ResolveSafePath(fullRoot, inner, isDirectory: false);
            if (!overwrite && File.Exists(target)) return 0;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var fs = File.OpenRead(archivePath);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var outFs = File.Create(target);
            gz.CopyTo(outFs);
            return 1;
        }

        if (kind == ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var e in zip.Entries)
            {
                var norm = NormalizeArchivePath(e.FullName);
                if (string.IsNullOrEmpty(norm) || norm == ".") continue;
                var isDir = norm.EndsWith('/');
                var target = ResolveSafePath(fullRoot, norm, isDirectory: isDir);
                if (isDir)
                {
                    Directory.CreateDirectory(target);
                }
                else
                {
                    if (!overwrite && File.Exists(target)) continue;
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
                var norm = NormalizeArchivePath(entry.Name);
                if (string.IsNullOrEmpty(norm) || norm == ".") continue;
                var isDir = entry.EntryType == TarEntryType.Directory || norm.EndsWith('/');
                var target = ResolveSafePath(fullRoot, norm, isDirectory: isDir);
                if (isDir)
                {
                    Directory.CreateDirectory(target);
                }
                else if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                {
                    if (!overwrite && File.Exists(target)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    using var outFs = File.Create(target);
                    entry.DataStream?.CopyTo(outFs);
                    count++;
                }
            }
        }

        return count;
    }

    public static void ExtractEntryToFile(string archivePath, string entryFullName, string destinationFile, string? password = null)
    {
        var targetNorm = NormalizeArchivePath(entryFullName);
        var fullDest = Path.GetFullPath(destinationFile);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest)!);
        var kind = DetectKind(archivePath);

        if (kind == ArchiveKind.Zip && EncryptedZipCodec.IsEncryptedZip(archivePath))
        {
            var data = EncryptedZipCodec.ReadEntryBytes(archivePath, targetNorm, password ?? string.Empty);
            File.WriteAllBytes(fullDest, data);
            return;
        }

        if (kind is ArchiveKind.SevenZip or ArchiveKind.Rar or ArchiveKind.Zstd or ArchiveKind.TarZstd)
        {
            var data = kind switch
            {
                ArchiveKind.SevenZip => ExtendedArchiveFormats.Read7zEntryBytes(archivePath, targetNorm),
                ArchiveKind.Rar => ExtendedArchiveFormats.ReadRarEntryBytes(archivePath, targetNorm),
                _ => ExtendedArchiveFormats.ReadZstdEntryBytes(archivePath, kind == ArchiveKind.TarZstd, targetNorm)
            };
            File.WriteAllBytes(fullDest, data);
            return;
        }

        if (kind == ArchiveKind.Gzip)
        {
            using var fs = File.OpenRead(archivePath);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            using var outFs = File.Create(fullDest);
            gz.CopyTo(outFs);
            return;
        }

        if (kind == ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            var match = zip.Entries.FirstOrDefault(e => string.Equals(NormalizeArchivePath(e.FullName), targetNorm, StringComparison.Ordinal))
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
                var norm = NormalizeArchivePath(entry.Name);
                if (string.Equals(norm, targetNorm, StringComparison.Ordinal) &&
                    entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                {
                    using var outFs = File.Create(fullDest);
                    entry.DataStream?.CopyTo(outFs);
                    return;
                }
            }
            throw new FileNotFoundException($"Entry '{entryFullName}' not found in archive.");
        }
    }

    public static void AddFolderToZip(string zipPath, string sourceFolderPath, string targetFolderPrefix, CompressionLevel level = CompressionLevel.Optimal)
    {
        var fullSrc = Path.GetFullPath(sourceFolderPath);
        if (!Directory.Exists(fullSrc))
            throw new DirectoryNotFoundException(fullSrc);

        var fullZip = Path.GetFullPath(zipPath);
        var dir = Path.GetDirectoryName(fullZip) ?? ".";
        var tempZip = Path.Combine(dir, $".{Path.GetFileName(fullZip)}.{Guid.NewGuid():N}.folio.tmp");
        var rootFolderName = Path.GetFileName(fullSrc.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        var basePrefix = string.IsNullOrEmpty(targetFolderPrefix)
            ? rootFolderName + "/"
            : targetFolderPrefix.Trim('/') + "/" + rootFolderName + "/";

        try
        {
            File.Copy(fullZip, tempZip, overwrite: true);
            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Update))
            {
                var files = Directory.EnumerateFiles(fullSrc, "*", SearchOption.AllDirectories).ToList();
                if (files.Count == 0)
                {
                    if (!zip.Entries.Any(e => string.Equals(NormalizeArchivePath(e.FullName), basePrefix, StringComparison.Ordinal)))
                        zip.CreateEntry(basePrefix);
                }
                else
                {
                    foreach (var file in files)
                    {
                        var rel = Path.GetRelativePath(fullSrc, file).Replace('\\', '/');
                        var entryName = basePrefix + rel;
                        foreach (var dup in zip.Entries.Where(e => string.Equals(NormalizeArchivePath(e.FullName), entryName, StringComparison.Ordinal)).ToList())
                            dup.Delete();
                        zip.CreateEntryFromFile(file, entryName, level);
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

    public static void AddFileToZip(string zipPath, string sourceFilePath, string targetFolderPrefix, CompressionLevel level = CompressionLevel.Optimal)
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
                foreach (var dup in zip.Entries.Where(e => string.Equals(NormalizeArchivePath(e.FullName), entryName, StringComparison.Ordinal)).ToList())
                    dup.Delete();
                zip.CreateEntryFromFile(sourceFilePath, entryName, level);
            }
            File.Move(tempZip, fullZip, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempZip)) { try { File.Delete(tempZip); } catch { /* ignore */ } }
            throw;
        }
    }

    public static void ReplaceEntryInZip(string zipPath, string entryFullName, string updatedSourceFilePath, CompressionLevel level = CompressionLevel.Optimal)
    {
        var fullZip = Path.GetFullPath(zipPath);
        var normTarget = NormalizeArchivePath(entryFullName);
        var dir = Path.GetDirectoryName(fullZip) ?? ".";
        var tempZip = Path.Combine(dir, $".{Path.GetFileName(fullZip)}.{Guid.NewGuid():N}.folio.tmp");
        try
        {
            File.Copy(fullZip, tempZip, overwrite: true);
            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Update))
            {
                foreach (var dup in zip.Entries.Where(e => string.Equals(NormalizeArchivePath(e.FullName), normTarget, StringComparison.Ordinal)).ToList())
                    dup.Delete();
                zip.CreateEntryFromFile(updatedSourceFilePath, normTarget, level);
            }
            File.Move(tempZip, fullZip, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempZip)) { try { File.Delete(tempZip); } catch { /* ignore */ } }
            throw;
        }
    }

    public static void CreateFolderInZip(string zipPath, string parentFolderPrefix, string folderName)
    {
        var clean = folderName.Trim().Trim('/', '\\');
        if (string.IsNullOrWhiteSpace(clean) || clean.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("Invalid folder name.", nameof(folderName));

        var fullZip = Path.GetFullPath(zipPath);
        var dir = Path.GetDirectoryName(fullZip) ?? ".";
        var tempZip = Path.Combine(dir, $".{Path.GetFileName(fullZip)}.{Guid.NewGuid():N}.folio.tmp");
        try
        {
            File.Copy(fullZip, tempZip, overwrite: true);
            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Update))
            {
                var prefix = string.IsNullOrEmpty(parentFolderPrefix) ? string.Empty : parentFolderPrefix.Trim('/') + "/";
                var entryName = prefix + clean + "/";
                if (!zip.Entries.Any(e => string.Equals(NormalizeArchivePath(e.FullName), entryName, StringComparison.Ordinal)))
                    zip.CreateEntry(entryName);
            }
            File.Move(tempZip, fullZip, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempZip)) { try { File.Delete(tempZip); } catch { /* ignore */ } }
            throw;
        }
    }

    public static void RenameEntryInZip(string zipPath, string entryFullName, string newName, bool isDirectory)
    {
        var cleanNew = newName.Trim().Trim('/', '\\');
        if (string.IsNullOrWhiteSpace(cleanNew) || cleanNew.Contains('/') || cleanNew.Contains('\\') || cleanNew.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("Invalid new entry name.", nameof(newName));

        var fullZip = Path.GetFullPath(zipPath);
        var dir = Path.GetDirectoryName(fullZip) ?? ".";
        var tempZip = Path.Combine(dir, $".{Path.GetFileName(fullZip)}.{Guid.NewGuid():N}.folio.tmp");
        var normOld = NormalizeArchivePath(entryFullName);
        if (isDirectory && !normOld.EndsWith('/')) normOld += "/";

        var trimmed = normOld.TrimEnd('/');
        var parentSlash = trimmed.LastIndexOf('/');
        var parent = parentSlash < 0 ? string.Empty : trimmed[..(parentSlash + 1)];
        var normNew = parent + cleanNew + (isDirectory ? "/" : string.Empty);

        try
        {
            using (var src = ZipFile.OpenRead(fullZip))
            using (var dst = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                foreach (var e in src.Entries)
                {
                    var norm = NormalizeArchivePath(e.FullName);
                    string targetName;
                    if (isDirectory && norm.StartsWith(normOld, StringComparison.Ordinal))
                        targetName = normNew + norm[normOld.Length..];
                    else if (!isDirectory && string.Equals(norm, normOld, StringComparison.Ordinal))
                        targetName = normNew;
                    else
                        targetName = e.FullName;

                    var copy = dst.CreateEntry(targetName, CompressionLevel.Optimal);
                    copy.LastWriteTime = e.LastWriteTime;
                    copy.ExternalAttributes = e.ExternalAttributes;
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

    public static void DeleteEntryFromZip(string zipPath, string entryFullName, bool isDirectory)
        => DeleteEntriesFromZip(zipPath, [(entryFullName, isDirectory)]);

    public static void DeleteEntriesFromZip(string zipPath, IReadOnlyList<(string FullName, bool IsDirectory)> targets)
    {
        if (targets.Count == 0) return;
        var fullZip = Path.GetFullPath(zipPath);
        var dir = Path.GetDirectoryName(fullZip) ?? ".";
        var tempZip = Path.Combine(dir, $".{Path.GetFileName(fullZip)}.{Guid.NewGuid():N}.folio.tmp");
        var normTargets = targets.Select(t =>
        {
            var n = NormalizeArchivePath(t.FullName);
            if (t.IsDirectory && !n.EndsWith('/')) n += "/";
            return (Norm: n, t.IsDirectory);
        }).ToList();

        try
        {
            using (var src = ZipFile.OpenRead(fullZip))
            using (var dst = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                foreach (var e in src.Entries)
                {
                    var norm = NormalizeArchivePath(e.FullName);
                    var skip = normTargets.Any(t => t.IsDirectory
                        ? norm.StartsWith(t.Norm, StringComparison.Ordinal)
                        : string.Equals(norm, t.Norm, StringComparison.Ordinal));
                    if (skip) continue;

                    var copy = dst.CreateEntry(e.FullName, CompressionLevel.Optimal);
                    copy.LastWriteTime = e.LastWriteTime;
                    copy.ExternalAttributes = e.ExternalAttributes;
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

    public static int ExtractEntries(
        string archivePath,
        IReadOnlyList<ArchiveEntryInfo> entries,
        string destinationFolder,
        ExtractConflictPolicy policy = ExtractConflictPolicy.Overwrite,
        string? password = null)
    {
        var effectiveDest = policy == ExtractConflictPolicy.AutoSubfolder
            ? Path.Combine(Path.GetFullPath(destinationFolder), Path.GetFileNameWithoutExtension(archivePath))
            : Path.GetFullPath(destinationFolder);
        var fullRoot = Path.GetFullPath(effectiveDest);
        if (!fullRoot.EndsWith(Path.DirectorySeparatorChar)) fullRoot += Path.DirectorySeparatorChar;
        Directory.CreateDirectory(fullRoot);

        var kind = DetectKind(archivePath);
        if (kind == ArchiveKind.Vault)
            throw new InvalidOperationException("Encrypted .fvault archives must be decrypted with your passphrase before extraction.");

        var allEntries = ListEntries(archivePath);
        var filesToExtract = new HashSet<string>(StringComparer.Ordinal);
        foreach (var sel in entries)
        {
            var norm = NormalizeArchivePath(sel.FullName);
            if (sel.IsDirectory)
            {
                var prefix = norm.EndsWith('/') ? norm : norm + "/";
                foreach (var child in allEntries.Where(e => !e.IsDirectory && NormalizeArchivePath(e.FullName).StartsWith(prefix, StringComparison.Ordinal)))
                    filesToExtract.Add(NormalizeArchivePath(child.FullName));
            }
            else
            {
                filesToExtract.Add(norm);
            }
        }

        if (filesToExtract.Count == 0) return 0;
        var overwrite = policy != ExtractConflictPolicy.Skip;
        var count = 0;

        if (kind == ArchiveKind.Zip && EncryptedZipCodec.IsEncryptedZip(archivePath))
            return EncryptedZipCodec.ExtractSelected(archivePath, filesToExtract, destinationFolder, password ?? string.Empty, policy);

        if (kind is ArchiveKind.SevenZip or ArchiveKind.Rar or ArchiveKind.Zstd or ArchiveKind.TarZstd)
        {
            ExtendedArchiveFormats.ForEachEntry(archivePath, kind, (norm, isDir, readBytes) =>
            {
                if (isDir || !filesToExtract.Contains(NormalizeArchivePath(norm))) return;
                var target = ResolveSafePath(fullRoot, norm, isDirectory: false);
                if (!overwrite && File.Exists(target)) return;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, readBytes());
                count++;
            });
            return count;
        }

        if (kind == ArchiveKind.Gzip)
        {
            var inner = GetGzipInnerName(archivePath);
            var target = ResolveSafePath(fullRoot, inner, isDirectory: false);
            if (!overwrite && File.Exists(target)) return 0;
            ExtractEntryToFile(archivePath, inner, target, password);
            return 1;
        }

        if (kind == ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var e in zip.Entries)
            {
                var norm = NormalizeArchivePath(e.FullName);
                if (!filesToExtract.Contains(norm)) continue;
                var target = ResolveSafePath(fullRoot, norm, isDirectory: false);
                if (!overwrite && File.Exists(target)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                e.ExtractToFile(target, overwrite: true);
                count++;
            }
            return count;
        }

        // Single-pass O(N) extraction for .tar and .tar.gz
        using var fs = File.OpenRead(archivePath);
        using Stream stream = kind == ArchiveKind.TarGz ? new GZipStream(fs, CompressionMode.Decompress) : fs;
        using var reader = new TarReader(stream);
        while (reader.GetNextEntry() is { } entry)
        {
            var norm = NormalizeArchivePath(entry.Name);
            if (!filesToExtract.Contains(norm) || entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                continue;
            var target = ResolveSafePath(fullRoot, norm, isDirectory: false);
            if (!overwrite && File.Exists(target)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using var outFs = File.Create(target);
            entry.DataStream?.CopyTo(outFs);
            count++;
        }
        return count;
    }

    public static IReadOnlyList<ArchiveContentMatch> SearchTextInArchive(
        string archivePath,
        string query,
        int maxMatches = 120,
        string? password = null)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];
        var kind = DetectKind(archivePath);
        if (kind == ArchiveKind.Vault) return [];
        var matches = new List<ArchiveContentMatch>();
        const int maxEntryBytes = 1024 * 1024;

        void ScanBytes(string entryName, byte[] bytes)
        {
            if (bytes.Length == 0 || matches.Count >= maxMatches) return;
            var slice = bytes.Length > maxEntryBytes ? bytes[..maxEntryBytes] : bytes;
            if (Array.IndexOf(slice, (byte)0) >= 0) return;
            var text = Encoding.UTF8.GetString(slice);
            var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            for (var i = 0; i < lines.Length && matches.Count < maxMatches; i++)
            {
                if (lines[i].Contains(query, StringComparison.OrdinalIgnoreCase))
                {
                    var preview = lines[i].Trim();
                    if (preview.Length > 120) preview = preview[..120] + "…";
                    matches.Add(new ArchiveContentMatch(entryName, i + 1, preview));
                }
            }
        }

        void ScanStream(string entryName, Stream? stream)
        {
            if (stream is null || matches.Count >= maxMatches) return;
            using var ms = new MemoryStream();
            var buf = new byte[8192];
            var rem = maxEntryBytes;
            while (rem > 0)
            {
                var n = stream.Read(buf, 0, Math.Min(buf.Length, rem));
                if (n <= 0) break;
                ms.Write(buf, 0, n);
                rem -= n;
            }
            ScanBytes(entryName, ms.ToArray());
        }

        if (kind == ArchiveKind.Zip && EncryptedZipCodec.IsEncryptedZip(archivePath))
        {
            EncryptedZipCodec.ForEachFileEntry(archivePath, password ?? string.Empty, (norm, readBytes) =>
            {
                if (matches.Count >= maxMatches) return;
                ScanBytes(norm, readBytes());
            });
            return matches;
        }

        if (kind is ArchiveKind.SevenZip or ArchiveKind.Rar or ArchiveKind.Zstd or ArchiveKind.TarZstd)
        {
            ExtendedArchiveFormats.ForEachEntry(archivePath, kind, (norm, isDir, readBytes) =>
            {
                if (isDir || matches.Count >= maxMatches) return;
                ScanBytes(norm, readBytes());
            });
            return matches;
        }

        if (kind == ArchiveKind.Gzip)
        {
            using var fs = File.OpenRead(archivePath);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            ScanStream(GetGzipInnerName(archivePath), gz);
            return matches;
        }

        if (kind == ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var e in zip.Entries)
            {
                if (matches.Count >= maxMatches) break;
                var norm = NormalizeArchivePath(e.FullName);
                if (string.IsNullOrEmpty(norm) || norm.EndsWith('/')) continue;
                using var s = e.Open();
                ScanStream(norm, s);
            }
            return matches;
        }

        using (var fs = File.OpenRead(archivePath))
        using (Stream stream = kind == ArchiveKind.TarGz ? new GZipStream(fs, CompressionMode.Decompress) : fs)
        using (var reader = new TarReader(stream))
        {
            while (reader.GetNextEntry() is { } entry && matches.Count < maxMatches)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
                ScanStream(NormalizeArchivePath(entry.Name), entry.DataStream);
            }
        }
        return matches;
    }

    public static void CreateEmptyZip(string destinationPath)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
        if (File.Exists(fullDest)) File.Delete(fullDest);
        using var zip = ZipFile.Open(fullDest, ZipArchiveMode.Create);
    }

    public static void ConvertArchiveFormat(
        string sourceArchivePath,
        string destinationArchivePath,
        CompressionLevel level = CompressionLevel.Optimal,
        string? password = null)
    {
        var tempStage = Path.Combine(Path.GetTempPath(), $"folio_arconv_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(tempStage);
            ExtractAll(sourceArchivePath, tempStage, ExtractConflictPolicy.Overwrite, password);
            CreateArchiveFromFolder(tempStage, destinationArchivePath, level);
        }
        finally
        {
            if (Directory.Exists(tempStage))
            {
                try { Directory.Delete(tempStage, recursive: true); } catch { /* ignore */ }
            }
        }
    }

    public static ArchiveEntryChecksum ComputeEntryChecksum(string archivePath, string entryFullName, string? password = null)
    {
        var targetNorm = NormalizeArchivePath(entryFullName);
        var kind = DetectKind(archivePath);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        uint crc = 0xFFFFFFFFu;
        long size = 0;
        var buf = new byte[16384];

        void HashStream(Stream? s)
        {
            if (s is null) return;
            int n;
            while ((n = s.Read(buf, 0, buf.Length)) > 0)
            {
                sha.AppendData(buf, 0, n);
                crc = UpdateCrc32(crc, buf.AsSpan(0, n));
                size += n;
            }
        }

        void HashBytes(byte[] bytes)
        {
            sha.AppendData(bytes);
            crc = UpdateCrc32(crc, bytes);
            size = bytes.Length;
        }

        if (kind == ArchiveKind.Vault)
        {
            using var fs = File.OpenRead(archivePath);
            HashStream(fs);
        }
        else if (kind == ArchiveKind.Zip && EncryptedZipCodec.IsEncryptedZip(archivePath))
        {
            var data = EncryptedZipCodec.ReadEntryBytes(archivePath, targetNorm, password ?? string.Empty);
            HashBytes(data);
        }
        else if (kind is ArchiveKind.SevenZip or ArchiveKind.Rar or ArchiveKind.Zstd or ArchiveKind.TarZstd)
        {
            var data = kind switch
            {
                ArchiveKind.SevenZip => ExtendedArchiveFormats.Read7zEntryBytes(archivePath, targetNorm),
                ArchiveKind.Rar => ExtendedArchiveFormats.ReadRarEntryBytes(archivePath, targetNorm),
                _ => ExtendedArchiveFormats.ReadZstdEntryBytes(archivePath, kind == ArchiveKind.TarZstd, targetNorm)
            };
            HashBytes(data);
        }
        else if (kind == ArchiveKind.Gzip)
        {
            using var fs = File.OpenRead(archivePath);
            using var gz = new GZipStream(fs, CompressionMode.Decompress);
            HashStream(gz);
        }
        else if (kind == ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            var match = zip.Entries.FirstOrDefault(e => string.Equals(NormalizeArchivePath(e.FullName), targetNorm, StringComparison.Ordinal))
                ?? throw new FileNotFoundException($"Entry '{entryFullName}' not found.");
            using var s = match.Open();
            HashStream(s);
        }
        else
        {
            using var fs = File.OpenRead(archivePath);
            using Stream stream = kind == ArchiveKind.TarGz ? new GZipStream(fs, CompressionMode.Decompress) : fs;
            using var reader = new TarReader(stream);
            var found = false;
            while (reader.GetNextEntry() is { } entry)
            {
                if (string.Equals(NormalizeArchivePath(entry.Name), targetNorm, StringComparison.Ordinal) &&
                    entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
                {
                    HashStream(entry.DataStream);
                    found = true;
                    break;
                }
            }
            if (!found) throw new FileNotFoundException($"Entry '{entryFullName}' not found.");
        }

        var shaHex = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        var crcHex = (crc ^ 0xFFFFFFFFu).ToString("x8", CultureInfo.InvariantCulture);
        return new ArchiveEntryChecksum(entryFullName, shaHex, crcHex, size);
    }

    private static readonly uint[] Crc32Table = BuildCrc32Table();

    private static uint[] BuildCrc32Table()
    {
        var t = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++)
                c = (c & 1) != 0 ? (0xEDB88320u ^ (c >> 1)) : (c >> 1);
            t[i] = c;
        }
        return t;
    }

    private static uint UpdateCrc32(uint crc, ReadOnlySpan<byte> data)
    {
        foreach (var b in data)
            crc = Crc32Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return crc;
    }

    public static string CreateSampleZip(string destinationPath)
    {
        var fullDest = Path.GetFullPath(destinationPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
        if (File.Exists(fullDest)) File.Delete(fullDest);
        using var zip = ZipFile.Open(fullDest, ZipArchiveMode.Create);

        void WriteText(string name, string content)
        {
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            using var sw = new StreamWriter(e.Open(), new UTF8Encoding(false));
            sw.Write(content);
        }

        WriteText("README.md", "# Folio Release Bundle\n\nDouble-click any file inside **Folio Archive** to open it directly in the matching Folio tab!\n\n- `docs/release-notes.md` — Markdown\n- `data/benchmarks.csv` — Folio Sheets\n- `config/appsettings.json` — JSON config\n");
        WriteText("docs/release-notes.md", "# Folio v5.0 Release Notes\n\n## Highlights\n\n- **Folio Archive** — `.zip`, `.tar`, `.tar.gz` browser with inline preview, integrity verification & folder packing.\n- **Folio Diff** — Myers diff with inline word-level highlights, 2-way hunk merge & folder comparison.\n- **Folio Slides** — `.pptx` studio with magnetic snap guides & enhanced `F5` presenter.\n");
        WriteText("docs/license-summary.txt", "Folio Document Suite — MIT License\nAll dependencies are strictly MIT, Apache 2.0, or BSD licensed.\n");
        WriteText("data/benchmarks.csv", "Operation,AvgMs,MemoryMB\nPDF Render (150 DPI),14.2,28.4\nSheet DAG Recalc (1000 cells),1.8,4.1\nMyers Diff (2000 lines),3.6,6.2\nSkiaSharp Color Matrix (4K),11.5,32.0\n");
        WriteText("config/appsettings.json", "{\n  \"suite\": \"Folio\",\n  \"version\": \"5.0.0\",\n  \"theme\": \"Dark\",\n  \"pdfCacheMb\": 192\n}\n");
        return destinationPath;
    }

    public static void CreateArchiveFromFolder(string sourceFolder, string destinationPath, CompressionLevel level = CompressionLevel.Optimal)
    {
        var fullSrc = Path.GetFullPath(sourceFolder);
        if (!Directory.Exists(fullSrc))
            throw new DirectoryNotFoundException(fullSrc);

        var fullDest = Path.GetFullPath(destinationPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");
        var kind = DetectKind(fullDest);

        try
        {
            if (kind == ArchiveKind.Zip)
            {
                ZipFile.CreateFromDirectory(fullSrc, tempPath, level, includeBaseDirectory: false);
            }
            else if (kind == ArchiveKind.Tar)
            {
                TarFile.CreateFromDirectory(fullSrc, tempPath, includeBaseDirectory: false);
            }
            else
            {
                using var fs = File.Create(tempPath);
                using var gz = new GZipStream(fs, level);
                TarFile.CreateFromDirectory(fullSrc, gz, includeBaseDirectory: false);
            }

            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath)) { try { File.Delete(tempPath); } catch { /* ignore */ } }
            throw;
        }
    }

    public static ArchiveVerifyResult VerifyIntegrity(string archivePath, string? password = null, CancellationToken ct = default)
    {
        var kind = DetectKind(archivePath);
        var failed = new List<string>();
        var total = 0;
        var ok = 0;
        var buf = new byte[32768];

        if (kind == ArchiveKind.Vault)
        {
            total = 1;
            if (ArchiveVaultCrypto.VerifyVaultHeader(archivePath, password))
                ok = 1;
            else
                failed.Add(Path.GetFileName(archivePath));
            return new ArchiveVerifyResult(total, ok, failed);
        }

        if (kind == ArchiveKind.Zip && EncryptedZipCodec.IsEncryptedZip(archivePath))
        {
            EncryptedZipCodec.ForEachFileEntry(archivePath, password ?? string.Empty, (norm, readBytes) =>
            {
                ct.ThrowIfCancellationRequested();
                total++;
                try
                {
                    _ = readBytes();
                    ok++;
                }
                catch
                {
                    failed.Add(norm);
                }
            });
            return new ArchiveVerifyResult(total, ok, failed);
        }

        if (kind is ArchiveKind.SevenZip or ArchiveKind.Rar or ArchiveKind.Zstd or ArchiveKind.TarZstd)
        {
            try
            {
                ExtendedArchiveFormats.ForEachEntry(archivePath, kind, (norm, isDir, readBytes) =>
                {
                    ct.ThrowIfCancellationRequested();
                    if (isDir) return;
                    total++;
                    try
                    {
                        _ = readBytes();
                        ok++;
                    }
                    catch
                    {
                        failed.Add(norm);
                    }
                }, ct);
            }
            catch
            {
                if (total == 0) total = 1;
                failed.Add(Path.GetFileName(archivePath));
            }
            return new ArchiveVerifyResult(total, ok, failed);
        }

        if (kind == ArchiveKind.Gzip)
        {
            total = 1;
            try
            {
                using var fs = File.OpenRead(archivePath);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                while (gz.Read(buf, 0, buf.Length) > 0) { }
                ok = 1;
            }
            catch
            {
                failed.Add(GetGzipInnerName(archivePath));
            }
            return new ArchiveVerifyResult(total, ok, failed);
        }

        if (kind == ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            foreach (var e in zip.Entries)
            {
                ct.ThrowIfCancellationRequested();
                var norm = NormalizeArchivePath(e.FullName);
                if (string.IsNullOrEmpty(norm) || norm.EndsWith('/')) continue;
                total++;
                try
                {
                    using var s = e.Open();
                    while (s.Read(buf, 0, buf.Length) > 0) { }
                    ok++;
                }
                catch
                {
                    failed.Add(norm);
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
                ct.ThrowIfCancellationRequested();
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile))
                    continue;
                total++;
                try
                {
                    if (entry.DataStream is not null)
                    {
                        while (entry.DataStream.Read(buf, 0, buf.Length) > 0) { }
                    }
                    ok++;
                }
                catch
                {
                    failed.Add(NormalizeArchivePath(entry.Name));
                }
            }
        }

        return new ArchiveVerifyResult(total, ok, failed);
    }

    public static byte[] ReadEntryPreviewBytes(string archivePath, string entryFullName, int maxBytes = 65536, string? password = null)
    {
        var targetNorm = NormalizeArchivePath(entryFullName);
        var kind = DetectKind(archivePath);
        using var ms = new MemoryStream();
        var buf = new byte[8192];

        void CopyCapped(Stream? src)
        {
            if (src is null) return;
            var remaining = maxBytes;
            while (remaining > 0)
            {
                var n = src.Read(buf, 0, Math.Min(buf.Length, remaining));
                if (n <= 0) break;
                ms.Write(buf, 0, n);
                remaining -= n;
            }
        }

        if (kind == ArchiveKind.Zip && EncryptedZipCodec.IsEncryptedZip(archivePath))
        {
            var plain = EncryptedZipCodec.ReadEntryBytes(archivePath, targetNorm, password ?? string.Empty);
            return plain.Length <= maxBytes ? plain : plain[..maxBytes];
        }

        if (kind is ArchiveKind.SevenZip or ArchiveKind.Rar or ArchiveKind.Zstd or ArchiveKind.TarZstd)
        {
            var plain = kind switch
            {
                ArchiveKind.SevenZip => ExtendedArchiveFormats.Read7zEntryBytes(archivePath, targetNorm),
                ArchiveKind.Rar => ExtendedArchiveFormats.ReadRarEntryBytes(archivePath, targetNorm),
                _ => ExtendedArchiveFormats.ReadZstdEntryBytes(archivePath, kind == ArchiveKind.TarZstd, targetNorm)
            };
            return plain.Length <= maxBytes ? plain : plain[..maxBytes];
        }

        if (kind == ArchiveKind.Gzip)
        {
            using var gzFs = File.OpenRead(archivePath);
            using var gz = new GZipStream(gzFs, CompressionMode.Decompress);
            CopyCapped(gz);
            return ms.ToArray();
        }

        if (kind == ArchiveKind.Zip)
        {
            using var zip = ZipFile.OpenRead(archivePath);
            var match = zip.Entries.FirstOrDefault(e => string.Equals(NormalizeArchivePath(e.FullName), targetNorm, StringComparison.Ordinal))
                ?? throw new FileNotFoundException($"Entry '{entryFullName}' not found.");
            using var s = match.Open();
            CopyCapped(s);
            return ms.ToArray();
        }

        using var fs = File.OpenRead(archivePath);
        using Stream stream = kind == ArchiveKind.TarGz ? new GZipStream(fs, CompressionMode.Decompress) : fs;
        using var reader = new TarReader(stream);
        while (reader.GetNextEntry() is { } entry)
        {
            if (string.Equals(NormalizeArchivePath(entry.Name), targetNorm, StringComparison.Ordinal) &&
                entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile)
            {
                CopyCapped(entry.DataStream);
                return ms.ToArray();
            }
        }
        throw new FileNotFoundException($"Entry '{entryFullName}' not found.");
    }

    private static string ResolveSafePath(string fullRootWithSep, string entryName, bool isDirectory)
    {
        var relative = NormalizeArchivePath(entryName);
        var combined = Path.GetFullPath(Path.Combine(fullRootWithSep, relative));
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var isRootSelf = string.Equals(combined + Path.DirectorySeparatorChar, fullRootWithSep, comparison) ||
                         string.Equals(combined, fullRootWithSep, comparison);
        if (!combined.StartsWith(fullRootWithSep, comparison) && !(isDirectory && isRootSelf))
        {
            throw new InvalidDataException($"Blocked unsafe archive path (Zip-Slip): {entryName}");
        }
        if (!isDirectory && isRootSelf)
        {
            throw new InvalidDataException($"Blocked unsafe archive file path resolving to destination root: {entryName}");
        }
        return combined;
    }
}
