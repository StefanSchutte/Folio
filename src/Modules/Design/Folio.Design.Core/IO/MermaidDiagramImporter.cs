using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Folio.Design.Core.Engine;
using Folio.Design.Core.Models;

namespace Folio.Design.Core.IO;

/// <summary>
/// Bidirectional Mermaid flowchart / graph importer &amp; exporter (TD, TB, LR, RL)
/// supporting subgraphs, chained edges (A --&gt; B --&gt; C), shapes, and labeled connectors.
/// </summary>
public static partial class MermaidDiagramImporter
{
    [GeneratedRegex(@"^\s*(?:flowchart|graph)\s+(TD|TB|LR|RL|BT)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"^(.+?)\s*(-->|-.->|==>|--)\s*(?:\|([^|]+)\|\s*)?(.+)$")]
    private static partial Regex EdgeRegex();

    [GeneratedRegex(@"^([A-Za-z0-9_\-]+)\s*(?:\[\((.+?)\)\]|\(\[(.+?)\]\)|\(\((.+?)\)\)|\{(.+?)\}|\[(.+?)\]|\((.+?)\))?$")]
    private static partial Regex NodeTokenRegex();

    [GeneratedRegex(@"(-->|-.->|==>|--)\s*(?:\|([^|]+)\|)?")]
    private static partial Regex ChainSplitRegex();

    public static DesignPage ParseToPage(string mermaidText, string pageName = "Mermaid Diagram")
    {
        var page = new DesignPage { Name = pageName };
        if (string.IsNullOrWhiteSpace(mermaidText))
            return page;

        var leftToRight = false;
        var nodesByKey = new Dictionary<string, DesignNode>(StringComparer.OrdinalIgnoreCase);

        DesignNode GetOrCreate(string rawToken)
        {
            var trimmed = rawToken.Trim().TrimEnd(';');
            var m = NodeTokenRegex().Match(trimmed);
            var key = m.Success ? m.Groups[1].Value : trimmed;

            if (nodesByKey.TryGetValue(key, out var existing))
            {
                // Upgrade label/kind if this occurrence includes shape delimiters
                if (m.Success && HasShapeLabel(m))
                    ApplyShape(existing, m);
                return existing;
            }

            var node = new DesignNode
            {
                Name = key,
                Text = key,
                Kind = DesignNodeKind.Rectangle,
                Width = 176,
                Height = 64,
                FillHex = "#1E293B",
                StrokeHex = "#4F8CFF",
                StrokeWidth = 1.75,
                CornerRadius = 10,
                HasShadow = true
            };

            if (m.Success && HasShapeLabel(m))
                ApplyShape(node, m);

            nodesByKey[key] = node;
            page.Nodes.Add(node);
            return node;
        }

        var lines = mermaidText.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var subgraphStack = new Stack<DesignNode>();
        var subgraphMembers = new Dictionary<string, List<DesignNode>>(StringComparer.Ordinal);

        void TrackSubgraphMember(DesignNode node)
        {
            if (subgraphStack.Count > 0)
            {
                var sg = subgraphStack.Peek();
                node.ParentId = sg.Id;
                if (!subgraphMembers.TryGetValue(sg.Id, out var list))
                    subgraphMembers[sg.Id] = list = [];
                if (!list.Contains(node)) list.Add(node);
            }
        }

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith("%%", StringComparison.Ordinal) ||
                line.StartsWith("style ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("classDef ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (line.StartsWith("subgraph ", StringComparison.OrdinalIgnoreCase))
            {
                var sgTitle = line[9..].Trim().Trim('"');
                var sgFrame = new DesignNode
                {
                    Name = string.IsNullOrWhiteSpace(sgTitle) ? "Subgraph" : sgTitle,
                    Kind = DesignNodeKind.Frame,
                    Width = 360,
                    Height = 240,
                    FillHex = "#111827",
                    StrokeHex = "#334155",
                    StrokeWidth = 1.5,
                    CornerRadius = 12
                };
                page.Nodes.Insert(0, sgFrame);
                subgraphStack.Push(sgFrame);
                continue;
            }

            if (string.Equals(line, "end", StringComparison.OrdinalIgnoreCase))
            {
                if (subgraphStack.Count > 0) subgraphStack.Pop();
                continue;
            }

            var header = HeaderRegex().Match(line);
            if (header.Success)
            {
                var dir = header.Groups[1].Value.ToUpperInvariant();
                leftToRight = dir is "LR" or "RL";
                continue;
            }

            // Support chained edges: A --> B -->|label| C
            var ops = ChainSplitRegex().Matches(line);
            if (ops.Count > 0)
            {
                var cursor = 0;
                DesignNode? prevNode = null;
                string? pendingOp = null;
                string pendingLabel = string.Empty;

                foreach (Match opMatch in ops)
                {
                    var seg = line[cursor..opMatch.Index].Trim();
                    var curNode = GetOrCreate(seg);
                    TrackSubgraphMember(curNode);
                    if (prevNode is not null && pendingOp is not null)
                    {
                        page.Nodes.Add(MakeConnector(prevNode, curNode, pendingOp, pendingLabel));
                    }
                    prevNode = curNode;
                    pendingOp = opMatch.Groups[1].Value;
                    pendingLabel = opMatch.Groups[2].Value.Trim();
                    cursor = opMatch.Index + opMatch.Length;
                }
                var tail = line[cursor..].Trim();
                if (!string.IsNullOrEmpty(tail) && prevNode is not null && pendingOp is not null)
                {
                    var lastNode = GetOrCreate(tail);
                    TrackSubgraphMember(lastNode);
                    page.Nodes.Add(MakeConnector(prevNode, lastNode, pendingOp, pendingLabel));
                }
            }
            else
            {
                var m = NodeTokenRegex().Match(line.TrimEnd(';'));
                if (m.Success)
                {
                    var n = GetOrCreate(line);
                    TrackSubgraphMember(n);
                }
            }
        }

        DesignLayoutEngine.AutoArrangeDiagram(page, leftToRight);

        // Fit subgraph frames cleanly around their arranged child nodes
        foreach (var (sgId, members) in subgraphMembers)
        {
            var sg = page.Nodes.FirstOrDefault(x => x.Id == sgId);
            if (sg is null || members.Count == 0) continue;
            var minX = members.Min(m => m.X) - 28;
            var minY = members.Min(m => m.Y) - 36;
            var maxX = members.Max(m => m.X + m.Width) + 28;
            var maxY = members.Max(m => m.Y + m.Height) + 28;
            sg.X = Math.Round(minX);
            sg.Y = Math.Round(minY);
            sg.Width = Math.Max(180, Math.Round(maxX - minX));
            sg.Height = Math.Max(120, Math.Round(maxY - minY));
        }
        return page;
    }

    private static DesignNode MakeConnector(DesignNode src, DesignNode dst, string op, string label) => new()
    {
        Name = $"{src.Name} → {dst.Name}",
        Kind = DesignNodeKind.Connector,
        SourceNodeId = src.Id,
        TargetNodeId = dst.Id,
        Text = label,
        StrokeHex = op == "==>" ? "#2DD4BF" : "#94A3B8",
        StrokeWidth = op == "==>" ? 2.5 : 1.75,
        StrokeDash = op == "-.->" ? "Dashed" : "Solid",
        Routing = ConnectorRouting.Orthogonal,
        EndArrow = op == "--" ? ArrowHeadStyle.None : ArrowHeadStyle.FilledArrow,
        FontSize = 11.5,
        TextColorHex = "#E2E8F0"
    };

    /// <summary>
    /// Exports any Folio DesignPage back into clean, valid Mermaid flowchart code (round-trip!).
    /// </summary>
    public static string ExportFromPage(DesignPage page, bool leftToRight = true)
    {
        ArgumentNullException.ThrowIfNull(page);
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.AppendLine(leftToRight ? "flowchart LR" : "flowchart TD");

        var shapes = page.Nodes.Where(n => n.IsVisible && !n.IsConnector && !n.IsFrame).ToList();
        var idMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var idx = 1;
        foreach (var n in shapes)
        {
            var key = $"N{idx++}";
            idMap[n.Id] = key;
        }

        static string FormatNodeToken(string key, DesignNode n)
        {
            var label = (string.IsNullOrWhiteSpace(n.Text) ? n.Name : n.Text).Replace("\"", "'", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal);
            return n.Kind switch
            {
                DesignNodeKind.Cylinder => $"{key}[(\"{label}\")]",
                DesignNodeKind.Pill => $"{key}([\"{label}\"])",
                DesignNodeKind.Ellipse => $"{key}((\"{label}\"))",
                DesignNodeKind.Diamond => $"{key}{{\"{label}\"}}",
                _ => $"{key}[\"{label}\"]"
            };
        }

        // Emit nodes grouped by parent Frame (subgraphs) when present
        var emitted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var frame in page.Nodes.Where(n => n.IsVisible && n.IsFrame))
        {
            var children = shapes.Where(s => string.Equals(s.ParentId, frame.Id, StringComparison.Ordinal)).ToList();
            if (children.Count == 0) continue;
            sb.AppendLine(inv, $"  subgraph {frame.Name}");
            foreach (var ch in children)
            {
                sb.AppendLine(inv, $"    {FormatNodeToken(idMap[ch.Id], ch)}");
                emitted.Add(ch.Id);
            }
            sb.AppendLine("  end");
        }
        foreach (var n in shapes.Where(s => !emitted.Contains(s.Id)))
            sb.AppendLine(inv, $"  {FormatNodeToken(idMap[n.Id], n)}");

        foreach (var conn in page.Nodes.Where(n => n.IsVisible && n.IsConnector))
        {
            if (conn.SourceNodeId is null || conn.TargetNodeId is null) continue;
            if (!idMap.TryGetValue(conn.SourceNodeId, out var sKey) || !idMap.TryGetValue(conn.TargetNodeId, out var tKey)) continue;
            var op = conn.StrokeDash == "Dashed" ? "-.->"
                   : conn.EndArrow == ArrowHeadStyle.None ? "--"
                   : conn.StrokeWidth >= 2.4 ? "==>"
                   : "-->";
            if (!string.IsNullOrWhiteSpace(conn.Text))
                sb.AppendLine(inv, $"  {sKey} {op}|{conn.Text.Trim()}| {tKey}");
            else
                sb.AppendLine(inv, $"  {sKey} {op} {tKey}");
        }

        return sb.ToString();
    }

    private static bool HasShapeLabel(Match m)
    {
        for (var i = 2; i <= 7; i++)
            if (m.Groups[i].Success) return true;
        return false;
    }

    private static void ApplyShape(DesignNode node, Match m)
    {
        if (m.Groups[2].Success) // [(Database)]
        {
            node.Kind = DesignNodeKind.Cylinder;
            node.Text = Unquote(m.Groups[2].Value);
            node.Name = node.Text;
            node.FillHex = "#172554";
            node.StrokeHex = "#60A5FA";
            node.Width = 156;
            node.Height = 76;
        }
        else if (m.Groups[3].Success) // ([Terminator / Pill])
        {
            node.Kind = DesignNodeKind.Pill;
            node.Text = Unquote(m.Groups[3].Value);
            node.Name = node.Text;
            node.FillHex = "#134E4A";
            node.StrokeHex = "#2DD4BF";
            node.Width = 166;
            node.Height = 56;
        }
        else if (m.Groups[4].Success) // ((Circle/Ellipse))
        {
            node.Kind = DesignNodeKind.Ellipse;
            node.Text = Unquote(m.Groups[4].Value);
            node.Name = node.Text;
            node.FillHex = "#312E81";
            node.StrokeHex = "#A78BFA";
            node.Width = 112;
            node.Height = 112;
        }
        else if (m.Groups[5].Success) // {Decision Diamond}
        {
            node.Kind = DesignNodeKind.Diamond;
            node.Text = Unquote(m.Groups[5].Value);
            node.Name = node.Text;
            node.FillHex = "#422006";
            node.StrokeHex = "#FBBF24";
            node.Width = 168;
            node.Height = 96;
        }
        else if (m.Groups[6].Success) // [Rectangle]
        {
            node.Kind = DesignNodeKind.Rectangle;
            node.Text = Unquote(m.Groups[6].Value);
            node.Name = node.Text;
            node.CornerRadius = 8;
        }
        else if (m.Groups[7].Success) // (Rounded Rect)
        {
            node.Kind = DesignNodeKind.Rectangle;
            node.Text = Unquote(m.Groups[7].Value);
            node.Name = node.Text;
            node.CornerRadius = 18;
        }
    }

    private static string Unquote(string s) => s.Trim().Trim('"');
}
