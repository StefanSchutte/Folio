using System.Text.RegularExpressions;
using Folio.Design.Core.Engine;
using Folio.Design.Core.Models;

namespace Folio.Design.Core.IO;

/// <summary>
/// Converts Mermaid flowchart / graph code (TD, TB, LR, RL) into editable Folio Design nodes & smart connectors.
/// </summary>
public static partial class MermaidDiagramImporter
{
    [GeneratedRegex(@"^\s*(?:flowchart|graph)\s+(TD|TB|LR|RL|BT)\b", RegexOptions.IgnoreCase)]
    private static partial Regex HeaderRegex();

    [GeneratedRegex(@"^(.+?)\s*(-->|-.->|==>|--)\s*(?:\|([^|]+)\|\s*)?(.+)$")]
    private static partial Regex EdgeRegex();

    [GeneratedRegex(@"^([A-Za-z0-9_\-]+)\s*(?:\[\((.+?)\)\]|\(\[(.+?)\]\)|\(\((.+?)\)\)|\{(.+?)\}|\[(.+?)\]|\((.+?)\))?$")]
    private static partial Regex NodeTokenRegex();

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
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith("%%", StringComparison.Ordinal) ||
                line.StartsWith("style ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("classDef ", StringComparison.OrdinalIgnoreCase) ||
                line.StartsWith("subgraph ", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(line, "end", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var header = HeaderRegex().Match(line);
            if (header.Success)
            {
                var dir = header.Groups[1].Value.ToUpperInvariant();
                leftToRight = dir is "LR" or "RL";
                continue;
            }

            var edge = EdgeRegex().Match(line);
            if (edge.Success)
            {
                var src = GetOrCreate(edge.Groups[1].Value);
                var op = edge.Groups[2].Value;
                var label = edge.Groups[3].Value.Trim();
                var dst = GetOrCreate(edge.Groups[4].Value);

                var conn = new DesignNode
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
                page.Nodes.Add(conn);
            }
            else
            {
                var m = NodeTokenRegex().Match(line.TrimEnd(';'));
                if (m.Success)
                    GetOrCreate(line);
            }
        }

        DesignLayoutEngine.AutoArrangeDiagram(page, leftToRight);
        return page;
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
