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
        TextAnnotation => "Add text note",
        InkAnnotation => "Add ink stroke",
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
