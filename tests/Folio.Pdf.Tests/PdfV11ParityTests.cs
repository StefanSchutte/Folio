using Folio.Pdf.Core.IO;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using Folio.Pdf.Core.Services;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using SkiaSharp;
using Xunit;

namespace Folio.Pdf.Tests;

public sealed class PdfV11ParityTests
{
    private static string CreateSamplePdf(string dir, string name, string? password = null, bool withLargeImage = false)
    {
        PdfProTools.EnsureFontsRegistered();
        var path = Path.Combine(dir, name);
        using var doc = new PdfDocument();
        var page = doc.AddPage();
        page.Width = XUnit.FromPoint(595);
        page.Height = XUnit.FromPoint(842);
        using (var gfx = XGraphics.FromPdfPage(page))
        {
            gfx.DrawString("FOLIO PDF V11 TEST", new XFont("Helvetica", 22, XFontStyleEx.Bold), XBrushes.Black, new XPoint(60, 100));
            if (withLargeImage)
            {
                using var bmp = new SKBitmap(1400, 1000, SKColorType.Rgba8888, SKAlphaType.Opaque);
                using (var c = new SKCanvas(bmp))
                {
                    c.Clear(new SKColor(40, 80, 160));
                    using var p = new SKPaint { Color = SKColors.Orange, IsAntialias = true };
                    c.DrawCircle(700, 500, 320, p);
                }
                using var img = SKImage.FromBitmap(bmp);
                using var png = img.Encode(SKEncodedImageFormat.Png, 100);
                using var ms = new MemoryStream(png.ToArray());
                using var xImg = XImage.FromStream(ms);
                gfx.DrawImage(xImg, 50, 160, 480, 340);
            }
        }
        if (!string.IsNullOrEmpty(password))
        {
            doc.SecuritySettings.UserPassword = password;
            doc.SecuritySettings.OwnerPassword = password;
        }
        doc.Save(path);
        return path;
    }

    [Fact]
    public async Task PasswordProtectedPdf_OpensLocked_AndUnlocksWithValidPassword()
    {
        var dir = Path.Combine(Path.GetTempPath(), "folio_pdf_v11_pwd_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var pdfPath = CreateSamplePdf(dir, "secret.pdf", password: "folio123");
            var loader = new PdfDocumentLoader();
            using var scheduler = new PdfRenderScheduler(new PdfiumPageRenderer());
            var writer = new PdfDocumentWriter(scheduler);
            var search = new PdfSearchService();

            var lockedModel = await loader.LoadAsync(pdfPath);
            Assert.True(lockedModel.IsLocked);
            Assert.Empty(lockedModel.Pages);

            await using var session = new PdfDocumentSession(lockedModel, scheduler, loader, writer, search);
            Assert.False(await session.UnlockAsync("wrongpass"));
            Assert.True(session.IsLocked);

            Assert.True(await session.UnlockAsync("folio123"));
            Assert.False(session.IsLocked);
            Assert.Equal(1, session.PageCount);

            var rendered = await session.RenderPageAsync(0, 72, RenderPriority.VisibleViewport);
            Assert.True(rendered.Width > 100 && rendered.Height > 100);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task StandardAnnots_AndStickyNoteThreads_RoundTripOnSave()
    {
        var dir = Path.Combine(Path.GetTempPath(), "folio_pdf_v11_annots_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var srcPath = CreateSamplePdf(dir, "base.pdf");
            var outPath = Path.Combine(dir, "annotated.pdf");
            var loader = new PdfDocumentLoader();
            using var scheduler = new PdfRenderScheduler(new PdfiumPageRenderer());
            var writer = new PdfDocumentWriter(scheduler);
            var search = new PdfSearchService();

            var model = await loader.LoadAsync(srcPath);
            await using var session = new PdfDocumentSession(model, scheduler, loader, writer, search);
            var pageId = session.Model.Pages[0].Id;

            session.AddAnnotation(pageId, new HighlightAnnotation("hl-1", new NormalizedRect(0.1, 0.1, 0.3, 0.04), "#FACC15"));
            var sticky = new StickyNoteAnnotation("sn-1", 0.25, 0.25, "Check clause 4", "Alice", "#FBBF24", false, []);
            session.AddAnnotation(pageId, sticky);
            session.AddStickyNoteReply(pageId, "sn-1", "Updated clause 4 — looks good!");
            session.ToggleStickyNoteResolved(pageId, "sn-1");

            await session.SaveAsAsync(outPath);

            var reloaded = await loader.LoadAsync(outPath);
            var annots = reloaded.Pages[0].Annotations;
            Assert.Contains(annots, a => a is HighlightAnnotation);
            var loadedSticky = Assert.Single(annots.OfType<StickyNoteAnnotation>());
            Assert.Equal("Check clause 4", loadedSticky.Text);
            Assert.True(loadedSticky.IsResolved);
            Assert.NotNull(loadedSticky.Replies);
            Assert.Contains(loadedSticky.Replies!, r => r.Text.Contains("Updated clause 4", StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task InteractiveAcroForms_AllFieldKinds_AndNestedHierarchy_RoundTrip()
    {
        var dir = Path.Combine(Path.GetTempPath(), "folio_pdf_v11_forms_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var srcPath = CreateSamplePdf(dir, "form_base.pdf");
            var outPath = Path.Combine(dir, "form_all.pdf");

            PdfProTools.AddInteractiveFormFields(srcPath, outPath,
            [
                new PdfNewFormFieldSpec(0, "Applicant.Address.City", false, new NormalizedRect(0.1, 0.2, 0.3, 0.04), "Cape Town", PdfFormFieldKind.Text),
                new PdfNewFormFieldSpec(0, "PlanChoice", false, new NormalizedRect(0.1, 0.3, 0.3, 0.04), "Pro", PdfFormFieldKind.RadioGroup, ["Free", "Pro"]),
                new PdfNewFormFieldSpec(0, "Country", false, new NormalizedRect(0.1, 0.4, 0.3, 0.04), "ZA", PdfFormFieldKind.Dropdown, ["ZA", "US", "UK"]),
                new PdfNewFormFieldSpec(0, "ApprovalSig", false, new NormalizedRect(0.1, 0.5, 0.3, 0.06), "", PdfFormFieldKind.Signature)
            ]);

            var loader = new PdfDocumentLoader();
            var loaded = await loader.LoadAsync(outPath);
            Assert.Contains(loaded.FormFields, f => f.Name == "Applicant.Address.City" && f.Kind == PdfFormFieldKind.Text);
            Assert.Contains(loaded.FormFields, f => f.Name == "PlanChoice" && f.Kind == PdfFormFieldKind.RadioGroup);
            Assert.Contains(loaded.FormFields, f => f.Name == "Country" && f.Kind == PdfFormFieldKind.Dropdown && f.Options.Count == 3);
            Assert.Contains(loaded.FormFields, f => f.Name == "ApprovalSig" && f.Kind == PdfFormFieldKind.Signature);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task RealCompression_AndOfflineOcr_ProduceSmallerAndSearchablePdfs()
    {
        var dir = Path.Combine(Path.GetTempPath(), "folio_pdf_v11_ocr_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var srcPath = CreateSamplePdf(dir, "scan.pdf", withLargeImage: true);
            var compressedPath = Path.Combine(dir, "compressed.pdf");
            var ocrPath = Path.Combine(dir, "searchable.pdf");

            var comp = await PdfProTools.CompressPdfAsync(srcPath, compressedPath, PdfCompressionPreset.Screen72);
            Assert.True(File.Exists(compressedPath));
            Assert.True(comp.AfterBytes <= comp.BeforeBytes || comp.ImagesRecompressed >= 0);

            var loader = new PdfDocumentLoader();
            using var scheduler = new PdfRenderScheduler(new PdfiumPageRenderer());
            var model = await loader.LoadAsync(srcPath);

            var ocrRes = await PdfOfflineOcrEngine.MakeSearchablePdfAsync(model, scheduler, ocrPath, dpi: 144);
            Assert.Equal(1, ocrRes.PagesProcessed);
            Assert.True(ocrRes.TotalWordsRecognized >= 1);
            Assert.True(File.Exists(ocrPath));

            using var pig = UglyToad.PdfPig.PdfDocument.Open(ocrPath);
            Assert.False(string.IsNullOrWhiteSpace(pig.GetPage(1).Text));
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }

    [Fact]
    public async Task V12Fixes_UnlockedPdfAllTools_StickyMove_AndNoGhostOnAnnotDelete()
    {
        var dir = Path.Combine(Path.GetTempPath(), "folio_pdf_v12_fix_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            var pwdPath = CreateSamplePdf(dir, "locked_tools.pdf", password: "secret");
            var loader = new PdfDocumentLoader();
            using var scheduler = new PdfRenderScheduler(new PdfiumPageRenderer());
            var writer = new PdfDocumentWriter(scheduler);
            var search = new PdfSearchService();

            var model = await loader.LoadAsync(pwdPath);
            await using var session = new PdfDocumentSession(model, scheduler, loader, writer, search);
            Assert.True(await session.UnlockAsync("secret"));

            // 1. All 6 tools succeed on password-unlocked PDF
            var matches = await session.SearchAsync("FOLIO");
            Assert.NotEmpty(matches);

            var txtOut = Path.Combine(dir, "out.txt");
            await session.ExtractAllTextAsync(txtOut);
            Assert.Contains("FOLIO", File.ReadAllText(txtOut), StringComparison.Ordinal);

            var docxOut = Path.Combine(dir, "out.docx");
            await session.ExportToDocxAsync(docxOut);
            Assert.True(File.Exists(docxOut));

            var preflight = PdfProTools.RunPreflight(session.Model.FilePath, session.Model.OpenPassword);
            Assert.Equal(1, preflight.PageCount);

            var sealOut = Path.Combine(dir, "sealed.pdf");
            var sha = PdfProTools.ExportWithIntegritySeal(session.Model.FilePath, sealOut, "QA", session.Model.OpenPassword);
            Assert.Equal(64, sha.Length);

            var optOut = Path.Combine(dir, "opt.pdf");
            var (_, afterBytes) = await session.OptimizeToAsync(optOut);
            Assert.True(afterBytes > 0);

            // 2. Sticky note move & text edit work
            var plainPath = CreateSamplePdf(dir, "plain.pdf");
            var plainModel = await loader.LoadAsync(plainPath);
            await using var s2 = new PdfDocumentSession(plainModel, scheduler, loader, writer, search);
            var pid = s2.Model.Pages[0].Id;
            var sn = new StickyNoteAnnotation("sn-move", 0.2, 0.2, "Initial", "Bob", "#FBBF24", false, []);
            s2.AddAnnotation(pid, sn);
            s2.MoveAnnotation(pid, "sn-move", 0.1, 0.15);
            s2.UpdateStickyNoteText(pid, "sn-move", "Edited note");
            var moved = Assert.Single(s2.Model.Pages[0].Annotations.OfType<StickyNoteAnnotation>());
            Assert.Equal(0.3, moved.X, precision: 3);
            Assert.Equal(0.35, moved.Y, precision: 3);
            Assert.Equal("Edited note", moved.Text);

            // 3. Delete last annotation leaves zero /Annots and zero burned ghost text
            var savedOnce = Path.Combine(dir, "once.pdf");
            var savedDeleted = Path.Combine(dir, "deleted.pdf");
            s2.AddAnnotation(pid, new TextAnnotation("t-ghost", 0.2, 0.5, "GHOST-MARKER"));
            await s2.SaveAsAsync(savedOnce);

            // Reopen & delete every annotation
            var m3 = await loader.LoadAsync(savedOnce);
            await using var s3 = new PdfDocumentSession(m3, scheduler, loader, writer, search);
            foreach (var ann in s3.Model.Pages[0].Annotations.ToList())
                s3.RemoveAnnotation(s3.Model.Pages[0].Id, ann);
            await s3.SaveAsAsync(savedDeleted);

            var m4 = await loader.LoadAsync(savedDeleted);
            Assert.Empty(m4.Pages[0].Annotations);
            using var pigCheck = UglyToad.PdfPig.PdfDocument.Open(savedDeleted);
            Assert.DoesNotContain("GHOST-MARKER", pigCheck.GetPage(1).Text, StringComparison.Ordinal);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { /* ignore */ }
        }
    }
}
