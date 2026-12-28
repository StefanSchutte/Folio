using Folio.Core.Abstractions;
using Folio.Pdf.Core.Models;

namespace Folio.Pdf.Core.Commands;

public sealed class RotatePageCommand(PdfDocumentModel model, int pageIndex, int deltaDegrees) : IUndoableCommand
{
    private readonly int _normalizedDelta = PdfPageInfo.NormalizeRotation(deltaDegrees);
    private PdfPageInfo? _previous;

    public string Description => $"Rotate page {pageIndex + 1} ({(_normalizedDelta == 90 ? "CW" : "CCW")})";

    public void Execute()
    {
        _previous = model.Pages[pageIndex];
        var nextRotation = PdfPageInfo.NormalizeRotation(_previous.RotationDegrees + _normalizedDelta);
        model.Pages[pageIndex] = _previous with { RotationDegrees = nextRotation };
    }

    public void Undo()
    {
        if (_previous is not null)
            model.Pages[pageIndex] = _previous;
    }
}

public sealed class DeletePageCommand(PdfDocumentModel model, int pageIndex) : IUndoableCommand
{
    private PdfPageInfo? _removed;

    public string Description => $"Delete page {pageIndex + 1}";

    public void Execute()
    {
        _removed = model.Pages[pageIndex];
        model.Pages.RemoveAt(pageIndex);
    }

    public void Undo()
    {
        if (_removed is not null)
            model.Pages.Insert(pageIndex, _removed);
    }
}

public sealed class ReorderPageCommand(PdfDocumentModel model, int fromIndex, int toIndex) : IUndoableCommand
{
    public string Description => $"Move page {fromIndex + 1} to {toIndex + 1}";

    public void Execute() => Move(fromIndex, toIndex);

    public void Undo() => Move(toIndex, fromIndex);

    private void Move(int src, int dst)
    {
        if (src == dst) return;
        var item = model.Pages[src];
        model.Pages.RemoveAt(src);
        model.Pages.Insert(dst, item);
    }
}

public sealed class InsertPagesCommand(
    PdfDocumentModel model,
    int insertIndex,
    IReadOnlyList<PdfPageInfo> pagesToInsert,
    string sourceLabel) : IUndoableCommand
{
    public string Description => $"Insert {pagesToInsert.Count} page(s) from {sourceLabel}";

    public void Execute()
    {
        model.Pages.InsertRange(insertIndex, pagesToInsert);
    }

    public void Undo()
    {
        model.Pages.RemoveRange(insertIndex, pagesToInsert.Count);
    }
}

public sealed class SetWatermarkCommand(PdfDocumentModel model, PdfWatermarkOptions? nextWatermark) : IUndoableCommand
{
    private PdfWatermarkOptions? _previous;

    public string Description => nextWatermark is null ? "Remove watermark" : $"Set watermark \"{nextWatermark.Text}\"";

    public void Execute()
    {
        _previous = model.Watermark;
        model.Watermark = nextWatermark;
    }

    public void Undo()
    {
        model.Watermark = _previous;
    }
}

public sealed class AddAnnotationCommand(PdfPageInfo page, PdfAnnotation annotation) : IUndoableCommand
{
    public string Description => annotation switch
    {
        HighlightAnnotation => "Add highlight",
        RectAnnotation => "Add rectangle",
        EllipseAnnotation => "Add ellipse",
        ArrowAnnotation => "Add arrow",
        StampAnnotation s => $"Add stamp ({s.Label})",
        TextAnnotation => "Add text note",
        InkAnnotation => "Add ink stroke",
        WhiteoutAnnotation => "Add whiteout cover",
        RedactionAnnotation => "Mark redaction",
        _ => "Add annotation"
    };

    public void Execute() => page.Annotations.Add(annotation);

    public void Undo() => page.Annotations.Remove(annotation);
}

public sealed class RemoveAnnotationCommand(PdfPageInfo page, PdfAnnotation annotation) : IUndoableCommand
{
    private int _removedIndex = -1;

    public string Description => "Remove annotation";

    public void Execute()
    {
        _removedIndex = page.Annotations.IndexOf(annotation);
        if (_removedIndex >= 0)
            page.Annotations.RemoveAt(_removedIndex);
    }

    public void Undo()
    {
        if (_removedIndex >= 0 && _removedIndex <= page.Annotations.Count)
            page.Annotations.Insert(_removedIndex, annotation);
        else
            page.Annotations.Add(annotation);
    }
}

public sealed class MoveAnnotationCommand(PdfPageInfo page, string annotationId, double deltaX, double deltaY) : IUndoableCommand
{
    private PdfAnnotation? _before;

    public string Description => "Move annotation";

    public void Execute()
    {
        var idx = page.Annotations.FindIndex(a => a.Id == annotationId);
        if (idx < 0) return;
        _before = page.Annotations[idx];
        page.Annotations[idx] = Shift(_before, deltaX, deltaY);
    }

    public void Undo()
    {
        if (_before is null) return;
        var idx = page.Annotations.FindIndex(a => a.Id == annotationId);
        if (idx >= 0)
            page.Annotations[idx] = _before;
    }

    private static PdfAnnotation Shift(PdfAnnotation annotation, double dx, double dy) => annotation switch
    {
        HighlightAnnotation h => h with { Rect = OffsetRect(h.Rect, dx, dy) },
        RectAnnotation r => r with { Rect = OffsetRect(r.Rect, dx, dy) },
        EllipseAnnotation e => e with { Rect = OffsetRect(e.Rect, dx, dy) },
        WhiteoutAnnotation w => w with { Rect = OffsetRect(w.Rect, dx, dy) },
        RedactionAnnotation d => d with { Rect = OffsetRect(d.Rect, dx, dy) },
        TextAnnotation t => t with { X = Math.Clamp(t.X + dx, 0, 0.98), Y = Math.Clamp(t.Y + dy, 0, 0.98) },
        StickyNoteAnnotation sn => sn with { X = Math.Clamp(sn.X + dx, 0, 0.96), Y = Math.Clamp(sn.Y + dy, 0, 0.96) },
        StampAnnotation s => s with { X = Math.Clamp(s.X + dx, 0, 0.95), Y = Math.Clamp(s.Y + dy, 0, 0.95) },
        ImageStampAnnotation img => img with { Rect = OffsetRect(img.Rect, dx, dy) },
        ArrowAnnotation a => a with
        {
            Start = new NormalizedPoint(Math.Clamp(a.Start.X + dx, 0, 1), Math.Clamp(a.Start.Y + dy, 0, 1)),
            End = new NormalizedPoint(Math.Clamp(a.End.X + dx, 0, 1), Math.Clamp(a.End.Y + dy, 0, 1))
        },
        InkAnnotation ink => ink with
        {
            Points = ink.Points.Select(p => new NormalizedPoint(Math.Clamp(p.X + dx, 0, 1), Math.Clamp(p.Y + dy, 0, 1))).ToArray()
        },
        var other => other
    };

    private static NormalizedRect OffsetRect(NormalizedRect r, double dx, double dy) => new(
        Math.Clamp(r.X + dx, 0, Math.Max(0, 1 - r.Width)),
        Math.Clamp(r.Y + dy, 0, Math.Max(0, 1 - r.Height)),
        r.Width,
        r.Height);
}

public sealed class SetAddPageNumbersCommand(PdfDocumentModel model, bool enabled) : IUndoableCommand
{
    private bool _previous;

    public string Description => enabled ? "Enable page numbers" : "Disable page numbers";

    public void Execute()
    {
        _previous = model.AddPageNumbers;
        model.AddPageNumbers = enabled;
    }

    public void Undo() => model.AddPageNumbers = _previous;
}

public sealed class UpdateMetadataCommand(PdfDocumentModel model, string? title, string? author, string? subject) : IUndoableCommand
{
    private PdfDocumentMetadata? _previous;

    public string Description => "Update document metadata";

    public void Execute()
    {
        _previous = model.Metadata;
        model.Metadata = model.Metadata with
        {
            Title = string.IsNullOrWhiteSpace(title) ? null : title.Trim(),
            Author = string.IsNullOrWhiteSpace(author) ? null : author.Trim(),
            Subject = string.IsNullOrWhiteSpace(subject) ? null : subject.Trim()
        };
    }

    public void Undo()
    {
        if (_previous is not null)
            model.Metadata = _previous;
    }
}

public sealed class CropPageCommand(PdfDocumentModel model, int pageIndex, NormalizedRect? cropBox) : IUndoableCommand
{
    private PdfPageInfo? _previous;

    public string Description => cropBox is null ? $"Reset crop on page {pageIndex + 1}" : $"Crop page {pageIndex + 1}";

    public void Execute()
    {
        _previous = model.Pages[pageIndex];
        model.Pages[pageIndex] = _previous with { CropBox = cropBox };
    }

    public void Undo()
    {
        if (_previous is not null)
            model.Pages[pageIndex] = _previous;
    }
}

public sealed class CropAllPagesCommand(PdfDocumentModel model, NormalizedRect? cropBox) : IUndoableCommand
{
    private List<PdfPageInfo>? _previous;

    public string Description => cropBox is null ? "Reset crop on all pages" : "Crop all pages";

    public void Execute()
    {
        _previous = model.Pages.ToList();
        for (var i = 0; i < model.Pages.Count; i++)
            model.Pages[i] = model.Pages[i] with { CropBox = cropBox };
    }

    public void Undo()
    {
        if (_previous is null) return;
        model.Pages.Clear();
        model.Pages.AddRange(_previous);
    }
}

public sealed class SetBatesCommand(PdfDocumentModel model, PdfBatesOptions? nextBates) : IUndoableCommand
{
    private PdfBatesOptions? _previous;

    public string Description => nextBates is null ? "Clear Bates numbering" : $"Set Bates prefix \"{nextBates.Prefix}\"";

    public void Execute()
    {
        _previous = model.Bates;
        model.Bates = nextBates;
    }

    public void Undo() => model.Bates = _previous;
}

public sealed class SetHeaderFooterCommand(PdfDocumentModel model, PdfHeaderFooterOptions? nextOptions) : IUndoableCommand
{
    private PdfHeaderFooterOptions? _previous;

    public string Description => nextOptions is null || nextOptions.IsEmpty ? "Clear headers & footers" : "Update headers & footers";

    public void Execute()
    {
        _previous = model.HeaderFooter;
        model.HeaderFooter = nextOptions is { IsEmpty: false } ? nextOptions : null;
    }

    public void Undo() => model.HeaderFooter = _previous;
}

public sealed class ResizeAnnotationCommand(PdfPageInfo page, string annotationId, NormalizedRect nextRect) : IUndoableCommand
{
    private PdfAnnotation? _before;

    public string Description => "Resize annotation";

    public void Execute()
    {
        var idx = page.Annotations.FindIndex(a => a.Id == annotationId);
        if (idx < 0) return;
        _before = page.Annotations[idx];
        page.Annotations[idx] = _before switch
        {
            HighlightAnnotation h => h with { Rect = nextRect },
            RectAnnotation r => r with { Rect = nextRect },
            EllipseAnnotation e => e with { Rect = nextRect },
            WhiteoutAnnotation w => w with { Rect = nextRect },
            RedactionAnnotation d => d with { Rect = nextRect },
            ImageStampAnnotation img => img with { Rect = nextRect },
            var other => other
        };
    }

    public void Undo()
    {
        if (_before is null) return;
        var idx = page.Annotations.FindIndex(a => a.Id == annotationId);
        if (idx >= 0) page.Annotations[idx] = _before;
    }
}

public sealed class UpdateTextAnnotationCommand(PdfPageInfo page, string annotationId, string nextText, double nextFontSize, string nextColorHex) : IUndoableCommand
{
    private TextAnnotation? _before;

    public string Description => "Edit text annotation";

    public void Execute()
    {
        var idx = page.Annotations.FindIndex(a => a.Id == annotationId);
        if (idx < 0 || page.Annotations[idx] is not TextAnnotation existing) return;
        _before = existing;
        page.Annotations[idx] = existing with { Text = nextText, FontSize = nextFontSize, ColorHex = nextColorHex };
    }

    public void Undo()
    {
        if (_before is null) return;
        var idx = page.Annotations.FindIndex(a => a.Id == annotationId);
        if (idx >= 0) page.Annotations[idx] = _before;
    }
}

public sealed class AddBatchRedactionsCommand(PdfDocumentModel model, IReadOnlyList<(string PageId, RedactionAnnotation Redaction)> items) : IUndoableCommand
{
    public string Description => $"Mark {items.Count} search match(es) for redaction";

    public void Execute()
    {
        foreach (var (pageId, redaction) in items)
        {
            var page = model.Pages.FirstOrDefault(p => p.Id == pageId);
            page?.Annotations.Add(redaction);
        }
    }

    public void Undo()
    {
        foreach (var (pageId, redaction) in items)
        {
            var page = model.Pages.FirstOrDefault(p => p.Id == pageId);
            page?.Annotations.Remove(redaction);
        }
    }
}

public sealed class InsertBlankPageCommand(PdfDocumentModel model, int insertIndex, double widthPts = 595.0, double heightPts = 842.0) : IUndoableCommand
{
    private readonly PdfPageInfo _blank = new(-1, widthPts, heightPts, IsBlankPage: true);

    public string Description => $"Insert blank page at {insertIndex + 1}";

    public void Execute() => model.Pages.Insert(Math.Clamp(insertIndex, 0, model.Pages.Count), _blank);

    public void Undo() => model.Pages.Remove(_blank);
}

public sealed class DuplicatePageCommand(PdfDocumentModel model, int sourceIndex) : IUndoableCommand
{
    private PdfPageInfo? _duplicate;

    public string Description => $"Duplicate page {sourceIndex + 1}";

    public void Execute()
    {
        var orig = model.Pages[sourceIndex];
        var newId = Guid.NewGuid().ToString("N");
        _duplicate = orig with { PageId = newId, Id = newId, Annotations = orig.Annotations.ToList() };
        model.Pages.Insert(sourceIndex + 1, _duplicate);
    }

    public void Undo()
    {
        if (_duplicate is not null) model.Pages.Remove(_duplicate);
    }
}

public sealed class ReversePagesCommand(PdfDocumentModel model) : IUndoableCommand
{
    public string Description => "Reverse page order";
    public void Execute() => model.Pages.Reverse();
    public void Undo() => model.Pages.Reverse();
}

public sealed class UpdateFormFieldCommand(PdfFormFieldInfo formField, string nextValue, bool nextChecked) : IUndoableCommand
{
    private readonly string _prevValue = formField.Value;
    private readonly bool _prevChecked = formField.IsChecked;
    private readonly bool _prevModified = formField.IsModified;

    public string Description => $"Edit form field \"{formField.Name}\"";

    public void Execute()
    {
        if (formField.IsCheckBox) formField.IsChecked = nextChecked;
        else formField.Value = nextValue;
        formField.IsModified = true;
    }

    public void Undo()
    {
        formField.Value = _prevValue;
        formField.IsChecked = _prevChecked;
        formField.IsModified = _prevModified;
    }
}

public sealed class AddBatchAnnotationsCommand(string description, PdfDocumentModel model, IReadOnlyList<(string PageId, PdfAnnotation Annotation)> items) : IUndoableCommand
{
    public string Description => description;

    public void Execute()
    {
        foreach (var (pageId, ann) in items)
            model.Pages.FirstOrDefault(p => p.Id == pageId)?.Annotations.Add(ann);
    }

    public void Undo()
    {
        foreach (var (pageId, ann) in items)
            model.Pages.FirstOrDefault(p => p.Id == pageId)?.Annotations.Remove(ann);
    }
}

public sealed class AddBookmarkCommand(PdfDocumentModel model, PdfBookmarkItem item) : IUndoableCommand
{
    public string Description => $"Add bookmark \"{item.Title}\"";
    public void Execute() => model.Bookmarks.Add(item);
    public void Undo() => model.Bookmarks.Remove(item);
}

public sealed class RemoveBookmarkCommand(PdfDocumentModel model, PdfBookmarkItem item) : IUndoableCommand
{
    private int _index = -1;
    public string Description => $"Remove bookmark \"{item.Title}\"";

    public void Execute()
    {
        _index = model.Bookmarks.IndexOf(item);
        if (_index >= 0) model.Bookmarks.RemoveAt(_index);
    }

    public void Undo()
    {
        if (_index >= 0 && _index <= model.Bookmarks.Count)
            model.Bookmarks.Insert(_index, item);
        else
            model.Bookmarks.Add(item);
    }
}
