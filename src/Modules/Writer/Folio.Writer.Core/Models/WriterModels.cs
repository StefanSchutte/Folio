namespace Folio.Writer.Core.Models;

public enum WriterBlockKind
{
    Title,
    Subtitle,
    Heading1,
    Heading2,
    Heading3,
    Paragraph,
    Quote,
    BulletItem,
    NumberedItem,
    Divider,
    Table,
    Image,
    PageBreak
}

public enum WriterAlignment
{
    Left,
    Center,
    Right,
    Justify
}

public enum WriterScriptMode
{
    Normal,
    Superscript,
    Subscript
}

public enum WriterRevisionKind
{
    None,
    Inserted,
    Deleted
}

public enum WriterPaperSize
{
    A4,
    Letter,
    Legal
}

public enum WriterMarginPreset
{
    Normal,
    Narrow,
    Wide
}

public sealed record WriterPageSetup(
    WriterPaperSize PaperSize = WriterPaperSize.A4,
    bool Landscape = false,
    WriterMarginPreset Margins = WriterMarginPreset.Normal)
{
    public double WidthPoints
    {
        get
        {
            var (w, h) = RawDimensions();
            return Landscape ? h : w;
        }
    }

    public double HeightPoints
    {
        get
        {
            var (w, h) = RawDimensions();
            return Landscape ? w : h;
        }
    }

    public double MarginPoints => Margins switch
    {
        WriterMarginPreset.Narrow => 36.0,
        WriterMarginPreset.Wide => 84.0,
        _ => 56.0
    };

    private (double W, double H) RawDimensions() => PaperSize switch
    {
        WriterPaperSize.Letter => (612.0, 792.0),
        WriterPaperSize.Legal => (612.0, 1008.0),
        _ => (595.0, 842.0)
    };
}

public sealed record WriterInlineRun(
    string Text,
    bool Bold = false,
    bool Italic = false,
    bool Underline = false,
    bool Strikethrough = false,
    string? TextColorHex = null,
    string? HighlightHex = null,
    WriterScriptMode ScriptMode = WriterScriptMode.Normal,
    string? HyperlinkUrl = null,
    WriterRevisionKind RevisionKind = WriterRevisionKind.None,
    string? RevisionAuthor = null,
    DateTimeOffset? RevisionUtc = null);

public sealed record WriterComment(
    string Id,
    string BlockId,
    string Author,
    DateTimeOffset CreatedUtc,
    string Text,
    bool Resolved = false);

public sealed record WriterFootnote(
    string Id,
    int Number,
    string BlockId,
    string Text);

public sealed record WriterStats(int Words, int Characters, int Blocks, int EstimatedPages, int ReadingMinutes = 1);

public sealed class WriterBlock
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public WriterBlockKind Kind { get; set; } = WriterBlockKind.Paragraph;
    public string Text { get; set; } = string.Empty;
    public string FontFamily { get; set; } = "Segoe UI";
    public double FontSize { get; set; } = 11.5;
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public bool Underline { get; set; }
    public bool Strikethrough { get; set; }
    public string TextColorHex { get; set; } = "#111827";
    public WriterAlignment Alignment { get; set; } = WriterAlignment.Left;
    public int IndentLevel { get; set; }
    public double? SpacingBeforePt { get; set; }
    public double? SpacingAfterPt { get; set; }
    public List<List<string>> TableRows { get; set; } = [];
    public bool TableHasHeaderRow { get; set; } = true;
    public string TableHeaderFillHex { get; set; } = "#F1F5F9";
    public byte[]? ImageBytes { get; set; }
    public double ImageWidthPercent { get; set; } = 80.0;
    public string ImageCaption { get; set; } = string.Empty;
    public List<WriterInlineRun> Runs { get; set; } = [];
    public bool HasRichRuns => Runs.Count > 0;
    public bool HasRevisions => Runs.Any(r => r.RevisionKind != WriterRevisionKind.None);

    public void ApplyInlineStyle(int start, int length, Func<WriterInlineRun, WriterInlineRun> transform)
    {
        var fullText = Text ?? string.Empty;
        if (length <= 0 || start < 0 || start >= fullText.Length) return;
        var end = Math.Min(fullText.Length, start + length);

        var sourceRuns = Runs.Count > 0 && string.Concat(Runs.Select(r => r.Text)) == fullText
            ? Runs
            : [new WriterInlineRun(fullText, Bold, Italic, Underline, Strikethrough, TextColorHex)];

        var next = new List<WriterInlineRun>();
        var pos = 0;
        foreach (var run in sourceRuns)
        {
            var rStart = pos;
            var rEnd = pos + run.Text.Length;
            pos = rEnd;

            if (rEnd <= start || rStart >= end)
            {
                next.Add(run);
                continue;
            }

            if (rStart < start)
                next.Add(run with { Text = run.Text[..(start - rStart)] });

            var ovStart = Math.Max(rStart, start) - rStart;
            var ovEnd = Math.Min(rEnd, end) - rStart;
            if (ovEnd > ovStart)
                next.Add(transform(run with { Text = run.Text[ovStart..ovEnd] }));

            if (rEnd > end)
                next.Add(run with { Text = run.Text[(end - rStart)..] });
        }

        Runs = CoalesceRuns(next);
        Text = string.Concat(Runs.Select(r => r.Text));
    }

    /// <summary>
    /// Updates block text while preserving existing inline rich-run styles via prefix/suffix diffing.
    /// Optionally records insertions/deletions as tracked revisions when Track Changes is enabled.
    /// </summary>
    public void UpdateTextPreservingRuns(string? newText, bool trackChanges = false, string? author = null)
    {
        var updated = newText ?? string.Empty;
        var oldText = Text ?? string.Empty;
        if (string.Equals(oldText, updated, StringComparison.Ordinal))
            return;

        if (!HasRichRuns && !trackChanges)
        {
            Text = updated;
            return;
        }

        var sourceRuns = Runs.Count > 0 && string.Concat(Runs.Select(r => r.Text)) == oldText
            ? Runs
            : (oldText.Length > 0
                ? [new WriterInlineRun(oldText, Bold, Italic, Underline, Strikethrough, TextColorHex)]
                : []);

        // Compute minimal common prefix and suffix between oldText and updated
        var prefix = 0;
        var minLen = Math.Min(oldText.Length, updated.Length);
        while (prefix < minLen && oldText[prefix] == updated[prefix])
            prefix++;

        var oldEnd = oldText.Length;
        var newEnd = updated.Length;
        while (oldEnd > prefix && newEnd > prefix && oldText[oldEnd - 1] == updated[newEnd - 1])
        {
            oldEnd--;
            newEnd--;
        }

        var insertedText = updated[prefix..newEnd];
        var deletedCount = oldEnd - prefix;
        var revAuthor = string.IsNullOrWhiteSpace(author) ? "Author" : author;
        var now = DateTimeOffset.UtcNow;

        var result = new List<WriterInlineRun>();
        var pos = 0;
        WriterInlineRun? styleTemplate = null;
        var insertedEmitted = false;

        foreach (var run in sourceRuns)
        {
            var rStart = pos;
            var rEnd = pos + run.Text.Length;
            pos = rEnd;

            // Prefix part before change
            if (rStart < prefix)
            {
                var take = Math.Min(rEnd, prefix) - rStart;
                var seg = run with { Text = run.Text[..take] };
                result.Add(seg);
                styleTemplate = seg;
            }

            // Deleted middle part
            if (deletedCount > 0 && rEnd > prefix && rStart < oldEnd)
            {
                var delStart = Math.Max(rStart, prefix) - rStart;
                var delEnd = Math.Min(rEnd, oldEnd) - rStart;
                if (delEnd > delStart)
                {
                    styleTemplate ??= run;
                    if (trackChanges && run.RevisionKind != WriterRevisionKind.Inserted)
                    {
                        result.Add(run with
                        {
                            Text = run.Text[delStart..delEnd],
                            RevisionKind = WriterRevisionKind.Deleted,
                            RevisionAuthor = revAuthor,
                            RevisionUtc = now
                        });
                    }
                }
            }

            // Emit inserted text right at oldEnd boundary
            if (!insertedEmitted && rEnd >= oldEnd)
            {
                if (insertedText.Length > 0)
                {
                    var tpl = styleTemplate ?? run;
                    result.Add(tpl with
                    {
                        Text = insertedText,
                        RevisionKind = trackChanges ? WriterRevisionKind.Inserted : WriterRevisionKind.None,
                        RevisionAuthor = trackChanges ? revAuthor : null,
                        RevisionUtc = trackChanges ? now : null
                    });
                }
                insertedEmitted = true;
            }

            // Suffix part after change
            if (rEnd > oldEnd)
            {
                var sufStart = Math.Max(rStart, oldEnd) - rStart;
                result.Add(run with { Text = run.Text[sufStart..] });
            }
        }

        if (!insertedEmitted && insertedText.Length > 0)
        {
            var tpl = styleTemplate ?? new WriterInlineRun(string.Empty, Bold, Italic, Underline, Strikethrough, TextColorHex);
            result.Add(tpl with
            {
                Text = insertedText,
                RevisionKind = trackChanges ? WriterRevisionKind.Inserted : WriterRevisionKind.None,
                RevisionAuthor = trackChanges ? revAuthor : null,
                RevisionUtc = trackChanges ? now : null
            });
        }

        Runs = CoalesceRuns(result);
        Text = string.Concat(Runs.Select(r => r.Text));

        // Collapse Runs back to empty if all runs match block defaults with no special inline attributes
        if (Runs.Count == 1 && !trackChanges && IsDefaultRun(Runs[0]))
            Runs.Clear();
    }

    public int AcceptAllRevisions()
    {
        if (!HasRevisions) return 0;
        var changed = 0;
        var kept = new List<WriterInlineRun>(Runs.Count);
        foreach (var r in Runs)
        {
            if (r.RevisionKind == WriterRevisionKind.Deleted)
            {
                changed++;
                continue;
            }
            if (r.RevisionKind == WriterRevisionKind.Inserted)
            {
                changed++;
                kept.Add(r with { RevisionKind = WriterRevisionKind.None, RevisionAuthor = null, RevisionUtc = null });
            }
            else
            {
                kept.Add(r);
            }
        }
        Runs = CoalesceRuns(kept);
        Text = string.Concat(Runs.Select(r => r.Text));
        if (Runs.Count == 1 && IsDefaultRun(Runs[0])) Runs.Clear();
        return changed;
    }

    public int RejectAllRevisions()
    {
        if (!HasRevisions) return 0;
        var changed = 0;
        var kept = new List<WriterInlineRun>(Runs.Count);
        foreach (var r in Runs)
        {
            if (r.RevisionKind == WriterRevisionKind.Inserted)
            {
                changed++;
                continue;
            }
            if (r.RevisionKind == WriterRevisionKind.Deleted)
            {
                changed++;
                kept.Add(r with { RevisionKind = WriterRevisionKind.None, RevisionAuthor = null, RevisionUtc = null });
            }
            else
            {
                kept.Add(r);
            }
        }
        Runs = CoalesceRuns(kept);
        Text = string.Concat(Runs.Select(r => r.Text));
        if (Runs.Count == 1 && IsDefaultRun(Runs[0])) Runs.Clear();
        return changed;
    }

    public void ClearFormatting()
    {
        Runs.Clear();
        Bold = false;
        Italic = false;
        Underline = false;
        Strikethrough = false;
        Alignment = WriterAlignment.Left;
        IndentLevel = 0;
        SpacingBeforePt = null;
        SpacingAfterPt = null;
        FontFamily = "Segoe UI";
        ApplyKindDefaults(this, Kind is WriterBlockKind.Table or WriterBlockKind.Image or WriterBlockKind.Divider or WriterBlockKind.PageBreak
            ? Kind
            : WriterBlockKind.Paragraph);
    }

    public (WriterBlock Left, WriterBlock Right) SplitAt(int caretIndex)
    {
        var full = Text ?? string.Empty;
        var split = Math.Clamp(caretIndex, 0, full.Length);
        var left = Clone();
        var right = Create(Kind is WriterBlockKind.BulletItem or WriterBlockKind.NumberedItem ? Kind : WriterBlockKind.Paragraph);
        right.FontFamily = FontFamily;
        right.IndentLevel = IndentLevel;

        if (!HasRichRuns)
        {
            left.Text = full[..split];
            right.Text = full[split..];
            return (left, right);
        }

        var leftRuns = new List<WriterInlineRun>();
        var rightRuns = new List<WriterInlineRun>();
        var pos = 0;
        foreach (var r in Runs)
        {
            var rEnd = pos + r.Text.Length;
            if (rEnd <= split)
            {
                leftRuns.Add(r);
            }
            else if (pos >= split)
            {
                rightRuns.Add(r);
            }
            else
            {
                var cut = split - pos;
                if (cut > 0) leftRuns.Add(r with { Text = r.Text[..cut] });
                if (cut < r.Text.Length) rightRuns.Add(r with { Text = r.Text[cut..] });
            }
            pos = rEnd;
        }

        left.Runs = CoalesceRuns(leftRuns);
        left.Text = string.Concat(left.Runs.Select(r => r.Text));
        right.Runs = CoalesceRuns(rightRuns);
        right.Text = string.Concat(right.Runs.Select(r => r.Text));
        return (left, right);
    }

    private bool IsDefaultRun(WriterInlineRun r) =>
        r.Bold == Bold && r.Italic == Italic && r.Underline == Underline && r.Strikethrough == Strikethrough &&
        r.ScriptMode == WriterScriptMode.Normal &&
        string.IsNullOrEmpty(r.HighlightHex) &&
        string.IsNullOrEmpty(r.HyperlinkUrl) &&
        r.RevisionKind == WriterRevisionKind.None &&
        string.Equals(r.TextColorHex ?? TextColorHex, TextColorHex, StringComparison.OrdinalIgnoreCase);

    public static List<WriterInlineRun> CoalesceRuns(IEnumerable<WriterInlineRun> runs)
    {
        var coalesced = new List<WriterInlineRun>();
        foreach (var r in runs)
        {
            if (string.IsNullOrEmpty(r.Text)) continue;
            if (coalesced.Count > 0)
            {
                var prev = coalesced[^1];
                if (prev.Bold == r.Bold && prev.Italic == r.Italic &&
                    prev.Underline == r.Underline && prev.Strikethrough == r.Strikethrough &&
                    prev.ScriptMode == r.ScriptMode &&
                    prev.RevisionKind == r.RevisionKind &&
                    string.Equals(prev.RevisionAuthor, r.RevisionAuthor, StringComparison.Ordinal) &&
                    string.Equals(prev.HyperlinkUrl, r.HyperlinkUrl, StringComparison.Ordinal) &&
                    string.Equals(prev.TextColorHex, r.TextColorHex, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(prev.HighlightHex, r.HighlightHex, StringComparison.OrdinalIgnoreCase))
                {
                    coalesced[^1] = prev with { Text = prev.Text + r.Text };
                    continue;
                }
            }
            coalesced.Add(r);
        }
        return coalesced;
    }

    public static WriterBlock Create(WriterBlockKind kind, string text = "")
    {
        var block = new WriterBlock { Kind = kind, Text = text };
        ApplyKindDefaults(block, kind);
        if (kind == WriterBlockKind.Table && block.TableRows.Count == 0)
        {
            block.TableRows =
            [
                ["Column 1", "Column 2", "Column 3"],
                ["", "", ""],
                ["", "", ""]
            ];
        }
        return block;
    }

    public static void ApplyKindDefaults(WriterBlock block, WriterBlockKind kind)
    {
        block.Kind = kind;
        switch (kind)
        {
            case WriterBlockKind.Title:
                block.FontSize = 26;
                block.Bold = true;
                block.Italic = false;
                block.TextColorHex = "#0F172A";
                break;
            case WriterBlockKind.Subtitle:
                block.FontSize = 13.5;
                block.Bold = false;
                block.Italic = false;
                block.TextColorHex = "#475569";
                break;
            case WriterBlockKind.Heading1:
                block.FontSize = 18;
                block.Bold = true;
                block.Italic = false;
                block.TextColorHex = "#0F172A";
                break;
            case WriterBlockKind.Heading2:
                block.FontSize = 14.5;
                block.Bold = true;
                block.Italic = false;
                block.TextColorHex = "#1E293B";
                break;
            case WriterBlockKind.Heading3:
                block.FontSize = 12.5;
                block.Bold = true;
                block.Italic = false;
                block.TextColorHex = "#334155";
                break;
            case WriterBlockKind.Quote:
                block.FontSize = 11.5;
                block.Bold = false;
                block.Italic = true;
                block.TextColorHex = "#475569";
                break;
            case WriterBlockKind.Divider:
            case WriterBlockKind.PageBreak:
                block.Text = string.Empty;
                block.FontSize = 11.5;
                block.Bold = false;
                block.Italic = false;
                break;
            case WriterBlockKind.Table:
                block.FontSize = 10.5;
                block.Bold = false;
                block.Italic = false;
                block.TextColorHex = "#111827";
                break;
            default:
                block.FontSize = 11.5;
                block.Bold = false;
                block.Italic = false;
                block.TextColorHex = "#111827";
                break;
        }
    }

    public WriterBlock Clone()
    {
        return new WriterBlock
        {
            Id = Id,
            Kind = Kind,
            Text = Text,
            FontFamily = FontFamily,
            FontSize = FontSize,
            Bold = Bold,
            Italic = Italic,
            Underline = Underline,
            Strikethrough = Strikethrough,
            TextColorHex = TextColorHex,
            Alignment = Alignment,
            IndentLevel = IndentLevel,
            SpacingBeforePt = SpacingBeforePt,
            SpacingAfterPt = SpacingAfterPt,
            TableRows = TableRows.Select(r => new List<string>(r)).ToList(),
            TableHasHeaderRow = TableHasHeaderRow,
            TableHeaderFillHex = TableHeaderFillHex,
            ImageBytes = ImageBytes is not null ? (byte[])ImageBytes.Clone() : null,
            ImageWidthPercent = ImageWidthPercent,
            ImageCaption = ImageCaption,
            Runs = Runs.Select(r => r with { }).ToList()
        };
    }
}

public sealed class WriterDocumentModel
{
    public string Title { get; set; } = "Untitled Document";
    public string HeaderText { get; set; } = string.Empty;
    public string FooterText { get; set; } = string.Empty;
    public bool ShowPageNumbers { get; set; } = true;
    public double LineSpacing { get; set; } = 1.45;
    public bool TrackChangesEnabled { get; set; }
    public WriterPageSetup PageSetup { get; set; } = new();
    public List<WriterBlock> Blocks { get; } = [];
    public List<WriterComment> Comments { get; } = [];
    public List<WriterFootnote> Footnotes { get; } = [];

    public int AcceptAllRevisions() => Blocks.Sum(b => b.AcceptAllRevisions());
    public int RejectAllRevisions() => Blocks.Sum(b => b.RejectAllRevisions());

    public WriterStats ComputeStats()
    {
        var words = 0;
        var chars = 0;
        var explicitBreaks = 0;

        foreach (var block in Blocks)
        {
            if (block.Kind == WriterBlockKind.PageBreak)
            {
                explicitBreaks++;
            }
            else if (block.Kind == WriterBlockKind.Table)
            {
                foreach (var row in block.TableRows)
                {
                    foreach (var cell in row)
                    {
                        CountText(cell, ref words, ref chars);
                    }
                }
            }
            else if (block.Kind is not (WriterBlockKind.Divider or WriterBlockKind.Image))
            {
                CountText(block.Text, ref words, ref chars);
            }
        }

        var pages = Math.Max(1 + explicitBreaks, (int)Math.Ceiling(words / 380.0));
        var mins = Math.Max(1, (int)Math.Ceiling(words / 220.0));
        return new WriterStats(words, chars, Blocks.Count, pages, mins);
    }

    private static void CountText(string? text, ref int words, ref int chars)
    {
        if (string.IsNullOrEmpty(text))
            return;

        chars += text.Length;
        var inWord = false;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (!inWord) { words++; inWord = true; }
            }
            else if (ch is not ('\'' or '-'))
            {
                inWord = false;
            }
        }
    }
}
