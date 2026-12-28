using System.Globalization;
using System.Text;
using Folio.Pdf.Core.Models;
using Folio.Pdf.Core.Rendering;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using SkiaSharp;

namespace Folio.Pdf.Core.Services;

public sealed record OcrRecognizedWord(string Text, NormalizedRect Box, double Confidence);
public sealed record OcrPageResult(int PageIndex, string FullText, IReadOnlyList<OcrRecognizedWord> Words);
public sealed record OcrDocumentResult(int PagesProcessed, int TotalWordsRecognized, string ExtractedText);

/// <summary>
/// 100% Offline, zero-NuGet, cross-platform OCR engine powered by SkiaSharp glyph template matching
/// + Otsu adaptive binarization + connected-component segmentation.
/// Embeds a standard invisible selectable PDF text layer (PDF rendering mode "3 Tr") onto scanned PDFs.
/// </summary>
public static class PdfOfflineOcrEngine
{
    private const int CellW = 16;
    private const int CellH = 20;
    private const int VecLen = CellW * CellH;

    private static readonly Lazy<List<(char Glyph, float[] Features, double AspectRatio)>> Templates = new(BuildReferenceTemplates);

    public static OcrPageResult RecognizePage(RenderedPage rendered, int pageIndex = 0)
    {
        var w = rendered.Width;
        var h = rendered.Height;
        if (w < 8 || h < 8) return new OcrPageResult(pageIndex, string.Empty, []);

        // 1. Grayscale & Otsu adaptive threshold -> binary ink bitmap
        var gray = new byte[w * h];
        var hist = new int[256];
        for (var y = 0; y < h; y++)
        {
            var rowOff = y * rendered.Stride;
            var gOff = y * w;
            for (var x = 0; x < w; x++)
            {
                var p = rowOff + x * 4;
                var lum = (byte)((rendered.BgraPixels[p] * 29 + rendered.BgraPixels[p + 1] * 150 + rendered.BgraPixels[p + 2] * 77) >> 8);
                gray[gOff + x] = lum;
                hist[lum]++;
            }
        }

        var threshold = ComputeOtsuThreshold(hist, w * h);
        var ink = new bool[w * h];
        var rowCounts = new int[h];
        for (var y = 0; y < h; y++)
        {
            var gOff = y * w;
            var count = 0;
            for (var x = 0; x < w; x++)
            {
                if (gray[gOff + x] < threshold)
                {
                    ink[gOff + x] = true;
                    count++;
                }
            }
            rowCounts[y] = count;
        }

        // 2. Horizontal projection -> text line bands
        var bands = new List<(int Y0, int Y1)>();
        var inBand = false;
        var bandStart = 0;
        for (var y = 0; y < h; y++)
        {
            if (rowCounts[y] >= 2)
            {
                if (!inBand) { inBand = true; bandStart = y; }
            }
            else if (inBand)
            {
                if (y - bandStart >= 5) bands.Add((bandStart, y - 1));
                inBand = false;
            }
        }
        if (inBand && h - bandStart >= 5) bands.Add((bandStart, h - 1));

        // 3. Vertical projection within each line band -> glyphs & words
        var templates = Templates.Value;
        var words = new List<OcrRecognizedWord>();
        var fullText = new StringBuilder();

        foreach (var (y0, y1) in bands)
        {
            var bandH = y1 - y0 + 1;
            if (bandH > h * 0.25) continue; // skip huge solid graphic blocks

            var colHasInk = new bool[w];
            for (var x = 0; x < w; x++)
            {
                for (var y = y0; y <= y1; y++)
                {
                    if (ink[y * w + x]) { colHasInk[x] = true; break; }
                }
            }

            // Collect horizontal glyph spans
            var spans = new List<(int X0, int X1)>();
            var inSpan = false;
            var spanStart = 0;
            for (var x = 0; x < w; x++)
            {
                if (colHasInk[x])
                {
                    if (!inSpan) { inSpan = true; spanStart = x; }
                }
                else if (inSpan)
                {
                    if (x - spanStart >= 1) spans.Add((spanStart, x - 1));
                    inSpan = false;
                }
            }
            if (inSpan) spans.Add((spanStart, w - 1));
            if (spans.Count == 0) continue;

            var spaceGap = Math.Max(3.0, bandH * 0.34);
            var curWord = new StringBuilder();
            var wordX0 = spans[0].X0;
            var wordX1 = spans[0].X1;
            double confSum = 0;
            int confCount = 0;

            void FlushWord()
            {
                if (curWord.Length == 0) return;
                var txt = curWord.ToString();
                var box = new NormalizedRect(
                    Math.Clamp(wordX0 / (double)w, 0, 1),
                    Math.Clamp(y0 / (double)h, 0, 1),
                    Math.Clamp((wordX1 - wordX0 + 1) / (double)w, 0.005, 1),
                    Math.Clamp(bandH / (double)h, 0.005, 1));
                words.Add(new OcrRecognizedWord(txt, box, confCount > 0 ? confSum / confCount : 0));
                if (fullText.Length > 0 && fullText[^1] != '\n') fullText.Append(' ');
                fullText.Append(txt);
                curWord.Clear();
                confSum = 0;
                confCount = 0;
            }

            for (var si = 0; si < spans.Count; si++)
            {
                var (sx0, sx1) = spans[si];
                if (si > 0 && sx0 - spans[si - 1].X1 > spaceGap)
                {
                    FlushWord();
                    wordX0 = sx0;
                }

                // Tighten vertical bounds of the glyph
                int gy0 = y1, gy1 = y0;
                for (var y = y0; y <= y1; y++)
                {
                    for (var x = sx0; x <= sx1; x++)
                    {
                        if (ink[y * w + x])
                        {
                            if (y < gy0) gy0 = y;
                            if (y > gy1) gy1 = y;
                        }
                    }
                }
                if (gy1 < gy0) continue;

                var gw = sx1 - sx0 + 1;
                var gh = gy1 - gy0 + 1;
                if (gw > bandH * 2.4) continue; // skip merged horizontal rules

                var feat = ExtractGlyphFeature(ink, w, sx0, gy0, gw, gh);
                var aspect = gw / (double)Math.Max(1, gh);
                var (bestChar, bestScore) = MatchGlyph(feat, aspect, templates);
                if (bestScore >= 0.25)
                {
                    if (curWord.Length == 0) wordX0 = sx0;
                    wordX1 = sx1;
                    curWord.Append(bestChar);
                    confSum += bestScore;
                    confCount++;
                }
            }

            FlushWord();
            if (fullText.Length > 0 && fullText[^1] != '\n')
                fullText.AppendLine();
        }

        return new OcrPageResult(pageIndex, fullText.ToString().Trim(), words);
    }

    /// <summary>
    /// Runs offline OCR across all pages of a PDF and saves a new searchable PDF with invisible
    /// selectable PDF text layers (rendering mode 3 Tr) embedded on every recognized page.
    /// </summary>
    public static async Task<OcrDocumentResult> MakeSearchablePdfAsync(
        PdfDocumentModel model,
        IPdfRenderScheduler renderScheduler,
        string destinationPath,
        int dpi = 160,
        string? sourcePdfOverride = null,
        CancellationToken cancellationToken = default)
    {
        var pageResults = new List<OcrPageResult>(model.Pages.Count);
        var allText = new StringBuilder();
        var totalWords = 0;

        for (var i = 0; i < model.Pages.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var pageInfo = model.Pages[i];
            if (pageInfo.IsBlankPage || pageInfo.SourcePageIndex < 0)
            {
                pageResults.Add(new OcrPageResult(i, string.Empty, []));
                continue;
            }

            var srcPath = pageInfo.SourceFilePath ?? model.FilePath;
            var ocrDocId = $"__ocr_{Guid.NewGuid():N}";
            RenderedPage rendered;
            try
            {
                rendered = await renderScheduler.RenderAsync(
                    ocrDocId, srcPath, pageInfo.SourcePageIndex, dpi, pageInfo.RotationDegrees,
                    RenderPriority.VisibleViewport, model.OpenPassword, cancellationToken);
            }
            finally
            {
                renderScheduler.EvictDocument(ocrDocId);
            }

            var res = await Task.Run(() => RecognizePage(rendered, i), cancellationToken);
            pageResults.Add(res);
            totalWords += res.Words.Count;
            if (!string.IsNullOrWhiteSpace(res.FullText))
            {
                allText.AppendLine(CultureInfo.InvariantCulture, $"--- Page {i + 1} ---");
                allText.AppendLine(res.FullText);
            }
        }

        // Inject invisible searchable text stream (3 Tr) into output PDF
        await Task.Run(() =>
        {
            var fullDest = Path.GetFullPath(destinationPath);
            Directory.CreateDirectory(Path.GetDirectoryName(fullDest) ?? ".");
            var tmp = fullDest + ".folio.tmp";

            var basePdfPath = !string.IsNullOrWhiteSpace(sourcePdfOverride) && File.Exists(sourcePdfOverride)
                ? sourcePdfOverride
                : model.FilePath;
            var openPwd = string.Equals(basePdfPath, model.FilePath, StringComparison.OrdinalIgnoreCase) ? model.OpenPassword : null;

            using (var doc = string.IsNullOrEmpty(openPwd)
                ? PdfReader.Open(basePdfPath, PdfDocumentOpenMode.Modify)
                : PdfReader.Open(basePdfPath, openPwd, PdfDocumentOpenMode.Modify))
            {
                for (var i = 0; i < Math.Min(doc.PageCount, pageResults.Count); i++)
                {
                    var res = pageResults[i];
                    if (res.Words.Count == 0) continue;

                    var pdfPage = doc.Pages[i];
                    var pw = pdfPage.Width.Point;
                    var ph = pdfPage.Height.Point;

                    // Ensure standard Type1 Helvetica font /FOCR is registered in /Resources /Font
                    var resources = pdfPage.Elements.GetDictionary("/Resources");
                    if (resources is null)
                    {
                        resources = new PdfDictionary(doc);
                        pdfPage.Elements["/Resources"] = resources;
                    }
                    var fonts = resources.Elements.GetDictionary("/Font");
                    if (fonts is null)
                    {
                        fonts = new PdfDictionary(doc);
                        resources.Elements["/Font"] = fonts;
                    }
                    if (!fonts.Elements.ContainsKey("/FOCR"))
                    {
                        var fDict = new PdfDictionary(doc);
                        fDict.Elements["/Type"] = new PdfName("/Font");
                        fDict.Elements["/Subtype"] = new PdfName("/Type1");
                        fDict.Elements["/BaseFont"] = new PdfName("/Helvetica");
                        doc.Internals.AddObject(fDict);
                        fonts.Elements["/FOCR"] = fDict.Reference!;
                    }

                    var sb = new StringBuilder();
                    sb.AppendLine("q");
                    sb.AppendLine("BT");
                    sb.AppendLine("3 Tr"); // Invisible searchable text rendering mode
                    foreach (var word in res.Words)
                    {
                        var fontSize = Math.Clamp(word.Box.Height * ph * 0.9, 6.0, 48.0);
                        var px = word.Box.X * pw;
                        var py = Math.Max(2.0, ph - word.Box.Bottom * ph);
                        sb.AppendLine(CultureInfo.InvariantCulture, $"/FOCR {fontSize:0.##} Tf");
                        sb.AppendLine(CultureInfo.InvariantCulture, $"1 0 0 1 {px:0.##} {py:0.##} Tm");
                        sb.AppendLine(CultureInfo.InvariantCulture, $"({EscapePdfLiteral(word.Text)} ) Tj");
                    }
                    sb.AppendLine("ET");
                    sb.AppendLine("Q");

                    var contentBytes = Encoding.ASCII.GetBytes(sb.ToString());
                    var streamObj = new PdfDictionary(doc);
                    streamObj.CreateStream(contentBytes);
                    doc.Internals.AddObject(streamObj);

                    var existing = pdfPage.Elements["/Contents"];
                    if (existing is PdfArray arr)
                    {
                        arr.Elements.Add(streamObj.Reference!);
                    }
                    else if (existing is PdfReference existingRef)
                    {
                        var newArr = new PdfArray(doc);
                        newArr.Elements.Add(existingRef);
                        newArr.Elements.Add(streamObj.Reference!);
                        pdfPage.Elements["/Contents"] = newArr;
                    }
                    else
                    {
                        pdfPage.Elements["/Contents"] = streamObj.Reference!;
                    }
                }

                doc.Save(tmp);
            }

            File.Move(tmp, fullDest, overwrite: true);
        }, cancellationToken);

        return new OcrDocumentResult(pageResults.Count, totalWords, allText.ToString().Trim());
    }

    private static string EscapePdfLiteral(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is '\\' or '(' or ')') sb.Append('\\');
            sb.Append(ch >= 32 && ch <= 126 ? ch : ' ');
        }
        return sb.ToString();
    }

    private static int ComputeOtsuThreshold(int[] hist, int total)
    {
        if (total <= 0) return 180;
        double sum = 0;
        for (var i = 0; i < 256; i++) sum += i * hist[i];
        double sumB = 0;
        int wB = 0;
        double maxVar = -1;
        var thresh = 180;
        for (var t = 0; t < 256; t++)
        {
            wB += hist[t];
            if (wB == 0) continue;
            var wF = total - wB;
            if (wF == 0) break;
            sumB += t * hist[t];
            var mB = sumB / wB;
            var mF = (sum - sumB) / wF;
            var varBetween = (double)wB * wF * (mB - mF) * (mB - mF);
            if (varBetween > maxVar) { maxVar = varBetween; thresh = t; }
        }
        return Math.Clamp(thresh, 90, 225);
    }

    private static float[] ExtractGlyphFeature(bool[] ink, int imgW, int gx, int gy, int gw, int gh)
    {
        var vec = new float[VecLen];
        double normSq = 0;
        for (var cy = 0; cy < CellH; cy++)
        {
            var sy0 = gy + (int)Math.Floor(cy * gh / (double)CellH);
            var sy1 = Math.Max(sy0 + 1, gy + (int)Math.Ceiling((cy + 1) * gh / (double)CellH));
            for (var cx = 0; cx < CellW; cx++)
            {
                var sx0 = gx + (int)Math.Floor(cx * gw / (double)CellW);
                var sx1 = Math.Max(sx0 + 1, gx + (int)Math.Ceiling((cx + 1) * gw / (double)CellW));
                var hits = 0;
                var cnt = 0;
                for (var y = sy0; y < sy1 && y < gy + gh; y++)
                {
                    for (var x = sx0; x < sx1 && x < gx + gw; x++)
                    {
                        cnt++;
                        if (ink[y * imgW + x]) hits++;
                    }
                }
                var val = cnt > 0 ? hits / (float)cnt : 0f;
                vec[cy * CellW + cx] = val;
                normSq += val * val;
            }
        }
        var norm = (float)Math.Sqrt(normSq);
        if (norm > 1e-5f)
        {
            for (var i = 0; i < VecLen; i++) vec[i] /= norm;
        }
        return vec;
    }

    private static (char Glyph, double Score) MatchGlyph(float[] feat, double aspect, List<(char Glyph, float[] Features, double AspectRatio)> templates)
    {
        char best = '?';
        double bestScore = -1;
        foreach (var (ch, tFeat, tAspect) in templates)
        {
            var aspectDiff = Math.Abs(aspect - tAspect);
            if (aspectDiff > 0.65) continue;
            double dot = 0;
            for (var i = 0; i < VecLen; i++) dot += feat[i] * tFeat[i];
            var score = dot - aspectDiff * 0.12;
            if (score > bestScore)
            {
                bestScore = score;
                best = ch;
            }
        }
        return (best, bestScore);
    }

    private static List<(char Glyph, float[] Features, double AspectRatio)> BuildReferenceTemplates()
    {
        const string charset = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789.,!?:;-/()@#%&";
        var list = new List<(char, float[], double)>();
        var families = new[] { "Arial", "Segoe UI", "DejaVu Sans", "Liberation Sans", "" };
        var typefaces = new List<SKTypeface>();
        foreach (var fam in families)
        {
            var tf = string.IsNullOrEmpty(fam) ? SKTypeface.Default : SKTypeface.FromFamilyName(fam);
            if (tf is not null && !typefaces.Any(t => string.Equals(t.FamilyName, tf.FamilyName, StringComparison.OrdinalIgnoreCase)))
                typefaces.Add(tf);
            if (typefaces.Count >= 2) break;
        }
        if (typefaces.Count == 0) typefaces.Add(SKTypeface.Default);

        foreach (var tf in typefaces)
        {
            using var font = new SKFont(tf, 36f);
            using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
            using var bmp = new SKBitmap(64, 64, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(bmp);

            foreach (var ch in charset)
            {
                canvas.Clear(SKColors.White);
                canvas.DrawText(ch.ToString(), 12, 46, SKTextAlign.Left, font, paint);
                var span = bmp.GetPixelSpan();
                var ink = new bool[64 * 64];
                int minX = 64, minY = 64, maxX = -1, maxY = -1;
                for (var y = 0; y < 64; y++)
                {
                    for (var x = 0; x < 64; x++)
                    {
                        var off = (y * 64 + x) * 4;
                        if (span[off] < 180)
                        {
                            ink[y * 64 + x] = true;
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                            if (y < minY) minY = y;
                            if (y > maxY) maxY = y;
                        }
                    }
                }
                if (maxX < minX || maxY < minY) continue;
                var gw = maxX - minX + 1;
                var gh = maxY - minY + 1;
                var feat = ExtractGlyphFeature(ink, 64, minX, minY, gw, gh);
                list.Add((ch, feat, gw / (double)Math.Max(1, gh)));
            }
        }
        return list;
    }
}
