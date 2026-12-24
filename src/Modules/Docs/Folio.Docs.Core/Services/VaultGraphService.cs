using System.Text.RegularExpressions;

namespace Folio.Docs.Core.Services;

public sealed record VaultBacklink(string SourceName, string SourcePath, string Snippet);
public sealed record VaultTagSummary(string Tag, int Count, IReadOnlyList<string> FilePaths)
{
    public string DisplayLabel => $"{Tag} ({Count})";
}

public sealed record VaultGraphNode(
    string Id,
    string Name,
    string FilePath,
    int LinkCount,
    double X,
    double Y);

public sealed record VaultGraphEdge(string SourceId, string TargetId);

public sealed record VaultKnowledgeGraph(
    IReadOnlyList<VaultGraphNode> Nodes,
    IReadOnlyList<VaultGraphEdge> Edges);

/// <summary>
/// Obsidian-style local Vault scanner: extracts [[wikilinks]], resolves incoming Backlinks,
/// and computes a deterministic force-directed 2D Knowledge Graph layout.
/// </summary>
public static partial class VaultGraphService
{
    [GeneratedRegex(@"\[\[([^\]|#]+)(?:#[^\]|]+)?(?:\|[^\]]+)?\]\]")]
    private static partial Regex WikiLinkRegex();

    [GeneratedRegex(@"(?:^|[\s,(])#([A-Za-z][A-Za-z0-9_\-/]{1,31})\b")]
    private static partial Regex TagRegex();

    public static IReadOnlyList<VaultTagSummary> ScanTags(string vaultDirectory)
    {
        if (string.IsNullOrWhiteSpace(vaultDirectory) || !Directory.Exists(vaultDirectory))
            return [];

        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mdFile in Directory.EnumerateFiles(vaultDirectory, "*.md", SearchOption.AllDirectories).Take(400))
        {
            try
            {
                var lines = File.ReadAllLines(mdFile);
                var inCode = false;
                foreach (var line in lines)
                {
                    var trimmed = line.TrimStart();
                    if (trimmed.StartsWith("```", StringComparison.Ordinal)) { inCode = !inCode; continue; }
                    if (inCode || trimmed.StartsWith('#')) continue; // skip ATX headings
                    foreach (Match m in TagRegex().Matches(line))
                    {
                        var tag = "#" + m.Groups[1].Value;
                        if (!map.TryGetValue(tag, out var set))
                        {
                            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            map[tag] = set;
                        }
                        set.Add(mdFile);
                    }
                }
            }
            catch { /* skip unreadable */ }
        }

        return map.OrderByDescending(kv => kv.Value.Count)
            .ThenBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => new VaultTagSummary(kv.Key, kv.Value.Count, kv.Value.OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList()))
            .ToList();
    }

    public static IReadOnlyList<VaultBacklink> FindBacklinks(string vaultDirectory, string currentNotePath)
    {
        if (string.IsNullOrWhiteSpace(vaultDirectory) || !Directory.Exists(vaultDirectory) || string.IsNullOrWhiteSpace(currentNotePath))
            return [];

        var targetName = Path.GetFileNameWithoutExtension(currentNotePath);
        var currentFull = Path.GetFullPath(currentNotePath);
        var results = new List<VaultBacklink>();

        foreach (var mdFile in Directory.EnumerateFiles(vaultDirectory, "*.md", SearchOption.AllDirectories).Take(400))
        {
            if (string.Equals(Path.GetFullPath(mdFile), currentFull, StringComparison.OrdinalIgnoreCase))
                continue;

            try
            {
                var text = File.ReadAllText(mdFile);
                foreach (Match m in WikiLinkRegex().Matches(text))
                {
                    var linked = m.Groups[1].Value.Trim();
                    if (string.Equals(linked, targetName, StringComparison.OrdinalIgnoreCase))
                    {
                        var start = Math.Max(0, m.Index - 28);
                        var len = Math.Min(text.Length - start, m.Length + 56);
                        var snippet = text.Substring(start, len).Replace('\r', ' ').Replace('\n', ' ').Trim();
                        results.Add(new VaultBacklink(Path.GetFileNameWithoutExtension(mdFile), mdFile, snippet));
                        break;
                    }
                }
            }
            catch
            {
                // skip unreadable file
            }
        }

        return results;
    }

    public static VaultKnowledgeGraph BuildGraph(string vaultDirectory)
    {
        if (string.IsNullOrWhiteSpace(vaultDirectory) || !Directory.Exists(vaultDirectory))
            return new VaultKnowledgeGraph([], []);

        var files = Directory.EnumerateFiles(vaultDirectory, "*.md", SearchOption.AllDirectories)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .Take(120)
            .ToList();

        if (files.Count == 0)
            return new VaultKnowledgeGraph([], []);

        var idByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var names = new List<string>(files.Count);
        for (var i = 0; i < files.Count; i++)
        {
            var name = Path.GetFileNameWithoutExtension(files[i]);
            names.Add(name);
            idByName.TryAdd(name, i);
        }

        var edges = new List<(int Src, int Dst)>();
        var degree = new int[files.Count];
        for (var i = 0; i < files.Count; i++)
        {
            try
            {
                var text = File.ReadAllText(files[i]);
                var seen = new HashSet<int>();
                foreach (Match m in WikiLinkRegex().Matches(text))
                {
                    var target = m.Groups[1].Value.Trim();
                    if (idByName.TryGetValue(target, out var j) && j != i && seen.Add(j))
                    {
                        edges.Add((i, j));
                        degree[i]++;
                        degree[j]++;
                    }
                }
            }
            catch
            {
                // ignore
            }
        }

        // Initial deterministic circular layout + 40 force-directed spring relaxation iterations
        var n = files.Count;
        var xs = new double[n];
        var ys = new double[n];
        for (var i = 0; i < n; i++)
        {
            var angle = 2.0 * Math.PI * i / n;
            xs[i] = 0.5 + 0.35 * Math.Cos(angle);
            ys[i] = 0.5 + 0.35 * Math.Sin(angle);
        }

        const double kRepel = 0.004;
        const double kAttract = 0.06;
        for (var iter = 0; iter < 40; iter++)
        {
            var fx = new double[n];
            var fy = new double[n];

            for (var i = 0; i < n; i++)
            {
                // Gentle center gravity
                fx[i] += (0.5 - xs[i]) * 0.02;
                fy[i] += (0.5 - ys[i]) * 0.02;

                for (var j = i + 1; j < n; j++)
                {
                    var dx = xs[i] - xs[j];
                    var dy = ys[i] - ys[j];
                    var d2 = Math.Max(0.002, dx * dx + dy * dy);
                    var d = Math.Sqrt(d2);
                    var f = kRepel / d2;
                    fx[i] += (dx / d) * f;
                    fy[i] += (dy / d) * f;
                    fx[j] -= (dx / d) * f;
                    fy[j] -= (dy / d) * f;
                }
            }

            foreach (var (u, v) in edges)
            {
                var dx = xs[v] - xs[u];
                var dy = ys[v] - ys[u];
                fx[u] += dx * kAttract;
                fy[u] += dy * kAttract;
                fx[v] -= dx * kAttract;
                fy[v] -= dy * kAttract;
            }

            for (var i = 0; i < n; i++)
            {
                xs[i] = Math.Clamp(xs[i] + Math.Clamp(fx[i], -0.05, 0.05), 0.08, 0.92);
                ys[i] = Math.Clamp(ys[i] + Math.Clamp(fy[i], -0.05, 0.05), 0.08, 0.92);
            }
        }

        var nodes = new List<VaultGraphNode>(n);
        for (var i = 0; i < n; i++)
            nodes.Add(new VaultGraphNode($"n{i}", names[i], files[i], degree[i], Math.Round(xs[i], 4), Math.Round(ys[i], 4)));

        var edgeRecords = edges.Select(e => new VaultGraphEdge($"n{e.Src}", $"n{e.Dst}")).ToList();
        return new VaultKnowledgeGraph(nodes, edgeRecords);
    }
}
