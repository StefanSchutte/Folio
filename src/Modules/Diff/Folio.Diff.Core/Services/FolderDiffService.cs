using System.Security.Cryptography;
using Folio.Diff.Core.Models;

namespace Folio.Diff.Core.Services;

/// <summary>
/// Recursively compares two directories by relative path, file size, and SHA-256 digest.
/// </summary>
public static class FolderDiffService
{
    public static IReadOnlyList<FolderDiffEntry> Compare(string leftFolder, string rightFolder, CancellationToken ct = default)
    {
        var leftRoot = Path.GetFullPath(leftFolder);
        var rightRoot = Path.GetFullPath(rightFolder);
        if (!Directory.Exists(leftRoot)) throw new DirectoryNotFoundException(leftRoot);
        if (!Directory.Exists(rightRoot)) throw new DirectoryNotFoundException(rightRoot);

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var leftFiles = EnumerateRelative(leftRoot, comparer);
        var rightFiles = EnumerateRelative(rightRoot, comparer);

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
        var destPath = Path.GetFullPath(Path.Combine(destRoot, relOs));
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!destPath.StartsWith(destRoot, cmp))
            throw new InvalidDataException("Blocked path traversal during folder sync.");

        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        File.Copy(src, destPath, overwrite: true);
    }

    private static Dictionary<string, string> EnumerateRelative(string root, StringComparer comparer)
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
            map[rel] = file;
        }
        return map;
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
