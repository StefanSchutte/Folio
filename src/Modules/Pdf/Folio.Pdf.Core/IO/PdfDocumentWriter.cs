using System.Globalization;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.AcroForms;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace Folio.Pdf.Core.IO;

public interface IPdfDocumentWriter
{
    Task SaveAsync(
        PdfDocumentModel model,
        string destinationPath,
        int redactionDpi = 240,
        CancellationToken cancellationToken = default);

    Task ExtractPagesAsync(
        PdfDocumentModel model,
        IReadOnlyList<int> logicalPageIndices,
        string destinationPath,
        CancellationToken cancellationToken = default);

    Task<(long BeforeBytes, long AfterBytes)> OptimizeAsync(
        string sourcePath,
        string destinationPath,
        string? openPassword = null,
        CancellationToken cancellationToken = default);

    Task FlattenAsync(
        PdfDocumentModel model,
        string destinationPath,
        int dpi = 200,
        CancellationToken cancellationToken = default);

    Task<bool> SanitizePrivacyAsync(
        PdfDocumentModel model,
        string destinationPath,
        int dpi = 200,
        CancellationToken cancellationToken = default);

    Task<int> SplitEveryNPagesAsync(
        PdfDocumentModel model,
        int pagesPerChunk,
        string outputFolder,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Writes a <see cref="PdfDocumentModel"/> atomically via a sibling temporary file.
/// Supports reordering, rotating, deleting, merging multiple source PDFs, watermarks,
/// vector annotations, and verified high-DPI burn-in redaction for redacted pages only.
/// </summary>
public sealed class PdfDocumentWriter(IPdfRenderScheduler renderScheduler) : IPdfDocumentWriter
{
    public Task SaveAsync(
        PdfDocumentModel model,
        string destinationPath,
        int redactionDpi = 240,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => WritePages(model, model.Pages, destinationPath, redactionDpi, cancellationToken), cancellationToken);
    }

    public Task ExtractPagesAsync(
        PdfDocumentModel model,
        IReadOnlyList<int> logicalPageIndices,
        string destinationPath,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var selected = logicalPageIndices
                .Where(i => i >= 0 && i < model.Pages.Count)
                .Select(i => model.Pages[i])
                .ToList();

            if (selected.Count == 0)
                throw new ArgumentException("At least one valid page index must be selected.", nameof(logicalPageIndices));

            WritePages(model, selected, destinationPath, redactionDpi: 240, cancellationToken);
        }, cancellationToken);
    }

    public Task<(long BeforeBytes, long AfterBytes)> OptimizeAsync(
        string sourcePath,
        string destinationPath,
        string? openPassword = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var fullSrc = Path.GetFullPath(sourcePath);
            var fullDest = Path.GetFullPath(destinationPath);
            var beforeBytes = new FileInfo(fullSrc).Length;
            var destDir = Path.GetDirectoryName(fullDest) ?? ".";
            Directory.CreateDirectory(destDir);
            var tempPath = Path.Combine(destDir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

            try
            {
                using (var srcDoc = string.IsNullOrEmpty(openPassword)
                    ? PdfReader.Open(fullSrc, PdfDocumentOpenMode.Import)
                    : PdfReader.Open(fullSrc, openPassword, PdfDocumentOpenMode.Import))
                using (var output = new PdfDocument())
                {
                    output.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
                    output.Options.CompressContentStreams = true;
                    output.Options.UseFlateDecoderForJpegImages = PdfUseFlateDecoderForJpegImages.Automatic;
                    output.Info.Title = srcDoc.Info.Title;
                    output.Info.Author = srcDoc.Info.Author;
                    output.Info.Subject = srcDoc.Info.Subject;
                    output.Info.Creator = "Folio Document Suite";

                    for (var i = 0; i < srcDoc.PageCount; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        output.AddPage(srcDoc.Pages[i]);
                    }
                    output.Save(tempPath);
                }

                File.Move(tempPath, fullDest, overwrite: true);
                var afterBytes = new FileInfo(fullDest).Length;
                return (beforeBytes, afterBytes);
            }
            catch
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { /* best-effort */ }
                }
                throw;
            }
        }, cancellationToken);
    }

    public Task FlattenAsync(
        PdfDocumentModel model,
        string destinationPath,
        int dpi = 200,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            SystemFontResolver.EnsureRegistered();
            var fullDest = Path.GetFullPath(destinationPath);
            var destDir = Path.GetDirectoryName(fullDest) ?? ".";
            Directory.CreateDirectory(destDir);
            var tempPath = Path.Combine(destDir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");
            var disposables = new List<IDisposable>();

            try
            {
                using (var output = new PdfDocument())
                {
                    output.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
                    output.Info.Title = model.Metadata.Title ?? string.Empty;
                    output.Info.Author = model.Metadata.Author ?? string.Empty;
                    output.Info.Creator = "Folio";

                    for (var i = 0; i < model.Pages.Count; i++)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var pageInfo = model.Pages[i];
                        var srcPath = pageInfo.SourceFilePath ?? model.FilePath;
                        var outPage = BuildRedactedPage(output, srcPath, pageInfo, dpi, disposables, model.OpenPassword);
                        ApplyCropBox(outPage, pageInfo.CropBox);
                        var pageLabel = model.AddPageNumbers
                            ? string.Create(CultureInfo.InvariantCulture, $"Page {i + 1} of {model.Pages.Count}")
                            : null;
                        var batesLabel = FormatBatesLabel(model.Bates, i);
                        DrawOverlays(outPage, pageInfo, model.Watermark, pageLabel, batesLabel, model.HeaderFooter, i + 1, model.Pages.Count, model.Metadata.Title, includeRedactions: false, pageRotation: 0, burnStandardAnnots: true);
                    }

                    output.Save(tempPath);
                }

                File.Move(tempPath, fullDest, overwrite: true);
            }
            catch
            {
                if (File.Exists(tempPath))
                {
                    try { File.Delete(tempPath); } catch { /* ignore */ }
                }
                throw;
            }
            finally
            {
                foreach (var d in disposables) d.Dispose();
            }
        }, cancellationToken);
    }

    public Task<bool> SanitizePrivacyAsync(
        PdfDocumentModel model,
        string destinationPath,
        int dpi = 200,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            // Strip all identifying metadata & flatten every page (burning redactions & locking forms)
            var sanitized = new PdfDocumentModel(
                model.DocumentId,
                model.FilePath,
                new PdfDocumentMetadata(null, null, null, null, null, model.Pages.Count, 0),
                model.Pages);
            sanitized.OpenPassword = model.OpenPassword;
            sanitized.Watermark = model.Watermark;
            sanitized.Bates = model.Bates;
            sanitized.HeaderFooter = model.HeaderFooter;
            sanitized.AddPageNumbers = model.AddPageNumbers;

            FlattenAsync(sanitized, destinationPath, dpi, cancellationToken).GetAwaiter().GetResult();

            // Verify with PdfPig that flattened/sanitized output exposes zero extractable text streams
            using var check = UglyToad.PdfPig.PdfDocument.Open(destinationPath);
            var leakedChars = 0;
            for (var p = 1; p <= check.NumberOfPages; p++)
                leakedChars += check.GetPage(p).Text.Trim().Length;
            return leakedChars == 0;
        }, cancellationToken);
    }

    public Task<int> SplitEveryNPagesAsync(
        PdfDocumentModel model,
        int pagesPerChunk,
        string outputFolder,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            var chunk = Math.Max(1, pagesPerChunk);
            Directory.CreateDirectory(outputFolder);
            var stem = Path.GetFileNameWithoutExtension(model.FilePath);
            var filesCreated = 0;
            for (var start = 0; start < model.Pages.Count; start += chunk)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var slice = model.Pages.Skip(start).Take(chunk).ToList();
                filesCreated++;
                var dest = Path.Combine(outputFolder, string.Create(CultureInfo.InvariantCulture, $"{stem}_part_{filesCreated:000}.pdf"));
                WritePages(model, slice, dest, redactionDpi: 240, cancellationToken);
            }
            return filesCreated;
        }, cancellationToken);
    }

    private void WritePages(
        PdfDocumentModel model,
        List<PdfPageInfo> pages,
        string destinationPath,
        int redactionDpi,
        CancellationToken cancellationToken)
    {
        if (pages.Count == 0)
            throw new InvalidOperationException("Cannot save a PDF with zero pages.");

        SystemFontResolver.EnsureRegistered();

        var fullDest = Path.GetFullPath(destinationPath);
        var destDir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(destDir);
        var tempPath = Path.Combine(destDir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        var pathComparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var importedDocs = new Dictionary<string, PdfDocument>(pathComparer);
        var disposables = new List<IDisposable>();

        try
        {
            var canModifyInPlaceForForms =
                model.FormFields.Any(f => f.IsModified) &&
                !pages.Any(p => p.HasRedactions) &&
                pages.All(p => p.SourceFilePath is null) &&
                pages.Count == model.Metadata.PageCount &&
                Enumerable.Range(0, pages.Count).All(i => pages[i].SourcePageIndex == i);

            if (canModifyInPlaceForForms)
            {
                using (var modDoc = string.IsNullOrEmpty(model.OpenPassword)
                    ? PdfReader.Open(model.FilePath, PdfDocumentOpenMode.Modify)
                    : PdfReader.Open(model.FilePath, model.OpenPassword, PdfDocumentOpenMode.Modify))
                {
                    modDoc.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
                    modDoc.Info.Title = model.Metadata.Title ?? string.Empty;
                    modDoc.Info.Author = model.Metadata.Author ?? string.Empty;
                    modDoc.Info.Subject = model.Metadata.Subject ?? string.Empty;

                    if (modDoc.AcroForm is { } acro)
                    {
                        if (acro.Elements.ContainsKey("/NeedAppearances"))
                            acro.Elements["/NeedAppearances"] = new PdfBoolean(true);
                        else
                            acro.Elements.Add("/NeedAppearances", new PdfBoolean(true));

                        foreach (var f in model.FormFields.Where(x => x.IsModified))
                        {
                            var target = acro.Fields[f.Name];
                            if (target is PdfTextField tf)
                                tf.Value = new PdfString(f.Value ?? string.Empty);
                            else if (target is PdfCheckBoxField cb)
                                cb.Checked = f.IsChecked;
                            else if (target is PdfComboBoxField cmb)
                                cmb.Value = new PdfString(f.Value ?? string.Empty);
                            else if (target is PdfRadioButtonField rb && !string.IsNullOrEmpty(f.Value))
                                rb.Value = new PdfName("/" + f.Value.TrimStart('/'));
                        }
                    }

                    for (var i = 0; i < Math.Min(pages.Count, modDoc.PageCount); i++)
                    {
                        var pageInfo = pages[i];
                        var outPage = modDoc.Pages[i];
                        if (pageInfo.RotationDegrees != 0)
                            outPage.Rotate = PdfPageInfo.NormalizeRotation(outPage.Rotate + pageInfo.RotationDegrees);
                        ApplyCropBox(outPage, pageInfo.CropBox);
                        var pageLabel = model.AddPageNumbers
                            ? string.Create(CultureInfo.InvariantCulture, $"Page {i + 1} of {pages.Count}")
                            : null;
                        var batesLabel = FormatBatesLabel(model.Bates, i);
                        if (model.Watermark is not null || pageInfo.Annotations.Count > 0 || pageLabel is not null || batesLabel is not null || model.HeaderFooter is { IsEmpty: false })
                            DrawOverlays(outPage, pageInfo, model.Watermark, pageLabel, batesLabel, model.HeaderFooter, i + 1, pages.Count, model.Metadata.Title, includeRedactions: false, pageRotation: outPage.Rotate);
                        WriteStandardAnnots(modDoc, outPage, pageInfo);
                    }

                    WriteBookmarks(modDoc, model.Bookmarks);
                    ApplySecuritySettings(modDoc, model);
                    modDoc.Save(tempPath);
                }

                File.Move(tempPath, fullDest, overwrite: true);
                return;
            }

            using (var output = new PdfDocument())
            {
                output.Options.FlateEncodeMode = PdfFlateEncodeMode.BestCompression;
                output.Info.Title = model.Metadata.Title ?? string.Empty;
                output.Info.Author = model.Metadata.Author ?? string.Empty;
                output.Info.Subject = model.Metadata.Subject ?? string.Empty;
                output.Info.Creator = "Folio Document Suite";

                for (var pageIdx = 0; pageIdx < pages.Count; pageIdx++)
                {
                    var pageInfo = pages[pageIdx];
                    var pageLabel = model.AddPageNumbers
                        ? string.Create(CultureInfo.InvariantCulture, $"Page {pageIdx + 1} of {pages.Count}")
                        : null;
                    var batesLabel = FormatBatesLabel(model.Bates, pageIdx);
                    cancellationToken.ThrowIfCancellationRequested();
                    var sourcePath = pageInfo.SourceFilePath ?? model.FilePath;

                    if (pageInfo.IsBlankPage || pageInfo.SourcePageIndex < 0)
                    {
                        var outPage = output.AddPage();
                        outPage.Width = XUnit.FromPoint(pageInfo.EffectiveWidthPoints);
                        outPage.Height = XUnit.FromPoint(pageInfo.EffectiveHeightPoints);
                        ApplyCropBox(outPage, pageInfo.CropBox);
                        DrawOverlays(outPage, pageInfo, model.Watermark, pageLabel, batesLabel, model.HeaderFooter, pageIdx + 1, pages.Count, model.Metadata.Title, includeRedactions: false, pageRotation: 0);
                        WriteStandardAnnots(output, outPage, pageInfo);
                    }
                    else if (pageInfo.HasRedactions)
                    {
                        var outPage = BuildRedactedPage(output, sourcePath, pageInfo, redactionDpi, disposables, model.OpenPassword);
                        ApplyCropBox(outPage, pageInfo.CropBox);
                        DrawOverlays(outPage, pageInfo, model.Watermark, pageLabel, batesLabel, model.HeaderFooter, pageIdx + 1, pages.Count, model.Metadata.Title, includeRedactions: false, pageRotation: 0);
                        WriteStandardAnnots(output, outPage, pageInfo);
                    }
                    else
                    {
                        if (!importedDocs.TryGetValue(sourcePath, out var srcDoc))
                        {
                            var pwd = pathComparer.Equals(sourcePath, model.FilePath) ? model.OpenPassword : null;
                            srcDoc = string.IsNullOrEmpty(pwd)
                                ? PdfReader.Open(sourcePath, PdfDocumentOpenMode.Import)
                                : PdfReader.Open(sourcePath, pwd, PdfDocumentOpenMode.Import);
                            importedDocs[sourcePath] = srcDoc;
                        }

                        var outPage = output.AddPage(srcDoc.Pages[pageInfo.SourcePageIndex]);
                        if (pageInfo.RotationDegrees != 0)
                        {
                            outPage.Rotate = PdfPageInfo.NormalizeRotation(outPage.Rotate + pageInfo.RotationDegrees);
                        }
                        ApplyCropBox(outPage, pageInfo.CropBox);

                        if (model.Watermark is not null || pageInfo.Annotations.Count > 0 || pageLabel is not null || batesLabel is not null || model.HeaderFooter is { IsEmpty: false })
                        {
                            DrawOverlays(outPage, pageInfo, model.Watermark, pageLabel, batesLabel, model.HeaderFooter, pageIdx + 1, pages.Count, model.Metadata.Title, includeRedactions: false, pageRotation: outPage.Rotate);
                        }
                        WriteStandardAnnots(output, outPage, pageInfo);
                    }
                }

                WriteBookmarks(output, model.Bookmarks);
                ApplySecuritySettings(output, model);

                output.Save(tempPath);
            }

            // Release all imported source handles before atomically replacing destination (required on Windows).
            foreach (var doc in importedDocs.Values)
                doc.Dispose();
            importedDocs.Clear();

            File.Move(tempPath, fullDest, overwrite: true);
        }
        catch
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { /* best-effort cleanup */ }
            }
            throw;
        }
        finally
        {
            foreach (var doc in importedDocs.Values)
                doc.Dispose();
            foreach (var d in disposables)
                d.Dispose();
        }
    }

    private static void ApplySecuritySettings(PdfDocument doc, PdfDocumentModel model)
    {
        if (string.IsNullOrEmpty(model.UserPassword) && string.IsNullOrEmpty(model.OwnerPassword))
            return;
        var sec = doc.SecuritySettings;
        if (!string.IsNullOrEmpty(model.UserPassword)) sec.UserPassword = model.UserPassword;
        sec.OwnerPassword = string.IsNullOrEmpty(model.OwnerPassword) ? model.UserPassword! : model.OwnerPassword;
        sec.PermitPrint = true;
        sec.PermitExtractContent = true;
    }

    private static void WriteBookmarks(PdfDocument doc, List<PdfBookmarkItem> bookmarks)
    {
        if (bookmarks.Count == 0 || doc.PageCount == 0) return;
        doc.Outlines.Clear();
        PdfOutline? lastRoot = null;
        foreach (var bm in bookmarks)
        {
            var pageIdx = Math.Clamp(bm.PageNumber - 1, 0, doc.PageCount - 1);
            var targetPage = doc.Pages[pageIdx];
            if (bm.Level > 0 && lastRoot is not null)
                lastRoot.Outlines.Add(bm.Title, targetPage, true);
            else
                lastRoot = doc.Outlines.Add(bm.Title, targetPage, true);
        }
    }

    private static void WriteStandardAnnots(PdfDocument doc, PdfPage outPage, PdfPageInfo pageInfo)
    {
        var annots = outPage.Elements.GetArray("/Annots");
        if (annots is null && pageInfo.Annotations.Count == 0) return;

        var pw = Math.Max(1.0, outPage.Width.Point);
        var ph = Math.Max(1.0, outPage.Height.Point);
        if (annots is null)
        {
            annots = new PdfArray(doc);
            outPage.Elements["/Annots"] = annots;
        }
        else
        {
            // Remove previous non-widget/non-link standard markup annots so round-trip edits & deletions don't leave ghosts
            for (var i = annots.Elements.Count - 1; i >= 0; i--)
            {
                var d = annots.Elements[i] is PdfReference r ? r.Value as PdfDictionary : annots.Elements[i] as PdfDictionary;
                var st = d?.Elements.GetName("/Subtype");
                if (st is "/Highlight" or "/Square" or "/Circle" or "/FreeText" or "/Ink" or "/Text")
                    annots.Elements.RemoveAt(i);
            }
        }
        if (pageInfo.Annotations.Count == 0) return;

        PdfArray MakeRect(NormalizedRect nr)
        {
            var x1 = nr.X * pw;
            var x2 = nr.Right * pw;
            var y2 = ph - nr.Y * ph;
            var y1 = ph - nr.Bottom * ph;
            var arr = new PdfArray(doc);
            arr.Elements.Add(new PdfReal(x1));
            arr.Elements.Add(new PdfReal(Math.Min(y1, y2)));
            arr.Elements.Add(new PdfReal(x2));
            arr.Elements.Add(new PdfReal(Math.Max(y1, y2)));
            return arr;
        }

        PdfArray MakeRgb(string hex)
        {
            var c = SKColor.TryParse(hex, out var parsed) ? parsed : new SKColor(250, 204, 21);
            var arr = new PdfArray(doc);
            arr.Elements.Add(new PdfReal(c.Red / 255.0));
            arr.Elements.Add(new PdfReal(c.Green / 255.0));
            arr.Elements.Add(new PdfReal(c.Blue / 255.0));
            return arr;
        }

        foreach (var ann in pageInfo.Annotations)
        {
            switch (ann)
            {
                case HighlightAnnotation hl:
                {
                    var d = new PdfDictionary(doc);
                    d.Elements["/Type"] = new PdfName("/Annot");
                    d.Elements["/Subtype"] = new PdfName("/Highlight");
                    d.Elements["/NM"] = new PdfString(hl.Id);
                    d.Elements["/Rect"] = MakeRect(hl.Rect);
                    d.Elements["/C"] = MakeRgb(hl.ColorHex);
                    d.Elements["/F"] = new PdfInteger(4);
                    var x1 = hl.Rect.X * pw; var x2 = hl.Rect.Right * pw;
                    var yTop = ph - hl.Rect.Y * ph; var yBot = ph - hl.Rect.Bottom * ph;
                    var qp = new PdfArray(doc);
                    qp.Elements.Add(new PdfReal(x1)); qp.Elements.Add(new PdfReal(yTop));
                    qp.Elements.Add(new PdfReal(x2)); qp.Elements.Add(new PdfReal(yTop));
                    qp.Elements.Add(new PdfReal(x1)); qp.Elements.Add(new PdfReal(yBot));
                    qp.Elements.Add(new PdfReal(x2)); qp.Elements.Add(new PdfReal(yBot));
                    d.Elements["/QuadPoints"] = qp;
                    doc.Internals.AddObject(d);
                    annots.Elements.Add(d.Reference!);
                    break;
                }
                case RectAnnotation rc:
                {
                    var d = new PdfDictionary(doc);
                    d.Elements["/Type"] = new PdfName("/Annot");
                    d.Elements["/Subtype"] = new PdfName("/Square");
                    d.Elements["/NM"] = new PdfString(rc.Id);
                    d.Elements["/Rect"] = MakeRect(rc.Rect);
                    d.Elements["/C"] = MakeRgb(rc.StrokeHex);
                    d.Elements["/F"] = new PdfInteger(4);
                    doc.Internals.AddObject(d);
                    annots.Elements.Add(d.Reference!);
                    break;
                }
                case EllipseAnnotation el:
                {
                    var d = new PdfDictionary(doc);
                    d.Elements["/Type"] = new PdfName("/Annot");
                    d.Elements["/Subtype"] = new PdfName("/Circle");
                    d.Elements["/NM"] = new PdfString(el.Id);
                    d.Elements["/Rect"] = MakeRect(el.Rect);
                    d.Elements["/C"] = MakeRgb(el.StrokeHex);
                    d.Elements["/F"] = new PdfInteger(4);
                    doc.Internals.AddObject(d);
                    annots.Elements.Add(d.Reference!);
                    break;
                }
                case TextAnnotation txt:
                {
                    var d = new PdfDictionary(doc);
                    d.Elements["/Type"] = new PdfName("/Annot");
                    d.Elements["/Subtype"] = new PdfName("/FreeText");
                    d.Elements["/NM"] = new PdfString(txt.Id);
                    d.Elements["/Rect"] = MakeRect(new NormalizedRect(txt.X, txt.Y, 0.35, 0.05));
                    d.Elements["/Contents"] = new PdfString(txt.Text);
                    d.Elements["/C"] = MakeRgb(txt.ColorHex);
                    d.Elements["/DA"] = new PdfString(string.Create(CultureInfo.InvariantCulture, $"/Helv {txt.FontSize:0.#} Tf 0 g"));
                    d.Elements["/F"] = new PdfInteger(4);
                    doc.Internals.AddObject(d);
                    annots.Elements.Add(d.Reference!);
                    break;
                }
                case InkAnnotation ink when ink.Points.Count >= 2:
                {
                    var d = new PdfDictionary(doc);
                    d.Elements["/Type"] = new PdfName("/Annot");
                    d.Elements["/Subtype"] = new PdfName("/Ink");
                    d.Elements["/NM"] = new PdfString(ink.Id);
                    var minX = ink.Points.Min(p => p.X); var minY = ink.Points.Min(p => p.Y);
                    var maxX = ink.Points.Max(p => p.X); var maxY = ink.Points.Max(p => p.Y);
                    d.Elements["/Rect"] = MakeRect(new NormalizedRect(minX, minY, Math.Max(0.01, maxX - minX), Math.Max(0.01, maxY - minY)));
                    d.Elements["/C"] = MakeRgb(ink.StrokeHex);
                    var strokeArr = new PdfArray(doc);
                    foreach (var pt in ink.Points)
                    {
                        strokeArr.Elements.Add(new PdfReal(pt.X * pw));
                        strokeArr.Elements.Add(new PdfReal(ph - pt.Y * ph));
                    }
                    var inkList = new PdfArray(doc);
                    inkList.Elements.Add(strokeArr);
                    d.Elements["/InkList"] = inkList;
                    d.Elements["/F"] = new PdfInteger(4);
                    doc.Internals.AddObject(d);
                    annots.Elements.Add(d.Reference!);
                    break;
                }
                case StickyNoteAnnotation note:
                {
                    var noteRect = MakeRect(new NormalizedRect(note.X, note.Y, 0.035, 0.035));
                    var d = new PdfDictionary(doc);
                    d.Elements["/Type"] = new PdfName("/Annot");
                    d.Elements["/Subtype"] = new PdfName("/Text");
                    d.Elements["/NM"] = new PdfString(note.Id);
                    d.Elements["/Name"] = new PdfName("/Comment");
                    d.Elements["/Rect"] = noteRect;
                    d.Elements["/C"] = MakeRgb(note.ColorHex);
                    d.Elements["/T"] = new PdfString(note.Author);
                    d.Elements["/Contents"] = new PdfString(note.Text);
                    if (note.IsResolved)
                    {
                        d.Elements["/StateModel"] = new PdfString("Review");
                        d.Elements["/State"] = new PdfString("Completed");
                    }
                    d.Elements["/F"] = new PdfInteger(4);
                    doc.Internals.AddObject(d);
                    annots.Elements.Add(d.Reference!);

                    if (note.Replies is { Count: > 0 })
                    {
                        foreach (var rep in note.Replies)
                        {
                            var rd = new PdfDictionary(doc);
                            rd.Elements["/Type"] = new PdfName("/Annot");
                            rd.Elements["/Subtype"] = new PdfName("/Text");
                            rd.Elements["/NM"] = new PdfString(rep.Id);
                            rd.Elements["/Rect"] = MakeRect(new NormalizedRect(note.X, note.Y, 0.035, 0.035));
                            rd.Elements["/T"] = new PdfString(rep.Author);
                            rd.Elements["/Contents"] = new PdfString(rep.Text);
                            rd.Elements["/IRT"] = d.Reference!;
                            rd.Elements["/RT"] = new PdfName("/R");
                            doc.Internals.AddObject(rd);
                            annots.Elements.Add(rd.Reference!);
                        }
                    }
                    break;
                }
            }
        }
    }

    private PdfPage BuildRedactedPage(
        PdfDocument output,
        string sourcePath,
        PdfPageInfo pageInfo,
        int dpi,
        List<IDisposable> disposables,
        string? openPassword = null)
    {
        // Route through IPdfRenderScheduler so non-thread-safe PDFium is never called concurrently,
        // then immediately evict the temporary high-DPI bitmap so it doesn't pollute the viewer cache.
        var redactDocId = $"__redact_{Guid.NewGuid():N}";
        RenderedPage rendered;
        try
        {
            rendered = renderScheduler.RenderAsync(
                redactDocId,
                sourcePath,
                pageInfo.SourcePageIndex,
                dpi,
                pageInfo.RotationDegrees,
                RenderPriority.VisibleViewport,
                openPassword).GetAwaiter().GetResult();
        }
        finally
        {
            renderScheduler.EvictDocument(redactDocId);
        }
        var pixels = (byte[])rendered.BgraPixels.Clone();

        foreach (var redaction in pageInfo.Annotations.OfType<RedactionAnnotation>())
        {
            var x0 = Math.Clamp((int)Math.Floor(redaction.Rect.X * rendered.Width), 0, rendered.Width);
            var y0 = Math.Clamp((int)Math.Floor(redaction.Rect.Y * rendered.Height), 0, rendered.Height);
            var x1 = Math.Clamp((int)Math.Ceiling(redaction.Rect.Right * rendered.Width), 0, rendered.Width);
            var y1 = Math.Clamp((int)Math.Ceiling(redaction.Rect.Bottom * rendered.Height), 0, rendered.Height);

            for (var y = y0; y < y1; y++)
            {
                var rowStart = y * rendered.Stride;
                for (var x = x0; x < x1; x++)
                {
                    var idx = rowStart + x * 4;
                    pixels[idx] = 0;     // B
                    pixels[idx + 1] = 0; // G
                    pixels[idx + 2] = 0; // R
                    pixels[idx + 3] = 255; // A
                }
            }
        }

        var pngStream = EncodeBgraToPng(pixels, rendered.Width, rendered.Height, rendered.Stride);
        disposables.Add(pngStream);

        var xImage = XImage.FromStream(pngStream);
        disposables.Add(xImage);

        var outPage = output.AddPage();
        outPage.Width = XUnit.FromPoint(pageInfo.EffectiveWidthPoints);
        outPage.Height = XUnit.FromPoint(pageInfo.EffectiveHeightPoints);

        using var gfx = XGraphics.FromPdfPage(outPage);
        gfx.DrawImage(xImage, 0, 0, outPage.Width.Point, outPage.Height.Point);
        return outPage;
    }

    private static MemoryStream EncodeBgraToPng(byte[] bgraPixels, int width, int height, int stride)
    {
        var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        var dstSpan = bitmap.GetPixelSpan();
        var rowBytes = Math.Min(bitmap.RowBytes, stride);
        for (var y = 0; y < height; y++)
        {
            bgraPixels.AsSpan(y * stride, rowBytes).CopyTo(dstSpan.Slice(y * bitmap.RowBytes, rowBytes));
        }

        using var image = SKImage.FromBitmap(bitmap);
        using var encoded = image.Encode(SKEncodedImageFormat.Png, 100);
        var ms = new MemoryStream(encoded.ToArray());
        ms.Position = 0;
        return ms;
    }

    private static string? FormatBatesLabel(PdfBatesOptions? bates, int pageIndex)
    {
        if (bates is null || string.IsNullOrWhiteSpace(bates.Prefix)) return null;
        var num = bates.StartNumber + pageIndex;
        var padded = num.ToString(CultureInfo.InvariantCulture).PadLeft(Math.Clamp(bates.Digits, 1, 10), '0');
        return $"{bates.Prefix.Trim()}-{padded}";
    }

    private static void DrawOverlays(
        PdfPage outPage,
        PdfPageInfo pageInfo,
        PdfWatermarkOptions? watermark,
        string? pageNumberLabel,
        string? batesLabel,
        PdfHeaderFooterOptions? headerFooter,
        int pageNumber,
        int totalPages,
        string? docTitle,
        bool includeRedactions,
        int pageRotation,
        bool burnStandardAnnots = false)
    {
        using var gfx = XGraphics.FromPdfPage(outPage, XGraphicsPdfPageOptions.Append);
        var rawW = outPage.Width.Point;
        var rawH = outPage.Height.Point;

        // Align graphics canvas with visual display orientation when page is rotated.
        var rot = PdfPageInfo.NormalizeRotation(pageRotation);
        var (dispW, dispH) = rot is 90 or 270 ? (rawH, rawW) : (rawW, rawH);

        var state = gfx.Save();
        switch (rot)
        {
            case 90:
                gfx.TranslateTransform(0, rawH);
                gfx.RotateTransform(270);
                break;
            case 180:
                gfx.TranslateTransform(rawW, rawH);
                gfx.RotateTransform(180);
                break;
            case 270:
                gfx.TranslateTransform(rawW, 0);
                gfx.RotateTransform(90);
                break;
        }

        if (watermark is not null && !string.IsNullOrWhiteSpace(watermark.Text))
        {
            var wmState = gfx.Save();
            var color = ParseColor(watermark.ColorHex, watermark.Opacity);
            var font = new XFont("FolioSans", watermark.FontSize, XFontStyleEx.Bold);
            var brush = new XSolidBrush(color);
            gfx.TranslateTransform(dispW / 2.0, dispH / 2.0);
            gfx.RotateTransform(watermark.AngleDegrees);
            gfx.DrawString(watermark.Text, font, brush, new XPoint(0, 0), XStringFormats.Center);
            gfx.Restore(wmState);
        }

        foreach (var annotation in pageInfo.Annotations)
        {
            // Editable standard PDF /Annots (Highlight, Square, Circle, FreeText, Ink, StickyNote) are written
            // exclusively via WriteStandardAnnots on normal Save so they remain editable/deletable without
            // leaving undeletable content-stream ghosts; only burn them into the stream on FlattenAsync.
            if (!burnStandardAnnots && annotation is HighlightAnnotation or RectAnnotation or EllipseAnnotation or TextAnnotation or InkAnnotation or StickyNoteAnnotation)
                continue;

            switch (annotation)
            {
                case HighlightAnnotation h:
                {
                    var brush = new XSolidBrush(ParseColor(h.ColorHex, h.Opacity));
                    gfx.DrawRectangle(brush, h.Rect.X * dispW, h.Rect.Y * dispH, h.Rect.Width * dispW, h.Rect.Height * dispH);
                    break;
                }
                case RectAnnotation r:
                {
                    var pen = new XPen(ParseColor(r.StrokeHex, 1.0), r.StrokeWidth);
                    gfx.DrawRectangle(pen, r.Rect.X * dispW, r.Rect.Y * dispH, r.Rect.Width * dispW, r.Rect.Height * dispH);
                    break;
                }
                case EllipseAnnotation el:
                {
                    var pen = new XPen(ParseColor(el.StrokeHex, 1.0), el.StrokeWidth);
                    gfx.DrawEllipse(pen, el.Rect.X * dispW, el.Rect.Y * dispH, el.Rect.Width * dispW, el.Rect.Height * dispH);
                    break;
                }
                case ArrowAnnotation arr:
                {
                    var color = ParseColor(arr.StrokeHex, 1.0);
                    var pen = new XPen(color, arr.StrokeWidth) { LineCap = XLineCap.Round };
                    var x1 = arr.Start.X * dispW;
                    var y1 = arr.Start.Y * dispH;
                    var x2 = arr.End.X * dispW;
                    var y2 = arr.End.Y * dispH;
                    gfx.DrawLine(pen, x1, y1, x2, y2);
                    var angle = Math.Atan2(y2 - y1, x2 - x1);
                    const double headLen = 11.0;
                    const double spread = Math.PI / 6.0;
                    var pA = new XPoint(x2 - headLen * Math.Cos(angle - spread), y2 - headLen * Math.Sin(angle - spread));
                    var pB = new XPoint(x2 - headLen * Math.Cos(angle + spread), y2 - headLen * Math.Sin(angle + spread));
                    gfx.DrawPolygon(new XSolidBrush(color), [new XPoint(x2, y2), pA, pB], XFillMode.Winding);
                    break;
                }
                case StampAnnotation st when !string.IsNullOrWhiteSpace(st.Label):
                {
                    var stState = gfx.Save();
                    var color = ParseColor(st.ColorHex, 0.88);
                    var font = new XFont("FolioSans", 15, XFontStyleEx.Bold);
                    var text = st.Label.ToUpperInvariant();
                    var size = gfx.MeasureString(text, font);
                    var bw = size.Width + 20;
                    var bh = size.Height + 10;
                    var cx = st.X * dispW + bw / 2.0;
                    var cy = st.Y * dispH + bh / 2.0;
                    gfx.TranslateTransform(cx, cy);
                    gfx.RotateTransform(-10);
                    gfx.DrawRoundedRectangle(new XPen(color, 2.2), new XSolidBrush(ParseColor(st.ColorHex, 0.08)), -bw / 2.0, -bh / 2.0, bw, bh, 5, 5);
                    gfx.DrawString(text, font, new XSolidBrush(color), new XPoint(0, 0), XStringFormats.Center);
                    gfx.Restore(stState);
                    break;
                }
                case TextAnnotation t when !string.IsNullOrWhiteSpace(t.Text):
                {
                    var font = new XFont("FolioSans", t.FontSize, XFontStyleEx.Regular);
                    var brush = new XSolidBrush(ParseColor(t.ColorHex, 1.0));
                    gfx.DrawString(t.Text, font, brush, new XPoint(t.X * dispW, t.Y * dispH), XStringFormats.TopLeft);
                    break;
                }
                case InkAnnotation ink when ink.Points.Count >= 2:
                {
                    var pen = new XPen(ParseColor(ink.StrokeHex, 1.0), ink.StrokeWidth)
                    {
                        LineCap = XLineCap.Round,
                        LineJoin = XLineJoin.Round
                    };
                    var pts = ink.Points.Select(p => new XPoint(p.X * dispW, p.Y * dispH)).ToArray();
                    gfx.DrawLines(pen, pts);
                    break;
                }
                case ImageStampAnnotation img when img.ImageBytes.Length > 0:
                {
                    using var ms = new MemoryStream(img.ImageBytes);
                    using var xImg = XImage.FromStream(ms);
                    gfx.DrawImage(xImg, img.Rect.X * dispW, img.Rect.Y * dispH, img.Rect.Width * dispW, img.Rect.Height * dispH);
                    break;
                }
                case WhiteoutAnnotation wo:
                {
                    var brush = new XSolidBrush(ParseColor(wo.FillHex, 1.0));
                    gfx.DrawRectangle(brush, wo.Rect.X * dispW, wo.Rect.Y * dispH, wo.Rect.Width * dispW, wo.Rect.Height * dispH);
                    break;
                }
                case RedactionAnnotation red when includeRedactions:
                {
                    gfx.DrawRectangle(XBrushes.Black, red.Rect.X * dispW, red.Rect.Y * dispH, red.Rect.Width * dispW, red.Rect.Height * dispH);
                    break;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(pageNumberLabel))
        {
            var pnFont = new XFont("FolioSans", 9, XFontStyleEx.Regular);
            var pnBrush = new XSolidBrush(XColor.FromArgb(180, 75, 85, 99));
            gfx.DrawString(pageNumberLabel, pnFont, pnBrush, new XPoint(dispW / 2.0, dispH - 22), XStringFormats.Center);
        }

        if (!string.IsNullOrWhiteSpace(batesLabel))
        {
            var bFont = new XFont("FolioMono", 9, XFontStyleEx.Regular);
            var bBrush = new XSolidBrush(XColor.FromArgb(220, 30, 41, 59));
            gfx.DrawString(batesLabel, bFont, bBrush, new XRect(24, dispH - 28, dispW - 48, 16), XStringFormats.CenterRight);
        }

        if (headerFooter is { IsEmpty: false } hf)
        {
            string Expand(string raw) => raw
                .Replace("{page}", pageNumber.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                .Replace("{pages}", totalPages.ToString(CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                .Replace("{date}", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), StringComparison.OrdinalIgnoreCase)
                .Replace("{title}", docTitle ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            var hfFont = new XFont("FolioSans", Math.Clamp(hf.FontSize, 7, 16), XFontStyleEx.Regular);
            var hfBrush = new XSolidBrush(XColor.FromArgb(210, 71, 85, 105));
            var hRect = new XRect(28, 16, dispW - 56, 16);
            var fRect = new XRect(28, dispH - 30, dispW - 56, 16);
            if (!string.IsNullOrWhiteSpace(hf.LeftHeader)) gfx.DrawString(Expand(hf.LeftHeader), hfFont, hfBrush, hRect, XStringFormats.CenterLeft);
            if (!string.IsNullOrWhiteSpace(hf.CenterHeader)) gfx.DrawString(Expand(hf.CenterHeader), hfFont, hfBrush, hRect, XStringFormats.Center);
            if (!string.IsNullOrWhiteSpace(hf.RightHeader)) gfx.DrawString(Expand(hf.RightHeader), hfFont, hfBrush, hRect, XStringFormats.CenterRight);
            if (!string.IsNullOrWhiteSpace(hf.LeftFooter)) gfx.DrawString(Expand(hf.LeftFooter), hfFont, hfBrush, fRect, XStringFormats.CenterLeft);
            if (!string.IsNullOrWhiteSpace(hf.CenterFooter)) gfx.DrawString(Expand(hf.CenterFooter), hfFont, hfBrush, fRect, XStringFormats.Center);
            if (!string.IsNullOrWhiteSpace(hf.RightFooter)) gfx.DrawString(Expand(hf.RightFooter), hfFont, hfBrush, fRect, XStringFormats.CenterRight);
        }

        gfx.Restore(state);
    }

    private static void ApplyCropBox(PdfPage page, NormalizedRect? crop)
    {
        if (crop is not { Width: > 0.05, Height: > 0.05 } c) return;
        var w = page.Width.Point;
        var h = page.Height.Point;
        var x1 = Math.Clamp(c.X * w, 0, w - 10);
        var x2 = Math.Clamp(c.Right * w, x1 + 10, w);
        var y1 = Math.Clamp((1.0 - c.Bottom) * h, 0, h - 10);
        var y2 = Math.Clamp((1.0 - c.Y) * h, y1 + 10, h);
        page.CropBox = new PdfRectangle(new XPoint(x1, y1), new XPoint(x2, y2));
    }

    private static XColor ParseColor(string hex, double opacity)
    {
        var clean = hex.Trim().TrimStart('#');
        byte r = 0, g = 0, b = 0;
        if (clean.Length == 6)
        {
            r = byte.Parse(clean.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            g = byte.Parse(clean.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            b = byte.Parse(clean.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        }
        var a = (byte)Math.Clamp(Math.Round(opacity * 255), 0, 255);
        return XColor.FromArgb(a, r, g, b);
    }
}
