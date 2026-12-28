using System.Globalization;

namespace Folio.Archive.Core.Models;

public enum ArchiveKind
{
    Zip,
    Tar,
    TarGz,
    Gzip,
    Vault,
    SevenZip,
    Rar,
    Zstd,
    TarZstd
}

public enum ExtractConflictPolicy
{
    Overwrite,
    Skip,
    AutoSubfolder
}

public sealed record ArchiveContentMatch(
    string EntryFullName,
    int LineNumber,
    string LinePreview);

public sealed record ArchiveEntryInfo(
    string FullName,
    string Name,
    bool IsDirectory,
    long SizeBytes,
    long CompressedBytes,
    DateTimeOffset LastModifiedUtc,
    string? DisplayName = null)
{
    public string DisplayLabel => DisplayName ?? Name;
    public string Extension => IsDirectory ? string.Empty : Path.GetExtension(Name).ToLowerInvariant();
    public string TypeLabel => IsDirectory ? "Folder" : (string.IsNullOrEmpty(Extension) ? "File" : Extension.TrimStart('.').ToUpperInvariant());
    public string SizeLabel => IsDirectory ? "—" : FormatBytes(SizeBytes);
    public string CompressedLabel => IsDirectory ? "—" : FormatBytes(CompressedBytes);
    public string RatioLabel => IsDirectory || SizeBytes <= 0
        ? "—"
        : string.Create(CultureInfo.InvariantCulture, $"{Math.Clamp((1.0 - CompressedBytes / (double)SizeBytes) * 100.0, 0, 99.9):0.#}%");
    public string ModifiedLabel => LastModifiedUtc == default ? "—" : LastModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes} B");
        if (bytes < 1024 * 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.0} KB");
        if (bytes < 1024L * 1024 * 1024) return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0):0.2} MB");
        return string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024.0 * 1024.0):0.2} GB");
    }
}

public sealed record ArchiveStats(
    int FileCount,
    int FolderCount,
    long TotalSizeBytes,
    long TotalCompressedBytes,
    double SavedPercent);

public sealed record ArchiveVerifyResult(
    int TotalEntries,
    int VerifiedEntries,
    IReadOnlyList<string> FailedEntries)
{
    public bool IsValid => FailedEntries.Count == 0;
}

public sealed record ArchiveEntryChecksum(
    string EntryFullName,
    string Sha256Hex,
    string Crc32Hex,
    long SizeBytes);
