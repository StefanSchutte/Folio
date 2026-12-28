using System.Security.Cryptography;
using Folio.Diff.Core.Models;

namespace Folio.Diff.Core.Services;

/// <summary>
/// Recursively compares two directories by relative path, file size, and SHA-256 digest.
/// </summary>
public static class FolderDiffService
{
    public static IReadOnlyList<FolderDiffEntry> Compare(
        string leftFolder,
        string rightFolder,
        IReadOnlyList<string>? excludePatterns = null,
        CancellationToken ct = default)
    {
        var leftRoot = Path.GetFullPath(leftFolder);
        var rightRoot = Path.GetFullPath(rightFolder);
        if (!Directory.Exists(leftRoot)) throw new DirectoryNotFoundException(leftRoot);
        if (!Directory.Exists(rightRoot)) throw new DirectoryNotFoundException(rightRoot);

        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var excludes = (excludePatterns ?? []).Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p.Trim()).ToList();
        var leftFiles = EnumerateRelative(leftRoot, comparer, excludes);
        var rightFiles = EnumerateRelative(rightRoot, comparer, excludes);

        var allKeys = new HashSet<string>(leftFiles.Keys, comparer);
        allKeys.UnionWith(rightFiles.Keys);

        var results = new List<FolderDiffEntry>(allKeys.Count);
        foreach (var rel in allKeys.OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var hasL = leftFiles.TryGetValue(rel, out var lp);
            var hasR = rightFiles.TryGetValue(rel, out var rp);

            if (hasL && !hasR)
            {
                results.Add(new(rel, FolderDiffStatus.Removed, lp, null, new FileInfo(lp!).Length, 0));
            }
            else if (!hasL && hasR)
            {
                results.Add(new(rel, FolderDiffStatus.Added, null, rp, 0, new FileInfo(rp!).Length));
            }
            else
            {
                var lLen = new FileInfo(lp!).Length;
                var rLen = new FileInfo(rp!).Length;
                var same = lLen == rLen && FilesHaveSameHash(lp!, rp!);
                results.Add(new(rel, same ? FolderDiffStatus.Identical : FolderDiffStatus.Modified, lp, rp, lLen, rLen));
            }
        }

        return results
            .OrderBy(e => e.Status)
            .ThenBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static void SyncCopy(FolderDiffEntry entry, bool leftToRight, string leftRoot, string rightRoot)
    {
        var relOs = entry.RelativePath.Replace('/', Path.DirectorySeparatorChar);
        var src = leftToRight ? entry.LeftFullPath : entry.RightFullPath;
        if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
            throw new FileNotFoundException("Source file does not exist for sync copy.");

        var destRoot = Path.GetFullPath(leftToRight ? rightRoot : leftRoot);
        var destRootWithSep = destRoot.EndsWith(Path.DirectorySeparatorChar) ? destRoot : destRoot + Path.DirectorySeparatorChar;
        var destPath = Path.GetFullPath(Path.Combine(destRootWithSep, relOs));
        var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!destPath.StartsWith(destRootWithSep, cmp))
            throw new InvalidDataException("Blocked path traversal during folder sync.");

        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        File.Copy(src, destPath, overwrite: true);
    }

    public static int MirrorLeftToRight(IReadOnlyList<FolderDiffEntry> entries, string leftRoot, string rightRoot, bool deleteExtraRight = false)
    {
        var count = 0;
        var rightFull = Path.GetFullPath(rightRoot);
        var rightWithSep = rightFull.EndsWith(Path.DirectorySeparatorChar) ? rightFull : rightFull + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        foreach (var e in entries)
        {
            if (e.Status is FolderDiffStatus.Removed or FolderDiffStatus.Modified && e.LeftFullPath is not null)
            {
                SyncCopy(e, leftToRight: true, leftRoot, rightRoot);
                count++;
            }
            else if (deleteExtraRight && e.Status == FolderDiffStatus.Added && e.RightFullPath is not null && File.Exists(e.RightFullPath))
            {
                var target = Path.GetFullPath(e.RightFullPath);
                if (target.StartsWith(rightWithSep, cmp))
                {
                    File.Delete(target);
                    count++;
                }
            }
        }
        return count;
    }

    public static int SyncNewerFiles(IReadOnlyList<FolderDiffEntry> entries, string leftRoot, string rightRoot)
    {
        var count = 0;
        foreach (var e in entries)
        {
            if (e.Status == FolderDiffStatus.Removed && e.LeftFullPath is not null)
            {
                SyncCopy(e, leftToRight: true, leftRoot, rightRoot);
                count++;
            }
            else if (e.Status == FolderDiffStatus.Added && e.RightFullPath is not null)
            {
                SyncCopy(e, leftToRight: false, leftRoot, rightRoot);
                count++;
            }
            else if (e.Status == FolderDiffStatus.Modified && e.LeftFullPath is not null && e.RightFullPath is not null)
            {
                var lTime = File.GetLastWriteTimeUtc(e.LeftFullPath);
                var rTime = File.GetLastWriteTimeUtc(e.RightFullPath);
                if (lTime > rTime)
                {
                    SyncCopy(e, leftToRight: true, leftRoot, rightRoot);
                    count++;
                }
                else if (rTime > lTime)
                {
                    SyncCopy(e, leftToRight: false, leftRoot, rightRoot);
                    count++;
                }
            }
        }
        return count;
    }

    private static Dictionary<string, string> EnumerateRelative(string root, StringComparer comparer, List<string> excludes)
    {
        var map = new Dictionary<string, string>(comparer);
        foreach (var file in Directory.EnumerateFiles(root, "*", new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true
        }))
        {
            var rel = Path.GetRelativePath(root, file).Replace('\\', '/');
            if (rel.StartsWith(".git/", StringComparison.Ordinal) || rel.Contains("/.git/", StringComparison.Ordinal))
                continue;
            if (excludes.Count > 0 && IsExcluded(rel, excludes))
                continue;
            map[rel] = file;
        }
        return map;
    }

    private static bool IsExcluded(string relPath, List<string> patterns)
    {
        var segments = relPath.Split('/');
        var fileName = segments[^1];
        foreach (var pat in patterns)
        {
            if (pat.StartsWith("*.", StringComparison.Ordinal))
            {
                if (fileName.EndsWith(pat[1..], StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            else if (segments.Any(s => string.Equals(s, pat, StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }
        }
        return false;
    }

    private static bool FilesHaveSameHash(string pathA, string pathB)
    {
        Span<byte> hashA = stackalloc byte[32];
        Span<byte> hashB = stackalloc byte[32];
        using (var fa = File.OpenRead(pathA)) SHA256.HashData(fa, hashA);
        using (var fb = File.OpenRead(pathB)) SHA256.HashData(fb, hashB);
        return hashA.SequenceEqual(hashB);
    }
}
