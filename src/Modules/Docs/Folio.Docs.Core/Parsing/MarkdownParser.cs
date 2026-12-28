using System.Text;
using Folio.Docs.Core.Models;

namespace Folio.Docs.Core.Parsing;

/// <summary>
/// Lightweight, zero-dependency Markdown parser producing an immutable block/inline AST.
/// Supports headings, paragraphs, bullet/ordered lists, fenced code blocks, blockquotes,
/// horizontal rules, bold, italic, and inline code.
/// </summary>
public static class MarkdownParser
{
    public static IReadOnlyList<MarkdownBlock> Parse(string markdown)
    {
        if (string.IsNullOrEmpty(markdown))
            return Array.Empty<MarkdownBlock>();

        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var blocks = new List<MarkdownBlock>();
        var i = 0;

        // YAML Frontmatter (--- ... --- at start of file)
        if (lines.Length >= 3 && lines[0].Trim() == "---")
        {
            var endIdx = -1;
            for (var k = 1; k < Math.Min(lines.Length, 40); k++)
            {
                if (lines[k].Trim() is "---" or "...") { endIdx = k; break; }
            }
            if (endIdx > 1)
            {
                var fields = new List<KeyValuePair<string, string>>();
                for (var k = 1; k < endIdx; k++)
                {
                    var colon = lines[k].IndexOf(':');
                    if (colon > 0)
                    {
                        var key = lines[k][..colon].Trim();
                        var val = lines[k][(colon + 1)..].Trim().Trim('"', '\'');
                        if (!string.IsNullOrEmpty(key))
                            fields.Add(new KeyValuePair<string, string>(key, val));
                    }
                }
                if (fields.Count > 0)
                {
                    blocks.Add(new FrontmatterBlock(fields));
                    i = endIdx + 1;
                }
            }
        }

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.Trim();

            if (string.IsNullOrEmpty(trimmed))
            {
                i++;
                continue;
            }

            // Display math block ($$ ... $$)
            if (trimmed.StartsWith("$$", StringComparison.Ordinal))
            {
                if (trimmed.Length > 4 && trimmed.EndsWith("$$", StringComparison.Ordinal))
                {
                    blocks.Add(new MathBlock(trimmed[2..^2].Trim()));
                    i++;
                    continue;
                }
                var mathSb = new StringBuilder();
                var firstLineRest = trimmed[2..].Trim();
                if (!string.IsNullOrEmpty(firstLineRest)) mathSb.Append(firstLineRest);
                i++;
                while (i < lines.Length && !lines[i].Trim().EndsWith("$$", StringComparison.Ordinal))
                {
                    if (mathSb.Length > 0) mathSb.AppendLine();
                    mathSb.Append(lines[i]);
                    i++;
                }
                if (i < lines.Length)
                {
                    var closing = lines[i].Trim();
                    var beforeClose = closing.Length > 2 ? closing[..^2].Trim() : string.Empty;
                    if (!string.IsNullOrEmpty(beforeClose))
                    {
                        if (mathSb.Length > 0) mathSb.AppendLine();
                        mathSb.Append(beforeClose);
                    }
                    i++;
                }
                blocks.Add(new MathBlock(mathSb.ToString().Trim()));
                continue;
            }

            // Fenced code block
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                var lang = trimmed[3..].Trim();
                var sb = new StringBuilder();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    if (sb.Length > 0) sb.AppendLine();
                    sb.Append(lines[i]);
                    i++;
                }
                if (i < lines.Length) i++; // skip closing fence
                blocks.Add(new CodeBlock(lang, sb.ToString()));
                continue;
            }

            // Horizontal rule
            if (IsHorizontalRule(trimmed))
            {
                blocks.Add(new HorizontalRuleBlock());
                i++;
                continue;
            }

            // ATX Heading (# .. ######)
            if (trimmed[0] == '#')
            {
                var level = 0;
                while (level < trimmed.Length && level < 6 && trimmed[level] == '#')
                    level++;

                if (level < trimmed.Length && trimmed[level] == ' ')
                {
                    var text = trimmed[(level + 1)..].Trim();
                    blocks.Add(new HeadingBlock(level, ParseInlines(text)));
                    i++;
                    continue;
                }
            }

            // Blockquote or GitHub/Obsidian Callout (> [!NOTE], > [!TIP], > [!IMPORTANT], > [!WARNING], > [!CAUTION])
            if (trimmed.StartsWith('>'))
            {
                var quoteLines = new List<string>();
                while (i < lines.Length && lines[i].TrimStart().StartsWith('>'))
                {
                    quoteLines.Add(lines[i].TrimStart()[1..].Trim());
                    i++;
                }
                if (quoteLines.Count > 0 && TryParseCalloutHeader(quoteLines[0], out var calloutKind, out var calloutTitle, out var isCollapsible, out var defaultExpanded))
                {
                    var bodyParts = new List<string>();
                    for (var q = 1; q < quoteLines.Count; q++)
                        if (!string.IsNullOrWhiteSpace(quoteLines[q])) bodyParts.Add(quoteLines[q]);
                    if (bodyParts.Count == 0 && !string.IsNullOrWhiteSpace(calloutTitle))
                    {
                        bodyParts.Add(calloutTitle);
                        calloutTitle = null;
                    }
                    blocks.Add(new CalloutBlock(calloutKind, ParseInlines(string.Join(" ", bodyParts)), calloutTitle, isCollapsible, defaultExpanded));
                }
                else
                {
                    blocks.Add(new QuoteBlock(ParseInlines(string.Join(" ", quoteLines.Where(l => !string.IsNullOrEmpty(l))))));
                }
                continue;
            }

            // Footnote definition: [^id]: text
            if (TryParseFootnoteDef(trimmed, out var fnId, out var fnBody))
            {
                blocks.Add(new FootnoteDefinitionBlock(fnId, ParseInlines(fnBody)));
                i++;
                continue;
            }

            // GFM Table (header | row followed by |---| separator with optional alignment colons)
            if (trimmed.Contains('|', StringComparison.Ordinal) && i + 1 < lines.Length && IsTableSeparator(lines[i + 1].Trim()))
            {
                var headers = SplitTableRow(trimmed);
                var alignments = ParseTableAlignments(lines[i + 1].Trim(), headers.Count);
                i += 2;
                var rows = new List<IReadOnlyList<string>>();
                while (i < lines.Length)
                {
                    var rt = lines[i].Trim();
                    if (string.IsNullOrEmpty(rt) || !rt.Contains('|', StringComparison.Ordinal)) break;
                    rows.Add(SplitTableRow(rt));
                    i++;
                }
                blocks.Add(new TableBlock(headers, rows, alignments));
                continue;
            }

            // Task list (- [ ] or - [x])
            if (IsTaskLine(trimmed))
            {
                var items = new List<TaskListItem>();
                while (i < lines.Length && IsTaskLine(lines[i].Trim()))
                {
                    var t = lines[i].Trim();
                    var isChecked = t[3] is 'x' or 'X';
                    items.Add(new TaskListItem(isChecked, ParseInlines(t[6..].Trim())));
                    i++;
                }
                blocks.Add(new TaskListBlock(items));
                continue;
            }

            // Standalone Obsidian transclusion: ![[Note]] or ![[Note#Heading]]
            if (trimmed.StartsWith("![[", StringComparison.Ordinal) && trimmed.EndsWith("]]", StringComparison.Ordinal) && trimmed.Length > 5)
            {
                var (tTarget, tHeading) = SplitTransclusionTarget(trimmed[3..^2]);
                if (!string.IsNullOrWhiteSpace(tTarget))
                {
                    blocks.Add(new TransclusionBlock(tTarget, tHeading));
                    i++;
                    continue;
                }
            }

            // Standalone image: ![alt](src)
            if (trimmed.StartsWith("![", StringComparison.Ordinal))
            {
                var closeB = trimmed.IndexOf("](", 2, StringComparison.Ordinal);
                var closeP = closeB > 0 ? trimmed.LastIndexOf(')') : -1;
                if (closeB > 0 && closeP == trimmed.Length - 1)
                {
                    blocks.Add(new ImageBlock(trimmed[2..closeB], trimmed[(closeB + 2)..closeP].Trim()));
                    i++;
                    continue;
                }
            }

            // Bullet list (preserving nesting levels from leading spaces)
            if (IsBulletLine(trimmed))
            {
                var items = new List<IReadOnlyList<MarkdownInline>>();
                var indents = new List<int>();
                while (i < lines.Length)
                {
                    var cur = lines[i].Trim();
                    if (!IsBulletLine(cur) || IsHorizontalRule(cur) || IsTaskLine(cur))
                        break;
                    var spaces = CountLeadingSpaces(lines[i]);
                    indents.Add(Math.Clamp(spaces / 2, 0, 3));
                    items.Add(ParseInlines(cur[2..].Trim()));
                    i++;
                }
                blocks.Add(new BulletListBlock(items, indents.Any(l => l > 0) ? indents : null));
                continue;
            }

            // Ordered list
            if (TryStripOrderedPrefix(trimmed, out _))
            {
                var items = new List<IReadOnlyList<MarkdownInline>>();
                var indents = new List<int>();
                while (i < lines.Length && TryStripOrderedPrefix(lines[i].Trim(), out var rest))
                {
                    var spaces = CountLeadingSpaces(lines[i]);
                    indents.Add(Math.Clamp(spaces / 2, 0, 3));
                    items.Add(ParseInlines(rest));
                    i++;
                }
                blocks.Add(new OrderedListBlock(items, indents.Any(l => l > 0) ? indents : null));
                continue;
            }

            // Paragraph (consecutive plain lines)
            var para = new StringBuilder();
            while (i < lines.Length)
            {
                var cur = lines[i].Trim();
                if (string.IsNullOrEmpty(cur) ||
                    cur.StartsWith("```", StringComparison.Ordinal) ||
                    cur.StartsWith("$$", StringComparison.Ordinal) ||
                    cur.StartsWith('>') ||
                    IsHorizontalRule(cur) ||
                    IsHeadingLine(cur) ||
                    IsTaskLine(cur) ||
                    IsBulletLine(cur) ||
                    (cur.Contains('|', StringComparison.Ordinal) && i + 1 < lines.Length && IsTableSeparator(lines[i + 1].Trim())) ||
                    TryStripOrderedPrefix(cur, out _))
                {
                    break;
                }

                if (para.Length > 0) para.Append(' ');
                para.Append(cur);
                i++;
            }
            if (para.Length > 0)
                blocks.Add(new ParagraphBlock(ParseInlines(para.ToString())));
        }

        return blocks;
    }

    public static IReadOnlyList<MarkdownInline> ParseInlines(string text) => ParseInlines(text, depth: 0);

    private static List<MarkdownInline> ParseInlines(string text, int depth)
    {
        var result = new List<MarkdownInline>();
        if (string.IsNullOrEmpty(text))
            return result;

        if (depth >= 6)
        {
            result.Add(new TextInline(text));
            return result;
        }

        IReadOnlyList<MarkdownInline>? ParseNestedChildren(string inner)
        {
            var kids = ParseInlines(inner, depth + 1);
            return kids.Count == 1 && kids[0] is TextInline ? null : kids;
        }

        var plain = new StringBuilder();
        var i = 0;

        void FlushPlain()
        {
            if (plain.Length == 0) return;
            result.Add(new TextInline(plain.ToString()));
            plain.Clear();
        }

        while (i < text.Length)
        {
            // Inline code `...`
            if (text[i] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    FlushPlain();
                    result.Add(new CodeInline(text[(i + 1)..end]));
                    i = end + 1;
                    continue;
                }
            }

            // Inline Obsidian Transclusion ![[Note]] or ![[Note#Heading]]
            if (i + 2 < text.Length && text[i] == '!' && text[i + 1] == '[' && text[i + 2] == '[')
            {
                var closeTr = text.IndexOf("]]", i + 3, StringComparison.Ordinal);
                if (closeTr > i + 3)
                {
                    var (tTarget, tHeading) = SplitTransclusionTarget(text[(i + 3)..closeTr]);
                    if (!string.IsNullOrWhiteSpace(tTarget))
                    {
                        FlushPlain();
                        result.Add(new TransclusionInline(tTarget, tHeading));
                        i = closeTr + 2;
                        continue;
                    }
                }
            }

            // Inline image ![alt](src)
            if (i + 1 < text.Length && text[i] == '!' && text[i + 1] == '[')
            {
                var closeBracket = text.IndexOf(']', i + 2);
                if (closeBracket >= i + 2 && closeBracket + 1 < text.Length && text[closeBracket + 1] == '(')
                {
                    var closeParen = text.IndexOf(')', closeBracket + 2);
                    if (closeParen > closeBracket + 2)
                    {
                        FlushPlain();
                        result.Add(new ImageInline(text[(i + 2)..closeBracket], text[(closeBracket + 2)..closeParen].Trim()));
                        i = closeParen + 1;
                        continue;
                    }
                }
            }

            // WikiLink [[Target]] or [[Target|Display]]
            if (i + 1 < text.Length && text[i] == '[' && text[i + 1] == '[')
            {
                var closeWiki = text.IndexOf("]]", i + 2, StringComparison.Ordinal);
                if (closeWiki > i + 2)
                {
                    FlushPlain();
                    var inner = text[(i + 2)..closeWiki];
                    var pipe = inner.IndexOf('|');
                    var target = pipe > 0 ? inner[..pipe].Trim() : inner.Trim();
                    var display = pipe > 0 ? inner[(pipe + 1)..].Trim() : target;
                    result.Add(new WikiLinkInline(target, string.IsNullOrEmpty(display) ? target : display));
                    i = closeWiki + 2;
                    continue;
                }
            }

            // Footnote reference [^id]
            if (i + 2 < text.Length && text[i] == '[' && text[i + 1] == '^')
            {
                var closeFn = text.IndexOf(']', i + 2);
                if (closeFn > i + 2)
                {
                    FlushPlain();
                    result.Add(new FootnoteRefInline(text[(i + 2)..closeFn].Trim()));
                    i = closeFn + 1;
                    continue;
                }
            }

            // Link [label](url)
            if (text[i] == '[')
            {
                var closeBracket = text.IndexOf(']', i + 1);
                if (closeBracket > i + 1 && closeBracket + 1 < text.Length && text[closeBracket + 1] == '(')
                {
                    var closeParen = text.IndexOf(')', closeBracket + 2);
                    if (closeParen > closeBracket + 2)
                    {
                        FlushPlain();
                        result.Add(new LinkInline(text[(i + 1)..closeBracket], text[(closeBracket + 2)..closeParen]));
                        i = closeParen + 1;
                        continue;
                    }
                }
            }

            // Highlight ==...==
            if (i + 1 < text.Length && text[i] == '=' && text[i + 1] == '=')
            {
                var end = text.IndexOf("==", i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    FlushPlain();
                    var inner = text[(i + 2)..end];
                    result.Add(new HighlightInline(inner, ParseNestedChildren(inner)));
                    i = end + 2;
                    continue;
                }
            }

            // Inline LaTeX math $...$ (avoid currency like "$100 " followed by space before closing $)
            if (text[i] == '$' && (i + 1 < text.Length && text[i + 1] != '$' && !char.IsWhiteSpace(text[i + 1])))
            {
                var end = text.IndexOf('$', i + 1);
                if (end > i + 1 && !char.IsWhiteSpace(text[end - 1]))
                {
                    var candidate = text[(i + 1)..end];
                    if (!candidate.Contains('\n'))
                    {
                        FlushPlain();
                        result.Add(new MathInline(candidate));
                        i = end + 1;
                        continue;
                    }
                }
            }

            // Strikethrough ~~...~~
            if (i + 1 < text.Length && text[i] == '~' && text[i + 1] == '~')
            {
                var end = text.IndexOf("~~", i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    FlushPlain();
                    var inner = text[(i + 2)..end];
                    result.Add(new StrikethroughInline(inner, ParseNestedChildren(inner)));
                    i = end + 2;
                    continue;
                }
            }

            // Subscript ~...~
            if (text[i] == '~' && (i + 1 < text.Length && text[i + 1] != '~' && !char.IsWhiteSpace(text[i + 1])))
            {
                var end = text.IndexOf('~', i + 1);
                if (end > i + 1 && !char.IsWhiteSpace(text[end - 1]) && end - i <= 24)
                {
                    FlushPlain();
                    result.Add(new SubscriptInline(text[(i + 1)..end]));
                    i = end + 1;
                    continue;
                }
            }

            // Superscript ^...^
            if (text[i] == '^' && (i + 1 < text.Length && !char.IsWhiteSpace(text[i + 1])))
            {
                var end = text.IndexOf('^', i + 1);
                if (end > i + 1 && !char.IsWhiteSpace(text[end - 1]) && end - i <= 24)
                {
                    FlushPlain();
                    result.Add(new SuperscriptInline(text[(i + 1)..end]));
                    i = end + 1;
                    continue;
                }
            }

            // Bold+Italic ***...***
            if (i + 2 < text.Length && text[i] == '*' && text[i + 1] == '*' && text[i + 2] == '*')
            {
                var end = text.IndexOf("***", i + 3, StringComparison.Ordinal);
                if (end > i + 3)
                {
                    FlushPlain();
                    var inner = text[(i + 3)..end];
                    result.Add(new BoldItalicInline(inner, ParseNestedChildren(inner)));
                    i = end + 3;
                    continue;
                }
            }

            // Bold **...** or __...__ (supports nested *italic* inside **bold *italic***!)
            if (i + 1 < text.Length && ((text[i] == '*' && text[i + 1] == '*') || (text[i] == '_' && text[i + 1] == '_')))
            {
                var delim = text.Substring(i, 2);
                var end = FindClosingDoubleDelimiter(text, i + 2, delim);
                if (end > i + 2)
                {
                    FlushPlain();
                    var inner = text[(i + 2)..end];
                    result.Add(new BoldInline(inner, ParseNestedChildren(inner)));
                    i = end + 2;
                    continue;
                }
            }

            // Italic *...* or _..._ (enforce word boundaries on '_' so snake_case_identifiers stay intact)
            if (text[i] is '*' or '_')
            {
                var delim = text[i];
                var validOpen = delim == '*' || i == 0 || !char.IsLetterOrDigit(text[i - 1]);
                if (validOpen)
                {
                    var end = text.IndexOf(delim, i + 1);
                    while (end > i + 1 && delim == '_' && end + 1 < text.Length && char.IsLetterOrDigit(text[end + 1]))
                        end = text.IndexOf(delim, end + 1);

                    if (end > i + 1 && (delim == '*' || end + 1 >= text.Length || !char.IsLetterOrDigit(text[end + 1])))
                    {
                        FlushPlain();
                        var inner = text[(i + 1)..end];
                        result.Add(new ItalicInline(inner, ParseNestedChildren(inner)));
                        i = end + 1;
                        continue;
                    }
                }
            }

            plain.Append(text[i++]);
        }

        FlushPlain();
        return result;
    }

    private static int FindClosingDoubleDelimiter(string text, int startIndex, string delim)
    {
        var ch = delim[0];
        var idx = text.IndexOf(delim, startIndex, StringComparison.Ordinal);
        while (idx >= 0)
        {
            // Handle **bold *italic*** where three consecutive stars end inner * then outer **
            if (idx + 2 < text.Length && text[idx + 2] == ch)
                return idx + 1;
            return idx;
        }
        return -1;
    }

    public static string ToPlainText(IReadOnlyList<MarkdownInline> inlines)
    {
        var sb = new StringBuilder();
        foreach (var inline in inlines)
        {
            sb.Append(inline switch
            {
                TextInline t => t.Text,
                BoldInline b => b.Children is { Count: > 0 } ? ToPlainText(b.Children) : b.Text,
                ItalicInline it => it.Children is { Count: > 0 } ? ToPlainText(it.Children) : it.Text,
                BoldItalicInline bi => bi.Children is { Count: > 0 } ? ToPlainText(bi.Children) : bi.Text,
                StrikethroughInline st => st.Children is { Count: > 0 } ? ToPlainText(st.Children) : st.Text,
                CodeInline c => c.Text,
                LinkInline lk => lk.Text,
                WikiLinkInline wl => wl.Display,
                ImageInline img => img.AltText,
                TransclusionInline tr => tr.Heading is not null ? $"{tr.Target}#{tr.Heading}" : tr.Target,
                FootnoteRefInline fn => $"[{fn.Id}]",
                HighlightInline hl => hl.Children is { Count: > 0 } ? ToPlainText(hl.Children) : hl.Text,
                SuperscriptInline sup => sup.Text,
                SubscriptInline sub => sub.Text,
                MathInline m => m.Expression,
                _ => string.Empty
            });
        }
        return sb.ToString();
    }

    public static DocumentStats ComputeStats(string markdown)
    {
        if (string.IsNullOrEmpty(markdown))
            return new DocumentStats(0, 0, 1, 0);

        var words = 0;
        var inWord = false;
        var lines = 1;
        foreach (var ch in markdown)
        {
            if (ch == '\n') lines++;
            if (char.IsLetterOrDigit(ch))
            {
                if (!inWord) { words++; inWord = true; }
            }
            else if (ch is not ('\'' or '-'))
            {
                inWord = false;
            }
        }

        var minutes = words == 0 ? 0 : Math.Max(1, (int)Math.Ceiling(words / 200.0));
        return new DocumentStats(words, markdown.Length, lines, minutes);
    }

    private static int CountLeadingSpaces(string line)
    {
        var count = 0;
        foreach (var ch in line)
        {
            if (ch == ' ') count++;
            else if (ch == '\t') count += 2;
            else break;
        }
        return count;
    }

    private static bool TryParseCalloutHeader(string firstLine, out string kind, out string? title, out bool isCollapsible, out bool defaultExpanded)
    {
        kind = string.Empty;
        title = null;
        isCollapsible = false;
        defaultExpanded = true;
        if (!firstLine.StartsWith("[!", StringComparison.Ordinal)) return false;
        var close = firstLine.IndexOf(']');
        if (close <= 2) return false;
        var rawKind = firstLine[2..close].Trim().ToUpperInvariant();
        if (rawKind is not ("NOTE" or "TIP" or "IMPORTANT" or "WARNING" or "CAUTION")) return false;
        kind = rawKind;
        var rest = firstLine[(close + 1)..];
        if (rest.StartsWith('-'))
        {
            isCollapsible = true;
            defaultExpanded = false;
            rest = rest[1..];
        }
        else if (rest.StartsWith('+'))
        {
            isCollapsible = true;
            defaultExpanded = true;
            rest = rest[1..];
        }
        var trimmedTitle = rest.Trim();
        title = string.IsNullOrEmpty(trimmedTitle) ? null : trimmedTitle;
        return true;
    }

    private static (string Target, string? Heading) SplitTransclusionTarget(string raw)
    {
        var inner = raw.Trim();
        var pipe = inner.IndexOf('|');
        if (pipe >= 0) inner = inner[..pipe].Trim();
        var hash = inner.IndexOf('#');
        if (hash > 0)
            return (inner[..hash].Trim(), inner[(hash + 1)..].Trim());
        return (inner, null);
    }

    private static List<TableColumnAlignment> ParseTableAlignments(string separatorLine, int colCount)
    {
        var cells = SplitTableRow(separatorLine);
        var list = new List<TableColumnAlignment>(colCount);
        for (var c = 0; c < colCount; c++)
        {
            var token = c < cells.Count ? cells[c].Trim() : string.Empty;
            var left = token.StartsWith(':');
            var right = token.EndsWith(':');
            if (left && right) list.Add(TableColumnAlignment.Center);
            else if (right) list.Add(TableColumnAlignment.Right);
            else list.Add(TableColumnAlignment.Left);
        }
        return list;
    }

    public static string? ResolveTransclusion(string target, string? heading, string? baseDirectory, ISet<string>? visitedPaths = null)
    {
        if (string.IsNullOrWhiteSpace(target) || string.IsNullOrWhiteSpace(baseDirectory) || !Directory.Exists(baseDirectory))
            return null;

        var cleanTarget = target.Trim();
        string? matchedPath = null;
        var direct = Path.Combine(baseDirectory, cleanTarget.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? cleanTarget : cleanTarget + ".md");
        if (File.Exists(direct))
        {
            matchedPath = Path.GetFullPath(direct);
        }
        else
        {
            var wantedName = Path.GetFileNameWithoutExtension(cleanTarget);
            foreach (var f in Directory.EnumerateFiles(baseDirectory, "*.md", SearchOption.AllDirectories).Take(400))
            {
                if (string.Equals(Path.GetFileNameWithoutExtension(f), wantedName, StringComparison.OrdinalIgnoreCase))
                {
                    matchedPath = Path.GetFullPath(f);
                    break;
                }
            }
        }

        if (matchedPath is null) return null;
        if (visitedPaths is not null && !visitedPaths.Add(matchedPath))
            return null; // cycle guard

        var content = File.ReadAllText(matchedPath);
        if (string.IsNullOrWhiteSpace(heading))
            return content;

        var lines = content.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var sb = new StringBuilder();
        var capturing = false;
        var headingLevel = 0;
        foreach (var line in lines)
        {
            var t = line.Trim();
            if (IsHeadingLine(t))
            {
                var lvl = 0;
                while (lvl < t.Length && lvl < 6 && t[lvl] == '#') lvl++;
                var title = ToPlainText(ParseInlines(t[(lvl + 1)..].Trim()));
                if (!capturing)
                {
                    if (string.Equals(title, heading.Trim(), StringComparison.OrdinalIgnoreCase))
                    {
                        capturing = true;
                        headingLevel = lvl;
                        sb.AppendLine(line);
                    }
                    continue;
                }
                else if (lvl <= headingLevel)
                {
                    break;
                }
            }
            if (capturing) sb.AppendLine(line);
        }
        return sb.Length > 0 ? sb.ToString().TrimEnd() : content;
    }

    private static bool TryParseFootnoteDef(string trimmed, out string id, out string body)
    {
        id = string.Empty;
        body = string.Empty;
        if (!trimmed.StartsWith("[^", StringComparison.Ordinal)) return false;
        var close = trimmed.IndexOf("]:", 2, StringComparison.Ordinal);
        if (close <= 2) return false;
        id = trimmed[2..close].Trim();
        body = trimmed[(close + 2)..].Trim();
        return !string.IsNullOrEmpty(id);
    }

    private static bool IsHorizontalRule(string trimmed)
        => trimmed.Length >= 3 &&
           (trimmed.All(c => c is '-' or ' ') && trimmed.Count(c => c == '-') >= 3 ||
            trimmed.All(c => c is '*' or ' ') && trimmed.Count(c => c == '*') >= 3);

    private static bool IsHeadingLine(string trimmed)
    {
        var level = 0;
        while (level < trimmed.Length && level < 6 && trimmed[level] == '#') level++;
        return level > 0 && level < trimmed.Length && trimmed[level] == ' ';
    }

    public static IReadOnlyList<TocHeading> ExtractToc(string markdown)
    {
        if (string.IsNullOrEmpty(markdown)) return Array.Empty<TocHeading>();
        var lines = markdown.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        var toc = new List<TocHeading>();
        var inCode = false;
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith("```", StringComparison.Ordinal)) { inCode = !inCode; continue; }
            if (inCode || !IsHeadingLine(trimmed)) continue;
            var level = 0;
            while (level < 6 && level < trimmed.Length && trimmed[level] == '#') level++;
            toc.Add(new TocHeading(ToPlainText(ParseInlines(trimmed[(level + 1)..].Trim())), level, i));
        }
        return toc;
    }

    private static bool IsTaskLine(string trimmed)
        => trimmed.Length >= 6 &&
           (trimmed.StartsWith("- [ ] ", StringComparison.Ordinal) ||
            trimmed.StartsWith("- [x] ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("* [ ] ", StringComparison.Ordinal) ||
            trimmed.StartsWith("* [x] ", StringComparison.OrdinalIgnoreCase));

    private static bool IsTableSeparator(string trimmed)
        => trimmed.Contains('|', StringComparison.Ordinal) &&
           trimmed.Contains('-', StringComparison.Ordinal) &&
           trimmed.All(c => c is '|' or '-' or ':' or ' ');

    private static List<string> SplitTableRow(string row)
    {
        var inner = row.Trim();
        if (inner.StartsWith('|')) inner = inner[1..];
        if (inner.EndsWith('|')) inner = inner[..^1];
        return inner.Split('|').Select(c => c.Trim()).ToList();
    }

    private static bool IsBulletLine(string trimmed)
        => trimmed.Length >= 2 && (trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal));

    private static bool TryStripOrderedPrefix(string trimmed, out string rest)
    {
        rest = string.Empty;
        var i = 0;
        while (i < trimmed.Length && char.IsAsciiDigit(trimmed[i])) i++;
        if (i == 0 || i + 1 >= trimmed.Length || trimmed[i] != '.' || trimmed[i + 1] != ' ')
            return false;
        rest = trimmed[(i + 2)..].Trim();
        return true;
    }
}
