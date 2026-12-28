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
    PageBreak,
    Callout
}

public enum WriterPaperTint
{
    White,
    WarmCream,
    Sepia,
    DarkPaper
}

public enum TextCaseKind
{
    Upper,
    Lower,
    Title,
    Sentence,
    Toggle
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

public enum WriterTableBorderPreset
{
    All,
    Outer,
    HeaderOnly,
    None
}

public sealed record WriterCitation(
    string Id,
    int Number,
    string Author,
    string Title,
    string Year,
    string? Url = null)
{
    public string Formatted => string.IsNullOrWhiteSpace(Url)
        ? $"[{Number}] {Author} ({Year}). {Title}."
        : $"[{Number}] {Author} ({Year}). {Title}. {Url}";
}

public sealed record WriterReadabilityReport(
    double FleschReadingEase,
    string GradeLabel,
    int Sentences,
    double AvgWordsPerSentence,
    IReadOnlyList<string> RepeatedWords);

public sealed record WriterPageSetup(
    WriterPaperSize PaperSize = WriterPaperSize.A4,
    bool Landscape = false,
    WriterMarginPreset Margins = WriterMarginPreset.Normal,
    int ColumnCount = 1,
    double? CustomMarginPoints = null)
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

    public double MarginPoints => CustomMarginPoints.HasValue
        ? Math.Clamp(CustomMarginPoints.Value, 24.0, 144.0)
        : Margins switch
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

public sealed record WriterEndnote(
    string Id,
    int Number,
    string BlockId,
    string Text);

public sealed record WriterIndexEntry(
    string Id,
    string Term,
    string BlockId,
    string? SubTerm = null);

public sealed record WriterStyleTheme(
    string Name,
    string HeadingFont,
    string BodyFont,
    double BodySize,
    string HeadingColorHex,
    string BodyColorHex,
    string AccentColorHex,
    double LineSpacing);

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
    public WriterTableBorderPreset TableBorderPreset { get; set; } = WriterTableBorderPreset.All;
    public bool TableStripedRows { get; set; } = true;
    public string? BookmarkName { get; set; }
    public bool DropCap { get; set; }
    public string CalloutTone { get; set; } = "Note";
    public string? CaptionLabel { get; set; }
    public double FirstLineIndentPt { get; set; }
    public List<double> TabStopsPt { get; set; } = [];
    public byte[]? ImageBytes { get; set; }
    public double ImageWidthPercent { get; set; } = 80.0;
    public string ImageCaption { get; set; } = string.Empty;
    public List<WriterInlineRun> Runs { get; set; } = [];
    public bool HasRichRuns => Runs.Count > 0;
    public bool HasRevisions => Runs.Any(r => r.RevisionKind != WriterRevisionKind.None);

    /// <summary>
    /// Transforms text across all inline runs (if present) or plain Text while preserving
    /// bold/italic/color/highlight/hyperlink/revision metadata.
    /// </summary>
    public void TransformTextPreservingRuns(Func<string, string> transform)
    {
        if (HasRichRuns)
        {
            Runs = CoalesceRuns(Runs.Select(r => r with { Text = transform(r.Text) }).Where(r => r.Text.Length > 0).ToList());
            Text = string.Concat(Runs.Select(r => r.Text));
        }
        else
        {
            Text = transform(Text ?? string.Empty);
        }
    }

    /// <summary>
    /// Replaces a substring at [start..start+length] while preserving inline run styles.
    /// </summary>
    public void ReplaceSpanPreservingRuns(int start, int length, string replacement)
    {
        var full = Text ?? string.Empty;
        if (start < 0 || start > full.Length) return;
        length = Math.Clamp(length, 0, full.Length - start);
        if (!HasRichRuns)
        {
            Text = string.Concat(full.AsSpan(0, start), replacement, full.AsSpan(start + length));
            return;
        }

        var end = start + length;
        var next = new List<WriterInlineRun>(Runs.Count + 1);
        var pos = 0;
        var inserted = false;
        foreach (var r in Runs)
        {
            var rStart = pos;
            var rEnd = pos + r.Text.Length;
            pos = rEnd;

            if (rEnd <= start || rStart >= end)
            {
                if (!inserted && rStart >= start)
                {
                    if (!string.IsNullOrEmpty(replacement))
                        next.Add(r with { Text = replacement });
                    inserted = true;
                }
                next.Add(r);
                continue;
            }

            var beforeLen = Math.Max(0, start - rStart);
            var afterOffset = Math.Min(r.Text.Length, end - rStart);
            if (beforeLen > 0)
                next.Add(r with { Text = r.Text[..beforeLen] });
            if (!inserted)
            {
                if (!string.IsNullOrEmpty(replacement))
                    next.Add(r with { Text = replacement });
                inserted = true;
            }
            if (afterOffset < r.Text.Length)
                next.Add(r with { Text = r.Text[afterOffset..] });
        }
        if (!inserted && !string.IsNullOrEmpty(replacement))
            next.Add(new WriterInlineRun(replacement, Bold, Italic, Underline, Strikethrough, TextColorHex));

        Runs = CoalesceRuns(next);
        Text = string.Concat(Runs.Select(r => r.Text));
    }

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

    public bool AcceptFirstRevision()
    {
        var idx = Runs.FindIndex(r => r.RevisionKind != WriterRevisionKind.None);
        if (idx < 0) return false;
        var r = Runs[idx];
        if (r.RevisionKind == WriterRevisionKind.Deleted)
            Runs.RemoveAt(idx);
        else
            Runs[idx] = r with { RevisionKind = WriterRevisionKind.None, RevisionAuthor = null, RevisionUtc = null };
        Runs = CoalesceRuns(Runs);
        Text = string.Concat(Runs.Select(x => x.Text));
        if (Runs.Count == 1 && IsDefaultRun(Runs[0])) Runs.Clear();
        return true;
    }

    public bool RejectFirstRevision()
    {
        var idx = Runs.FindIndex(r => r.RevisionKind != WriterRevisionKind.None);
        if (idx < 0) return false;
        var r = Runs[idx];
        if (r.RevisionKind == WriterRevisionKind.Inserted)
            Runs.RemoveAt(idx);
        else
            Runs[idx] = r with { RevisionKind = WriterRevisionKind.None, RevisionAuthor = null, RevisionUtc = null };
        Runs = CoalesceRuns(Runs);
        Text = string.Concat(Runs.Select(x => x.Text));
        if (Runs.Count == 1 && IsDefaultRun(Runs[0])) Runs.Clear();
        return true;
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
            TableBorderPreset = TableBorderPreset,
            TableStripedRows = TableStripedRows,
            BookmarkName = BookmarkName,
            DropCap = DropCap,
            CalloutTone = CalloutTone,
            CaptionLabel = CaptionLabel,
            FirstLineIndentPt = FirstLineIndentPt,
            TabStopsPt = TabStopsPt.ToList(),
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
    public bool IsReadOnlyProtected { get; set; }
    public string WatermarkText { get; set; } = string.Empty;
    public bool DifferentFirstPageHeader { get; set; }
    public bool ShowLineNumbers { get; set; }
    public bool ShowPageBorder { get; set; }
    public bool SmartTypographyEnabled { get; set; } = true;
    public WriterPaperTint PaperTint { get; set; } = WriterPaperTint.White;
    public string ThemeName { get; set; } = "Modern";
    public WriterPageSetup PageSetup { get; set; } = new();
    public List<WriterBlock> Blocks { get; } = [];
    public List<WriterComment> Comments { get; } = [];
    public List<WriterFootnote> Footnotes { get; } = [];
    public List<WriterEndnote> Endnotes { get; } = [];
    public List<WriterCitation> Citations { get; } = [];
    public List<WriterIndexEntry> IndexEntries { get; } = [];
    public HashSet<string> CustomDictionary { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int AcceptAllRevisions() => Blocks.Sum(b => b.AcceptAllRevisions());
    public int RejectAllRevisions() => Blocks.Sum(b => b.RejectAllRevisions());

    /// <summary>
    /// Evaluates simple Word-style table formulas (=SUM(ABOVE), =AVERAGE(ABOVE), =COUNT(ABOVE), =MIN(ABOVE), =MAX(ABOVE), =SUM(LEFT)).
    /// </summary>
    public static int EvaluateTableFormulas(WriterBlock table)
    {
        if (table.Kind != WriterBlockKind.Table || table.TableRows.Count == 0)
            return 0;

        var evaluated = 0;
        for (var r = 0; r < table.TableRows.Count; r++)
        {
            var row = table.TableRows[r];
            for (var c = 0; c < row.Count; c++)
            {
                var raw = (row[c] ?? string.Empty).Trim();
                if (!raw.StartsWith('=')) continue;
                var upper = raw.ToUpperInvariant().Replace(" ", "", StringComparison.Ordinal);

                List<double>? values = null;
                string? fn = null;
                if (upper.EndsWith("(ABOVE)", StringComparison.Ordinal))
                {
                    fn = upper[1..^7];
                    values = [];
                    for (var pr = 0; pr < r; pr++)
                    {
                        if (c < table.TableRows[pr].Count && TryParseTableNumber(table.TableRows[pr][c], out var num))
                            values.Add(num);
                    }
                }
                else if (upper.EndsWith("(LEFT)", StringComparison.Ordinal))
                {
                    fn = upper[1..^6];
                    values = [];
                    for (var pc = 0; pc < c; pc++)
                    {
                        if (TryParseTableNumber(row[pc], out var num))
                            values.Add(num);
                    }
                }

                if (values is null || fn is null) continue;
                double? result = fn switch
                {
                    "SUM" => values.Sum(),
                    "AVERAGE" or "AVG" => values.Count > 0 ? values.Average() : 0,
                    "COUNT" => values.Count,
                    "MIN" => values.Count > 0 ? values.Min() : 0,
                    "MAX" => values.Count > 0 ? values.Max() : 0,
                    _ => null
                };
                if (result is { } val)
                {
                    row[c] = val == Math.Truncate(val)
                        ? ((long)val).ToString(System.Globalization.CultureInfo.InvariantCulture)
                        : val.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                    evaluated++;
                }
            }
        }
        return evaluated;
    }

    private static bool TryParseTableNumber(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var clean = text.Trim().Replace("$", "", StringComparison.Ordinal).Replace(",", "", StringComparison.Ordinal).TrimEnd('%');
        return double.TryParse(clean, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    /// <summary>
    /// Moves a heading and its child blocks up or down past the adjacent sibling section.
    /// </summary>
    public bool MoveHeadingSection(string headingBlockId, bool moveUp)
    {
        var idx = Blocks.FindIndex(b => string.Equals(b.Id, headingBlockId, StringComparison.Ordinal));
        if (idx < 0) return false;
        var level = HeadingRank(Blocks[idx].Kind);
        if (level == 0) return false;

        var end = idx + 1;
        while (end < Blocks.Count && (HeadingRank(Blocks[end].Kind) == 0 || HeadingRank(Blocks[end].Kind) > level))
            end++;

        var section = Blocks.GetRange(idx, end - idx);
        if (moveUp)
        {
            if (idx == 0) return false;
            var prevStart = idx - 1;
            while (prevStart > 0 && (HeadingRank(Blocks[prevStart].Kind) == 0 || HeadingRank(Blocks[prevStart].Kind) > level))
                prevStart--;
            Blocks.RemoveRange(idx, section.Count);
            Blocks.InsertRange(prevStart, section);
            return true;
        }
        else
        {
            if (end >= Blocks.Count) return false;
            var nextEnd = end + 1;
            while (nextEnd < Blocks.Count && (HeadingRank(Blocks[nextEnd].Kind) == 0 || HeadingRank(Blocks[nextEnd].Kind) > level))
                nextEnd++;
            var nextLen = nextEnd - end;
            Blocks.RemoveRange(idx, section.Count);
            Blocks.InsertRange(idx + nextLen, section);
            return true;
        }
    }

    private static int HeadingRank(WriterBlockKind kind) => kind switch
    {
        WriterBlockKind.Title => 1,
        WriterBlockKind.Heading1 => 2,
        WriterBlockKind.Heading2 => 3,
        WriterBlockKind.Heading3 => 4,
        _ => 0
    };

    /// <summary>
    /// Computes Flesch Reading Ease, sentence statistics, and consecutive repeated-word alerts.
    /// </summary>
    public WriterReadabilityReport ComputeReadability()
    {
        var allText = string.Join("\n", Blocks
            .Where(b => b.Kind is not (WriterBlockKind.Divider or WriterBlockKind.PageBreak or WriterBlockKind.Image or WriterBlockKind.Table))
            .Select(b => b.Text));

        var words = new List<string>();
        var current = new System.Text.StringBuilder();
        var sentences = 0;
        foreach (var ch in allText)
        {
            if (char.IsLetterOrDigit(ch) || ch == '\'')
            {
                current.Append(ch);
            }
            else
            {
                if (current.Length > 0) { words.Add(current.ToString()); current.Clear(); }
                if (ch is '.' or '!' or '?') sentences++;
            }
        }
        if (current.Length > 0) words.Add(current.ToString());
        sentences = Math.Max(1, sentences);

        var repeated = new List<string>();
        var syllables = 0;
        for (var i = 0; i < words.Count; i++)
        {
            syllables += CountSyllables(words[i]);
            if (i > 0 && words[i].Length >= 2 && string.Equals(words[i], words[i - 1], StringComparison.OrdinalIgnoreCase))
                repeated.Add($"{words[i - 1]} {words[i]}");
        }

        var wordCount = Math.Max(1, words.Count);
        var avgWps = (double)wordCount / sentences;
        var avgSpw = (double)syllables / wordCount;
        var flesch = Math.Clamp(206.835 - 1.015 * avgWps - 84.6 * avgSpw, 0, 100);
        var grade = flesch switch
        {
            >= 80 => "Very Easy",
            >= 65 => "Plain English",
            >= 50 => "Standard",
            >= 30 => "College / Technical",
            _ => "Dense / Legal"
        };
        return new WriterReadabilityReport(Math.Round(flesch, 1), grade, sentences, Math.Round(avgWps, 1), repeated.Distinct(StringComparer.OrdinalIgnoreCase).Take(10).ToList());
    }

    private static int CountSyllables(string word)
    {
        var w = word.ToLowerInvariant().Trim('\'');
        if (w.Length <= 3) return 1;
        var count = 0;
        var prevVowel = false;
        foreach (var ch in w)
        {
            var isV = ch is 'a' or 'e' or 'i' or 'o' or 'u' or 'y';
            if (isV && !prevVowel) count++;
            prevVowel = isV;
        }
        if (w.EndsWith('e') && count > 1) count--;
        return Math.Max(1, count);
    }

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
