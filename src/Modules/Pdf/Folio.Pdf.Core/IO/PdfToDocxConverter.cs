using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using Folio.Core.Abstractions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;

namespace Folio.Pdf.Core.IO;

/// <summary>
/// Converts a PDF document into an editable OpenXML Word (.docx) document using PdfPig
/// word-geometry line reconstruction and DocumentFormat.OpenXml (both MIT/Apache-2.0).
/// </summary>
public sealed class PdfToDocxConverter : IDocumentConverter
{
    public string SourceExtension => ".pdf";
    public string TargetExtension => ".docx";
    public string DisplayName => "PDF to Word Document (.docx)";

    public Task ConvertAsync(
        ConversionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            ExportPdfToDocx(request.SourcePath, request.DestinationPath, progress, openPassword: null, cancellationToken);
        }, cancellationToken);
    }

    public static void ExportPdfToDocx(
        string pdfPath,
        string destinationDocxPath,
        IProgress<double>? progress = null,
        string? openPassword = null,
        CancellationToken cancellationToken = default)
    {
        var fullSrc = Path.GetFullPath(pdfPath);
        var fullDest = Path.GetFullPath(destinationDocxPath);
        var dir = Path.GetDirectoryName(fullDest) ?? ".";
        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".{Path.GetFileName(fullDest)}.{Guid.NewGuid():N}.folio.tmp");

        try
        {
            using var pdf = string.IsNullOrEmpty(openPassword)
                ? PdfDocument.Open(fullSrc)
                : PdfDocument.Open(fullSrc, new ParsingOptions { Password = openPassword });
            using (var wordDoc = WordprocessingDocument.Create(tempPath, WordprocessingDocumentType.Document))
            {
                wordDoc.PackageProperties.Title = pdf.Information.Title ?? Path.GetFileNameWithoutExtension(fullSrc);
                wordDoc.PackageProperties.Creator = "Folio";

                var mainPart = wordDoc.AddMainDocumentPart();
                AddBasicStyles(mainPart);
                var body = new Body();

                var allWordSizes = new List<double>();
                for (var p = 1; p <= pdf.NumberOfPages; p++)
                {
                    foreach (var w in pdf.GetPage(p).GetWords())
                    {
                        var sz = w.Letters.Count > 0 ? w.Letters[0].PointSize : 11.0;
                        if (sz > 3 && sz < 96) allWordSizes.Add(sz);
                    }
                }
                allWordSizes.Sort();
                var medianSize = allWordSizes.Count > 0 ? allWordSizes[allWordSizes.Count / 2] : 11.0;

                for (var p = 1; p <= pdf.NumberOfPages; p++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var page = pdf.GetPage(p);
                    var lines = ReconstructLines(page.GetWords());

                    var paraBuffer = new StringBuilder();
                    double prevBottom = double.NaN;
                    double prevLineHeight = medianSize * 1.4;

                    void FlushParagraph()
                    {
                        if (paraBuffer.Length == 0) return;
                        body.AppendChild(CreateParagraph(paraBuffer.ToString().Trim(), styleId: null, fontSizePts: Math.Clamp(medianSize, 9.5, 13.0), bold: false));
                        paraBuffer.Clear();
                    }

                    foreach (var line in lines)
                    {
                        var isHeading = line.AvgFontSize >= medianSize * 1.24 && line.Text.Length <= 140;
                        if (isHeading)
                        {
                            FlushParagraph();
                            var hStyle = line.AvgFontSize >= medianSize * 1.55 ? "Heading1" : "Heading2";
                            body.AppendChild(CreateParagraph(line.Text, hStyle, Math.Clamp(line.AvgFontSize, 13.5, 26.0), bold: true));
                            prevBottom = line.Bottom;
                            prevLineHeight = line.Height;
                            continue;
                        }

                        var verticalGap = double.IsNaN(prevBottom) ? 0 : prevBottom - line.Top;
                        if (paraBuffer.Length > 0 && verticalGap > Math.Max(prevLineHeight * 0.9, medianSize * 1.1))
                        {
                            FlushParagraph();
                        }

                        if (paraBuffer.Length > 0) paraBuffer.Append(' ');
                        paraBuffer.Append(line.Text);
                        prevBottom = line.Bottom;
                        prevLineHeight = Math.Max(line.Height, medianSize);
                    }

                    FlushParagraph();

                    if (p < pdf.NumberOfPages)
                    {
                        body.AppendChild(new Paragraph(new Run(new Break { Type = BreakValues.Page })));
                    }

                    progress?.Report(p / (double)Math.Max(1, pdf.NumberOfPages));
                }

                if (!body.Elements<Paragraph>().Any())
                {
                    body.AppendChild(CreateParagraph("(No extractable text found in PDF)", null, 11.0, false));
                }

                body.AppendChild(new SectionProperties(
                    new DocumentFormat.OpenXml.Wordprocessing.PageSize { Width = 11906U, Height = 16838U },
                    new PageMargin { Top = 1134, Bottom = 1134, Left = 1134U, Right = 1134U }));

                mainPart.Document = new Document(body);
                mainPart.Document.Save();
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
    }

    private sealed record TextLine(string Text, double Top, double Bottom, double Height, double AvgFontSize);

    private static List<TextLine> ReconstructLines(IEnumerable<Word> words)
    {
        var sorted = words
            .Where(w => !string.IsNullOrWhiteSpace(w.Text))
            .OrderByDescending(w => w.BoundingBox.Bottom)
            .ThenBy(w => w.BoundingBox.Left)
            .ToList();

        var groups = new List<List<Word>>();
        foreach (var word in sorted)
        {
            var matched = false;
            var wordMidY = (word.BoundingBox.Top + word.BoundingBox.Bottom) / 2.0;
            foreach (var g in groups)
            {
                var refWord = g[0];
                var refMidY = (refWord.BoundingBox.Top + refWord.BoundingBox.Bottom) / 2.0;
                var tol = Math.Max(3.5, Math.Max(word.BoundingBox.Height, refWord.BoundingBox.Height) * 0.55);
                if (Math.Abs(wordMidY - refMidY) <= tol)
                {
                    g.Add(word);
                    matched = true;
                    break;
                }
            }
            if (!matched) groups.Add([word]);
        }

        var result = new List<TextLine>(groups.Count);
        foreach (var g in groups.OrderByDescending(g => g.Average(w => w.BoundingBox.Top)))
        {
            var ordered = g.OrderBy(w => w.BoundingBox.Left).ToList();
            var text = string.Join(" ", ordered.Select(w => w.Text));
            var top = ordered.Max(w => w.BoundingBox.Top);
            var bottom = ordered.Min(w => w.BoundingBox.Bottom);
            var avgFont = ordered.Average(w => w.Letters.Count > 0 ? w.Letters[0].PointSize : 11.0);
            result.Add(new TextLine(text, top, bottom, Math.Max(8.0, top - bottom), avgFont));
        }
        return result;
    }

    private static Paragraph CreateParagraph(string text, string? styleId, double fontSizePts, bool bold)
    {
        var pPr = new ParagraphProperties(new SpacingBetweenLines { After = "120", Line = "276", LineRule = LineSpacingRuleValues.Auto });
        if (!string.IsNullOrEmpty(styleId))
            pPr.ParagraphStyleId = new ParagraphStyleId { Val = styleId };

        var halfPts = ((int)Math.Round(fontSizePts * 2)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        var rPr = new RunProperties(
            new RunFonts { Ascii = "Segoe UI", HighAnsi = "Segoe UI" },
            new FontSize { Val = halfPts },
            new Color { Val = bold ? "0F172A" : "111827" });
        if (bold) rPr.AppendChild(new Bold());

        return new Paragraph(pPr, new Run(rPr, new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
    }

    private static void AddBasicStyles(MainDocumentPart mainPart)
    {
        var stylesPart = mainPart.AddNewPart<StyleDefinitionsPart>();
        stylesPart.Styles = new Styles(
            new Style(new StyleName { Val = "Heading 1" }) { Type = StyleValues.Paragraph, StyleId = "Heading1" },
            new Style(new StyleName { Val = "Heading 2" }) { Type = StyleValues.Paragraph, StyleId = "Heading2" });
        stylesPart.Styles.Save();
    }
}
