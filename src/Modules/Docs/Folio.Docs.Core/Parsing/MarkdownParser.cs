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
                if (quoteLines.Count > 0 && TryParseCalloutKind(quoteLines[0], out var calloutKind, out var restFirst))
                {
                    var bodyParts = new List<string>();
                    if (!string.IsNullOrWhiteSpace(restFirst)) bodyParts.Add(restFirst);
                    for (var q = 1; q < quoteLines.Count; q++)
                        if (!string.IsNullOrWhiteSpace(quoteLines[q])) bodyParts.Add(quoteLines[q]);
                    blocks.Add(new CalloutBlock(calloutKind, ParseInlines(string.Join(" ", bodyParts))));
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

            // GFM Table (header | row followed by |---| separator)
            if (trimmed.Contains('|', StringComparison.Ordinal) && i + 1 < lines.Length && IsTableSeparator(lines[i + 1].Trim()))
            {
                var headers = SplitTableRow(trimmed);
                i += 2;
                var rows = new List<IReadOnlyList<string>>();
                while (i < lines.Length)
                {
                    var rt = lines[i].Trim();
                    if (string.IsNullOrEmpty(rt) || !rt.Contains('|', StringComparison.Ordinal)) break;
                    rows.Add(SplitTableRow(rt));
                    i++;
                }
                blocks.Add(new TableBlock(headers, rows));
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

    public static IReadOnlyList<MarkdownInline> ParseInlines(string text)
    {
        var result = new List<MarkdownInline>();
        if (string.IsNullOrEmpty(text))
            return result;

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
                    result.Add(new HighlightInline(text[(i + 2)..end]));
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
                    result.Add(new StrikethroughInline(text[(i + 2)..end]));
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
                    result.Add(new BoldItalicInline(text[(i + 3)..end]));
                    i = end + 3;
                    continue;
                }
            }

            // Bold **...** or __...__
            if (i + 1 < text.Length && ((text[i] == '*' && text[i + 1] == '*') || (text[i] == '_' && text[i + 1] == '_')))
            {
                var delim = text.Substring(i, 2);
                var end = text.IndexOf(delim, i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    FlushPlain();
                    result.Add(new BoldInline(text[(i + 2)..end]));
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
                        result.Add(new ItalicInline(text[(i + 1)..end]));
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

    public static string ToPlainText(IReadOnlyList<MarkdownInline> inlines)
    {
        var sb = new StringBuilder();
        foreach (var inline in inlines)
        {
            sb.Append(inline switch
            {
                TextInline t => t.Text,
                BoldInline b => b.Text,
                ItalicInline it => it.Text,
                BoldItalicInline bi => bi.Text,
                StrikethroughInline st => st.Text,
                CodeInline c => c.Text,
                LinkInline lk => lk.Text,
                WikiLinkInline wl => wl.Display,
                FootnoteRefInline fn => $"[{fn.Id}]",
                HighlightInline hl => hl.Text,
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

    private static bool TryParseCalloutKind(string firstLine, out string kind, out string remainder)
    {
        kind = string.Empty;
        remainder = string.Empty;
        if (!firstLine.StartsWith("[!", StringComparison.Ordinal)) return false;
        var close = firstLine.IndexOf(']');
        if (close <= 2) return false;
        var rawKind = firstLine[2..close].Trim().ToUpperInvariant();
        if (rawKind is not ("NOTE" or "TIP" or "IMPORTANT" or "WARNING" or "CAUTION")) return false;
        kind = rawKind;
        remainder = firstLine[(close + 1)..].Trim();
        return true;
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
