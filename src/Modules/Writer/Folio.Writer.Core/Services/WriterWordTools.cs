using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Folio.Writer.Core.Models;

namespace Folio.Writer.Core.Services;

public sealed record SpellIssue(
    string BlockId,
    string Word,
    int Index,
    IReadOnlyList<string> Suggestions,
    int? TableRow = null,
    int? TableCol = null);

/// <summary>
/// MS Word Power Tools engine for Folio Writer:
/// - Document Themes & Global Style Sheet updates
/// - Smart Typography & AutoCorrect
/// - Case conversion, Paragraph/Table sorting & Table cell merge
/// - Dynamic Cross-References, Captions, List of Figures & Alphabetical Back-of-Book Index
/// - Cover Page generator
/// - Document Compare & Redline (.docx vs .docx -> native Track Changes)
/// - Zero-dependency Offline Spell-Checker with morphology + Levenshtein suggestions + Custom Dictionary
/// </summary>
public static partial class WriterWordTools
{
    public static IReadOnlyList<WriterStyleTheme> BuiltInThemes { get; } =
    [
        new("Modern", "Segoe UI", "Segoe UI", 11.5, "#0F172A", "#111827", "#4F46E5", 1.45),
        new("Classic Book", "Georgia", "Georgia", 11.5, "#1C1917", "#1C1917", "#92400E", 1.55),
        new("Academic APA", "Times New Roman", "Times New Roman", 12.0, "#000000", "#000000", "#1E3A8A", 2.0),
        new("Executive", "Inter", "Inter", 11.0, "#0F172A", "#1E293B", "#0284C7", 1.35),
        new("Minimalist", "Segoe UI", "Georgia", 11.5, "#18181B", "#27272A", "#059669", 1.50)
    ];

    public static IReadOnlyList<(string Glyph, string Label)> CommonSymbols { get; } =
    [
        ("—", "Em Dash"), ("–", "En Dash"), ("…", "Ellipsis"), ("©", "Copyright"),
        ("®", "Registered"), ("™", "Trademark"), ("§", "Section"), ("¶", "Pilcrow"),
        ("†", "Dagger"), ("‡", "Double Dagger"), ("•", "Bullet"), ("°", "Degree"),
        ("±", "Plus-Minus"), ("×", "Multiply"), ("÷", "Divide"), ("≤", "Less/Eq"),
        ("≥", "Greater/Eq"), ("≠", "Not Eq"), ("≈", "Approx"), ("∞", "Infinity"),
        ("√", "Sqrt"), ("π", "Pi"), ("α", "Alpha"), ("β", "Beta"),
        ("Δ", "Delta"), ("Σ", "Sigma"), ("Ω", "Omega"), ("→", "Arrow Right"),
        ("←", "Arrow Left"), ("↔", "Double Arrow"), ("✓", "Check"), ("✦", "Scene Star")
    ];

    public static void ApplyTheme(WriterDocumentModel doc, string themeName)
    {
        var theme = BuiltInThemes.FirstOrDefault(t => string.Equals(t.Name, themeName, StringComparison.OrdinalIgnoreCase))
            ?? BuiltInThemes[0];

        doc.ThemeName = theme.Name;
        doc.LineSpacing = theme.LineSpacing;
        foreach (var b in doc.Blocks)
        {
            if (b.Kind is WriterBlockKind.Divider or WriterBlockKind.PageBreak or WriterBlockKind.Image) continue;
            var isHeading = b.Kind is WriterBlockKind.Title or WriterBlockKind.Subtitle or WriterBlockKind.Heading1 or WriterBlockKind.Heading2 or WriterBlockKind.Heading3;
            b.FontFamily = isHeading ? theme.HeadingFont : theme.BodyFont;
            b.TextColorHex = isHeading ? theme.HeadingColorHex : theme.BodyColorHex;
            if (b.Kind is WriterBlockKind.Paragraph or WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem)
                b.FontSize = theme.BodySize;
        }
    }

    public static int ModifyStyleGlobally(
        WriterDocumentModel doc,
        WriterBlockKind kind,
        string fontFamily,
        double fontSize,
        string colorHex,
        bool bold,
        bool italic)
    {
        var count = 0;
        foreach (var b in doc.Blocks)
        {
            if (b.Kind != kind) continue;
            b.FontFamily = fontFamily;
            b.FontSize = fontSize;
            b.TextColorHex = colorHex;
            b.Bold = bold;
            b.Italic = italic;
            count++;
        }
        return count;
    }

    public static string ApplySmartTypography(string input, IReadOnlyDictionary<string, string>? customAutoCorrect = null)
    {
        if (string.IsNullOrEmpty(input)) return input;
        var s = input
            .Replace("---", "—", StringComparison.Ordinal)
            .Replace("--", "—", StringComparison.Ordinal)
            .Replace("...", "…", StringComparison.Ordinal)
            .Replace("(c)", "©", StringComparison.OrdinalIgnoreCase)
            .Replace("(tm)", "™", StringComparison.OrdinalIgnoreCase)
            .Replace("(r)", "®", StringComparison.OrdinalIgnoreCase)
            .Replace("1/2", "½", StringComparison.Ordinal)
            .Replace("1/4", "¼", StringComparison.Ordinal)
            .Replace("3/4", "¾", StringComparison.Ordinal)
            .Replace("->", "→", StringComparison.Ordinal)
            .Replace("<-", "←", StringComparison.Ordinal);

        // Straight double quotes -> balanced typographic curly quotes
        if (s.Contains('"'))
        {
            var sb = new StringBuilder(s.Length);
            for (var i = 0; i < s.Length; i++)
            {
                if (s[i] == '"')
                {
                    var isOpen = i == 0 || char.IsWhiteSpace(s[i - 1]) || s[i - 1] is '(' or '[' or '{' or '—';
                    sb.Append(isOpen ? '“' : '”');
                }
                else
                {
                    sb.Append(s[i]);
                }
            }
            s = sb.ToString();
        }

        if (customAutoCorrect is { Count: > 0 })
        {
            foreach (var kv in customAutoCorrect)
            {
                if (!string.IsNullOrEmpty(kv.Key))
                    s = Regex.Replace(s, $@"\b{Regex.Escape(kv.Key)}\b", kv.Value, RegexOptions.IgnoreCase);
            }
        }
        return s;
    }

    public static string ConvertCase(string text, TextCaseKind kind)
    {
        if (string.IsNullOrEmpty(text)) return text;
        return kind switch
        {
            TextCaseKind.Upper => text.ToUpper(CultureInfo.CurrentCulture),
            TextCaseKind.Lower => text.ToLower(CultureInfo.CurrentCulture),
            TextCaseKind.Title => CultureInfo.CurrentCulture.TextInfo.ToTitleCase(text.ToLower(CultureInfo.CurrentCulture)),
            TextCaseKind.Sentence => ToSentenceCase(text),
            TextCaseKind.Toggle => new string(text.Select(c => char.IsUpper(c) ? char.ToLower(c, CultureInfo.CurrentCulture) : char.ToUpper(c, CultureInfo.CurrentCulture)).ToArray()),
            _ => text
        };
    }

    private static string ToSentenceCase(string text)
    {
        var sb = new StringBuilder(text.Length);
        var capNext = true;
        foreach (var ch in text)
        {
            if (capNext && char.IsLetter(ch))
            {
                sb.Append(char.ToUpper(ch, CultureInfo.CurrentCulture));
                capNext = false;
            }
            else
            {
                sb.Append(char.ToLower(ch, CultureInfo.CurrentCulture));
                if (ch is '.' or '!' or '?' or '\n') capNext = true;
            }
        }
        return sb.ToString();
    }

    public static int SortParagraphs(WriterDocumentModel doc, int startIndex, int count, bool descending = false)
    {
        if (startIndex < 0 || count < 2 || startIndex + count > doc.Blocks.Count) return 0;
        var slice = doc.Blocks.GetRange(startIndex, count);
        var ordered = descending
            ? slice.OrderByDescending(b => b.Text, StringComparer.OrdinalIgnoreCase).ToList()
            : slice.OrderBy(b => b.Text, StringComparer.OrdinalIgnoreCase).ToList();
        doc.Blocks.RemoveRange(startIndex, count);
        doc.Blocks.InsertRange(startIndex, ordered);
        return ordered.Count;
    }

    public static void SortTableRows(WriterBlock table, int columnIndex, bool descending = false)
    {
        if (table.Kind != WriterBlockKind.Table || table.TableRows.Count <= 1) return;
        var startRow = table.TableHasHeaderRow ? 1 : 0;
        var body = table.TableRows.Skip(startRow).ToList();

        int CompareRows(List<string> a, List<string> b)
        {
            var sa = columnIndex < a.Count ? a[columnIndex].Trim() : string.Empty;
            var sb = columnIndex < b.Count ? b[columnIndex].Trim() : string.Empty;
            var naOk = double.TryParse(sa.Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out var na);
            var nbOk = double.TryParse(sb.Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal), NumberStyles.Float, CultureInfo.InvariantCulture, out var nb);
            var cmp = (naOk && nbOk) ? na.CompareTo(nb) : StringComparer.OrdinalIgnoreCase.Compare(sa, sb);
            return descending ? -cmp : cmp;
        }

        body.Sort(CompareRows);
        var rebuilt = new List<List<string>>(table.TableRows.Count);
        if (table.TableHasHeaderRow) rebuilt.Add(table.TableRows[0]);
        rebuilt.AddRange(body);
        table.TableRows = rebuilt;
    }

    public static bool MergeAdjacentTableCells(WriterBlock table, int rowIndex, int colIndex)
    {
        if (table.Kind != WriterBlockKind.Table || rowIndex < 0 || rowIndex >= table.TableRows.Count) return false;
        var row = table.TableRows[rowIndex];
        if (colIndex < 0 || colIndex + 1 >= row.Count) return false;
        var combined = string.Join(" ", new[] { row[colIndex], row[colIndex + 1] }.Where(x => !string.IsNullOrWhiteSpace(x))).Trim();
        row[colIndex] = combined;
        row[colIndex + 1] = string.Empty;
        return true;
    }

    [GeneratedRegex(@"\{\{ref:([^}]+)\}\}", RegexOptions.IgnoreCase)]
    private static partial Regex CrossRefRegex();

    /// <summary>
    /// Refreshes numbered Figure/Table captions and resolves dynamic {{ref:...}} cross-references.
    /// </summary>
    public static int RefreshCrossReferencesAndCaptions(WriterDocumentModel doc)
    {
        var sectionNum = 0;
        var figNum = 0;
        var tblNum = 0;
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var b in doc.Blocks)
        {
            if (b.Kind is WriterBlockKind.Heading1 or WriterBlockKind.Heading2)
            {
                sectionNum++;
                var label = $"Section {sectionNum}: {b.Text.Trim()}";
                map[$"Section {sectionNum}"] = label;
                if (!string.IsNullOrWhiteSpace(b.BookmarkName))
                    map[b.BookmarkName] = label;
                if (!string.IsNullOrWhiteSpace(b.Text))
                    map[b.Text.Trim()] = label;
            }
            else if (b.Kind == WriterBlockKind.Image)
            {
                figNum++;
                b.CaptionLabel = $"Figure {figNum}";
                var label = string.IsNullOrWhiteSpace(b.ImageCaption) ? $"Figure {figNum}" : $"Figure {figNum}: {b.ImageCaption.Trim()}";
                map[$"Figure {figNum}"] = label;
                if (!string.IsNullOrWhiteSpace(b.BookmarkName)) map[b.BookmarkName] = label;
            }
            else if (b.Kind == WriterBlockKind.Table)
            {
                tblNum++;
                b.CaptionLabel = $"Table {tblNum}";
                map[$"Table {tblNum}"] = $"Table {tblNum}";
                if (!string.IsNullOrWhiteSpace(b.BookmarkName)) map[b.BookmarkName] = $"Table {tblNum}";
            }
        }

        var updated = 0;
        foreach (var b in doc.Blocks)
        {
            if (string.IsNullOrEmpty(b.Text) || !b.Text.Contains("{{ref:", StringComparison.OrdinalIgnoreCase)) continue;
            string ReplaceRefs(string input) => CrossRefRegex().Replace(input, m =>
            {
                var key = m.Groups[1].Value.Trim();
                if (map.TryGetValue(key, out var target))
                {
                    updated++;
                    return target;
                }
                return m.Value;
            });
            b.TransformTextPreservingRuns(ReplaceRefs);
        }
        return updated;
    }

    /// <summary>
    /// Compiles an alphabetical Back-of-Book Index from all marked IndexEntries with estimated page references.
    /// </summary>
    public static List<WriterBlock> BuildAlphabeticalIndex(WriterDocumentModel doc)
    {
        var pageByBlockId = EstimatePageNumbersByBlock(doc);
        var grouped = doc.IndexEntries
            .GroupBy(e => e.Term.Trim(), StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var blocks = new List<WriterBlock>
        {
            WriterBlock.Create(WriterBlockKind.PageBreak),
            WriterBlock.Create(WriterBlockKind.Heading1, "Index")
        };

        if (grouped.Count == 0)
        {
            blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, "No index terms marked yet. Use References → Mark Index Entry to add terms."));
            return blocks;
        }

        char? currentLetter = null;
        foreach (var g in grouped)
        {
            var first = char.ToUpperInvariant(g.Key[0]);
            if (first != currentLetter)
            {
                currentLetter = first;
                blocks.Add(WriterBlock.Create(WriterBlockKind.Heading3, first.ToString()));
            }
            var pages = g.Select(e => pageByBlockId.GetValueOrDefault(e.BlockId, 1))
                .Distinct()
                .OrderBy(p => p)
                .Select(p => p.ToString(CultureInfo.InvariantCulture));
            blocks.Add(WriterBlock.Create(WriterBlockKind.Paragraph, $"{g.Key} .......... p. {string.Join(", ", pages)}"));

            foreach (var sub in g.Where(e => !string.IsNullOrWhiteSpace(e.SubTerm))
                .GroupBy(e => e.SubTerm!.Trim(), StringComparer.OrdinalIgnoreCase)
                .OrderBy(sg => sg.Key, StringComparer.OrdinalIgnoreCase))
            {
                var subPages = sub.Select(e => pageByBlockId.GetValueOrDefault(e.BlockId, 1))
                    .Distinct()
                    .OrderBy(p => p)
                    .Select(p => p.ToString(CultureInfo.InvariantCulture));
                var subBlock = WriterBlock.Create(WriterBlockKind.Paragraph, $"{sub.Key} ...... p. {string.Join(", ", subPages)}");
                subBlock.IndentLevel = 1;
                blocks.Add(subBlock);
            }
        }

        return blocks;
    }

    public static List<WriterBlock> BuildListOfFiguresAndTables(WriterDocumentModel doc)
    {
        var pages = EstimatePageNumbersByBlock(doc);
        var blocks = new List<WriterBlock> { WriterBlock.Create(WriterBlockKind.Heading2, "List of Figures & Tables") };
        var fig = 0;
        var tbl = 0;
        foreach (var b in doc.Blocks)
        {
            if (b.Kind == WriterBlockKind.Image)
            {
                fig++;
                var cap = string.IsNullOrWhiteSpace(b.ImageCaption) ? "Embedded Image" : b.ImageCaption.Trim();
                blocks.Add(WriterBlock.Create(WriterBlockKind.BulletItem, $"Figure {fig}: {cap} (p. {pages.GetValueOrDefault(b.Id, 1)})"));
            }
            else if (b.Kind == WriterBlockKind.Table)
            {
                tbl++;
                var hdr = b.TableRows.Count > 0 ? string.Join(" / ", b.TableRows[0].Take(3)) : "Data Table";
                blocks.Add(WriterBlock.Create(WriterBlockKind.BulletItem, $"Table {tbl}: {hdr} (p. {pages.GetValueOrDefault(b.Id, 1)})"));
            }
        }
        return blocks;
    }

    private static Dictionary<string, int> EstimatePageNumbersByBlock(WriterDocumentModel doc)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        var page = 1;
        var wordsOnPage = 0;
        foreach (var b in doc.Blocks)
        {
            if (b.Kind == WriterBlockKind.PageBreak)
            {
                page++;
                wordsOnPage = 0;
                map[b.Id] = page;
                continue;
            }
            map[b.Id] = page;
            var wc = string.IsNullOrWhiteSpace(b.Text) ? 0 : b.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;
            wordsOnPage += wc;
            if (wordsOnPage >= 380)
            {
                page++;
                wordsOnPage = 0;
            }
        }
        return map;
    }

    public static void InsertCoverPage(WriterDocumentModel doc, string templateName, string? author = null)
    {
        var byline = string.IsNullOrWhiteSpace(author) ? Environment.UserName : author.Trim();
        var dateStr = DateTime.Now.ToString("MMMM yyyy", CultureInfo.InvariantCulture);
        var cover = new List<WriterBlock>();

        var title = WriterBlock.Create(WriterBlockKind.Title, string.IsNullOrWhiteSpace(doc.Title) ? "Untitled Document" : doc.Title);
        var sub = WriterBlock.Create(WriterBlockKind.Subtitle, templateName switch
        {
            "Academic" => $"Research Monograph · {byline} · {dateStr}",
            "Book" => $"A Novel by {byline}",
            _ => $"Prepared by {byline} · {dateStr}"
        });

        if (templateName is "Book" or "Academic")
        {
            title.Alignment = WriterAlignment.Center;
            sub.Alignment = WriterAlignment.Center;
            title.SpacingBeforePt = 96;
        }
        else
        {
            title.SpacingBeforePt = 64;
        }

        cover.Add(title);
        cover.Add(sub);
        cover.Add(WriterBlock.Create(WriterBlockKind.Divider));
        cover.Add(WriterBlock.Create(WriterBlockKind.PageBreak));

        doc.DifferentFirstPageHeader = true;
        doc.Blocks.InsertRange(0, cover);
    }

    /// <summary>
    /// Compares an original and revised WriterDocumentModel and produces a redlined document
    /// whose block runs carry native WriterRevisionKind.Inserted / Deleted markers (MS Word Compare).
    /// </summary>
    public static WriterDocumentModel CompareDocumentsAsTrackChanges(
        WriterDocumentModel original,
        WriterDocumentModel revised,
        string? reviewer = null)
    {
        var author = string.IsNullOrWhiteSpace(reviewer) ? Environment.UserName : reviewer;
        var now = DateTimeOffset.UtcNow;
        var merged = new WriterDocumentModel
        {
            Title = $"{original.Title} vs {revised.Title}",
            HeaderText = revised.HeaderText,
            FooterText = revised.FooterText,
            ShowPageNumbers = revised.ShowPageNumbers,
            LineSpacing = revised.LineSpacing,
            TrackChangesEnabled = true,
            PageSetup = revised.PageSetup with { }
        };

        var max = Math.Max(original.Blocks.Count, revised.Blocks.Count);
        for (var i = 0; i < max; i++)
        {
            var left = i < original.Blocks.Count ? original.Blocks[i] : null;
            var right = i < revised.Blocks.Count ? revised.Blocks[i] : null;

            if (left is null && right is not null)
            {
                var clone = right.Clone();
                if (!string.IsNullOrEmpty(clone.Text))
                    clone.Runs = [new WriterInlineRun(clone.Text, clone.Bold, clone.Italic, clone.Underline, clone.Strikethrough, clone.TextColorHex, RevisionKind: WriterRevisionKind.Inserted, RevisionAuthor: author, RevisionUtc: now)];
                merged.Blocks.Add(clone);
                continue;
            }
            if (right is null && left is not null)
            {
                var clone = left.Clone();
                if (!string.IsNullOrEmpty(clone.Text))
                    clone.Runs = [new WriterInlineRun(clone.Text, clone.Bold, clone.Italic, clone.Underline, clone.Strikethrough, clone.TextColorHex, RevisionKind: WriterRevisionKind.Deleted, RevisionAuthor: author, RevisionUtc: now)];
                merged.Blocks.Add(clone);
                continue;
            }

            if (left is null || right is null) continue;
            if (left.Kind == right.Kind && string.Equals(left.Text, right.Text, StringComparison.Ordinal))
            {
                merged.Blocks.Add(right.Clone());
                continue;
            }

            var diffBlock = right.Clone();
            diffBlock.Runs = DiffWordsToRevisionRuns(left.Text, right.Text, diffBlock, author, now);
            diffBlock.Text = string.Concat(diffBlock.Runs.Select(r => r.Text));
            merged.Blocks.Add(diffBlock);
        }

        return merged;
    }

    private static List<WriterInlineRun> DiffWordsToRevisionRuns(string oldText, string newText, WriterBlock style, string author, DateTimeOffset now)
    {
        var a = TokenizeWords(oldText);
        var b = TokenizeWords(newText);
        var n = a.Count;
        var m = b.Count;
        var dp = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
                dp[i, j] = string.Equals(a[i], b[j], StringComparison.Ordinal) ? dp[i + 1, j + 1] + 1 : Math.Max(dp[i + 1, j], dp[i, j + 1]);
        }

        var runs = new List<WriterInlineRun>();
        void Push(string tok, WriterRevisionKind rev)
        {
            if (runs.Count > 0 && runs[^1].RevisionKind == rev)
                runs[^1] = runs[^1] with { Text = runs[^1].Text + tok };
            else
                runs.Add(new WriterInlineRun(tok, style.Bold, style.Italic, style.Underline, style.Strikethrough, style.TextColorHex,
                    RevisionKind: rev, RevisionAuthor: rev == WriterRevisionKind.None ? null : author, RevisionUtc: rev == WriterRevisionKind.None ? null : now));
        }

        int x = 0, y = 0;
        while (x < n && y < m)
        {
            if (string.Equals(a[x], b[y], StringComparison.Ordinal))
            {
                Push(a[x], WriterRevisionKind.None);
                x++; y++;
            }
            else if (dp[x + 1, y] >= dp[x, y + 1])
            {
                Push(a[x++], WriterRevisionKind.Deleted);
            }
            else
            {
                Push(b[y++], WriterRevisionKind.Inserted);
            }
        }
        while (x < n) Push(a[x++], WriterRevisionKind.Deleted);
        while (y < m) Push(b[y++], WriterRevisionKind.Inserted);
        return runs;
    }

    private static List<string> TokenizeWords(string text)
    {
        var tokens = new List<string>();
        var i = 0;
        while (i < text.Length)
        {
            var start = i;
            if (char.IsWhiteSpace(text[i]))
                while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
            else
                while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
            tokens.Add(text[start..i]);
        }
        return tokens;
    }
}

/// <summary>
/// Zero-dependency offline English spell checker with inflectional morphology,
/// per-document Custom Dictionary, and Levenshtein edit-distance suggestions.
/// </summary>
public static partial class WriterSpellChecker
{
    [GeneratedRegex(@"\b[A-Za-z][A-Za-z']{1,}\b")]
    private static partial Regex WordTokenRegex();

    private static readonly HashSet<string> CoreVocab = BuildCoreVocabulary();

    public static IReadOnlyList<SpellIssue> CheckDocument(WriterDocumentModel doc, int maxIssues = 60, ISet<string>? sessionIgnored = null)
    {
        var issues = new List<SpellIssue>();
        foreach (var b in doc.Blocks)
        {
            if (b.Kind is WriterBlockKind.Divider or WriterBlockKind.PageBreak or WriterBlockKind.Image)
                continue;

            if (b.Kind == WriterBlockKind.Table)
            {
                for (var r = 0; r < b.TableRows.Count; r++)
                {
                    for (var c = 0; c < b.TableRows[r].Count; c++)
                    {
                        var cell = b.TableRows[r][c];
                        if (string.IsNullOrWhiteSpace(cell)) continue;
                        foreach (Match m in WordTokenRegex().Matches(cell))
                        {
                            var raw = m.Value;
                            if (sessionIgnored is not null && sessionIgnored.Contains(raw)) continue;
                            if (IsCorrect(raw, doc.CustomDictionary)) continue;
                            issues.Add(new SpellIssue(b.Id, raw, m.Index, Suggest(raw, doc.CustomDictionary, 4), r, c));
                            if (issues.Count >= maxIssues) return issues;
                        }
                    }
                }
                continue;
            }

            if (string.IsNullOrWhiteSpace(b.Text)) continue;

            foreach (Match m in WordTokenRegex().Matches(b.Text))
            {
                var raw = m.Value;
                if (sessionIgnored is not null && sessionIgnored.Contains(raw)) continue;
                if (IsCorrect(raw, doc.CustomDictionary)) continue;
                issues.Add(new SpellIssue(b.Id, raw, m.Index, Suggest(raw, doc.CustomDictionary, 4)));
                if (issues.Count >= maxIssues) return issues;
            }
        }
        return issues;
    }

    public static bool IsCorrect(string word, ISet<string>? customDictionary = null)
    {
        if (string.IsNullOrWhiteSpace(word) || word.Length <= 1) return true;
        var clean = word.Trim('\'');
        if (clean.Length <= 1) return true;
        // Skip ALL-CAPS acronyms (e.g. PDF, OOXML, EPUB, NASA) and CamelCase identifiers
        if (clean.All(char.IsUpper)) return true;
        if (customDictionary is not null && customDictionary.Contains(clean)) return true;

        var lower = clean.ToLowerInvariant();
        if (CoreVocab.Contains(lower)) return true;

        // Possessive / contraction forms
        if (lower.EndsWith("'s", StringComparison.Ordinal) && CoreVocab.Contains(lower[..^2])) return true;
        if (lower.EndsWith("n't", StringComparison.Ordinal) || lower.EndsWith("'re", StringComparison.Ordinal) ||
            lower.EndsWith("'ve", StringComparison.Ordinal) || lower.EndsWith("'ll", StringComparison.Ordinal) ||
            lower.EndsWith("'d", StringComparison.Ordinal) || lower.EndsWith("'m", StringComparison.Ordinal))
        {
            var stem = lower[..lower.IndexOf('\'')];
            if (stem.Length >= 1 && (CoreVocab.Contains(stem) || stem is "ca" or "wo" or "sha" or "don" or "doesn" or "didn" or "isn" or "aren" or "wasn" or "weren" or "hasn" or "haven" or "hadn" or "wouldn" or "couldn" or "shouldn"))
                return true;
        }

        // Common English suffixes
        string[] suffixes = ["s", "es", "ed", "ing", "er", "est", "ly", "tion", "ation", "ment", "ness", "able", "ible", "ful", "less", "al", "ive", "ous", "ize", "ise", "ity", "ies", "ied"];
        foreach (var suf in suffixes)
        {
            if (lower.Length > suf.Length + 2 && lower.EndsWith(suf, StringComparison.Ordinal))
            {
                var stem = lower[..^suf.Length];
                if (CoreVocab.Contains(stem) || CoreVocab.Contains(stem + "e") || (stem.Length > 2 && stem[^1] == stem[^2] && CoreVocab.Contains(stem[..^1])))
                    return true;
                if (suf is "ies" or "ied" && CoreVocab.Contains(stem + "y"))
                    return true;
            }
        }

        // Common English prefixes
        string[] prefixes = ["un", "re", "pre", "non", "dis", "mis", "over", "under", "out", "sub", "inter", "anti", "auto", "multi", "micro", "macro", "co", "bi"];
        foreach (var pre in prefixes)
        {
            if (lower.Length > pre.Length + 2 && lower.StartsWith(pre, StringComparison.Ordinal))
            {
                if (IsCorrect(lower[pre.Length..], customDictionary))
                    return true;
            }
        }

        return false;
    }

    public static IReadOnlyList<string> Suggest(string word, ISet<string>? customDictionary = null, int maxResults = 4)
    {
        var target = word.ToLowerInvariant().Trim('\'');
        var candidates = new List<(string Word, int Dist)>();

        void Consider(string w)
        {
            if (Math.Abs(w.Length - target.Length) > 2) return;
            var d = Levenshtein(target, w);
            if (d is >= 1 and <= 2) candidates.Add((w, d));
        }

        if (customDictionary is not null)
            foreach (var w in customDictionary) Consider(w.ToLowerInvariant());
        foreach (var w in CoreVocab) Consider(w);

        return candidates.OrderBy(c => c.Dist).ThenBy(c => c.Word, StringComparer.Ordinal).Select(c => c.Word).Distinct().Take(maxResults).ToList();
    }

    private static int Levenshtein(string a, string b)
    {
        var n = a.Length;
        var m = b.Length;
        var d = new int[n + 1, m + 1];
        for (var i = 0; i <= n; i++) d[i, 0] = i;
        for (var j = 0; j <= m; j++) d[0, j] = j;
        for (var i = 1; i <= n; i++)
        {
            for (var j = 1; j <= m; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                var val = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
                if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                    val = Math.Min(val, d[i - 2, j - 2] + 1); // Damerau transposition (e.g. teh -> the)
                d[i, j] = val;
            }
        }
        return d[n, m];
    }

    private static HashSet<string> BuildCoreVocabulary()
    {
        const string words = """
            a able about above accept access account across act action active actual add address adjust admit adult advance advice affect afford after again against age agency agent ago agree ahead aid aim air album align all allow almost alone along already also alter although always am among amount analysis analyze ancient and anger angle animal announce another answer any anyone anything anyway anywhere apart appear apple apply appoint approach approve area argue arm army around arrange arrive art article artist as ask aspect assess asset assign assist assume assure at attach attack attempt attend attention attitude attract audience author authority available average avoid award aware away baby back background bad bag balance ball band bank bar base basic basis battle be bear beat beautiful because become bed before begin behalf behavior behind believe belong below beneath benefit beside best bet better between beyond big bill billion bind bird birth bit black blade blame blank blind block blood blow blue board boat body bond bone book border born borrow boss both bother bottle bottom bound box boy brain branch brand brave bread break breath breathe bridge brief bright bring broad broken brother brown brush budget build building bullet bunch burden burn burst bury bus business busy but butter button buy by cabin cable cage cake calculate call calm camera camp campaign can cancel cancer candidate cap capable capacity capital captain capture car carbon card care career careful carry case cash cast castle cat catch category cause ceiling celebrate cell center central century certain chain chair chairman challenge chamber champion chance change channel chapter character charge charity chart chase cheap check cheek cheer cheese chef chemical chest chicken chief child childhood chip choice choose church circle citizen city civil claim class classic classroom clean clear clerk click client cliff climate climb clinic clock close cloth clothes cloud club clue cluster coach coal coast coat code coffee coil coin cold collapse collar collect college color column combination combine come comfort command comment commercial commission commit committee common communicate community company compare compete competition complain complete complex component compose computer concentrate concept concern concert conclude conclusion concrete condition conduct conference confidence confirm conflict confront confuse congress connect connection conscious consequence conservative consider consist consistent constant construct consult consumer contact contain contemporary content contest context continue contract contrast contribute control convention conversation convert convince cook cookie cool cooperate copy core corner corporate correct cost cotton couch could council count counter country county couple courage course court cousin cover cow crack craft crash crazy cream create creative creature credit crew crime criminal crisis critic critical crop cross crowd crucial cruel cruise crush cry crystal cultural culture cup curious current curtain curve custom customer cut cycle dad daily damage dance danger dangerous dare dark darkness data database date daughter dawn day dead deal dealer dear death debate debt decade decide decision deck declare decline decorate decrease deep deer defeat defend defense deficit define definite degree delay delete delicate deliver delivery demand democracy democrat demonstrate deny department depend dependent deposit depress depth deputy derive describe description desert deserve design designer desire desk desperate despite destroy destruction detail detect determine develop device devote dialogue diamond diary dictate dictionary die diet differ difference different difficult dig digital dimension dining dinner direct direction director dirt dirty disagree disappear disaster discipline disclose discount discover discovery discuss discussion disease dish disk dismiss display distance distant distinct distinguish distribute district disturb diverse divide divine division divorce do doctor document dog dollar domestic dominant dominate door double doubt down dozen draft drag drama dramatic draw drawer dream dress drink drive driver drop drug dry duck due dull during dust duty each eager ear early earn earth ease easily east eastern easy eat economic economy edge edit edition editor educate education effect effective efficiency efficient effort egg eight either elbow elder elect election electric electronic element elephant elevator eleven eliminate else email embrace emerge emergency emotion emphasis emphasize employ employee employer employment empty enable encounter encourage end enemy energy enforce engage engine engineer enhance enjoy enormous enough ensure enter enterprise entertain enthusiasm entire entrance entry envelope environment episode equal equipment era error escape especially essay essential establish estate estimate ethic evaluate even evening event eventually ever every everybody everyone everything everywhere evidence evil evolution evolve exact examine example exceed excellent except exception exchange excite exclude excuse execute executive exercise exhibit exist existence exit expand expect expense expensive experience experiment expert explain explode explore export expose express extend extent external extra extraordinary extreme eye fabric face facility fact factor factory fade fail failure fair faith fall false familiar family famous fan fancy fantasy far farm farmer fashion fast fat fatal fate father fault favor favorite fear feature federal fee feed feel fellow female fence festival fetch fever few fiber fiction field fifteen fifth fifty fight figure file fill film filter final finance financial find fine finger finish fire firm first fish fist fit five fix flag flame flash flat flavor flee flesh flight float flood floor flow flower fluid fly focus fog fold folk follow food fool foot football for force forecast foreign forest forever forget forgive fork form formal format formation former formula forth fortune forty forward found foundation founder fountain four fourth frame framework free freedom freeze french frequent fresh friend friendly friendship fright frighten from front frost frown frozen fruit frustrate fry fuel full fun function fund fundamental funeral funny fur furniture furthermore future gain galaxy gallery game gang gap garage garden garlic gas gate gather gay gaze gear gender gene general generate generation generous genetic genius gentle gentleman genuine geography get ghost giant gift girl give glad glance glass global globe gloom glory glove glow glue go goal goat god gold golden golf good goodbye goods goose govern government governor grace grade gradual graduate grain grand grandfather grandmother grant grape graph grasp grass grateful grave gravity gray great green greet grey grid grief grill grin grind grip grocery gross ground group grow growth guarantee guard guess guest guide guideline guilt guilty gun guy habit habitat hair half hall hammer hand handful handle hang happen happy harbor hard hardly harm harmony harvest hat hate have he head headline headquarters health healthy heap hear heart heat heaven heavy heel height heir helicopter hell hello help helpful hence her herb herd here heritage hero hesitate hey hi hide high highlight highway hill him himself hint hip hire his historian historic history hit hold hole holiday hollow holy home honest honey honor hook hope horizon horn horror horse hospital host hot hotel hour house household housing how however huge human humble humor hundred hunger hungry hunt hurry hurt husband hypothesis i ice icon idea ideal identify identity ideology if ignore ill illegal illness illustrate image imagine immediate immense immigrant immune impact implement imply import importance important impose impossible impress impression improve in incentive incident include income incorporate increase indeed independent index indicate individual industrial industry infant infection inflation influence inform information initial initiate injure injury ink inner innocent input inquiry insect insert inside insight insist inspect inspire install instance instant instead instinct institute institution instruct instruction instrument insult insurance intact integrate intellectual intelligence intend intense intent interact interest interior internal international internet interpret interrupt interval interview into introduce invade invent invest investigate investment investor invite involve iron island isolate issue it item its itself jacket jail jam jar jaw jazz jealous jeans jet jewel job join joint joke journal journalist journey joy judge judgment juice jump jungle junior jury just justice justify keen keep key kick kid kill killer kind king kingdom kiss kit kitchen knee knife knock knot know knowledge lab label labor laboratory lack ladder lady lake lamb lamp land landscape lane language lap large largely laser last late later latest latin laugh launch law lawn lawsuit lawyer lay layer lazy lead leader leadership leaf league lean leap learn least leather leave lecture left leg legacy legal legend legislation legitimate lemon lend length lens less lesson let letter level liberal liberty library license lid lie life lift light like likely limb limit line linear link lion lip liquid list listen literal literary literature little live load loan lobby local locate location lock lodge log logic lonely long look loop loose lord lose loss lot loud lounge love lovely lover low lower loyal luck lucky luggage lump lunch lung luxury machine mad magazine magic magnet mail main mainly maintain major majority make male mall mammal man manage management manager manner mansion manual manufacture many map maple marble march margin marine mark market marriage marry mask mass massive master match mate material math matter mature maximum may maybe mayor me meal mean meaning meanwhile measure meat mechanic mechanism media medical medicine medium meet meeting melt member memory mental mention menu merchant mere merely merge merit mess message metal meter method middle midnight might mild mile military milk mill million mind mine mineral minimal minimum minister minor minority minute miracle mirror miss missile mission mistake mix mixture mobile mode model moderate modern modest modify module mom moment money monitor monkey monster month mood moon moral more moreover morning mortgage most mostly mother motion motivate motor mount mountain mouse mouth move movement movie much mud multiple multiply murder muscle museum music musical musician must mutual my myself mystery myth nail naked name narrative narrow nation national native natural nature near nearby nearly neat necessary neck need negative neglect negotiate neighbor neighborhood neither nerve nervous nest net network neutral never nevertheless new news newspaper next nice night nine no noble nobody nod noise nominate none nonetheless noon nor norm normal north northern nose not note nothing notice notion novel now nowhere nuclear number numerous nurse nut oak obey object objective obligation observe obtain obvious occasion occupy occur ocean odd of off offense offer office officer official often oil okay old olive omit on once one ongoing onion online only onto open operate operation operator opinion opponent opportunity oppose opposite opt option or orange orbit order ordinary organ organic organize origin original other otherwise ought our ourselves out outcome outdoor outer outfit outlet outline output outside outstanding oven over overall overcome overlook overnight owe own owner pace pack package pad page pain painful paint painter pair palace pale palm pan panel panic paper parade paragraph parallel parent park part partial participate particle particular partly partner party pass passage passenger passion passive past paste pat patch path patience patient pattern pause pay payment peace peak peanut pear peasant peculiar peer pen penalty pencil people pepper per perceive percent percentage perception perfect perform performance perhaps period permanent permission permit person personal personality perspective persuade pet phase phenomenon philosophy phone photo photograph phrase physical piano pick picture pie piece pig pile pill pillow pilot pin pine pink pipe pit pitch place plain plan plane planet plant plastic plate platform play player please pleasure plenty plot plug plunge plus pocket poem poet poetry point poison pole police policy polish polite political politician politics poll pollution pond pool poor pop popular population porch pork port portion portrait pose position positive possess possibility possible post pot potato potential pound pour poverty powder power practical practice praise pray prayer preach precede precious precise predict prefer pregnant premise prepare presence present preserve president press pressure pretend pretty prevent previous price pride priest primary prime primitive prince princess principal principle print prior prison prisoner privacy private prize probable problem procedure proceed process produce product profession professional professor profile profit program progress project prominent promise promote prompt proof proper property proportion proposal propose prospect protect protein protest proud prove provide province provision psychological psychology pub public publication publish pull pulse pump punch punish pupil purchase pure purple purpose pursue push put puzzle qualify quality quantity quarter queen quest question quick quiet quit quite quote rabbit race racial rack radar radio rage raid rail rain raise rally ranch random range rank rapid rare rarely rat rate rather ratio raw reach react reaction read reader ready real reality realize really realm rear reason reasonable rebel recall receive recent recipe recognize recommend record recover recruit red reduce refer reference reflect reform refrigerator refuge refuse regard regime region register regret regular regulate reinforce reject relate relation relationship relative relax release relevant reliable relief religion religious rely remain remark remedy remember remind remote remove render rent repair repeat replace reply report represent republic reputation request require rescue research resemble reservation reserve resident resist resolve resort resource respect respond response responsibility rest restaurant restore restrict result resume retail retain retire retreat return reveal revenue reverse review revise revolution reward rhythm rib ribbon rice rich rid ride ridge ridiculous rifle right rigid ring riot rip rise risk ritual rival river road roar roast rob robot rock rocket rod role roll romance romantic roof room root rope rose rough round route routine row royal rub rubber rubbish rude rug ruin rule run rural rush russian sack sacred sad saddle safe safety sail saint sake salad salary sale salt same sample sanction sand sandwich satellite satisfy sauce save saw say scale scan scandal scare scarce scatter scenario scene schedule scheme scholar scholarship school science scientific scientist scope score scratch scream screen script sea seal search season seat second secret secretary section sector secure security see seed seek seem segment seize seldom select selection self sell senate senator send senior sense sensitive sentence separate sequence series serious servant serve service session set settle seven several severe sew sex sexual shade shadow shake shall shallow shame shape share sharp shave she shed sheep sheer sheet shelf shell shelter shift shine ship shirt shock shoe shoot shop shore short shot should shoulder shout show shower shrink shrug shut shy sibling sick side sigh sight sign signal signature significance significant silence silent silk silly silver similar simple simply sin since sing singer single sink sir sister sit site situation six size ski skill skin skip skirt sky slam slap slave sleep slice slide slight slim slip slope slot slow small smart smash smell smile smoke smooth snap snatch sneak snow so soak soap soccer social society sock soft software soil solar soldier sole solid solution solve some somebody somehow someone something sometimes somewhat somewhere son song soon sorry sort soul sound soup source south southern space span spare spark speak speaker special species specific specify spectacle speech speed spell spend sphere spice spider spill spin spine spirit spiritual spit spite split spoil sponsor spoon sport spot spouse spray spread spring spy square squeeze stable stack stadium staff stage stain stair stake stale stamp stand standard star stare start starve state statement station statistics statue status stay steady steak steal steam steel steep steer stem step stereo stick stiff still stimulate sting stir stock stomach stone stool stop storage store storm story stove straight strain strand strange stranger strap strategy straw stream street strength stress stretch strict strike string strip stroke strong structure struggle stuff stumble style subject submit subsequent substance substantial substitute subtle succeed success such suck sudden suffer sufficient sugar suggest suicide suit suitable suite sum summary summer summit sun super superior supermarket supply support suppose supreme sure surface surge surgeon surgery surprise surround survey survive suspect suspend sustain swallow swamp swap swear sweat sweep sweet swell swim swing switch sword symbol symptom system table tablespoon tablet tackle tag tail take tale talent talk tall tank tap tape target task taste tax taxi tea teach teacher team tear tease technical technique technology teen teenager telephone telescope television tell temper temperature temple temporary tempt ten tend tendency tender tennis tent tenth term terminal terrible territory terror test testify testimony text than thank that the theater their them theme themselves then theory therapy there therefore these they thick thief thigh thin thing think third thirst thirteen thirty this thorn thorough those though thought thousand thread threat threaten three threshold throat throne through throughout throw thumb thunder thus ticket tide tidy tie tiger tight tile till tilt timber time tin tiny tip tire tissue title to toast tobacco today toe together toilet token tolerate toll tomato tomorrow ton tone tongue tonight too tool tooth top topic torch toss total touch tough tour tournament toward towel tower town toy trace track trade tradition traffic tragedy trail train trait transaction transfer transform transit translate transmit transport trap trash travel tray treasure treat treaty tree tremble tremendous trend trial tribe trick trigger trim trip triumph troop trophy trouble truck true truly trumpet trunk trust truth try tube tuck tug Tuesday tumor tune tunnel turkey turn twelve twenty twice twin twist two type typical ugly ultimate unable uncle under undergo understand undertake undo unfold unfortunate uniform union unique unit unite universe university unknown unless unlike unlikely until unusual up update upgrade upon upper upset urban urge us usage use used useful user usual utility utilize vacation vaccine vacuum vague valid valley valuable value van vanish vapor variable variation variety various vary vast vegetable vehicle veil vein velvet vendor venture venue verb verdict verify version versus very vessel veteran via viable vibrant vice victim victory video view viewer village villain violate violence violent violet violin virtual virtue virus visible vision visit visitor visual vital vitamin vivid vocabulary vocal voice void volcano volume voluntary volunteer vote vow voyage wage wagon waist wait wake walk wall wallet wander want war ward warm warn warrant warrior wash waste watch water wave wax way we weak wealth wealthy weapon wear weather weave web wedding Wednesday weed week weekend weekly weigh weight weird welcome welfare well west western wet whale what whatever wheat wheel when whenever where whereas wherever whether which while whip whisper whistle white who whoever whole whom whose why wide widespread widow width wife wild wildlife will willing win wind window wine wing winner winter wipe wire wisdom wise wish wit witch with withdraw within without witness wolf woman wonder wonderful wood wooden wool word work worker workshop world worry worse worship worst worth would wound wrap wrath wreck wrist write writer wrong yard yawn yeah year yell yellow yes yesterday yet yield you young your yourself youth zero zone
            folio docx xlsx pptx pdf epub md html css json xml yaml sql api cli sdk cpu gpu ram ssd ui ux url uri http https localhost github git linux macos windows avalonia skia sharp dotnet
            architecture shown known grown drawn written taken given spoken broken chosen driven fallen forgotten hidden ridden risen shaken stolen sworn torn worn been done gone went said made came took gave found told knew thought saw got left felt kept held brought began wrote stood heard meant met paid sat spoke ran led understood drew broke spent grew won taught bought caught fought sought slept built sent fell takeaway manuscript protagonist antagonist dialogue synopsis corkboard worldbuilding screenplay novella anthology epilogue prologue
            """;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var w in words.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            set.Add(w);
        return set;
    }
}
